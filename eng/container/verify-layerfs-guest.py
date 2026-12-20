#!/usr/bin/env python3
"""Exercise a persistent host tree through QEMU's real virtio-9p device."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import time

HEADER = 64 * 1024
MAX_ASSET = 128 * 1024 * 1024
MAILBOX_SIZE = HEADER + MAX_ASSET + 4096 + 1024 * 1024


class Guest:
    def __init__(self, qemu, image, scratch, workspace, initialize, launcher=None):
        self.path = scratch / "mailbox.raw"
        self.mailbox = self.path.open("w+b", buffering=0)
        self.mailbox.truncate(MAILBOX_SIZE)
        self.counter = 0
        self.log = (scratch / "console.log").open("wb")
        self.started = time.monotonic()
        append = "console=ttyAMA0 rdinit=/init quiet panic=-1"
        if initialize:
            append += " minirp.initialize=1"
        command = [
            str(qemu), "-machine", "virt,gic-version=3", "-cpu", "cortex-a72",
            "-accel", "tcg,tb-size=32", "-m", "2048", "-smp", "2", "-nodefaults",
            "-no-user-config", "-display", "none", "-monitor", "none", "-no-reboot",
            "-serial", "stdio", "-kernel", str(image / "kernel"), "-initrd", str(image / "initrd.img"),
            "-append", append,
            "-drive", f"file={image / 'root.squashfs'},if=none,id=minirp-root,format=raw,readonly=on",
            "-device", "virtio-blk-device,drive=minirp-root,serial=minirp-root",
            "-drive", f"file={self.path},if=none,id=minirp-mailbox,format=raw",
            "-device", "virtio-blk-device,drive=minirp-mailbox,serial=minirp-mailbox",
            "-fsdev", f"local,id=minirp-workspace,path={workspace},security_model=mapped-xattr",
            "-device", "virtio-9p-device,fsdev=minirp-workspace,mount_tag=minirp-workspace",
            "-netdev", "user,id=outbound,restrict=on", "-device", "virtio-net-device,netdev=outbound",
        ]
        if launcher:
            command.insert(0, str(launcher))
        self.process = subprocess.Popen(command, stdout=self.log, stderr=subprocess.STDOUT)

    def send(self, op, **fields):
        self.counter += 1
        identifier = f"{self.counter:012x}"
        self.mailbox.seek(0)
        self.mailbox.write(json.dumps({"id": identifier, "op": op, **fields}).encode().ljust(HEADER, b"\0"))
        os.fsync(self.mailbox.fileno())
        return identifier

    def wait(self, match, timeout=40):
        end = time.monotonic() + timeout
        while time.monotonic() < end:
            self.mailbox.seek(0)
            try:
                response = json.loads(self.mailbox.read(HEADER).split(b"\0", 1)[0])
            except (ValueError, UnicodeError):
                response = {}
            if match(response):
                return response
            if self.process.poll() is not None:
                break
            time.sleep(.025)
        raise RuntimeError("The isolated guest did not return the expected reply.")

    def command(self, op, **fields):
        identifier = self.send(op, **fields)
        result = self.wait(lambda r: r.get("id") == identifier and "op" not in r)
        if "error" in result:
            raise RuntimeError(f"{op}: {result['error']}")
        return result

    def ready(self):
        response = self.wait(lambda r: "ready" in r)
        assert response.get("ready"), response
        assert response["workspace_verified"] and response["guest_arch"] == "aarch64"
        assert response["workspace_storage"] == "layerfs"
        print(f"QEMU_9P_READY {time.monotonic() - self.started:.3f}s", flush=True)

    def shell(self, command, asset_output=False):
        result = self.command("shell", command=command, seconds=20, memory_mib=256, asset_output=asset_output)
        assert result["exit_code"] == 0 and result["frozen"], result
        return result

    def resume(self):
        assert not self.command("resume")["frozen"]

    def stop(self):
        self.send("shutdown")
        assert self.process.wait(timeout=10) == 0

    def close(self):
        if self.process.poll() is None:
            self.process.terminate()
            try:
                self.process.wait(timeout=5)
            except subprocess.TimeoutExpired:
                self.process.kill()
                self.process.wait()
        self.mailbox.close()
        self.log.close()


def python_command(source):
    import shlex
    return "python3 -B -c " + shlex.quote(source)


def mapped_xattr(path, name):
    if os.name == "nt":
        return Path(str(path) + ":" + name).read_bytes()
    if sys.platform == "darwin":
        import ctypes
        getxattr = ctypes.CDLL(None, use_errno=True).getxattr
        getxattr.argtypes = [ctypes.c_char_p, ctypes.c_char_p, ctypes.c_void_p,
                             ctypes.c_size_t, ctypes.c_uint32, ctypes.c_int]
        getxattr.restype = ctypes.c_ssize_t
        size = getxattr(os.fsencode(path), os.fsencode(name), None, 0, 0, 0)
        if size < 0:
            raise OSError(ctypes.get_errno(), "Could not inspect mapped xattr.")
        value = ctypes.create_string_buffer(size)
        if getxattr(os.fsencode(path), os.fsencode(name), value, size, 0, 0) != size:
            raise OSError(ctypes.get_errno(), "Mapped xattr changed while reading.")
        return value.raw
    return os.getxattr(path, name)


def allocated_bytes(path):
    if os.name != "nt":
        return path.stat().st_blocks * 512
    import ctypes
    from ctypes import wintypes
    api = ctypes.WinDLL("kernel32", use_last_error=True).GetCompressedFileSizeW
    api.argtypes = [wintypes.LPCWSTR, ctypes.POINTER(wintypes.DWORD)]
    api.restype = wintypes.DWORD
    high = wintypes.DWORD()
    ctypes.set_last_error(0)
    low = api(str(path), ctypes.byref(high))
    if low == 0xffffffff and ctypes.get_last_error():
        raise OSError("Could not inspect host sparse-file allocation.")
    return (high.value << 32) | low


def sparse_allocation_limit(path):
    if os.name != "nt":
        return 100 * 512
    import ctypes
    from ctypes import wintypes
    api = ctypes.WinDLL("kernel32", use_last_error=True).GetDiskFreeSpaceW
    api.argtypes = [wintypes.LPCWSTR, *(ctypes.POINTER(wintypes.DWORD),) * 4]
    api.restype = wintypes.BOOL
    sectors, bytes_per_sector, free_clusters, total_clusters = (wintypes.DWORD() for _ in range(4))
    if not api(path.anchor, ctypes.byref(sectors), ctypes.byref(bytes_per_sector),
               ctypes.byref(free_clusters), ctypes.byref(total_clusters)):
        raise OSError("Could not determine host storage allocation unit.")
    # A sparse NTFS file can allocate a 16-cluster compression unit per
    # individual distant write, even when the data itself is only one byte.
    return max(100 * 512, 2 * 16 * sectors.value * bytes_per_sector.value)


def verify(qemu, image, scratch, coarse_mtime_probe=False, launcher=None, denied_link_probe=False):
    workspace = scratch / "working"
    workspace.mkdir()
    outside = scratch / "outside"
    outside.write_bytes(b"private-fixture")
    first = scratch / "first"
    first.mkdir()
    guest = Guest(qemu, image, first, workspace, True, launcher)
    expected_mtime = (1760000000000000000 if coarse_mtime_probe else
                      1760000000123456700 if os.name == "nt" else 1760000000123456789)
    try:
        guest.ready()
        assert guest.shell("set -e; test \"$(id -u)\" = 1000; test \"$(id -g)\" = 1000; "
            "grep -q ' /workspace 9p ' /proc/mounts; test ! -e /dev/minirp-workspace; "
            "grep -q '^0::/minirp-workspace/shell-[a-f0-9]' /proc/self/cgroup; "
            "test ! -r /dev/minirp-mailbox; ln -s ../outside escape; test ! -e escape; rm escape; printf MOUNT_PASS")["output"] == "MOUNT_PASS"
        guest.resume()
        # Cancellation may already be pending before the privileged launcher
        # starts. Publish the control marker before the request itself.
        pending = f"{guest.counter + 1:012x}"
        guest.mailbox.seek(HEADER + MAX_ASSET)
        guest.mailbox.write(pending.encode())
        os.fsync(guest.mailbox.fileno())
        identifier = guest.send("shell", command="printf forbidden >prelaunch-cancelled", seconds=20, memory_mib=256)
        assert identifier == pending
        cancelled = guest.wait(lambda r: r.get("id") == identifier and "op" not in r)
        assert cancelled.get("error") == "Guest command was interrupted." and cancelled.get("frozen"), cancelled
        assert not (workspace / "prelaunch-cancelled").exists()
        guest.resume()
        payload = guest.shell("python3 -B -c 'import sys; sys.stdout.buffer.write(b\"z\"*131072)'", asset_output=True)
        assert payload["size"] == 131072
        guest.mailbox.seek(HEADER)
        assert guest.mailbox.read(131072) == b"z" * 131072
        guest.resume()
        print("MANAGED_GATE_PRELAUNCH_CANCEL_AND_BUFFERED_OUTPUT_PASS", flush=True)
        source = r"""
