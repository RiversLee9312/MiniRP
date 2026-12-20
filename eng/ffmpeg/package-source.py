"""Combine verified FFmpeg build archives for one MiniRP release."""

import hashlib
import os
from pathlib import Path, PurePosixPath
import shutil
import sys
import tarfile
import tempfile
import zipfile


TARGETS = ("android", "linux", "windows")
NAME = "ffmpeg-source.zip"
README = """MiniRP FFmpeg corresponding source

Copy the contents of common/ to an empty build directory. Copy the contents
of your target directory over that tree (android/, linux/, macos/ or windows/).
An absent target directory means all files are already in common/.
On Unix, use unzip to preserve executable permissions. The resulting tree
contains the upstream FFmpeg and x264 sources, asset I/O changes, build
scripts and filter dependency ports and archives. See the matching MiniRP
release's docs/project/agent-container.md for build commands and toolchains.
For macOS, filters/triplet.cmake records the dependency triplet and filters/ports
contains the actual port recipes, including the compiler path maps. When present,
filters/build-tools/vcpkg-tool-meson records the local compatibility build's
Meson tool overlay and the revision and checksum of the original helper.
SHA256SUMS covers the shared files and each target's additional files.
"""


def unpack(archive, directory):
    entries = {}
    with tarfile.open(archive, "r|xz") as source:
        for item in source:
            path = PurePosixPath(item.name)
            if path.is_absolute() or ".." in path.parts or "\\" in item.name or ":" in item.name:
                raise ValueError(f"Unsafe source path {item.name}")
            if item.isdir():
                continue
            if not item.isfile() or path in entries:
                raise ValueError(f"Unsupported or duplicate source entry {item.name}")
            dest = directory / path
            dest.parent.mkdir(parents=True, exist_ok=True)
            with source.extractfile(item) as data, dest.open("xb") as out:
                shutil.copyfileobj(data, out)
            with dest.open("rb") as data:
                entries[path] = (hashlib.file_digest(data, "sha256").hexdigest(), item.mode & 0o777)
    for required in ("build.sh", "prepare.py", "filters/notices.txt"):
        if PurePosixPath(required) not in entries:
            raise ValueError(f"Missing {required} in {archive}")
    return entries


def package(root, include_macos=False):
    targets = (*TARGETS, "macos") if include_macos else TARGETS
    with tempfile.TemporaryDirectory() as scratch:
        staging = Path(scratch)
        inputs = {target: unpack(root / target / "ffmpeg-source.tar.xz", staging / target)
                  for target in targets}
        paths = sorted(set().union(*inputs.values()))
        archive = staging / NAME
        checksums = {}
        with zipfile.ZipFile(archive, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as output:
            output.writestr("README.txt", README)
            for path in paths:
                shared = len({files.get(path) for files in inputs.values()}) == 1
                for target, files in inputs.items():
                    if path not in files:
                        continue
                    digest, mode = files[path]
                    name = ("common" if shared else target) + "/" + path.as_posix()
                    info = zipfile.ZipInfo(name)
                    info.create_system = 3
                    info.external_attr = (0o100000 | mode) << 16
                    output.writestr(info, (staging / target / path).read_bytes(),
                                    compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
                    checksums[name] = digest
                    if shared:
                        break
            output.writestr("SHA256SUMS", "".join(f"{digest}  {path}\n" for path, digest in sorted(checksums.items())))
        with zipfile.ZipFile(archive) as check:
            if check.testzip() is not None:
                raise ValueError("ZIP integrity check failed")
            for name, digest in checksums.items():
                with check.open(name) as source:
                    if hashlib.file_digest(source, "sha256").hexdigest() != digest:
                        raise ValueError(f"Source mismatch in {name}")
        for target in targets:
            dest = root / target / NAME
            with tempfile.NamedTemporaryFile(dir=dest.parent, delete=False) as temp:
                with archive.open("rb") as data:
                    shutil.copyfileobj(data, temp)
            os.replace(temp.name, dest)
        print(f"{NAME}: {len(checksums)} files, {archive.stat().st_size} bytes")


if __name__ == "__main__":
    import argparse

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path)
    parser.add_argument("--macos", action="store_true", help="Include the macOS runtime's source archive.")
    args = parser.parse_args()
    package(args.root, args.macos)
