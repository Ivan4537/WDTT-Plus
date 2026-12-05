#!/usr/bin/env python3
"""Проверка контрактов компонентов без изменений, сборки, загрузки и сетевых операций."""
import pathlib
import json
import os
import re
import subprocess
import sys
from package_version import read_release_date, verify_version_contract

ROOT = pathlib.Path(__file__).resolve().parents[2]


def match(path, pattern):
    values = re.findall(pattern, (ROOT / path).read_text(encoding='utf-8'))
    if len(values) != 1:
        raise ValueError(f"ambiguous version contract: {path}")
    return values[0]


if __name__ == '__main__':
    try:
        contract = (ROOT / 'server-installer/compatibility-contract.env').read_text(encoding='utf-8')
        expected = re.search(r'^WDTT_SERVER_VERSION="(\d+)"$', contract, re.M).group(1)
        patterns = {
            'app/build.gradle.kts': r'val appVersionName = "(\d+)"',
            'server.go': r'wdttServerVersion\s*=\s*"(\d+)"',
            'app/src/main/assets/deploy.sh': r'readonly WDTT_SERVER_VERSION="(\d+)"',
            'app/src/main/java/com/wdtt/plus/ui/ServerUpdateSafety.kt': r'internal const val SERVER_UPDATE_TARGET_VERSION = (\d+)',
            'windows/src/Tarvis.Admin/ServerDeploy.cs': r'public const int ServerVersion = (\d+);',
            'server-installer/install.sh': r'readonly SUPPORTED_SERVER_VERSION="(\d+)"',
            'go_client/external_network.go': r'var clientVersion = "(\d+)"',
        }
        for path, pattern in patterns.items():
            assert match(path, pattern) == expected, f'version mismatch: {path}'
        package_version, package_label = verify_version_contract(ROOT, expected)
        for script in ['build.ps1', 'build-setup.ps1']:
            text = (ROOT / 'windows/installer' / script).read_text(encoding='utf-8-sig')
            assert 'Get-TarvisPackageVersion' in text and 'package-version.ps1' in text, f'installer metadata missing: {script}'
            assert not re.search(r"\$PackageVersion\s*=\s*'\d", text), f'hardcoded installer version: {script}'
        assert 'define PackageVersion' not in (ROOT / 'windows/installer/Tarvis.wxs').read_text(), 'MSI template duplicates version'
        assert 'WDTT_DEPLOY_CONTRACT_VERSION="1"' in contract, 'deploy contract changed: review all consumers'
        # Обе точки сборки напрямую используют корневой Go-пакет, без копии.
        gradle = (ROOT / 'app/build.gradle.kts').read_text(encoding='utf-8')
        powershell = (ROOT / 'windows/scripts/build.ps1').read_text(encoding='utf-8')
        assert 'val goClientDir = rootProject.layout.projectDirectory.dir("go_client")' in gradle
        assert 'goClientDir.asFile.absolutePath' in gradle
        assert "$Transport = Join-Path $Repo 'go_client'" in powershell
        assert 'Push-Location $Transport' in powershell
        for source in (ROOT / 'windows').rglob('*.go'):
            if not {'bin', 'obj', 'artifacts'}.intersection(source.relative_to(ROOT / 'windows').parts):
                raise ValueError(f'copied transport/helper requires explicit review: {source.relative_to(ROOT)}')
        platform_files = {}
        for platform, arch in [('android', 'arm64'), ('windows', 'amd64')]:
            env = dict(os.environ, GOOS=platform, GOARCH=arch, CGO_ENABLED='1')
            package = json.loads(subprocess.check_output(['go', 'list', '-json', '.'], cwd=ROOT / 'go_client', env=env))
            assert pathlib.Path(package['Dir']).resolve() == (ROOT / 'go_client').resolve()
            platform_files[platform] = set(package['GoFiles'])
        for filename in ['main.go', 'group.go', 'session.go', 'creds.go', 'creds_vkcalls.go', 'wrap.go', 'socks_wg.go', 'masque_warp.go']:
            assert all(filename in files for files in platform_files.values()), f'shared transport missing: {filename}'
        assert 'external_network_windows.go' not in platform_files['android']
        assert 'external_network_other.go' not in platform_files['windows']
        for name in ['Core', 'Protocol', 'Platform', 'Service', 'Cli', 'Admin']:
            folder = ROOT / 'windows/src' / f'Tarvis.{name}'
            for file in folder.glob('*'):
                if file.suffix in ('.cs', '.csproj'):
                    text = file.read_text(encoding='utf-8')
                    # Crash reports may identify the faulting DLL by its literal
                    # filename. This does not reference a GUI type or assembly.
                    if file.suffix == '.cs':
                        text = text.replace('"Microsoft.UI.Xaml.dll"', '""')
                    assert 'Microsoft.UI.Xaml' not in text and '<UseWinUI>' not in text, f'GUI dependency in {file}'
        # SSH remains exclusively in the user frontend, never in LocalSystem.
        for name in ['Core', 'Protocol', 'Platform', 'Service']:
            project = ROOT / 'windows/src' / f'Tarvis.{name}' / f'Tarvis.{name}.csproj'
            dependencies = project.read_text(encoding='utf-8')
            assert 'Tarvis.Admin' not in dependencies and 'SSH.NET' not in dependencies, f'SSH dependency in {name}'
        print(f'Windows package {package_version} {package_label}; release {read_release_date(ROOT)}; Android/server v{expected}; deploy v1; same Go package; headless dependency guard passed')
    except (AssertionError, ValueError, AttributeError) as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
