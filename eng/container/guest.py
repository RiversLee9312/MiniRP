import io
import array
import ctypes
import fcntl
import json
import mmap
import os
import platform
import re
import selectors
import stat
import subprocess
import sys
import tempfile
import termios
import threading
import time


HEADER = 64 * 1024
MAX_ASSET = 128 * 1024 * 1024
LIMIT = 8 * 1024
USER = 1000
ENV = {"PATH": "/usr/local/bin:/usr/bin:/bin", "HOME": "/workspace", "USER": "agent", "LANG": "C.UTF-8"}
with open("/proc/cmdline") as boot:
    BOOT = boot.read().split()
MAILBOX = "/dev/minirp-mailbox"
CGROUP = "/sys/fs/cgroup"
WORKSPACE_CGROUP = CGROUP + "/minirp-workspace"
WORKSPACE_STATE_TIMEOUT = 12


def privileged(*args, check=True):
    return subprocess.run(args, check=check)


def as_agent():
    os.setgroups([])
    os.setgid(USER)
    os.setuid(USER)


def copy(source, target, length):
    while length:
        data = source.read(min(65536, length))
        if not data:
            raise OSError("Incomplete Asset data.")
        target.write(data)
        length -= len(data)


def read_host_asset(direct, target, length):
    # The host replaces these blocks outside the guest's page cache.
    position = HEADER
    with mmap.mmap(-1, 65536) as buffer:
        while length:
            amount = min(len(buffer), length)
            if os.preadv(direct, [buffer], position) < amount:
                raise OSError("Incomplete Asset data.")
            target.write(buffer[:amount])
            position += amount
            length -= amount


def workspace_parent(path):
    # Resolve each component relative to an already-open directory. Shell jobs
    # can rename paths concurrently, so a realpath prefix check is insufficient.
    parts = path.split("/")
    if any(part in ("", ".", "..") or "\\" in part for part in parts):
        raise ValueError("Expected a workspace-relative path.")
    flags = os.O_DIRECTORY | os.O_NOFOLLOW | os.O_RDONLY
    fd = os.open("/workspace", flags)
    try:
        for part in parts[:-1]:
            child = os.open(part, flags, dir_fd=fd)
            os.close(fd)
            fd = child
        return fd, parts[-1]
    except BaseException:
        os.close(fd)
        raise


def workspace_version(info):
    return f"{info.st_dev}:{info.st_ino}:{info.st_ctime_ns}:{info.st_mtime_ns}:{info.st_size}"


