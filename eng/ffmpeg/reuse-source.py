#!/usr/bin/env python3
"""Recover verified upstream inputs from a MiniRP FFmpeg corresponding-source ZIP."""

import argparse
import hashlib
from pathlib import Path, PurePosixPath
import shutil
import zipfile


def extract(archive, output):
    ffmpeg = "ffmpeg-8.1.4"
    x264 = "x264-31e19f92f00c7003fa115047ce50978bc98c3a0d"
    with zipfile.ZipFile(archive) as source:
        sums = {}
        for line in source.read("SHA256SUMS").decode("utf-8").splitlines():
            digest, name = line.split("  ", 1)
            sums[name] = digest
        selected = {}
        for item in source.infolist():
            path = PurePosixPath(item.filename)
            if item.is_dir() or len(path.parts) < 3:
                continue
            target, *parts = path.parts
            if path.is_absolute() or ".." in parts or "\\" in item.filename or ":" in item.filename:
                raise ValueError(f"Unsafe source member: {item.filename}")
            if target == "common" and parts[0] in (ffmpeg, x264):
                destination = output.joinpath(*parts)
            elif target in ("common", "android", "linux", "windows", "macos") and parts[:2] == ["filters", "archives"] and len(parts) == 3:
                destination = output / "downloads" / parts[2]
            else:
                continue
            digest = sums.get(item.filename)
            if digest is None or (destination in selected and selected[destination] != digest):
                raise ValueError(f"Missing or conflicting source checksum: {item.filename}")
            if destination in selected:
                continue
            selected[destination] = digest
            destination.parent.mkdir(parents=True, exist_ok=True)
            with source.open(item) as stream, destination.open("xb") as file:
                shutil.copyfileobj(stream, file)
            with destination.open("rb") as stream:
                hasher = hashlib.sha256()
                while chunk := stream.read(1024 * 1024):
                    hasher.update(chunk)
                if hasher.hexdigest() != digest:
                    raise ValueError(f"Source checksum mismatch: {item.filename}")
            destination.chmod((item.external_attr >> 16) & 0o777)
        if not (output / ffmpeg / "configure").is_file() or not (output / x264 / "configure").is_file():
            raise ValueError("This archive does not contain the expected common upstream sources.")
        print(f"Verified and extracted {len(selected)} common source files and dependency archives.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=False)
    extract(args.archive, args.output)
