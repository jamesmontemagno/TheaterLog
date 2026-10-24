import json
import os
from pathlib import Path
import tempfile
import unittest

from build_inputs import prepare_inputs


class BuildInputTests(unittest.TestCase):
    def test_restores_only_byte_identical_inputs_including_generated_project(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            paths = ["App.swift", "image with spaces.png", "project.pbxproj"]
            original_time = 1_700_000_000_000_000_000
            checkout_time = original_time + 100_000_000_000
            for name in paths:
                path = root / name
                path.write_bytes(name.encode())
                os.utime(path, ns=(original_time, original_time))
            manifest = root / "inputs.json"
            self.assertEqual(prepare_inputs(root, manifest, paths), 0)

            for name in paths:
                os.utime(root / name, ns=(checkout_time, checkout_time))
            (root / "App.swift").write_text("changed source")
            os.utime(root / "App.swift", ns=(checkout_time, checkout_time))
            self.assertEqual(prepare_inputs(root, manifest, paths), 2)
            self.assertEqual((root / "App.swift").read_text(), "changed source")
            self.assertEqual((root / "App.swift").stat().st_mtime_ns, checkout_time)
            for name in paths[1:]:
                self.assertEqual((root / name).stat().st_mtime_ns, original_time)
            saved = json.loads(manifest.read_text())
            self.assertEqual(saved["App.swift"]["mtime_ns"], checkout_time)

    def test_tracks_additions_removes_deleted_inputs_and_refreshes_manifest(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            manifest = root / "inputs.json"
            (root / "old.swift").write_text("old")
            prepare_inputs(root, manifest, ["old.swift"])
            (root / "old.swift").unlink()
            (root / "new.swift").write_text("new")
            self.assertEqual(
                prepare_inputs(root, manifest, ["old.swift", "new.swift"]), 0
            )
            self.assertEqual(list(json.loads(manifest.read_text())), ["new.swift"])
            self.assertEqual(prepare_inputs(root, manifest, ["new.swift"]), 1)

    def test_invalid_manifest_is_an_error_not_a_silent_cache_hit(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            manifest = root / "inputs.json"
            manifest.write_text("not json")
            with self.assertRaises(json.JSONDecodeError):
                prepare_inputs(root, manifest, [])


if __name__ == "__main__":
    unittest.main()