def workspace_fs(mailbox, direct, request):
    method = request["method"]
    path = request["path"]
    if method == "list":
        directory, _ = workspace_parent(path + "/entry" if path else "entry")
        try:
            version = workspace_version(os.fstat(directory))
            if request.get("version", version) != version:
                raise OSError("Directory changed during enumeration.")
            entries = []
            after = request.get("after", "")
            with os.scandir(directory) as items:
                for item in items:
                    if item.name <= after or "\\" in item.name or any(ord(c) < 32 for c in item.name):
                        continue
                    if not (item.is_file(follow_symlinks=False) or item.is_dir(follow_symlinks=False)):
                        continue
                    try:
                        item.name.encode("utf8")
                    except UnicodeError:
                        continue
                    entries.append({"name": item.name, "kind": "directory" if item.is_dir(follow_symlinks=False) else "file"})
                    if len(entries) > 128:
                        entries.sort(key=lambda entry: entry["name"])
                        del entries[64:]
            entries.sort(key=lambda entry: entry["name"])
            return {"entries": entries[:48], "more": len(entries) > 48, "version": version}
        finally:
            os.close(directory)

    parent, name = workspace_parent(path)
    try:
        def stat_entry():
            info = os.stat(name, dir_fd=parent, follow_symlinks=False)
            if not (stat.S_ISREG(info.st_mode) or stat.S_ISDIR(info.st_mode)):
                raise OSError("Only regular workspace files and directories are supported.")
            return info

        changed = False
        if method in ("file", "directory") and request.get("create"):
            try:
                if method == "directory":
                    os.mkdir(name, dir_fd=parent)
                else:
                    os.close(os.open(name, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600, dir_fd=parent))
                changed = True
            except FileExistsError:
                pass
        info = stat_entry()
        folder = stat.S_ISDIR(info.st_mode)
        kind = "directory" if folder else "file"
        if method in ("file", "directory") and method != kind:
            raise OSError("File type mismatch.")
        if method in ("file", "directory", "stat"):
            return {"kind": kind, "size": 0 if folder else info.st_size,
                    "version": workspace_version(info), "changed": changed}
        if method == "remove":
            (os.rmdir if folder else os.unlink)(name, dir_fd=parent)
            return {"changed": True}
        if method == "move":
            dest, target = workspace_parent(request["destination"])
            try:
                if folder:
                    fd = os.open(name, os.O_DIRECTORY | os.O_NOFOLLOW | os.O_RDONLY, dir_fd=parent)
                    try:
                        with os.scandir(fd) as items:
                            if next(items, None) is not None:
                                raise OSError("Directory is not empty.")
                    finally:
                        os.close(fd)
                # The guest kernel supports atomic no-replace moves.
                import ctypes
                libc = ctypes.CDLL(None, use_errno=True)
                if libc.renameat2(parent, os.fsencode(name), dest, os.fsencode(target), 1):
                    raise OSError(os.strerror(ctypes.get_errno()))
                return {"changed": True}
            finally:
                os.close(dest)
        if folder:
            raise OSError("Select a regular workspace file.")
        version = workspace_version(info)
        if method == "read":
            if info.st_size > MAX_ASSET:
                raise ValueError("File exceeds the mailbox transfer limit.")
            fd = os.open(name, os.O_NOFOLLOW | os.O_NONBLOCK | os.O_RDONLY, dir_fd=parent)
            with io.FileIO(fd, "r") as source:
                if workspace_version(os.fstat(fd)) != version:
                    raise OSError("File changed during open.")
                copy(source, mailbox, info.st_size)
                if workspace_version(os.fstat(fd)) != version:
                    raise OSError("File changed during read.")
            return {"size": info.st_size, "version": version}
        if method != "write" or not 0 <= request["size"] <= MAX_ASSET:
            raise ValueError("Invalid workspace operation or transfer size.")
        if request["version"] != version:
            raise OSError("Workspace file changed. Reopen it before writing.")
        temp = ".minirp-" + os.urandom(16).hex()
        fd = os.open(temp, os.O_WRONLY | os.O_EXCL | os.O_CREAT, 0o600, dir_fd=parent)
        try:
            with os.fdopen(fd, "wb") as output:
                read_host_asset(direct, output, request["size"])
                os.fchmod(fd, info.st_mode & 0o777)
            if workspace_version(stat_entry()) != version:
                raise OSError("Workspace file changed during write.")
            os.replace(temp, name, src_dir_fd=parent, dst_dir_fd=parent)
            return {"changed": True, "version": workspace_version(stat_entry())}
        finally:
            try:
                os.unlink(temp, dir_fd=parent)
            except FileNotFoundError:
                pass
    finally:
        os.close(parent)


def transfer(mailbox, direct, request):
    # Open the mailbox as PID 1, but access guest paths with the same permissions as shell.
    as_agent()
    if request["op"] != "filesystem":
        raise ValueError("Unknown workspace operation.")
    return workspace_fs(mailbox, direct, request)


def discard_output(stream):
    with stream:
        while os.read(stream.fileno(), 65536):
            pass


def cgroup_write(group, name, value):
    with open(group + "/" + name, "w") as control:
        control.write(str(value))


def await_cgroup(group, field, value, timeout=WORKSPACE_STATE_TIMEOUT):
    deadline = time.monotonic() + timeout
    while True:
        with open(group + "/cgroup.events") as events:
            if dict(line.split() for line in events)[field] == str(value):
                return
        if time.monotonic() >= deadline:
            raise OSError("The workspace process group did not reach a stable state.")
        time.sleep(0.02)


class WorkspaceStateError(OSError):
    pass


