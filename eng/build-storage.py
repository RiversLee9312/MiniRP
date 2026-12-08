"""Check build volumes and manage disposable staging directories."""

import argparse
from contextlib import contextmanager
import json
import os
from pathlib import Path
import re
import shutil
import signal
import stat
import subprocess
import sys
import tempfile
import time


MIB = 1024 * 1024
RESERVE_MIB = 1024
STALE_SECONDS = 24 * 60 * 60
STAGE_PREFIX = "run-"
STAGE_ENV = "MINIRP_MANAGED_BUILD_STAGE"


def real_directory(path):
    info = path.lstat()
    return stat.S_ISDIR(info.st_mode) and not (
        getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT
    )


def existing_directory(path):
    path = Path(path).resolve()
    while not path.is_dir():
        if path == path.parent:
            raise OSError(f"Cannot find a volume for {path}.")
        path = path.parent
    return path


def wsl_host_directory():
    distro = os.environ.get("WSL_DISTRO_NAME")
    if sys.platform != "linux" or not distro:
        return None
    if (configured := os.environ.get("MINIRP_WSL_HOST_PATH")):
        host = Path(configured).resolve()
        if not host.is_dir() or host.stat().st_dev == Path("/").stat().st_dev:
            raise OSError("MINIRP_WSL_HOST_PATH must point to the mounted Windows volume containing the WSL virtual disk.")
        return host
    if not shutil.which("powershell.exe") or not shutil.which("wslpath"):
        return None
    query = (
        "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); "
        "Get-ItemProperty -Path 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Lxss\\*' | "
        "Select-Object DistributionName,BasePath,VhdFileName | ConvertTo-Json -Compress"
    )
    try:
        output = subprocess.check_output(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", query],
            stderr=subprocess.DEVNULL, encoding="utf-8", timeout=10,
        )
        records = json.loads(output)
        for record in records if isinstance(records, list) else [records]:
            if record["DistributionName"] != distro or not record["BasePath"]:
                continue
            windows_path = record["BasePath"].removeprefix("\\\\?\\")
            linux_path = subprocess.check_output(
                ["wslpath", "-u", windows_path], stderr=subprocess.DEVNULL, encoding="utf-8", timeout=5,
            )
            directory = Path(linux_path.strip()).resolve()
            if (directory / (record.get("VhdFileName") or "ext4.vhdx")).is_file():
                return directory
    except (subprocess.SubprocessError, OSError, ValueError, KeyError, TypeError):
        pass
    return None


def check_space(requirements):
    volumes = {}
    for label, path, size in requirements:
        directory = existing_directory(path)
        device = directory.stat().st_dev
        mib = int(size)
        if mib <= 0:
            raise ValueError("Each disk space budget must be positive.")
        volumes.setdefault(device, []).append((label, directory, mib))

    if sys.platform == "linux" and (distro_entries := volumes.get(Path("/").stat().st_dev)):
        if (host := wsl_host_directory()) is not None:
            host_device = host.stat().st_dev
            if host_device != Path("/").stat().st_dev:
                growth = sum(size for _, _, size in distro_entries)
                volumes.setdefault(host_device, []).append(("WSL virtual disk backing volume", host, growth))

    problems = []
    for entries in volumes.values():
        needed = (sum(size for _, _, size in entries) + RESERVE_MIB) * MIB
        free = min(shutil.disk_usage(directory).free for _, directory, _ in entries)
        if free < needed:
            destinations = ", ".join(f"{label}: {directory}" for label, directory, _ in entries)
            problems.append(f"{free / 1024**3:.2f} GiB free, {needed / 1024**3:.2f} GiB required ({destinations})")
    if problems:
        raise OSError(
            "Insufficient disk space before build:\n  " + "\n  ".join(problems)
            + "\nFree space on the listed volume or set MINIRP_BUILD_SCRATCH to a volume with more space."
        )


