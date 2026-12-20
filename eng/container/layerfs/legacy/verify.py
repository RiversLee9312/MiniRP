#!/usr/bin/env python3
"""Verify a production legacy reader against disposable, synthetic old images."""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import tempfile

def sha256(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()

def invoke(converter, source, target, succeeds=True):
    original = sha256(source)
    result = subprocess.run([converter, source, target], timeout=120, check=False)
    assert (result.returncode == 0) == succeeds, result.returncode
    assert sha256(source) == original, "The source disk was changed"
    assert target.exists() == succeeds, "Unexpected archive publication"

def fixture(root):
    tree = root / "tree"
    tree.mkdir()
    (tree / ".hidden").write_bytes(b"abc\x00def")
    os.link(tree / ".hidden", tree / "linked")
    os.symlink(".hidden", tree / "symlink")
    os.setxattr(tree / ".hidden", b"user.demo", b"a\x00\xff")
    os.setxattr(tree, b"user.dir", b"dir\x00")
    os.utime(tree / ".hidden", ns=(1712345678123456789, 1712345678123456789))
    with (tree / "sparse").open("wb") as stream:
        stream.write(b"left")
        stream.seek(32 * 1024 * 1024 - 5)
        stream.write(b"right")
    with sqlite3.connect(tree / "db.sqlite") as database:
        database.execute("PRAGMA journal_mode=wal")
        database.execute("CREATE TABLE t(x)")
        database.execute("INSERT INTO t VALUES (?)", ("fixture",))
        database.commit()
        for path in tree.glob("db.sqlite*"):
            (tree / ("saved-" + path.name)).write_bytes(path.read_bytes())
    for file in tree.iterdir():
        os.chown(file, 1000, 1000, follow_symlinks=False)
    os.chown(tree, 1000, 1000)
    source = root / "legacy.raw"
    with source.open("wb") as stream:
        stream.truncate(128 * 1024 * 1024)
    subprocess.run(["mke2fs", "-qF", "-t", "ext4", "-b", "4096", "-E",
                    "root_owner=1000:1000", "-d", tree, source], check=True)
    return source

def verify(converter, frozen_source):
    with tempfile.TemporaryDirectory(prefix="minirp-legacy-verify-") as scratch:
        root = Path(scratch)
        source = fixture(root)
        tar = root / "metadata.tar"
        invoke(converter, source, tar)
        unpacked = root / "unpacked"
        unpacked.mkdir()
        subprocess.run(["tar", "--xattrs", "--xattrs-include=*", "--acls", "--numeric-owner",
                        "-xf", tar, "-C", unpacked], check=True)
        tree = root / "tree"
        assert (unpacked / ".hidden").stat().st_ino == (unpacked / "linked").stat().st_ino
        assert os.readlink(unpacked / "symlink") == ".hidden"
        assert os.getxattr(unpacked / ".hidden", b"user.demo") == b"a\x00\xff"
        assert os.getxattr(unpacked, b"user.dir") == b"dir\x00"
        assert (unpacked / "sparse").stat().st_blocks < 100
        assert (unpacked / ".hidden").stat().st_uid == 1000
        for name in (".hidden", "sparse", "saved-db.sqlite", "saved-db.sqlite-wal"):
            assert (unpacked / name).read_bytes() == (tree / name).read_bytes(), name
        corrupt = root / "corrupt.raw"
        shutil.copyfile(source, corrupt)
        with corrupt.open("r+b") as stream:
            stream.seek(1024 + 56)
            stream.write(b"\0\0")
        invoke(converter, corrupt, root / "corrupt.tar", False)
        bad_links = root / "bad-links.raw"
        shutil.copyfile(source, bad_links)
        subprocess.run(["debugfs", "-w", "-R", "set_inode_field /.hidden links_count 9", bad_links], check=True)
        invoke(converter, bad_links, root / "bad-links.tar", False)
        if frozen_source is not None:
            invoke(converter, frozen_source, root / "recovered.tar")
            subprocess.run(["tar", "-tf", root / "recovered.tar"], check=True)
    print("Legacy migration checks passed")

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("converter", type=lambda value: Path(value).resolve(strict=True))
    parser.add_argument("--frozen-source", type=lambda value: Path(value).resolve(strict=True))
    args = parser.parse_args()
    verify(args.converter, args.frozen_source)
