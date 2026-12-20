"""PRoot workspace worker using the existing guest Workspace operations.

The host owns the LayerFS Store, mailbox and the freeze/resume control channel.
Only framed requests and declared asset data cross the worker's pipes.
"""
import json
import os
import platform
import select
import signal
import subprocess
import sys
import tempfile

import guest


def require_agent_identity():
    if (os.getuid(), os.getgid(), os.geteuid(), os.getegid()) != (guest.USER,) * 4:
        raise OSError("Unexpected workspace identity.")


def command(request, output, source):
    def launch(request):
        capacity = str(int(request.get("memory_mib", 2048)) * 1024)
        process = subprocess.Popen(
            ["/bin/bash", "-c", 'ulimit -v "$1" || exit 125; shift; exec "$@"',
             "minirp", capacity, "/bin/bash", "-lc", request["command"]],
            cwd="/workspace", env=guest.ENV, start_new_session=True,
            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
        )

        def interrupt():
            try:
                os.killpg(process.pid, signal.SIGKILL)
            except ProcessLookupError:
                pass

        return process, interrupt

    def cancelled():
        if not select.select([source], [], [], 0)[0]:
            return False
        frame = source.readline(guest.HEADER)
        return not frame or frame == ("cancel " + request["id"] + "\n").encode("ascii")

    return guest.shell(request, output, cancelled, launch=launch)


def operate(request, source, output):
    op = request.get("op")
    if op == "ready":
        guest.verify_workspace()
        legacy = {"legacy_native_files": 0, "legacy_scan_incomplete": False}
        if request.get("scan_legacy"):
            legacy = guest.scan_legacy_native_files()
        return {"guest_arch": platform.machine(), "workspace_verified": True,
                "workspace_storage": "layerfs", **legacy}
    if op == "filesystem":
        with tempfile.TemporaryFile(dir="/tmp") as asset:
            if request.get("method") == "write":
                size = request["size"]
                if not 0 <= size <= guest.MAX_ASSET:
                    raise ValueError("Invalid workspace transfer size.")
                # Consume the entire frame even if the filesystem operation
                # will reject an invalid path, stale version, or permission.
                guest.copy(source, asset, size)
                asset.seek(0)
            return guest.workspace_fs(output, asset, request)
    if op == "shell":
        return command(request, output, source)
    raise ValueError("Unknown workspace operation.")


def main():
    source = open(sys.stdin.fileno(), "rb", buffering=0, closefd=False)
    target = sys.stdout.buffer
    require_agent_identity()
    # PRoot already sets the required simulation identity and this worker has
    # no mailbox block device. Keep the shared guest.py byte-identical.
    guest.as_agent = require_agent_identity
    guest.read_host_asset = guest.copy
    while True:
        frame = source.readline(guest.HEADER)
        if not frame:
            return
        # A cancel may reach the pipe immediately after a shell has completed.
        if frame.startswith(b"cancel "):
            continue
        request = json.loads(frame)
        if request.get("op") == "shutdown":
            target.write(b'{"stopped":true}\n')
            target.flush()
            return
        with tempfile.TemporaryFile(dir="/tmp") as output:
            try:
                result = operate(request, source, output)
                size = (result.get("size", 0)
                        if request.get("op") == "shell" or request.get("method") == "read" else 0)
                if size and output.tell() != size:
                    raise OSError("Incomplete workspace transfer.")
            except Exception as error:
                result, size = {"error": str(error)}, 0
            target.write(json.dumps(result, ensure_ascii=False).encode() + b"\n")
            output.seek(0)
            guest.copy(output, target, size)
            target.flush()


if __name__ == "__main__":
    main()