@contextmanager
def stage_lock(path):
    # The lock is released by the OS even when the build process is killed.
    with path.open("r+b") as lease:
        if os.name == "nt":
            import msvcrt
            try:
                msvcrt.locking(lease.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError:
                yield False
                return
        else:
            import fcntl
            try:
                fcntl.flock(lease, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                yield False
                return
        yield True


def remove_stage(root, stage):
    if not real_directory(stage) or stage.resolve().parent != root:
        raise OSError(f"Refusing to remove a staging directory outside {root}.")
    shutil.rmtree(stage)


def prune_stages(root):
    cutoff = time.time() - STALE_SECONDS
    for stage in root.iterdir():
        if not re.fullmatch(r"run-[a-z0-9_]{8}", stage.name):
            continue
        try:
            lease = stage / ".lease"
            if not real_directory(stage) or not stat.S_ISREG(lease.lstat().st_mode):
                continue
            if lease.stat().st_mtime > cutoff:
                continue
            with stage_lock(lease) as available:
                if not available:
                    continue
            remove_stage(root, stage)
        except FileNotFoundError:
            # A different build can finish cleaning the same stale directory.
            continue
        except OSError as error:
            print(f"Could not clean old staging directory {stage}: {error}", file=sys.stderr)


def run_child(command, env):
    # Keep the shell in the foreground on Windows so console cancellation also reaches its tools.
    with subprocess.Popen(command, env=env, start_new_session=os.name != "nt") as child:
        handlers = {}

        def forward(signum, _frame):
            if child.poll() is None:
                if os.name == "nt":
                    if signum == signal.SIGTERM:
                        child.terminate()
                else:
                    try:
                        os.killpg(child.pid, signum)
                    except ProcessLookupError:
                        pass

        for signum in (signal.SIGINT, signal.SIGTERM):
            handlers[signum] = signal.signal(signum, forward)
        try:
            status = child.wait()
            return status if status >= 0 else 128 - status
        finally:
            for signum, handler in handlers.items():
                signal.signal(signum, handler)


def run_staged(scratch, scratch_mib, requirements, command):
    # A caller can place scratch on another volume. Keep our disposable runs in a dedicated child.
    root = Path(scratch).resolve() / "minirp-build-runs"
    if root.exists() or root.is_symlink():
        if not real_directory(root):
            raise OSError(f"Staging root must be a real directory: {root}")
        prune_stages(root)
    check_space([("temporary build files", root, scratch_mib), *requirements])
    root.mkdir(parents=True, exist_ok=True)
    if not real_directory(root):
        raise OSError(f"Staging root must be a real directory: {root}")
    stage = Path(tempfile.mkdtemp(prefix=STAGE_PREFIX, dir=root))
    try:
        lease = stage / ".lease"
        lease.write_bytes(b"1")
        temp = stage / "temp"
        temp.mkdir()
        env = dict(os.environ, TMP=str(temp), TEMP=str(temp), TMPDIR=str(temp), **{STAGE_ENV: str(stage)})
        with stage_lock(lease) as acquired:
            if not acquired:
                raise OSError(f"Could not lock staging directory {stage}.")
            return run_child(command, env)
    finally:
        try:
            remove_stage(root, stage)
        except OSError as error:
            print(f"Could not clean staging directory {stage}: {error}", file=sys.stderr)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("check", "run"))
    parser.add_argument("--space", nargs=3, metavar=("LABEL", "PATH", "MIB"), action="append", default=[])
    parser.add_argument("--scratch", type=Path)
    parser.add_argument("--scratch-mib", type=int)
    arguments, command = parser.parse_known_args()
    if arguments.action == "check":
        if command or arguments.scratch or arguments.scratch_mib or not arguments.space:
            parser.error("check requires at least one --space.")
        check_space(arguments.space)
        return 0
    if not arguments.scratch or not arguments.scratch_mib or command[:1] != ["--"] or len(command) < 2:
        parser.error("run requires --scratch, --scratch-mib and -- COMMAND.")
    return run_staged(arguments.scratch, arguments.scratch_mib, arguments.space, command[1:])


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError) as error:
        print(error, file=sys.stderr)
        sys.exit(1)