class ShellLaunchError(OSError):
    pass


def set_workspace_frozen(frozen):
    try:
        cgroup_write(WORKSPACE_CGROUP, "cgroup.freeze", int(frozen))
        await_cgroup(WORKSPACE_CGROUP, "frozen", int(frozen))
    except OSError as error:
        raise WorkspaceStateError("Could not change the workspace process freeze state.") from error


def shell_group(identifier):
    if not re.fullmatch(r"[a-f0-9]{12}", identifier):
        raise ValueError("Invalid shell execution identifier.")
    return WORKSPACE_CGROUP + "/shell-" + identifier


def start_shell(request, cancelled, deadline):
    for name in os.listdir(WORKSPACE_CGROUP):
        if name.startswith("shell-"):
            try:
                os.rmdir(WORKSPACE_CGROUP + "/" + name)
            except OSError:
                pass
    identifier = request["id"]
    group = shell_group(identifier)
    os.mkdir(group)
    cgroup_write(group, "memory.max", int(request.get("memory_mib", 2048)) * 1024 * 1024)

    def interrupt():
        try:
            cgroup_write(group, "cgroup.kill", 1)
            await_cgroup(group, "populated", 0)
        except OSError as error:
            raise WorkspaceStateError("Could not terminate the managed workspace command.") from error

    def validate_start():
        if cancelled():
            raise ShellLaunchError("Guest command was interrupted.")
        if deadline is not None and time.monotonic() >= deadline:
            raise ShellLaunchError("Guest command timed out.")
        if time.monotonic() >= start_limit:
            raise ShellLaunchError("The managed workspace launcher exceeded its startup limit.")

    start_limit = time.monotonic() + WORKSPACE_STATE_TIMEOUT

    read_fd, write_fd = os.pipe()
    process = None
    try:
        validate_start()
        process = subprocess.Popen(
            ["/usr/share/minirp/workspace-gate", str(read_fd), request["command"]],
            cwd="/workspace", env=ENV, start_new_session=True, pass_fds=(read_fd,),
            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        )
        validate_start()
        if process.poll() is not None:
            raise ShellLaunchError(f"The managed workspace launcher exited before authorization ({process.returncode}).")
        # The trusted privileged launcher cannot execute Bash until PID 1
        # releases the private pipe. The user command never runs outside the
        # cgroup, and older unprivileged background jobs cannot release it.
        cgroup_write(group, "cgroup.procs", process.pid)
        with open(group + "/cgroup.procs") as members:
            if str(process.pid) not in members.read().split():
                raise ShellLaunchError("The managed workspace launcher did not join its cgroup.")
        validate_start()
        try:
            os.write(write_fd, b"1")
        except BrokenPipeError as error:
            raise ShellLaunchError("The managed workspace launcher exited before authorization.") from error
        return process, interrupt
    except BaseException as error:
        try:
            if process is not None and process.poll() is None:
                # The trusted launcher may not yet belong to the cgroup.
                process.kill()
            interrupt()
            if process is not None:
                process.wait(timeout=WORKSPACE_STATE_TIMEOUT)
        except (OSError, subprocess.TimeoutExpired) as cleanup_error:
            raise WorkspaceStateError("Could not clean up the managed workspace launcher.") from cleanup_error
        if isinstance(error, OSError) and not isinstance(error, ShellLaunchError):
            raise ShellLaunchError("Could not start the managed workspace launcher (errno %s)." % error.errno) from error
        raise
    finally:
        os.close(read_fd)
        os.close(write_fd)


