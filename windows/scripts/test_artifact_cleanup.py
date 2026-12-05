"""Проверки удаления результатов сборки на временных данных, без APK-сборки."""
import pathlib
import os
import re
import shutil
import subprocess
import tempfile
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]


@unittest.skipUnless(os.name == 'posix' and shutil.which('bash'), 'Нужен Unix с bash для сценариев Android-сборки.')
class AndroidArtifactsTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = pathlib.Path(self.temp.name)
        self.release = self.root / 'release'
        self.named = self.release / 'named'
        self.named.mkdir(parents=True)
        self.abis = ['universal', 'arm64-v8a', 'armeabi-v7a', 'x86_64']
        source = (ROOT / 'app/build.gradle.kts').read_text()
        task = source.split('val nameReleaseApks =', 1)[1].split('val serverInstallerReleaseScript', 1)[0]
        self.script = re.search(r'"""(.*?)"""', task, re.S)[1].replace("${'$'}", '$')
        for abi in self.abis:
            (self.release / f'app-{abi}-release.apk').write_bytes(b'current-fixture')
            (self.named / f'WDTT-Plus-v19-{abi}-release.apk').write_bytes(b'old-fixture')

    def run_copy(self):
        return subprocess.run(['bash', '-c', self.script, 'bash', str(self.release), str(self.named), 'WDTT-Plus', '20'], capture_output=True)

    def test_success_removes_only_older_canonical_names(self):
        user = self.named / 'keep.apk'
        user.write_bytes(b'not-a-managed-artifact')
        malformed = self.named / 'WDTT-Plus-v19-special-arm64-v8a-release.apk'
        malformed.write_bytes(b'keep')
        result = self.run_copy()
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual(b'not-a-managed-artifact', user.read_bytes())
        self.assertTrue(malformed.exists())
        for abi in self.abis:
            self.assertFalse((self.named / f'WDTT-Plus-v19-{abi}-release.apk').exists())
            self.assertEqual(b'current-fixture', (self.named / f'WDTT-Plus-v20-{abi}-release.apk').read_bytes())

    def test_failed_copy_retains_previous_version(self):
        (self.release / 'app-x86_64-release.apk').unlink()
        self.assertNotEqual(0, self.run_copy().returncode)
        for abi in self.abis:
            self.assertEqual(b'old-fixture', (self.named / f'WDTT-Plus-v19-{abi}-release.apk').read_bytes())

    def test_symbolic_named_directory_is_refused(self):
        shutil.rmtree(self.named)
        foreign = self.root / 'foreign'
        foreign.mkdir()
        (foreign / 'WDTT-Plus-v19-universal-release.apk').write_bytes(b'keep')
        self.named.symlink_to(foreign, target_is_directory=True)
        self.assertNotEqual(0, self.run_copy().returncode)
        self.assertEqual([foreign / 'WDTT-Plus-v19-universal-release.apk'], list(foreign.iterdir()))

    def test_symbolic_old_file_target_is_preserved(self):
        old = self.named / 'WDTT-Plus-v18-universal-release.apk'
        external = self.root / 'external.apk'
        external.write_bytes(b'keep')
        old.symlink_to(external)
        self.assertEqual(0, self.run_copy().returncode)
        self.assertTrue(old.is_symlink())
        self.assertEqual(b'keep', external.read_bytes())


@unittest.skipUnless(os.name == 'posix' and shutil.which('bash'), 'Нужен Unix с bash для подготовки комплекта.')
class ReleaseStageTests(unittest.TestCase):
    def test_failure_removes_own_stage_and_keeps_other_stages(self):
        with tempfile.TemporaryDirectory() as directory:
            root = pathlib.Path(directory)
            scripts = root / 'server-installer'
            scripts.mkdir()
            outputs = root / 'app/build/outputs'
            outputs.mkdir(parents=True)
            other = outputs / '.release-ready.stage.42'
            other.mkdir()
            (other / 'keep.apk').write_bytes(b'other-process')
            source = (ROOT / 'server-installer/release_bundle.sh').read_text()
            source = source.removesuffix('main "$@"\n')
            self.assertNotIn('\nmain "$@"', source)
            script = scripts / 'release_bundle.sh'
            script.write_text(source + '\nRELEASE_STAGE="$OUTPUTS_ROOT/.release-ready.stage.$$"\nmkdir "$RELEASE_STAGE"\nprintf partial > "$RELEASE_STAGE/partial.apk"\nexit 7\n')
            result = subprocess.run(['bash', str(script)], capture_output=True)
            self.assertEqual(7, result.returncode, result.stderr)
            self.assertEqual(b'other-process', (other / 'keep.apk').read_bytes())
            self.assertEqual([other], list(outputs.iterdir()))


if __name__ == '__main__':
    unittest.main()
