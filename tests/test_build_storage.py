"""Regression coverage for the build preflight and staging lifecycle."""

import importlib.util
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import patch


SCRIPT = Path(__file__).resolve().parents[1] / "eng/build-storage.py"
SPEC = importlib.util.spec_from_file_location("build_storage", SCRIPT)
storage = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(storage)


class BuildStorageTests(unittest.TestCase):
    def test_combines_destinations_on_the_same_volume_before_writing(self):
        with tempfile.TemporaryDirectory() as temp:
            parent = Path(temp)
            available = (storage.RESERVE_MIB + 150) * storage.MIB
            usage = shutil.disk_usage(parent)._replace(free=available)
            with patch.object(storage.shutil, "disk_usage", return_value=usage):
                with self.assertRaisesRegex(OSError, "staging.*output"):
                    storage.check_space([
                        ("staging", parent / "missing-stage", 100),
                        ("output", parent / "missing-output", 100),
                    ])
                with self.assertRaisesRegex(OSError, "temporary build files"):
                    storage.run_staged(parent / "missing-stage", 200, [], [sys.executable, "-c", "raise AssertionError()"])
            self.assertEqual(list(parent.iterdir()), [])

    def test_staging_cleans_up_after_success_and_failure(self):
        code = """
import os
from pathlib import Path
import sys
stage = Path(os.environ["MINIRP_MANAGED_BUILD_STAGE"])
assert Path(os.environ["TEMP"]) == Path(os.environ["TMPDIR"]) == stage / "temp"
(stage / "temp" / "fixture").write_text("disposable")
sys.exit(int(sys.argv[1]))
"""
        with tempfile.TemporaryDirectory() as temp:
            parent = Path(temp)
            keep = parent / "installer"
            keep.write_text("keep")
            usage = shutil.disk_usage(parent)._replace(free=10 * 1024 * storage.MIB)
            with patch.object(storage.shutil, "disk_usage", return_value=usage):
                for exit_code in (0, 13):
                    self.assertEqual(storage.run_staged(parent, 1, [], [sys.executable, "-c", code, str(exit_code)]), exit_code)
                    self.assertEqual(list((parent / "minirp-build-runs").iterdir()), [])
                    self.assertEqual(keep.read_text(), "keep")

    def test_prune_removes_stale_unlocked_stages_only(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            old = time.time() - storage.STALE_SECONDS - 60
            for name in ("run-oldstage", "run-busystag", "run-newstage", "unrelated"):
                stage = root / name
                stage.mkdir()
                lease = stage / ".lease"
                lease.write_bytes(b"1")
                if name != "run-newstage":
                    os.utime(lease, (old, old))
            with storage.stage_lock(root / "run-busystag" / ".lease") as acquired:
                self.assertTrue(acquired)
                subprocess.run(
                    [sys.executable, "-c",
                     "import runpy, sys; from pathlib import Path; runpy.run_path(sys.argv[1])['prune_stages'](Path(sys.argv[2]))",
                     SCRIPT, root],
                    check=True,
                )
            self.assertEqual(sorted(path.name for path in root.iterdir()), ["run-busystag", "run-newstage", "unrelated"])


if __name__ == "__main__":
    unittest.main()
