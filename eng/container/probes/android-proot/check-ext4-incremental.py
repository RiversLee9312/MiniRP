#!/usr/bin/env python3
"""Validate one real offline ext4 mutation on a copy without flattening the tree.

Compile ext4-edit-probe.c against the system's matching libext2fs development
headers, then supply the executable as the single argument. All test content
and both raw images are created in a disposable private directory.
"""
import argparse
import hashlib
import os
from pathlib import Path
import re
import shutil
import sqlite3
import subprocess
import tempfile


def invoke(*arguments):
    result = subprocess.run(arguments, check=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
    return result.stdout


def inspect(image, command):
    return invoke("debugfs", "-R", command, str(image))


def digest(path):
    result = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            result.update(block)
    return result.hexdigest()


def file_inode(image, name):
    details = inspect(image, f"stat /{name}")
    return int(re.search(r"Inode:\s+(\d+)", details).group(1))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("editor", type=Path)
    options = parser.parse_args()
    editor = options.editor.resolve(strict=True)
    for program in ("mke2fs", "debugfs", "e2fsck"):
        if shutil.which(program) is None:
            raise RuntimeError(f"Missing {program}")
    with tempfile.TemporaryDirectory(prefix="minirp-incremental-ext4-") as directory:
        base = Path(directory)
        tree = base / "before"
        tree.mkdir()
        regular = tree / "regular.txt"
        regular.write_text("original")
        regular.chmod(0o640)
        if os.geteuid() == 0:
            os.chown(regular, 1000, 1000)
        os.link(regular, tree / "hardlink.txt")
        os.setxattr(regular, "user.minirp-fixture", b"metadata")
        (tree / "symbolic").symlink_to("regular.txt")
        sparse = tree / "sparse.bin"
        with sparse.open("wb") as stream:
            stream.write(b"head")
            stream.seek((8 * 1024 * 1024) - 4)
            stream.write(b"tail")
        with sqlite3.connect(tree / "state.sqlite") as db:
            db.execute("create table fixture(value text)")
            db.execute("insert into fixture values ('original')")
        original = base / "original.raw"
        branch = base / "branch.raw"
        with original.open("xb") as stream:
            stream.truncate(64 * 1024 * 1024)
        invoke("mke2fs", "-qF", "-t", "ext4", "-m", "0", "-d", str(tree), str(original))
        invoke("e2fsck", "-fn", str(original))
        source_digest=digest(original)
        unchanged={name: inspect(original,f"stat /{name}") for name in ("sparse.bin","symbolic","state.sqlite")}
        inode=file_inode(original,"regular.txt")
        assert inode==file_inode(original,"hardlink.txt")
        xattr=inspect(original,"ea_list /regular.txt")
        with original.open("rb") as src, branch.open("xb") as dst:
            shutil.copyfileobj(src,dst)
        assert digest(branch)==source_digest
        # Existing inode update through libext2fs and a new branch file through
        # debugfs, both only on the independent verified copy.
        invoke(str(editor),str(branch))
        added=base/"branch-only.txt"
        added.write_text("branch")
        invoke("debugfs","-w","-R",f"write {added} /branch-only.txt",str(branch))
        invoke("e2fsck","-fn",str(branch))
        assert digest(original)==source_digest
        assert digest(branch)!=source_digest
        assert file_inode(branch,"regular.txt")==inode==file_inode(branch,"hardlink.txt")
        assert inspect(branch,"ea_list /regular.txt")==xattr
        assert all(inspect(branch,f"stat /{name}")==details for name,details in unchanged.items())
        for name in ("regular.txt","hardlink.txt","branch-only.txt","sparse.bin","state.sqlite"):
            path=base/("checked-"+name)
            invoke("debugfs","-R",f"dump /{name} {path}",str(branch))
        assert (base/"checked-regular.txt").read_text()=="branch-modified"
        assert (base/"checked-hardlink.txt").read_text()=="branch-modified"
        assert (base/"checked-branch-only.txt").read_text()=="branch"
        assert digest(base/"checked-sparse.bin")==digest(sparse)
        assert digest(base/"checked-state.sqlite")==digest(tree/"state.sqlite")
        invoke("debugfs","-R",f"dump /regular.txt {base/'checked-original.txt'}",str(original))
        assert (base/"checked-original.txt").read_text()=="original"
        print("source_unchanged=true copied_branch_valid_fsck=true")
        print("existing_inode_update=true hardlink_inode_identity_preserved=true xattr_preserved=true")
        print("unchanged_sparse_inode_and_extents=true unchanged_symlink_inode=true unchanged_sqlite_inode_and_content=true")
        print("new_branch_file=true original_data_retained=true")


if __name__ == "__main__":
    main()
