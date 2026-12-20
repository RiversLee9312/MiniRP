#!/usr/bin/env python3
"""Collect the target libraries' upstream source archives and distribution notices."""
import hashlib
import os
import re
import shutil
import sys
from pathlib import Path


def collect(prefix, registry, downloads, output):
    output.mkdir(parents=True, exist_ok=True)
    overlays = None
    if prefix.name in ("arm64-minirp-osx", "arm64-minirp-osx-make", "x64-minirp-linux", "arm64-minirp-linux"):
        triplet = prefix.parent.parent / "triplets" / (prefix.name + ".cmake")
        shutil.copyfile(triplet, output / "triplet.cmake")
        overlays = triplet.parent.parent / "ports"
        meson_overlay = overlays / "vcpkg-tool-meson"
        if meson_overlay.is_dir():
            shutil.copytree(meson_overlay, output / "build-tools" / "vcpkg-tool-meson", dirs_exist_ok=True)
    archives = {}
    for path in downloads.iterdir():
        if path.is_file() and path.name.endswith((".zip", ".gz", ".bz2", ".xz", ".tgz", ".zst")):
            hasher = hashlib.sha512()
            with path.open("rb") as source:
                while chunk := source.read(1024 * 1024):
                    hasher.update(chunk)
            archives[hasher.hexdigest()] = path

    notices = []
    for package in sorted((prefix / "share").iterdir()):
        notice = package / "copyright"
        if not notice.is_file():
            continue
        port = registry / "ports" / package.name
        if overlays is not None and (overlays / package.name).is_dir():
            port = overlays / package.name
        if not port.is_dir():
            continue
        shutil.copytree(port, output / "ports" / package.name, dirs_exist_ok=True)
        entries = sorted(package.glob("copyright*"))
        notices.append(package.name + "\n" + "\n".join(entry.read_text(errors="replace") for entry in entries if entry.is_file()))
        if not any(f.suffix in {".a", ".dll", ".lib"} for listing in (prefix.parent / "vcpkg/info").glob(
                f"{package.name}_*_{prefix.name}.list") for f in map(Path, listing.read_text().splitlines())):
            continue
        recipes = "\n".join(path.read_text(errors="replace") for path in port.rglob("*.cmake"))
        found = {archives[digest] for digest in re.findall(r"\b[0-9a-f]{128}\b", recipes) if digest in archives}
        if not found:
            raise ValueError(f"Missing corresponding upstream archive for {package.name}")
        for source in found:
            destination = output / "archives" / source.name
            if not destination.exists():
                destination.parent.mkdir(exist_ok=True)
                try:
                    os.link(source, destination)
                except OSError:
                    shutil.copyfile(source, destination)
    (output / "notices.txt").write_text("\n\n".join(notices) + "\n", encoding="utf-8")


if __name__ == "__main__":
    # Keep the logical installed path so split-storage symlinks still identify
    # the owning dependency workspace's triplets and overlay ports.
    prefix = Path(os.path.abspath(sys.argv[1]))
    collect(prefix, *(Path(arg).resolve() for arg in sys.argv[2:]))
