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
    archives = {}
    for path in downloads.iterdir():
        if path.is_file() and path.name.endswith((".zip", ".gz", ".bz2", ".xz", ".tgz", ".zst")):
            with path.open("rb") as source:
                archives[hashlib.file_digest(source, "sha512").hexdigest()] = path

    notices = []
    for package in sorted((prefix / "share").iterdir()):
        notice = package / "copyright"
        if not notice.is_file():
            continue
        port = registry / "ports" / package.name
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
    collect(*(Path(arg).resolve() for arg in sys.argv[1:]))
