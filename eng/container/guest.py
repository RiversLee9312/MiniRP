import fcntl
import io
import json
import mmap
import os
import selectors
import signal
import stat
import subprocess
import sys
import tempfile
import threading
import time


HEADER = 64 * 1024
MAX_ASSET = 128 * 1024 * 1024
LIMIT = 8 * 1024
USER = 1000
ENV = {"PATH": "/usr/local/bin:/usr/bin:/bin", "HOME": "/workspace", "USER": "agent", "LANG": "C.UTF-8"}
with open("/proc/cmdline") as boot:
    BOOT = boot.read().split()
MICROVM = "minirp.microvm=1" in BOOT
WORKSPACE_DISK = "/dev/minirp-workspace" if MICROVM else "/dev/vdb"
MAILBOX = "/dev/minirp-mailbox" if MICROVM else "/dev/vdc"
FREEZE = 0xC0045877
THAW = 0xC0045878
CGROUP = "/sys/fs/cgroup"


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
    if request["op"] == "filesystem":
        return workspace_fs(mailbox, direct, request)
    path = request["path"]
    if request["op"] == "export_asset":
        length = request["size"]
        if not 0 <= length <= MAX_ASSET:
            raise ValueError("Invalid Asset size.")
        with tempfile.NamedTemporaryFile(dir=os.path.dirname(path) or ".", delete=False) as out:
            temporary = out.name
            try:
                read_host_asset(direct, out, length)
                out.close()
                os.replace(temporary, path)
            finally:
                if os.path.lexists(temporary):
                    os.unlink(temporary)
        return {"size": length}
    with io.FileIO(os.open(path, os.O_RDONLY | os.O_NONBLOCK), "r") as source:
        info = os.fstat(source.fileno())
        if not stat.S_ISREG(info.st_mode) or info.st_size > MAX_ASSET:
            raise ValueError("Use a regular guest file no larger than 128 MiB.")
        copy(source, mailbox, info.st_size)
        return {"size": info.st_size}


def discard_output(stream):
    with stream:
        while os.read(stream.fileno(), 65536):
            pass