import hashlib, mmap, os, sqlite3
data = hashlib.shake_256(b'synthetic-persistent-tree').digest(3 * 1024 * 1024 + 29)
with open('big', 'wb') as file:
    file.write(data)
    file.flush()
    os.fsync(file.fileno())
if DENIED_LINK:
    try:
        os.link('big', 'hard')
    except PermissionError:
        pass
    else:
        raise AssertionError("Expected the diagnosed host hardlink restriction")
else:
    os.link('big', 'hard')
os.symlink('big', 'symlink')
os.setxattr('big','user.fixture',b'\x00\xffA\x00')
os.utime('big', ns=(1760000000123456789,)*2)
assert os.stat('big').st_mtime_ns == EXPECTED_MTIME, os.stat('big').st_mtime_ns
with open('sparse','wb') as file:
    file.write(b'A')
    file.seek(32*1024*1024)
    file.write(b'Z')
with open('mapped','wb') as file:
    file.write(b'old-value')
with open('mapped','r+b') as file:
    with mmap.mmap(file.fileno(),0) as region:
        region[:3] = b'new'
        region.flush()
db=sqlite3.connect('fixture.db')
assert db.execute('PRAGMA journal_mode=WAL').fetchone()[0]=='wal'
db.execute('create table fixture(value text)')
db.execute("insert into fixture values ('persisted')")
db.commit()
db.close()
print('NATIVE_TREE_PASS',end='')
"""
        result = guest.shell(python_command(source.replace('EXPECTED_MTIME', str(expected_mtime))
                                            .replace('DENIED_LINK', str(denied_link_probe))))
        assert result["output"] == "NATIVE_TREE_PASS"
        big = workspace / "big"
        expected = hashlib.shake_256(b"synthetic-persistent-tree").digest(3 * 1024 * 1024 + 29)
        assert big.read_bytes() == expected
        if denied_link_probe:
            assert not (workspace / "hard").exists()
            print("HOST_HARDLINK_RESTRICTION_CONFIRMED", flush=True)
        else:
            assert big.stat().st_ino == (workspace / "hard").stat().st_ino
        assert (workspace / "symlink").read_bytes() == b"big"
        assert mapped_xattr(big, "user.fixture") == b"\0\xffA\0"
        assert struct.unpack("<I", mapped_xattr(big, "user.virtfs.uid"))[0] == 1000
        assert struct.unpack("<I", mapped_xattr(big, "user.virtfs.gid"))[0] == 1000
        # QEMU local mapped-xattr stores the host's mode_t width.
        mode_format = "<H" if sys.platform == "darwin" else "<I"
        assert struct.unpack(mode_format, mapped_xattr(workspace / "symlink", "user.virtfs.mode"))[0] & 0o170000 == 0o120000
        assert big.stat().st_mtime_ns == expected_mtime, big.stat().st_mtime_ns
        assert (workspace / "mapped").read_bytes() == b"new-value"
        sparse = workspace / "sparse"
        assert sparse.stat().st_size == 32 * 1024 * 1024 + 1
        with sparse.open("rb") as file:
            assert file.read(1) == b"A"
            file.seek(32 * 1024 * 1024)
            assert file.read(1) == b"Z"
        assert allocated_bytes(sparse) <= sparse_allocation_limit(sparse), allocated_bytes(sparse)
        assert outside.read_bytes() == b"private-fixture"
        print("HOST_DIRECT_METADATA_MMAP_SQLITE_PASS", flush=True)
        guest.resume()
        result = guest.shell(python_command(r"""
