"""Attach desktop ARM64 QEMU recipes to verified corresponding-source inputs.

The input ZIP contains upstream archives, platform dependency sources/recipes
and SHA256SUMS. The optional macOS input ZIP must contain the actual linked
libraries' corresponding sources, build recipes and SHA256SUMS.
"""

import argparse
import hashlib
from pathlib import Path, PurePosixPath
import tempfile
import zipfile


SCRIPTS = (
    "build-qemu.sh", "qemu-devices.mak",
    "qemu-macos-arm64-stack.patch", "qemu-macos-arm64-signals.patch", "prepare-windows.ps1",
    "prepare-macos.py",
    "verify-macos.mjs",
    "qemu-windows-9p-fixes.patch",
    "qcw-windows-9p/0001-9pfs-Add-9pfs-support-for-Windows-host.patch",
    "qcw-windows-9p/0002-win32-Add-ftruncate-function-detection.patch",
    "qcw-windows-9p/0003-win32-Windows-specific-fixes-from-the-mailing-list.patch",
    "qcw-windows-9p/README.md",
)


def checked_entries(archive):
    manifest = {}
    for line in archive.read("SHA256SUMS").decode("utf-8").splitlines():
        digest, name = line.split("  ", 1)
        if name in manifest or len(digest) != 64:
            raise ValueError("Invalid source manifest.")
        manifest[name] = digest
    names = set()
    for item in archive.infolist():
        if item.is_dir():
            continue
        mode = (item.external_attr >> 16) & 0o170000
        if mode not in (0, 0o100000):
            raise ValueError("Unsupported special source entry.")
        path = PurePosixPath(item.filename)
        if path.is_absolute() or ".." in path.parts or "\\" in item.filename or ":" in item.filename:
            raise ValueError("Unsafe source entry.")
        if item.filename in names:
            raise ValueError("Duplicate source entry.")
        names.add(item.filename)
        if item.filename == "SHA256SUMS":
            continue
        with archive.open(item) as source:
            if hashlib.file_digest(source, "sha256").hexdigest() != manifest.get(item.filename):
                raise ValueError(f"Source digest mismatch: {item.filename}")
    if names - {"SHA256SUMS"} != manifest.keys():
        raise ValueError("Incomplete source manifest.")
    return manifest


def package(source_archive, destination, macos_archive=None):
    repository = Path(__file__).resolve().parents[2]
    scripts = repository / "eng/container"
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as directory:
        temporary = Path(directory) / destination.name
        checksums = {}
        with zipfile.ZipFile(temporary, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as output:
            def add(name, data, mode=0o644):
                if name in checksums:
                    raise ValueError(f"Duplicate source output: {name}")
                info = zipfile.ZipInfo(name)
                info.create_system = 3
                info.external_attr = (0o100000 | mode) << 16
                output.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
                checksums[name] = hashlib.sha256(data).hexdigest()

            def copy_archive(path, prefix=""):
                with zipfile.ZipFile(path) as source:
                    manifest = checked_entries(source)
                    for item in source.infolist():
                        name = item.filename
                        if item.is_dir() or name == "SHA256SUMS":
                            continue
                        if not prefix and (
                            name in ("README.md", "build-android.sh", "android-complete.patch", "TARGETS",
                                     "pc-bios.SHA256SUMS", "msys2/README.md") or
                            name.startswith(("eng/", "android/", "termux-patches/", "msys2/whpx/")) or
                            (macos_archive and name.startswith("macos/"))
                        ):
                            continue
                        info = zipfile.ZipInfo(prefix + name)
                        info.create_system = 3
                        mode = (item.external_attr >> 16) & 0o777
                        info.external_attr = (0o100000 | (mode or 0o644)) << 16
                        info.compress_type = zipfile.ZIP_DEFLATED
                        output.writestr(info, source.read(item), compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)
                        checksums[info.filename] = manifest[name]

            copy_archive(source_archive)
            for name in ("qemu-11.1.4.tar.xz", "qemu-11.1.4.tar.xz.sig",
                         "dtc-b6910bec11614980a21e46fbccc35934b671bd81.tar.gz",
                         "slirp-26be815b86e8d49add8c9a8b320239b9594ff03d.tar.gz"):
                if name not in checksums:
                    raise ValueError(f"Missing corresponding input: {name}")
            if macos_archive:
                copy_archive(macos_archive, "macos/")
            if any(name.startswith("macos/") for name in checksums) and "macos/README.md" not in checksums:
                raise ValueError("Describe the actual macOS dependencies and build recipes.")
            for name in SCRIPTS:
                add("eng/container/" + name, (scripts / name).read_bytes(),
                    0o755 if name.endswith(".sh") else 0o644)
            add("eng/build-storage.py", (repository / "eng/build-storage.py").read_bytes())
            add("README.md", (scripts / "qemu-source.md").read_bytes())
            add("msys2/README.md", (scripts / "qemu-windows-dependency-source.md").read_bytes())
            add("TARGETS", ("windows\nlinux\n" + ("macos\n" if "macos/README.md" in checksums else "")).encode())
            output.writestr("SHA256SUMS", "".join(
                f"{digest}  {name}\n" for name, digest in sorted(checksums.items())))
        with zipfile.ZipFile(temporary) as check:
            checked_entries(check)
        temporary.replace(destination)
    with destination.open("rb") as data:
        digest = hashlib.file_digest(data, "sha256").hexdigest()
    destination.with_suffix(destination.suffix + ".sha256").write_text(
        f"{digest}  {destination.name}\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("sources", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--macos-source", type=Path)
    args = parser.parse_args()
    package(args.sources, args.output, args.macos_source)
