#!/usr/bin/env python3
"""Host regression for the trusted staging and descriptor contract."""
from pathlib import Path
import os
import subprocess
import tempfile

source = Path(__file__).resolve().parent
with tempfile.TemporaryDirectory(prefix="minirp-proot-sandbox-test-") as scratch:
    stage = Path(scratch)
    native = stage / "native"
    native.mkdir()
    executable = native / "test"
    subprocess.run([
        os.environ.get("CC", "cc"), "-std=c17", "-Wall", "-Wextra", "-Werror", "-O2",
        str(source / "sandbox.c"), str(source / "sandbox-test.c"), "-o", str(executable),
    ], check=True)
    for name in ("libminirp_proot.so", "libminirp_proot_loader.so"):
        # Exact names of disposable executable placeholders; nothing executes them.
        (native / name).write_bytes(b"fixture")
        (native / name).chmod(0o755)
    run = stage / "run with space"
    run.mkdir()
    root, workspace, temporary = [run / name for name in ("proot-root", "guest-workspace", "guest-tmp")]
    for directory in (root, workspace, temporary):
        directory.mkdir(mode=0o700)
    # A restored workspace can legitimately have permissive guest mode
    # bits; the application-owned containing run remains private.
    workspace.chmod(0o777)
    outside = stage / "outside"
    outside.mkdir()
    symlink = run / "other"
    symlink.symlink_to(outside)
    environment = {**os.environ, "SECRET": "fixture", "LD_PRELOAD": ""}
    for invalid in (outside, symlink):
        subprocess.run([executable, root, workspace, temporary, invalid],
                       env=environment, check=True)