import fcntl, subprocess, sys
with open('lock','w+b') as holder:
    fcntl.flock(holder, fcntl.LOCK_EX)
    other=subprocess.run([sys.executable,'-c',"import fcntl; f=open('lock','r+b'); fcntl.flock(f,fcntl.LOCK_EX|fcntl.LOCK_NB)"],capture_output=True)
    assert other.returncode != 0 and b'BlockingIOError' in other.stderr
print('LOCK_PASS',end='')
"""))
        assert result["output"] == "LOCK_PASS"
        guest.resume()
        assert guest.shell("(sleep 1; printf resident >background) & printf BG_OK")["output"] == "BG_OK"
        time.sleep(2)
        assert not (workspace / "background").exists()
        guest.resume()
        assert guest.shell("for i in $(seq 1 40); do test -f background && break; sleep .1; done; cat background")["output"] == "resident"
        guest.resume()
        identifier = guest.send("shell", command="/bin/busybox setsid /bin/sh -c 'printf committed >cancelled; sleep 7; printf late >late' & wait",
                                seconds=20, memory_mib=256)
        deadline = time.monotonic() + 5
        committed = workspace / "cancelled"
        while time.monotonic() < deadline:
            if committed.exists() and committed.read_bytes() == b"committed":
                break
            time.sleep(.025)
        assert committed.read_bytes() == b"committed"
        guest.mailbox.seek(HEADER + MAX_ASSET)
        guest.mailbox.write(identifier.encode())
        os.fsync(guest.mailbox.fileno())
        cancelled = guest.wait(lambda r: r.get("id") == identifier and "op" not in r)
        assert cancelled.get("error") and cancelled.get("frozen"), cancelled
        guest.resume()
        time.sleep(7)
        assert guest.shell("test ! -e late && cat cancelled")["output"] == "committed"
        stat_before = big.stat()
        guest.stop()
        print("FREEZE_LOCK_BACKGROUND_DETACHED_CANCEL_PASS", flush=True)
    finally:
        guest.close()
    second = scratch / "second"
    second.mkdir()
    guest = Guest(qemu, image, second, workspace, False, launcher)
    try:
        guest.ready()
        result = guest.shell(python_command(r"""