def shell(request, mailbox, cancelled):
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

    process = subprocess.Popen(
        ["/bin/bash", "-lc", request["command"]], cwd="/workspace", env=ENV,
        user=USER, group=USER, extra_groups=[], start_new_session=True,
        stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
    )
    if os.path.isfile(CGROUP + "/cgroup.subtree_control"):
        for name in os.listdir(CGROUP):
            if name.startswith("shell-"):
                try:
                    os.rmdir(CGROUP + "/" + name)
                except OSError:
                    pass
        group = CGROUP + "/shell-" + request["id"]
        try:
            os.mkdir(group)
            with open(group + "/memory.max", "w") as limit:
                limit.write(str(request.get("memory_mib", 2048) * 1024 * 1024))
            with open(group + "/cgroup.procs", "w") as members:
                members.write(str(process.pid))
        except (OSError, ProcessLookupError):
            pass
    with selectors.DefaultSelector() as ready:
        ready.register(process.stdout, selectors.EVENT_READ)
        try:
            exit_deadline = None
            while True:
                now = time.monotonic()
                if process.poll() is not None:
                    if exit_deadline is None:
                        exit_deadline = now + 0.025
                    if now >= exit_deadline or not ready.get_map() or not ready.select(0):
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
                try:
                    os.killpg(process.pid, signal.SIGKILL)
                except ProcessLookupError:
                    pass
            process.wait()
            if error:
                drain_until = time.monotonic() + 0.025
                while size < MAX_ASSET and time.monotonic() < drain_until and ready.select(0):
                    data = os.read(process.stdout.fileno(), 65536)
                    if not data or not capture(data):
                        break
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
    result = subprocess.run([sys.executable, __file__, "--transfer", str(fd), str(direct)],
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


def setup():
    privileged("mount", "-t", "tmpfs", "-o", "mode=1777,size=64m", "tmpfs", "/tmp")
    privileged("mount", "-t", "tmpfs", "-o", "mode=0755", "tmpfs", "/run")
    with open("/run/resolv.conf", "w") as resolver:
        resolver.write("nameserver 10.0.2.3\n")
    privileged("mount", "--bind", "/run/resolv.conf", "/etc/resolv.conf")
    os.chmod(MAILBOX, 0o600)
    if "minirp.initialize=1" in BOOT:
        privileged("mkfs.ext4", "-qF", "-m", "0", "-i", "65536", "-E",
                   "nodiscard,lazy_itable_init=1,lazy_journal_init=1", WORKSPACE_DISK)
    privileged("mount", "-t", "ext4", "-o", "nodev,nosuid,discard", WORKSPACE_DISK, "/workspace")
    if "minirp.initialize=1" not in BOOT:
        privileged("/usr/sbin/resize2fs", WORKSPACE_DISK)
    os.chown("/workspace", USER, USER)
    os.chdir("/workspace")
    privileged("ip", "link", "set", "lo", "up")
    privileged("ip", "link", "set", "eth0", "up")
    privileged("ip", "addr", "add", "10.0.2.15/24", "dev", "eth0")
    privileged("ip", "route", "add", "default", "via", "10.0.2.2")
    if privileged("mount", "-t", "cgroup2", "none", CGROUP, check=False).returncode == 0:
        with open(CGROUP + "/cgroup.controllers") as controllers:
            if "memory" in controllers.read().split():
                with open(CGROUP + "/cgroup.subtree_control", "w") as control:
                    control.write("+memory")


def serve(mailbox):
    direct = os.open(MAILBOX, os.O_RDONLY | os.O_DIRECT)
    workspace = os.open("/workspace", os.O_RDONLY | os.O_DIRECTORY)
    frozen = False
    try:
        with mmap.mmap(-1, 4096) as first, mmap.mmap(-1, HEADER) as header, mmap.mmap(-1, 4096) as control:
            def cancelled():
                os.preadv(direct, [control], HEADER + MAX_ASSET)
                return control[:12] == request["id"].encode("ascii")

            reply(mailbox, {"ready": True, "unlimited_shell": True, "workspace_fs": True})
            while True:
                os.preadv(direct, [first], 0)
                if b'"op":' not in first[:]:
                    try:
                        while os.waitpid(-1, os.WNOHANG)[0]:
                            pass
                    except ChildProcessError:
                        pass
                    time.sleep(0.05)
                    continue
                os.preadv(direct, [header], 0)
                try:
                    request = json.loads(header[:].split(b"\x00", 1)[0])
                except (UnicodeError, ValueError):
                    request = {}
                op = request.get("op")
                if not op:
                    time.sleep(0.05)
                    continue
                response = {}
                try:
                    if frozen:
                        fcntl.ioctl(workspace, THAW, 0)
                        frozen = False
                    if op == "shutdown":
                        return
                    if op not in ("resume", "checkpoint"):
                        mailbox.seek(HEADER)
                        response = shell(request, mailbox, cancelled) if op == "shell" else operate(mailbox, direct, request)
                    if op in ("checkpoint", "shell", "export_asset") or response.get("changed"):
                        fcntl.ioctl(workspace, FREEZE, 0)
                        frozen = True
                except Exception as error:
                    response = {**response, "error": str(error)}
                reply(mailbox, {**response, "id": request["id"], "frozen": frozen})
    finally:
        if frozen:
            fcntl.ioctl(workspace, THAW, 0)
        os.close(workspace)
        os.close(direct)


def main():
    with open(MAILBOX, "r+b", buffering=0) as mailbox:
        try:
            setup()
        except Exception as error:
            reply(mailbox, {"ready": False, "error": str(error)})
            return
        serve(mailbox)
    os.chdir("/")
    os.sync()


if len(sys.argv) > 1 and sys.argv[1] == "--transfer":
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
        privileged("reboot" if MICROVM else "poweroff", "-f")
