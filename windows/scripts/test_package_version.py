import pathlib
import tempfile
import unittest

from package_version import read_package_version, read_release_date, verify_version_contract


class PackageVersionTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory()
        self.addCleanup(self.temporary.cleanup)
        self.root = pathlib.Path(self.temporary.name)
        (self.root / 'windows').mkdir()

    def write(self, file='20.0.3.0', info='20.0.3-beta.3', contract='20.0.0', date='09.11.2026'):
        (self.root / 'windows/Directory.Build.props').write_text(
            f'<Project><PropertyGroup><Version>{contract}</Version><FileVersion>{file}</FileVersion>'
            f'<InformationalVersion>{info}</InformationalVersion><ReleaseDate>{date}</ReleaseDate></PropertyGroup></Project>')

    def test_release_date_has_russian_format_and_real_calendar_day(self):
        self.write(date='29.02.2024')
        self.assertEqual('29.02.2024', read_release_date(self.root))
        for date in ['', '2026-11-09', '9.11.2026', '09/11/2026', '31.11.2026', '29.02.2026', '０９.11.2026']:
            with self.subTest(date=date):
                self.write(date=date)
                with self.assertRaises(ValueError): verify_version_contract(self.root, '20')

    def test_package_patch_is_independent_of_server_contract(self):
        self.write()
        self.assertEqual(('20.0.3', 'beta.3'), verify_version_contract(self.root, '20'))
        self.write('20.1.12.0', '20.1.12-beta.4')
        self.assertEqual(('20.1.12', 'beta.4'), verify_version_contract(self.root, '20'))

    def test_stable_and_development_metadata(self):
        for suffix, label in [('', ''), ('-development', 'development')]:
            with self.subTest(label=label):
                self.write(info='20.0.3' + suffix)
                self.assertEqual(('20.0.0', '20.0.3', label), read_package_version(self.root))

    def test_wrong_server_contract_is_refused(self):
        for file, info, contract in [('21.0.3.0', '21.0.3', '20.0.0'), ('20.0.3.0', '20.0.3', '21.0.0')]:
            self.write(file, info, contract)
            with self.assertRaises(ValueError): verify_version_contract(self.root, '20')

    def test_file_revision_leading_zeros_and_msi_overflow_are_refused(self):
        for file in ['20.0.3.1', '020.0.3.0', '20.00.3.0', '20.0.03.0', '256.0.3.0', '20.256.3.0', '20.0.65536.0', '20.0.3']:
            with self.subTest(file=file):
                self.write(file=file)
                with self.assertRaises(ValueError): read_package_version(self.root)

    def test_information_mismatch_and_unknown_channels_are_refused(self):
        for info in ['20.0.4', '20.0.30', '20.0.3-beta.0', '20.0.3-beta.03', '20.0.3-preview', '20.0.3-beta.3+private', '']:
            with self.subTest(info=info):
                self.write(info=info)
                with self.assertRaises(ValueError): read_package_version(self.root)


if __name__ == '__main__': unittest.main()
