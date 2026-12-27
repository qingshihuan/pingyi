from __future__ import annotations

import hashlib
import io
import json
from pathlib import Path
import tarfile
import tempfile
import unittest
import zipfile

if __package__:
    from . import qwen_tts_component as component
else:
    import qwen_tts_component as component


class QwenTtsComponentTests(unittest.TestCase):
    version = "0.11.2-local.2"

    def setUp(self):
        self.work = tempfile.TemporaryDirectory()
        self.addCleanup(self.work.cleanup)
        self.root = Path(self.work.name)
        self.assets = self.root / "assets"
        self.app = self.root / "app"
        self.app.mkdir()
        self.source = self.root / "voice"
        self.source.mkdir()
        for names in component.LIBRARIES.values():
            for name in names:
                (self.source / name).write_bytes((name.encode() + b"\n") * 128)
        for name in component.LICENSES[:2]:
            (self.source / name).write_bytes(b"Sample license text\n" * 20)
        (self.source / "unrelated.model").write_bytes(b"never ship this")

    def package(self, rid):
        return component.package(self.source, self.app, self.assets, rid, self.version)

    def portable(self, rid, files):
        prefix = f"PingYi-Complete-{self.version}-{rid}"
        if rid == "win-x64":
            with zipfile.ZipFile(self.assets / (prefix + ".zip"), "w") as zip_file:
                for name, data in files.items():
                    zip_file.writestr(name, data)
        else:
            with tarfile.open(self.assets / (prefix + ".tar.gz"), "w:gz") as archive:
                for name, data in files.items():
                    info = tarfile.TarInfo("./" + name)
                    info.size = len(data)
                    archive.addfile(info, io.BytesIO(data))

    def test_windows_and_linux_release_pairs(self):
        for rid, libraries in component.LIBRARIES.items():
            with self.subTest(rid=rid):
                asset = self.package(rid)
                self.assertEqual(f"PingYi-QwenTTS-{self.version}-{rid}.zip", asset.name)
                self.assertEqual([component.MANIFEST], [file.name for file in self.app.iterdir()])
                raw = (self.app / component.MANIFEST).read_bytes()
                manifest = json.loads(raw)
                self.assertEqual(manifest["version"], self.version)
                self.assertEqual(manifest["runtime"], rid)
                self.assertEqual(manifest["asset"], asset.name)
                self.assertEqual(manifest["schemaVersion"], 1)
                self.assertEqual(manifest["size"], asset.stat().st_size)
                self.assertEqual(manifest["sha256"], hashlib.sha256(asset.read_bytes()).hexdigest())
                with zipfile.ZipFile(asset) as archive:
                    self.assertEqual([*libraries, *component.LICENSES], archive.namelist())
                    for item in manifest["files"]:
                        data = archive.read(item["name"])
                        self.assertEqual(len(data), item["size"])
                        self.assertEqual(hashlib.sha256(data).hexdigest(), item["sha256"])
                self.portable(rid, {component.MANIFEST: raw})
                component.verify_release(self.assets, rid, self.version)
                # The same native build remains byte-identical when repackaged.
                self.assertEqual(manifest["sha256"], hashlib.sha256(self.package(rid).read_bytes()).hexdigest())
                self.portable(rid, {component.MANIFEST: raw, libraries[0]: b"unexpected"})
                with self.assertRaisesRegex(ValueError, "must not be bundled"):
                    component.verify_release(self.assets, rid, self.version)

    def test_mixed_builds_and_unexpected_members_are_rejected(self):
        rid = "win-x64"
        asset = self.package(rid)
        self.portable(rid, {component.MANIFEST: (self.app / component.MANIFEST).read_bytes()})
        (self.source / "pingyi-voice.dll").write_bytes(b"another build")
        self.package(rid)
        with self.assertRaisesRegex(ValueError, "does not match"):
            component.verify_release(self.assets, rid, self.version)
        with zipfile.ZipFile(asset, "a") as archive:
            archive.writestr("../extra", b"unexpected")
        with self.assertRaisesRegex(ValueError, "file list"):
            component.verify_release(self.assets, rid, self.version)

    def test_invalid_version_missing_license_or_nested_output_is_rejected(self):
        for version in ("", "v0.11.2", "1.0.0/extra", "1.0.0-" + "x" * 64):
            with self.subTest(version=version), self.assertRaises(ValueError):
                component.asset_name("win-x64", version)
        with self.assertRaises(ValueError):
            component.package(self.source, self.app, self.app / "other", "win-x64", self.version)
        (self.source / "LICENSE-qwentts.txt").write_bytes(b"")
        with self.assertRaisesRegex(ValueError, "LICENSE-qwentts"):
            self.package("win-x64")
        self.assertFalse((self.app / component.MANIFEST).exists())


if __name__ == "__main__":
    unittest.main()