def shell(request, mailbox, cancelled, launch=None):
    seconds = request.get("seconds", 0)
    deadline = time.monotonic() + seconds if seconds > 0 else None
    size = 0
    prefix = bytearray()
    error = None

    def capture(data):
        nonlocal size
        prefix.extend(data[:max(0, LIMIT * 4 - len(prefix))])
        remaining = MAX_ASSET - size
        mailbox.write(data[:remaining])
        size += min(len(data), remaining)
        return len(data) <= remaining

    try:
        process, interrupt = (start_shell(request, cancelled, deadline) if launch is None else launch(request))
    except ShellLaunchError as error:
        return {"exit_code": 125, "error": str(error), "output": ""}

    def drain_queued():
        # Once the foreground process has exited, consume the bytes already
        # queued in its pipe without waiting for resident background writers.
        queued = array.array("i", [0])
        fcntl.ioctl(process.stdout.fileno(), termios.FIONREAD, queued, True)
        remaining = queued[0]
        while remaining:
            data = os.read(process.stdout.fileno(), min(remaining, 65536))
            if not data:
                return True
            remaining -= len(data)
            if not capture(data):
                return False
        return True

    with selectors.DefaultSelector() as ready:
        ready.register(process.stdout, selectors.EVENT_READ)
        try:
            while True:
                now = time.monotonic()
                if process.poll() is not None:
                    if not drain_queued():
                        error = "Guest command exceeded the 128 MiB output limit."
                    break
                elif deadline is not None and now >= deadline:
                    error = "Guest command timed out."
                    break
                elif cancelled():
                    error = "Guest command was interrupted."
                    break
                elif not ready.get_map():
                    time.sleep(0.05)
                    continue
                elif not ready.select(0.05):
                    continue
                data = os.read(process.stdout.fileno(), 65536)
                if not data:
                    ready.unregister(process.stdout)
                    continue
                if not capture(data):
                    error = "Guest command exceeded the 128 MiB output limit."
                    break
        finally:
            if error or process.poll() is None:
                interrupt()
            try:
                process.wait(timeout=WORKSPACE_STATE_TIMEOUT)
            except subprocess.TimeoutExpired as wait_error:
                raise WorkspaceStateError("The managed workspace command did not exit.") from wait_error
            if error:
                drain_queued()
            threading.Thread(target=discard_output, args=(process.stdout,), daemon=True).start()
    result = {"exit_code": process.returncode}
    if error:
        result["error"] = error
    if not request.get("asset_output") and size == len(prefix):
        text = prefix.decode(errors="replace")
        if len(text) <= LIMIT:
            return {**result, "output": text}
    return {**result, "size": size}


def operate(mailbox, direct, request):
    fd = mailbox.fileno()
    result = subprocess.run([sys.executable, "-I", "-B", __file__, "--transfer", str(fd), str(direct)],
                            pass_fds=(fd, direct), input=json.dumps(request), text=True,
                            stdout=subprocess.PIPE, check=True, timeout=30)
    return json.loads(result.stdout)


def reply(mailbox, response):
    data = json.dumps(response, ensure_ascii=False).encode()
    if len(data) >= HEADER:
        data = json.dumps({"id": response.get("id"), "error": "Guest reply is too large."}).encode()
    mailbox.seek(0)
    mailbox.write(data.ljust(HEADER, b"\x00"))
    os.fsync(mailbox.fileno())


def verify_workspace(workspace="/workspace"):
    as_agent()
    timestamps = os.stat(workspace)
    fd, path = tempfile.mkstemp(prefix=".minirp-workspace-probe-", dir=workspace)
    try:
        token = os.urandom(32)
        with os.fdopen(fd, "w+b") as probe:
            probe.write(token)
            probe.flush()
            os.fsync(probe.fileno())
            probe.seek(0)
            if probe.read() != token:
                raise OSError("Workspace verification data did not match.")
    finally:
        os.unlink(path)
        os.utime(workspace, ns=(timestamps.st_atime_ns, timestamps.st_mtime_ns))


