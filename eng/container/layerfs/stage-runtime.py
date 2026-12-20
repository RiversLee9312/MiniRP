#!/usr/bin/env python3
"""Stage exactly the verified LayerFS tools and their accompanying notices."""
import argparse
import hashlib
from pathlib import Path
import shutil
import sys

def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()

def files(platform):
    suffix = ".exe" if platform == "windows" else ""
    return (
        "minirp-layerfs" + suffix, "minirp-layerfs-legacy" + suffix,
        "LayerFS-ThirdPartyLicenses.zip", "LayerFS-source.txt",
        "e2fsprogs-NOTICE.txt", "e2fsprogs-source.txt",
    )

def manifest(directory, names):
    entries = {}
    for line in (directory / "SHA256SUMS").read_text(encoding="utf-8").splitlines():
        checksum, name = line.split("  ", 1)
        if name not in names or name in entries or len(checksum) != 64:
            raise ValueError("Unexpected LayerFS runtime manifest record")
        path = directory / name
        if path.is_symlink() or not path.is_file() or not path.stat().st_size:
            raise ValueError(f"Missing LayerFS runtime member {name}")
        if digest(path) != checksum:
            raise ValueError(f"LayerFS runtime hash mismatch for {name}")
        entries[name] = checksum
    if entries.keys() != set(names):
        raise ValueError("Incomplete LayerFS runtime manifest")
    return entries

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("runtime", type=Path)
    parser.add_argument("destination", type=Path)
    parser.add_argument("platform", choices=["linux", "macos", "windows"])
    parser.add_argument("--verify-only", action="store_true")
    args = parser.parse_args()
    names = files(args.platform)
    expected = manifest(args.runtime, names)
    if args.verify_only:
        if manifest(args.destination, names) != expected:
            raise ValueError("Staged LayerFS runtime does not match its source")
        return
    args.destination.mkdir(parents=True, exist_ok=True)
    for name in names:
        target = args.destination / name
        if target.is_symlink():
            raise ValueError("Cannot write a linked LayerFS runtime member")
        shutil.copyfile(args.runtime / name, target)
        target.chmod(0o755 if name.startswith("minirp-") else 0o644)
    shutil.copyfile(args.runtime / "SHA256SUMS", args.destination / "SHA256SUMS")
    if manifest(args.destination, names) != expected:
        raise ValueError("LayerFS staging changed a verified runtime member")

if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError) as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
