import hashlib
import importlib.util
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("source_manifest", Path(__file__).with_name("source-manifest.py"))
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class SourceManifestTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        (self.root / "main.cs").write_text("original")
        self.manifest = {"format": 1, "files": {"main.cs": module.digest(self.root / "main.cs")}}

    def test_same_inputs_allow_generated_outputs(self):
        (self.root / "windows/artifacts/x64").mkdir(parents=True)
        (self.root / "windows/artifacts/x64/output.txt").write_text("output")
        module.verify(self.root, self.manifest)

    def test_only_exact_rebuilt_native_assets_are_allowed(self):
        asset = self.root / "app/src/main/assets/server-operation"
        asset.parent.mkdir(parents=True)
        asset.write_bytes(b"synthetic compiled helper")
        module.verify(self.root, self.manifest)
        extra = asset.with_name("server-operation-extra")
        extra.write_bytes(b"unreviewed input")
        with self.assertRaises(ValueError):
            module.verify(self.root, self.manifest)
        extra.unlink()
        asset.unlink()
        try:
            asset.symlink_to(self.root / "main.cs")
        except OSError:
            self.skipTest("Symlinks unavailable on this host")
        with self.assertRaises(ValueError):
            module.verify(self.root, self.manifest)

    def test_changed_missing_and_added_sources_are_rejected(self):
        (self.root / "extra.cs").write_text("extra")
        with self.assertRaises(ValueError): module.verify(self.root, self.manifest)
        (self.root / "extra.cs").unlink()
        (self.root / "main.cs").write_text("modified")
        with self.assertRaises(ValueError): module.verify(self.root, self.manifest)
        (self.root / "main.cs").unlink()
        with self.assertRaises(ValueError): module.verify(self.root, self.manifest)

    def test_invalid_names_and_case_collisions_are_rejected(self):
        for name in ("../outside.cs", "/absolute.cs", "a/../main.cs", "C:/main.cs", "a\\main.cs"):
            with self.subTest(name=name), self.assertRaises(ValueError):
                module.verify(self.root, {"format": 1, "files": {name: "a" * 64}})
        self.manifest["files"]["MAIN.cs"] = self.manifest["files"]["main.cs"]
        with self.assertRaises(ValueError): module.verify(self.root, self.manifest)

    def test_links_and_git_metadata_are_not_snapshot_inputs(self):
        (self.root / ".git").mkdir()
        (self.root / ".git/config").write_text("local config")
        with self.assertRaises(ValueError): module.verify(self.root, self.manifest)
        (self.root / ".git/config").unlink(); (self.root / ".git").rmdir()
        try: (self.root / "link.cs").symlink_to(self.root / "main.cs")
        except OSError: self.skipTest("Symlinks unavailable on this host")
        with self.assertRaises(ValueError): module.verify(self.root, self.manifest)

    def test_receipt_binds_release_mode_date_and_payload(self):
        props = self.root / 'windows/Directory.Build.props'
        props.parent.mkdir()
        props.write_text('<Project><PropertyGroup><ReleaseDate>09.11.2026</ReleaseDate></PropertyGroup></Project>')
        self.manifest['files']['windows/Directory.Build.props'] = module.digest(props)
        output = self.root / 'windows/artifacts'
        output.mkdir()
        manifest = output / 'source.json'
        manifest.write_text(json.dumps(self.manifest))
        payload = output / 'payload.json'
        payload.write_text('{"files":{}}')
        receipt = output / 'build-source.json'
        for mode in ('unsigned-stable', 'unsigned-beta', 'authenticode'):
            with patch('sys.argv', ['source-manifest.py', '--root', str(self.root), '--manifest', str(manifest),
                                    '--receipt', str(receipt), '--payload-manifest', str(payload), '--release-mode', mode]):
                module.main()
            result = json.loads(receipt.read_text())
            self.assertEqual(mode, result['release_mode'])
            self.assertEqual('09.11.2026', result['release_date'])
            self.assertEqual(module.digest(payload), result['payload_manifest_sha256'])
            self.assertFalse(result['publication_ready'])


if __name__ == "__main__": unittest.main()