def scan_legacy_native_files(workspace="/workspace"):
    as_agent()
    count = 0
    incomplete = False
    remaining = 8192
    deadline = time.monotonic() + 2

    def on_error(_):
        nonlocal incomplete
        incomplete = True

    for directory, directories, files, directory_fd in os.fwalk(
        workspace, onerror=on_error, follow_symlinks=False
    ):
        remaining -= len(directories)
        for name in files:
            if remaining <= 0 or time.monotonic() >= deadline:
                return {"legacy_native_files": count, "legacy_scan_incomplete": True}
            remaining -= 1
            try:
                info = os.stat(name, dir_fd=directory_fd, follow_symlinks=False)
                if not stat.S_ISREG(info.st_mode):
                    continue
                fd = os.open(
                    name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK, dir_fd=directory_fd
                )
                with os.fdopen(fd, "rb", buffering=0) as file:
                    if not stat.S_ISREG(os.fstat(file.fileno()).st_mode):
                        continue
                    header = file.read(20)
                # ELF e_machine values for little-endian x86 and x86-64.
                if (header[:4] == b"\x7fELF" and len(header) >= 20 and header[5] == 1
                        and header[18:20] in (b"\x03\x00", b"\x3e\x00")):
                    count += 1
            except OSError:
                incomplete = True
        if remaining <= 0 or time.monotonic() >= deadline:
            return {"legacy_native_files": count, "legacy_scan_incomplete": True}
    return {"legacy_native_files": count, "legacy_scan_incomplete": incomplete}


def mount_workspace(initialize):
    # QEMU exports exactly the trusted persistent working directory. The
    # guest never receives the LayerFS Store or a mutable block device.
    privileged("mount", "-t", "9p", "-o",
               "trans=virtio,version=9p2000.L,cache=mmap,access=client,nodev,nosuid,msize=1048576",
               "minirp-workspace", "/workspace")
    if initialize and not os.listdir("/workspace"):
        os.chown("/workspace", USER, USER)
        os.chmod("/workspace", 0o700)
    info = os.stat("/workspace")
    if (info.st_uid, info.st_gid) != (USER, USER):
        raise OSError("The persistent workspace ownership does not match the Linux agent.")


def sync_workspace():
    descriptor = os.open("/workspace", os.O_RDONLY | os.O_DIRECTORY)
    try:
        libc = ctypes.CDLL(None, use_errno=True)
        if libc.syncfs(descriptor) != 0:
            raise WorkspaceStateError("The persistent workspace could not be synchronized.")
    finally:
        os.close(descriptor)


def setup_cgroups():
    privileged("mount", "-t", "cgroup2", "none", CGROUP)
    with open(CGROUP + "/cgroup.controllers") as controllers:
        if "memory" not in controllers.read().split():
            raise OSError("The workspace requires the cgroup memory controller.")
    cgroup_write(CGROUP, "cgroup.subtree_control", "+memory")
    os.mkdir(WORKSPACE_CGROUP)
    cgroup_write(WORKSPACE_CGROUP, "cgroup.subtree_control", "+memory")
    # Confirm that the kernel supports the freezer before accepting commands.
    set_workspace_frozen(True)
    set_workspace_frozen(False)


def setup():
    architecture = platform.machine()
    if architecture != "aarch64":
        raise OSError("MiniRP requires an AArch64 guest.")
    privileged("mount", "-t", "tmpfs", "-o", "mode=1777,size=64m", "tmpfs", "/tmp")
    privileged("mount", "-t", "tmpfs", "-o", "mode=0755", "tmpfs", "/run")
    with open("/run/resolv.conf", "w") as resolver:
        resolver.write("nameserver 10.0.2.3\n")
    privileged("mount", "--bind", "/run/resolv.conf", "/etc/resolv.conf")
    os.chmod(MAILBOX, 0o600)
    mount_workspace("minirp.initialize=1" in BOOT)
    setup_cgroups()
    privileged("ip", "link", "set", "lo", "up")
    privileged("ip", "link", "set", "eth0", "up")
    privileged("ip", "addr", "add", "10.0.2.15/24", "dev", "eth0")
    privileged("ip", "route", "add", "default", "via", "10.0.2.2")
    return verify_restored_workspace()


