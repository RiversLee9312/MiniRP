#!/usr/bin/env python3
"""Stage the verified Android LayerFS executables and migration notices."""
import argparse
import hashlib
from pathlib import Path
import shutil
import tempfile


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def verify_manifest(directory):
    entries = {}
    for line in (directory / "SHA256SUMS").read_text(encoding="ascii").splitlines():
        checksum, name = line.split(maxsplit=1)
        target = directory / name
        if (len(checksum) != 64 or name in entries or target.is_symlink() or
                target.resolve().parent != directory.resolve() or digest(target) != checksum):
            raise ValueError("Invalid input manifest or checksum.")
        entries[name] = target
    return entries


def stage(bridge, legacy, output):
    bridge_files = verify_manifest(bridge)
    legacy_files = verify_manifest(legacy)
    if output.exists():
        raise ValueError("Choose an unused LayerFS staging directory.")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as temporary:
        root = Path(temporary) / "runtime"
        native = root / "jniLibs" / "arm64-v8a"
        licenses = root / "assets" / "licenses"
        native.mkdir(parents=True)
        licenses.mkdir(parents=True)
        for entries, name in ((bridge_files, "libminirp_layerfs.so"),
                              (legacy_files, "libminirp_layerfs_legacy.so")):
            source = entries[name]
            with source.open("rb") as stream:
                header = stream.read(20)
            if header[:6] != b"\x7fELF\x02\x01" or header[18:20] != b"\xb7\x00":
                raise ValueError("Expected an AArch64 ELF64 native executable.")
            shutil.copyfile(source, native / name)
            (native / name).chmod(0o755)
            for filename, path in entries.items():
                if filename.endswith(".txt") or filename == "LayerFS-ThirdPartyLicenses.zip":
                    target = licenses / filename
                    if target.exists():
                        raise ValueError("Duplicate LayerFS license filename.")
                    shutil.copyfile(path, target)
        if not any(licenses.iterdir()):
            raise ValueError("Missing LayerFS and migration licenses.")
        (root / "SHA256SUMS").write_text("".join(
            f"{digest(path)}  {path.relative_to(root).as_posix()}\n"
            for path in sorted(root.rglob("*")) if path.is_file()), encoding="ascii")
        (root / "ARM64_LAYERFS").write_text("MINIRP_ANDROID_LAYERFS_RUNTIME\n", encoding="ascii")
        root.rename(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bridge", type=Path)
    parser.add_argument("legacy", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    stage(args.bridge, args.legacy, args.output)
