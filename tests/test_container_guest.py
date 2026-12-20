"""Guest disk initialization and legacy native-file migration regressions."""

import importlib.util
from pathlib import Path
import stat
import sys
import tempfile
import unittest
from unittest.mock import patch


guest = None
if sys.platform == "linux":
    spec = importlib.util.spec_from_file_location(
        "minirp_guest", Path(__file__).resolve().parents[1] / "eng/container/guest.py"
    )
    guest = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(guest)


def elf(machine):
    header = bytearray(20)
    header[:4] = b"\x7fELF"
    header[4] = 2
    header[5] = 1
    header[18:20] = machine.to_bytes(2, "little")
    return bytes(header)


@unittest.skipUnless(guest is not None, "The guest disk tests require Linux.")
class WorkspaceDiskTests(unittest.TestCase):
    def test_restored_disk_is_mounted_without_formatting_or_chown(self):
        with patch.object(guest, "privileged") as command, patch.object(guest.os, "chown") as chown:
            guest.mount_workspace(False)
            self.assertEqual([call.args[0] for call in command.call_args_list],
                             ["mount", "/usr/sbin/resize2fs"])
            chown.assert_not_called()

    def test_restore_failure_does_not_format_disk(self):
        with patch.object(guest, "privileged", side_effect=OSError("mount failed")) as command:
            with self.assertRaises(OSError):
                guest.mount_workspace(False)
            self.assertEqual(command.call_count, 1)
            self.assertEqual(command.call_args.args[0], "mount")

    def test_initialization_rejects_nonblank_disk(self):
        with tempfile.TemporaryDirectory() as root:
            disk = Path(root) / "workspace.raw"
            disk.write_bytes(b"old filesystem".ljust(4096, b"\x00"))
            with patch.object(guest, "WORKSPACE_DISK", str(disk)), patch.object(guest, "privileged") as command:
                with self.assertRaises(OSError):
                    guest.mount_workspace(True)
                command.assert_not_called()

    def test_initialization_formats_only_blank_disk(self):
        with tempfile.TemporaryDirectory() as root:
            disk = Path(root) / "workspace.raw"
            disk.write_bytes(bytes(4096))
            with patch.object(guest, "WORKSPACE_DISK", str(disk)), patch.object(
                guest, "privileged"
            ) as command, patch.object(guest.os, "chown") as chown:
                guest.mount_workspace(True)
                self.assertEqual([call.args[0] for call in command.call_args_list],
                                 ["mkfs.ext4", "mount"])
                chown.assert_called_once_with("/workspace", guest.USER, guest.USER)

    def test_workspace_verification_removes_probe(self):
        with tempfile.TemporaryDirectory() as root:
            with patch.object(guest, "as_agent") as as_agent:
                guest.verify_workspace(root)
                as_agent.assert_called_once()
            self.assertEqual(list(Path(root).iterdir()), [])

    def test_legacy_scan_checks_elf_headers_without_following_links(self):
        with tempfile.TemporaryDirectory() as root:
            workspace = Path(root) / "workspace"
            outside = Path(root) / "outside"
            workspace.mkdir()
            outside.mkdir()
            (workspace / "addon.node").write_bytes(elf(62))
            (workspace / "library.so").write_bytes(elf(3))
            (workspace / "arm64").write_bytes(elf(183))
            (workspace / "truncated").write_bytes(b"\x7fELF")
            (outside / "other.node").write_bytes(elf(62))
            (workspace / "external").symlink_to(outside, target_is_directory=True)
            (workspace / "lost+found").symlink_to(outside, target_is_directory=True)
            (workspace / "external-file").symlink_to(outside / "other.node")
            with patch.object(guest, "as_agent"):
                self.assertEqual(guest.scan_legacy_native_files(workspace),
                                 {"legacy_native_files": 2, "legacy_scan_incomplete": False})

    def test_legacy_scan_skips_only_reserved_ext4_recovery_directory(self):
        with tempfile.TemporaryDirectory() as root:
            workspace = Path(root)
            recovery = workspace / "lost+found"
            recovery.mkdir(mode=0o700)
            (recovery / "recovered.node").write_bytes(elf(62))
            nested = workspace / "project" / "lost+found"
            nested.mkdir(parents=True)
            (nested / "addon.node").write_bytes(elf(62))
            actual_stat = guest.os.stat

            def scan(owner):
                def stat_entry(path, *args, **kwargs):
                    result = actual_stat(path, *args, **kwargs)
                    if path == "lost+found" and kwargs.get("follow_symlinks") is False:
                        fields = list(result)
                        fields[stat.ST_UID] = fields[stat.ST_GID] = owner
                        return guest.os.stat_result(fields)
                    return result

                with patch.object(guest, "as_agent"), patch.object(guest.os, "stat", side_effect=stat_entry):
                    return guest.scan_legacy_native_files(root)

            self.assertEqual(scan(0), {"legacy_native_files": 1, "legacy_scan_incomplete": False})
            self.assertEqual(scan(1000), {"legacy_native_files": 2, "legacy_scan_incomplete": False})


if __name__ == "__main__":
    unittest.main()
