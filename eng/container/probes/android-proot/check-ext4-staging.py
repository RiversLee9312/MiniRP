#!/usr/bin/env python3
"""Measure a conservative, synthetic ext4 tree round trip. Never modify input.

This is a Linux/WSL experiment for migration design, not a production converter.
All fixtures are made in a fresh private temporary directory.
"""
import hashlib
import os
from pathlib import Path
import shutil
import sqlite3
import stat
import subprocess
import tempfile


def invoke(*arguments):
    subprocess.run(arguments, check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE)


def digest(path):
    with path.open("rb") as stream:
        result = hashlib.sha256()
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(chunk)
        return result.hexdigest()


def make_image(path, source):
    with path.open("xb") as stream:
        stream.truncate(64 * 1024 * 1024)
    invoke("mke2fs", "-qF", "-t", "ext4", "-m", "0", "-d", str(source), str(path))
    invoke("e2fsck", "-fn", str(path))


def dump_image(path, target):
    target.mkdir()
    invoke("debugfs", "-R", f"rdump / {target}", str(path))


def inventory(tree):
    file = tree / "regular.txt"
    other = tree / "hardlink.txt"
    hardlinked = file.stat().st_ino == other.stat().st_ino
    symbolic = (tree / "symbolic").is_symlink() and os.readlink(tree / "symbolic") == "regular.txt"
    sparse = tree / "sparse.bin"
    xattr = None
    try:
        xattr = os.getxattr(file, "user.minirp-fixture").decode()
    except OSError:
        pass
    with sqlite3.connect(f"file:{tree / 'state.sqlite'}?mode=ro", uri=True) as db:
        sqlite_value = db.execute("select value from fixture").fetchone()[0]
    return {
        "data": file.read_text(), "mode": oct(stat.S_IMODE(file.stat().st_mode)),
        "uid": file.stat().st_uid, "gid": file.stat().st_gid,
        "hardlink": hardlinked, "symlink": symbolic,
        "sparse_content": digest(sparse), "sparse_holes": sparse.stat().st_blocks * 512 < sparse.stat().st_size,
        "xattr": xattr, "sqlite": sqlite_value,
    }


def main():
    for executable in ("mke2fs", "debugfs", "e2fsck"):
        if shutil.which(executable) is None:
            raise RuntimeError(f"Missing {executable}")
    with tempfile.TemporaryDirectory(prefix="minirp-ext4-fixture-") as temporary:
        base = Path(temporary)
        tree = base / "before"
        tree.mkdir()
        file = tree / "regular.txt"
        file.write_text("original")
        file.chmod(0o640)
        if os.geteuid() == 0:
            os.chown(file, 1000, 1000)
        os.link(file, tree / "hardlink.txt")
        (tree / "symbolic").symlink_to("regular.txt")
        with (tree / "sparse.bin").open("wb") as stream:
            stream.write(b"head")
            stream.seek((8 * 1024 * 1024) - 4)
            stream.write(b"tail")
        os.setxattr(file, "user.minirp-fixture", b"metadata")
        with sqlite3.connect(tree / "state.sqlite") as db:
            db.execute("create table fixture(value text)")
            db.execute("insert into fixture values ('original')")
        before = inventory(tree)
        original = base / "original.raw"
        make_image(original, tree)
        original_hash = digest(original)
        exported = base / "exported"
        dump_image(original, exported)
        first = inventory(exported)
        # All operations target the independent tree, and a fresh output image.
        (exported / "branch-only.txt").write_text("branch")
        output = base / "branch.raw"
        make_image(output, exported)
        restored = base / "restored"
        dump_image(output, restored)
        after = inventory(restored)
        assert digest(original) == original_hash
        assert (restored / "branch-only.txt").read_text() == "branch"
        assert not (tree / "branch-only.txt").exists()
        assert after["data"] == before["data"] and after["sqlite"] == before["sqlite"]
        for name in before:
            print(f"{name}: exported_equal={first[name] == before[name]} final_equal={after[name] == before[name]}")
        print("source_unchanged=true temporary_branch_verified=true raw_ext4_fsck=true")
        print("full_metadata_parity=" + str(all(after[name] == before[name] for name in before)).lower())


if __name__ == "__main__":
    main()
