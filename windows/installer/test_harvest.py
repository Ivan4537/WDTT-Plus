"""Проверки границы MSI: состав, подмена, пути и атомарность."""
import hashlib
import json
import os
import pathlib
import struct
import tempfile
import unittest
from unittest import mock
import xml.etree.ElementTree as ET
import harvest


class PayloadTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.base = pathlib.Path(self.temporary.name)
        self.root = self.base / 'payload'
        self.manifest = self.base / 'manifest.json'
        self.output = self.base / 'Payload.wxs'
        pe = bytearray(100)
        pe[:2] = b'MZ'
        struct.pack_into('<I', pe, 0x3c, 80)
        pe[80:86] = b'PE\0\0\x64\x86'
        for name in harvest.REQUIRED + harvest.DESKTOP_REQUIRED:
            path = self.root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(pe if path.suffix in ('.exe', '.dll') else b'data')
        digest = hashlib.sha256(pe).hexdigest()
        (self.root / 'service/tarvis-client.exe.sha256').write_text(digest)
        elf = bytearray(64); elf[:6] = b'\x7fELF\x02\x01'; elf[18:20] = b'\x3e\x00'
        for frontend in ('cli', 'app'):
            (self.root / frontend / 'deploy/wdtt-server').write_bytes(elf)
            (self.root / frontend / 'deploy/wdtt-server.sha256').write_text(hashlib.sha256(elf).hexdigest())

    def verify(self, desktop=True):
        harvest.create_manifest(self.root, self.manifest, desktop)
        return harvest.generate(self.root, self.output, self.manifest)

    def test_complete_stable_and_host_files_not_duplicated(self):
        self.verify()
        first = self.output.read_bytes()
        self.verify()
        self.assertEqual(first, self.output.read_bytes())
        for name in harvest.HOSTS:
            self.assertNotIn(name.replace('/', '\\'), first.decode())
        self.assertIn('Tarvis.App.pri', first.decode())

    def test_local_flag_svg_requires_license_and_other_svg_paths_stay_rejected(self):
        flags = self.root / 'app/Assets/Flags'
        flags.mkdir(parents=True)
        (flags / 'de.svg').write_text('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 4 3"/>')
        with self.assertRaises(ValueError): self.verify()
        (flags / 'LICENSE.txt').write_text('MIT license fixture')
        self.verify()
        self.assertIn('de.svg', self.output.read_text(encoding='utf-8'))
        (self.root / 'app/unreviewed.svg').write_text('<svg/>')
        with self.assertRaises(ValueError): self.verify()

    def test_runtime_only_omits_desktop(self):
        import shutil
        shutil.rmtree(self.root / 'app')
        self.assertFalse(self.verify(False))
        self.assertNotIn('Tarvis.App.pri', self.output.read_text(encoding='utf-8'))

    def test_missing_required_files(self):
        for name in ('app/Tarvis.App.pri', 'service/Wintun-LICENSE.txt', 'cli/tarvisctl.exe',
                     'service/Netipx-LICENSE.txt', 'service/WARP-MASQUE-NOTICES.txt', 'service/Tailscale-WFP-LICENSE.txt',
                     'app/WiX-DTF-LICENSE.txt', 'cli/WiX-DTF-LICENSE.txt', 'service/WiX-DTF-LICENSE.txt'):
            with self.subTest(name=name):
                path = self.root / name
                old = path.read_bytes()
                path.unlink()
                with self.assertRaises(ValueError): self.verify()
                path.write_bytes(old)

    def test_transport_checksum(self):
        (self.root / 'service/tarvis-client.exe.sha256').write_text('0' * 64)
        with self.assertRaises(ValueError): self.verify()

    def test_deploy_checksum_and_elf_and_component_identity(self):
        for frontend in ('cli', 'app'):
            path = self.root / frontend / 'deploy/wdtt-server'
            original = path.read_bytes()
            path.write_bytes(b'not-a-server')
            with self.assertRaises(ValueError): self.verify()
            path.write_bytes(original)
        path = self.root / 'app/deploy/wdtt-server'
        path.write_bytes(path.read_bytes() + b'different')
        (self.root / 'app/deploy/wdtt-server.sha256').write_text(hashlib.sha256(path.read_bytes()).hexdigest())
        with self.assertRaises(ValueError): self.verify()

    def test_no_other_extensionless_binary_allowed(self):
        (self.root / 'cli/foreign-server').write_bytes(b'foreign')
        with self.assertRaises(ValueError): self.verify()

    def test_pe_architecture(self):
        path = self.root / 'cli/tarvisctl.exe'
        old = path.read_bytes()
        path.write_bytes(old[:84] + b'\xaa\x64' + old[86:])
        with self.assertRaises(ValueError): self.verify()

    def test_corrupt_pe(self):
        (self.root / 'cli/tarvisctl.exe').write_bytes(b'MZ')
        with self.assertRaises((ValueError, struct.error)): self.verify()

    def test_changed_added_and_deleted_files_preserve_output(self):
        self.verify()
        old = self.output.read_bytes()
        path = self.root / 'cli/tarvisctl.runtimeconfig.json'
        path.write_bytes(b'changed')
        with self.assertRaises(ValueError): harvest.generate(self.root, self.output, self.manifest)
        self.assertEqual(old, self.output.read_bytes())
        self.verify()
        path = self.root / 'cli/new.dll'
        path.write_bytes(b'new')
        with self.assertRaises(ValueError): harvest.generate(self.root, self.output, self.manifest)
        path.unlink()
        (self.root / 'cli/tarvisctl.dll').unlink()
        with self.assertRaises(ValueError): harvest.generate(self.root, self.output, self.manifest)

    def test_secrets_and_ambiguous_names(self):
        for name in ('vault.json', 'password.txt'):
            with self.subTest(name=name):
                (self.root / 'cli' / name).write_bytes(b'private')
                with self.assertRaises(ValueError): self.verify()
                (self.root / 'cli' / name).unlink()

    def test_ambiguous_names_are_rejected_before_filesystem_access(self):
        # On Windows CON.txt writes to the console, and ':' opens an alternate
        # data stream. Do not create these names to test their rejection.
        for name in ('CON.txt', 'nul.dll', 'COM1', 'LPT9.txt', 'file .', 'file:ads.dll', 'bad?.dll', 'bad\x01.dll'):
            with self.subTest(name=name):
                path = self.root / 'cli' / name
                with mock.patch.object(pathlib.Path, 'rglob', return_value=[path]), mock.patch.object(harvest, 'regular', wraps=harvest.regular) as metadata:
                    with self.assertRaisesRegex(ValueError, 'Неоднозначный путь Windows'):
                        harvest.inventory(self.root, True)
                    self.assertNotIn(mock.call(path), metadata.call_args_list)

    def test_case_collision(self):
        path = self.root / 'cli/TARVISCTL.DLL'
        if path.exists(): self.skipTest('ФС не различает регистр')
        path.write_bytes(b'collision')
        with self.assertRaises(ValueError): self.verify()

    def test_symbols_excluded(self):
        (self.root / 'cli/debug.pdb').write_bytes(b'debug')
        self.verify()
        self.assertNotIn('debug.pdb', self.output.read_text(encoding='utf-8'))

    def test_nested_directories_use_full_path(self):
        for name in ('cli/en-US/resources/a.dll', 'cli/ru-RU/resources/a.dll'):
            path = self.root / name
            path.parent.mkdir(parents=True)
            path.write_bytes(b'resource')
        self.verify()
        directories = ET.parse(self.output).findall('.//{*}Directory')
        self.assertEqual(len(directories), len({node.get('Id') for node in directories}))

    def test_hardlink(self):
        os.link(self.root / 'cli/tarvisctl.dll', self.root / 'cli/duplicate.dll')
        with self.assertRaises(ValueError): self.verify()

    def test_symlink(self):
        try: (self.root / 'cli/link.dll').symlink_to(self.root / 'cli/tarvisctl.dll')
        except OSError: self.skipTest('Недостаточно прав для symlink')
        with self.assertRaises(ValueError): self.verify()

    def test_symlink_component_root(self):
        (self.root / 'cli').rename(self.root / 'original-cli')
        try: (self.root / 'cli').symlink_to(self.root / 'original-cli', target_is_directory=True)
        except OSError: self.skipTest('Недостаточно прав для symlink')
        with self.assertRaises(ValueError): self.verify()

    def test_reparse_point(self):
        with mock.patch('pathlib.Path.lstat') as stat:
            stat.return_value.st_file_attributes = 0x400
            with self.assertRaises(ValueError): harvest.regular(self.root)

    def test_atomic_failure_preserves_previous_and_other_temp(self):
        self.output.write_bytes(b'previous')
        foreign = self.output.with_name(self.output.name + '.tmp')
        foreign.write_bytes(b'other work')
        with mock.patch('harvest.os.replace', side_effect=OSError('fixture')):
            with self.assertRaises(OSError): harvest.atomic_write(self.output, b'new')
        self.assertEqual(b'previous', self.output.read_bytes())
        self.assertEqual(b'other work', foreign.read_bytes())
        self.assertEqual([foreign], list(self.base.glob('*.tmp')))

    def test_duplicate_manifest_fields(self):
        self.manifest.write_text('{"version":1,"version":1}')
        with self.assertRaises(ValueError): harvest.generate(self.root, self.output, self.manifest)

    def test_version_guards_and_fixture_not_in_normal_build(self):
        source = pathlib.Path(__file__).with_name('Tarvis.wxs').read_text(encoding='utf-8')
        self.assertIn('Schedule="afterInstallExecute"', source)
        self.assertIn('CurrentBuildNumber', source)
        self.assertNotIn('WindowsBuild', source)
        self.assertIn('&amp;Desktop = 3', source)
        normal = pathlib.Path(__file__).with_name('build.ps1').read_text(encoding='utf-8')
        self.assertNotIn('RollbackFixture=', normal)
        self.assertNotIn('rollback-fixture.wxs', normal)
        self.assertIn('verified.wxs', normal)

    def test_invalid_manifest_architecture(self):
        self.verify()
        data = json.loads(self.manifest.read_text(encoding='utf-8'))
        data['architecture'] = 'arm64'
        self.manifest.write_text(json.dumps(data))
        with self.assertRaises(ValueError): harvest.generate(self.root, self.output, self.manifest)

    def test_manifest_schema_types(self):
        for mutation in ('version', 'bytes', 'unknown', 'array'):
            with self.subTest(mutation=mutation):
                self.verify()
                data = json.loads(self.manifest.read_text(encoding='utf-8'))
                if mutation == 'version': data['version'] = True
                elif mutation == 'bytes': next(iter(data['files'].values()))['bytes'] = True
                elif mutation == 'unknown': data['unknown'] = 'fixture'
                else: data = []
                self.manifest.write_text(json.dumps(data))
                with self.assertRaises(ValueError): harvest.generate(self.root, self.output, self.manifest)


if __name__ == '__main__':
    unittest.main()
