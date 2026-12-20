#!/usr/bin/env python3
"""Run the embedded LayerFS CLI against isolated synthetic PAX and working trees."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import io
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import tarfile
import tempfile
import time
import uuid


def fixture(path, collision=False):
    with tarfile.open(path, "w", format=tarfile.PAX_FORMAT) as archive:
        directory = tarfile.TarInfo(".")
        directory.type = tarfile.DIRTYPE
        directory.mode = 0o700
        directory.uid = directory.gid = 1000
        archive.addfile(directory)
        member = tarfile.TarInfo("file")
        member.mode = 0o600
        member.uid = member.gid = 1000
        member.size = 7
        member.pax_headers = {"SCHILY.xattr.user.fixture": "value"}
        if collision:
            member.pax_headers["SCHILY.xattr.user.FIXTURE"] = "other"
        archive.addfile(member, io.BytesIO(b"planned"))
        alias = tarfile.TarInfo("hard")
        alias.type = tarfile.LNKTYPE
        alias.linkname = "file"
        alias.uid = alias.gid = 1000
        alias.mode = 0o600
        archive.addfile(alias)


def verify(executable, scratch):
    store = scratch / "store"
    store.mkdir(mode=0o700)
    working = scratch / "working"
    working.mkdir(mode=0o700)
    project, branch = str(uuid.uuid4()), str(uuid.uuid4())
    ref = {"project": project, "branch": branch}
    direct = {**ref, "tree_format": "qemu-mapped-xattr", "index": branch}

    def call(op, expected_failure=False, **values):
        request = {"op": op, "store": str(store), **values}
        child = subprocess.run([str(executable)], input=json.dumps(request).encode(),
                               capture_output=True, timeout=60)
        result = json.loads(child.stdout)
        assert (child.returncode != 0) == expected_failure, (op, result)
        assert result["ok"] != expected_failure
        return result

    source = scratch / "source.tar"
    fixture(source)
    call("ensure")
    first = call("project-init", **ref, input=str(source))
    call("materialize", **direct, revision=first["revision"], output_tree=str(working))
    measured = call("verify-tree", **direct, revision=first["revision"], output_tree=str(working))
    assert measured["files_read"] == measured["bytes_read"] == 0
    original = working / "file"
    alias = working / "hard"
    assert original.stat().st_ino == alias.stat().st_ino
    inode = original.stat().st_ino
    commit = {**direct, "expected": first["revision"], "input_tree": str(working),
              "message": "synthetic"}
    no_change = call("snapshot-commit", **commit)
    assert no_change["revision"] == first["revision"] and no_change["bytes_read"] == 0
    assert original.read_bytes() == b"planned"
    # Open the existing inode rather than replacing it: NTFS CREATE_ALWAYS
    # removes alternate data streams, which hold mapped metadata.
    with alias.open("r+b") as stream:
        stream.write(b"new")
        stream.truncate()
    second = call("snapshot-commit", **commit)
    assert second["files_read"] == 1 and second["bytes_read"] == 3
    assert original.read_bytes() == b"new" and original.stat().st_ino == inode
    restored = call("materialize", **direct, revision=first["revision"],
                    output_tree=str(working), **{"from": second["revision"]})
    assert restored["files_written"] == 1 and restored["bytes_written"] == 7
    assert original.read_bytes() == b"planned"
    roots = [{**ref, "revision": second["revision"], "tree": second["tree"]}]
    backup = scratch / "selected.tar"
    call("backup", roots=roots, output=str(backup))
    call("verify-backup", roots=roots, input=str(backup))
    store = scratch / "restored-store"
    store.mkdir(mode=0o700)
    call("restore", roots=roots, input=str(backup))
    assert call("inspect", **ref)["revision"] == second["revision"]

    if os.name == "nt":
        # Two independent Linux xattrs differing only in case cannot both be
        # represented by NTFS ADS. Reject before changing the real tree.
        collision = scratch / "collision.tar"
        fixture(collision, collision=True)
        other_project, other_branch = str(uuid.uuid4()), str(uuid.uuid4())
        other = {"project": other_project, "branch": other_branch}
        root = call("project-init", **other, input=str(collision))
        target = scratch / "must-remain-empty"
        target.mkdir()
        error = call("materialize", expected_failure=True, **other,
                     revision=root["revision"], output_tree=str(target),
                     tree_format="qemu-mapped-xattr", index=other_branch)
        assert "incompatible extended attribute names" in error["error"]["message"]
        assert not any(target.iterdir())

    print("LAYERFS_NATIVE_TREE_INCREMENTAL_ARCHIVE_PASS")


def verify_restore_interruption(executable, scratch):
    source, target = scratch / "archive-source", scratch / "archive-target"
    source.mkdir(mode=0o700)
    target.mkdir(mode=0o700)

    def request(store, op, **values):
        return json.dumps({"op": op, "store": str(store), **values}).encode()

    def call(store, op, expected_failure=False, **values):
        result = subprocess.run([str(executable)], input=request(store, op, **values),
                                capture_output=True, timeout=120)
        body = json.loads(result.stdout)
        assert (result.returncode != 0) == expected_failure, (op, body)
        return body

    def identity():
        return {"project": str(uuid.uuid4()), "branch": str(uuid.uuid4())}

    ref, unrelated = identity(), identity()
    call(source, "ensure")
    call(target, "ensure")
    first = call(source, "project-init", **ref)
    unaffected = call(target, "project-init", **unrelated)
    payload = scratch / "large.tar"
    with tarfile.open(payload, "w", format=tarfile.PAX_FORMAT) as archive:
        root = tarfile.TarInfo(".")
        root.type, root.mode = tarfile.DIRTYPE, 0o755
        root.uid = root.gid = 1000
        archive.addfile(root)
        data = os.urandom(16 * 1024 * 1024)
        item = tarfile.TarInfo("content")
        item.size, item.mode, item.uid, item.gid = len(data), 0o600, 1000, 1000
        archive.addfile(item, io.BytesIO(data))
    second = call(source, "snapshot-commit", **ref, expected=first["revision"], input=str(payload))
    # Multiple real commits expose the original failure window after project
    # initialization and before the requested history has finished replaying.
    for serial in range(24):
        small = scratch / "revision.tar"
        with tarfile.open(small, "w", format=tarfile.PAX_FORMAT) as archive:
            archive.addfile(root)
            contents = str(serial).encode()
            member = tarfile.TarInfo("changed")
            member.size, member.uid, member.gid, member.mode = len(contents), 1000, 1000, 0o600
            archive.addfile(member, io.BytesIO(contents))
        second = call(source, "snapshot-commit", **ref, expected=second["revision"], input=str(small))
    roots = [{**ref, "revision": second["revision"], "tree": second["tree"]}]
    backup = scratch / "interrupted.tar"
    call(source, "backup", roots=roots, output=str(backup))
    values = {"roots": roots, "input": str(backup)}
    child = subprocess.Popen([str(executable)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    observer = None
    try:
        child.stdin.write(request(target, "restore", **values))
        child.stdin.close()
        deadline = time.monotonic() + 60
        while child.poll() is None and time.monotonic() < deadline:
            stage = target / "restore-work"
            # Inspect only our disposable candidate DB, read-only. The archive
            # has one project; the candidate starts with one unrelated project
            # and gains a second on replay initialization. Kill while at least
            # one genuine requested Commit remains absent.
            initialized = False
            for candidate in stage.glob("transfer-*/store.sqlite"):
                try:
                    connection = sqlite3.connect(candidate.as_uri() + "?mode=ro", uri=True, timeout=0.01)
                    try:
                        stacks = connection.execute("SELECT count(*) FROM layer_stack").fetchone()[0]
                        commits = connection.execute('SELECT count(*) FROM "commit"').fetchone()[0]
                        initialized = stacks == 2 and commits < 25
                    finally:
                        connection.close()
                except sqlite3.Error:
                    continue
                if initialized:
                    break
            if initialized:
                observer = subprocess.Popen([str(executable)], stdin=subprocess.PIPE,
                                            stdout=subprocess.PIPE, stderr=subprocess.PIPE)
                observer.stdin.write(request(target, "inspect", **unrelated))
                observer.stdin.close()
                assert child.poll() is None, "restore finished before interrupt injection"
                child.kill()
                child.wait(timeout=15)
                break
            time.sleep(0.001)
        else:
            raise AssertionError("did not observe the initialized but incomplete restore candidate")
        assert child.returncode != 0
        assert observer is not None and observer.wait(timeout=60) == 0
        assert json.load(observer.stdout)["revision"] == unaffected["revision"]
    finally:
        for process in (observer, child):
            if process is not None:
                if process.poll() is None:
                    process.kill()
                    process.wait(timeout=15)
                process.stdout.close()
                process.stderr.close()
    assert (target / "restore-work").is_dir(), "crash did not leave the expected staging directory"
    call(target, "inspect", expected_failure=True, **ref)
    call(target, "restore", **values)
    assert not (target / "restore-work").exists()
    assert call(target, "inspect", **ref)["revision"] == second["revision"]
    assert call(target, "inspect", **unrelated)["revision"] == unaffected["revision"]
    with ThreadPoolExecutor(max_workers=2) as workers:
        repeated = [workers.submit(call, target, "restore", **values) for _ in range(2)]
        assert all(task.result()["ok"] for task in repeated)
    assert not (target / "restore-work").exists()

    # A genuinely unrelated, independently advanced allocation scope must
    # still reject incoming new Commit IDs. The atomic path cannot weaken this.
    empty = scratch / "empty.tar"
    with tarfile.open(empty, "w", format=tarfile.PAX_FORMAT) as archive:
        archive.addfile(root)
    newer = call(source, "snapshot-commit", **ref, expected=second["revision"], input=str(empty))
    assert newer["revision"] != second["revision"]
    later = scratch / "later.tar"
    call(source, "backup", roots=[{**ref, "revision": newer["revision"], "tree": newer["tree"]}], output=str(later))
    error = call(target, "restore", expected_failure=True, input=str(later),
                 roots=[{**ref, "revision": newer["revision"], "tree": newer["tree"]}])
    assert "existing allocation scope" in error["error"]["message"]
    assert call(target, "inspect", **ref)["revision"] == second["revision"]
    assert call(target, "inspect", **unrelated)["revision"] == unaffected["revision"]
    print("LAYERFS_RESTORE_KILL_RETRY_CONCURRENT_PASS")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    parser.add_argument("--scratch", type=Path, help="Private directory on a supported local filesystem")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(dir=args.scratch, prefix="layerfs-native-") as temporary:
        verify(args.executable.resolve(), Path(temporary))
        verify_restore_interruption(args.executable.resolve(), Path(temporary))