import os, sqlite3
if DENIED_LINK:
    assert not os.path.lexists('hard')
else:
    assert os.stat('big').st_ino == os.stat('hard').st_ino
assert os.getxattr('big','user.fixture') == b'\x00\xffA\x00'
db=sqlite3.connect('fixture.db')
assert db.execute('select value from fixture').fetchone()[0]=='persisted'
db.close()
print('REOPEN_PASS', end='')
""".replace('DENIED_LINK', str(denied_link_probe))))
        assert result["output"] == "REOPEN_PASS"
        stat_after = big.stat()
        assert (stat_after.st_ino, stat_after.st_mtime_ns, stat_after.st_size) == (
            stat_before.st_ino, stat_before.st_mtime_ns, stat_before.st_size)
        assert big.read_bytes() == expected
        guest.stop()
        print("PERSISTENT_SAME_DIRECTORY_REOPEN_PASS", flush=True)
    finally:
        guest.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("qemu", type=Path)
    parser.add_argument("image", type=Path)
    parser.add_argument("--scratch", type=Path, required=True)
    parser.add_argument("--probe-coarse-mtime", action="store_true", help="diagnose remaining operations with unpatched v9fs")
    parser.add_argument("--launcher", type=Path, help="Compatibility executable launcher on macOS")
    parser.add_argument("--probe-denied-hardlink", action="store_true",
                        help="diagnose remaining operations when the host refuses hardlinks")
    args = parser.parse_args()
    args.scratch.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.scratch, prefix="layerfs-9p-") as directory:
        try:
            verify(args.qemu.resolve(), args.image.resolve(), Path(directory), args.probe_coarse_mtime,
                   args.launcher.resolve() if args.launcher else None, args.probe_denied_hardlink)
        except Exception:
            for log in sorted(Path(directory).glob("*/console.log")):
                print("Synthetic guest console tail:", flush=True)
                print(log.read_text(errors="replace")[-4000:].replace(directory, "<probe>"), flush=True)
            raise


if __name__ == "__main__":
    main()