def verify_restored_workspace():
    subprocess.run([sys.executable, "-I", "-B", __file__, "--verify-workspace"], check=True,
                   timeout=WORKSPACE_STATE_TIMEOUT)
    legacy = {"legacy_native_files": 0, "legacy_scan_incomplete": False}
    if "minirp.scan_legacy=1" in BOOT:
        try:
            scan = subprocess.run([sys.executable, "-I", "-B", __file__, "--scan-legacy-native"], check=True,
                                  capture_output=True, text=True, timeout=4)
            legacy = json.loads(scan.stdout)
        except (subprocess.SubprocessError, ValueError):
            legacy["legacy_scan_incomplete"] = True
    os.chdir("/workspace")
    return {"ready": True, "unlimited_shell": True, "workspace_fs": True,
            "guest_arch": platform.machine(), "workspace_initialized": "minirp.initialize=1" in BOOT,
            "workspace_storage": "layerfs", "workspace_verified": True, **legacy}


def next_request(direct, first, header):
    os.preadv(direct, [first], 0)
    if b'"op":' not in first[:]:
        return None
    os.preadv(direct, [header], 0)
    try:
        request = json.loads(header[:].split(b"\x00", 1)[0])
    except (UnicodeError, ValueError):
        return None
    if not request.get("op"):
        return None
    identifier = request.get("id")
    if not isinstance(identifier, str) or not re.fullmatch(r"[a-f0-9]{12}", identifier):
        raise OSError("Invalid workspace request identifier.")
    return request


def serve(mailbox, readiness):
    direct = os.open(MAILBOX, os.O_RDONLY | os.O_DIRECT)
    frozen = False
    try:
        with mmap.mmap(-1, 4096) as first, mmap.mmap(-1, HEADER) as header, mmap.mmap(-1, 4096) as control:
            def cancelled():
                os.preadv(direct, [control], HEADER + MAX_ASSET)
                return control[:12] == request["id"].encode("ascii")

            reply(mailbox, readiness)
            while True:
                request = next_request(direct, first, header)
                if request is None:
                    try:
                        while os.waitpid(-1, os.WNOHANG)[0]:
                            pass
                    except ChildProcessError:
                        pass
                    time.sleep(0.05)
                    continue
                op = request["op"]
                response = {}
                try:
                    if op == "shutdown":
                        return
                    if op == "resume":
                        if frozen:
                            set_workspace_frozen(False)
                            frozen = False
                    elif frozen:
                        raise OSError("The workspace is frozen for a checkpoint.")
                    elif op in ("checkpoint", "shell", "filesystem"):
                        if op != "checkpoint":
                            mailbox.seek(HEADER)
                            response = shell(request, mailbox, cancelled) if op == "shell" else operate(mailbox, direct, request)
                        if op in ("checkpoint", "shell") or response.get("changed"):
                            set_workspace_frozen(True)
                            sync_workspace()
                            frozen = True
                    else:
                        raise OSError("Unknown workspace operation.")
                except Exception as error:
                    response = {**response, "error": str(error)}
                    if isinstance(error, WorkspaceStateError):
                        reply(mailbox, {**response, "id": request["id"], "frozen": False})
                        return
                reply(mailbox, {**response, "id": request["id"], "frozen": frozen})
    finally:
        cgroup_write(WORKSPACE_CGROUP, "cgroup.kill", 1)
        await_cgroup(WORKSPACE_CGROUP, "populated", 0)
        os.close(direct)


def main():
    with open(MAILBOX, "r+b", buffering=0) as mailbox:
        try:
            readiness = setup()
        except Exception as error:
            reply(mailbox, {"ready": False, "guest_arch": platform.machine(), "error": str(error)})
            return
        serve(mailbox, readiness)
    os.chdir("/")
    os.sync()


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "--verify-workspace":
        verify_workspace()
    elif len(sys.argv) > 1 and sys.argv[1] == "--scan-legacy-native":
        print(json.dumps(scan_legacy_native_files()))
    elif len(sys.argv) > 1 and sys.argv[1] == "--transfer":
        with open(int(sys.argv[2]), "r+b", buffering=0) as inherited:
            try:
                print(json.dumps(transfer(inherited, int(sys.argv[3]), json.load(sys.stdin))))
            except Exception as error:
                print(json.dumps({"error": str(error)}))
    else:
        try:
            main()
        finally:
            os.sync()
            privileged("poweroff", "-f")
