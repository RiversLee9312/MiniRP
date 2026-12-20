#!/usr/bin/env python3
"""Verify the exact Termux ARM64 input packages, using an official signing key.

Run under Linux with gpg/gpgv and network access. Existing verified inputs are
reused. New upstream versions require an explicit review and updated hashes.
"""
import gzip
import hashlib
import argparse
from pathlib import Path
import subprocess
from urllib.request import urlopen

REPOSITORY = Path(__file__).resolve().parents[4]
REPO = "https://packages.termux.dev/apt/termux-main/"
KEY = "https://raw.githubusercontent.com/termux/termux-packages/master/packages/termux-keyring/termux-autobuilds.gpg"
FINGERPRINT = "CC72CF8BA7DBFA0182877D045A897D96E57CF20C"
INDEX = "dists/stable/main/binary-aarch64/Packages.gz"
INDEX_SHA = "7793db77859126f6022851b40cac693219b70dc7862cb87f72fc93903a05a5c3"
VERSIONS = {"proot": "5.1.107.105", "libtalloc": "2.6.0", "libandroid-shmem": "0.7"}
SOURCE_SHA = "d41ccba799f2998b19f13b89cf1bcc756cdd1f264f8d74f41fbf6bcf77990971"


def fetch(url, path, expected=None, size=None):
    if not path.is_file():
        with urlopen(url, timeout=45) as response:
            data = response.read()
        temporary = path.with_suffix(path.suffix + ".part")
        temporary.write_bytes(data)
        temporary.replace(path)
    data = path.read_bytes()
    if expected is not None and hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"SHA256 mismatch for {path.name}")
    if size is not None and len(data) != size:
        raise ValueError(f"Length mismatch for {path.name}")
    return data


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=REPOSITORY / "artifacts/proot-android-qa/upstream")
    root = parser.parse_args().cache.resolve()
    root.mkdir(parents=True, exist_ok=True)
    key = root / "termux-autobuilds.gpg"
    fetch(KEY, key)
    fingerprints = subprocess.check_output(["gpg", "--show-keys", "--with-colons", str(key)], text=True)
    if FINGERPRINT not in [line.split(":")[9] for line in fingerprints.splitlines() if line.startswith("fpr:")]:
        raise ValueError("Unexpected Termux autobuild signing key")
    release = root / "InRelease"
    data = fetch(REPO + "dists/stable/InRelease", release)
    subprocess.run(["gpgv", "--keyring", str(key), str(release)], check=True)
    entries = [line.split() for line in data.decode("utf-8").splitlines()]
    if not any(len(entry) == 3 and entry[0] == INDEX_SHA and entry[2] == "main/binary-aarch64/Packages.gz" for entry in entries):
        raise ValueError("Expected aarch64 package index is absent from the signed repository metadata")
    packages = gzip.decompress(fetch(REPO + INDEX, root / "Packages.gz", INDEX_SHA)).decode("utf-8")
    selected = set()
    for record in packages.split("\n\n"):
        fields = dict(line.split(": ", 1) for line in record.splitlines() if ": " in line and not line.startswith(" "))
        name = fields.get("Package")
        if name not in VERSIONS:
            continue
        if fields["Version"] != VERSIONS[name] or fields["Architecture"] != "aarch64":
            raise ValueError(f"Unexpected package input {name}")
        file = root / Path(fields["Filename"]).name
        fetch(REPO + fields["Filename"], file, fields["SHA256"], int(fields["Size"]))
        selected.add(name)
        print(file.name, fields["SHA256"])
    if selected != VERSIONS.keys():
        raise ValueError("Missing verified Termux packages")
    fetch("https://github.com/termux/proot/archive/v5.1.107.105.zip", root / "proot-v5.1.107.105.zip", SOURCE_SHA)
    print("TERMUX_SOURCE_AND_PACKAGE_INPUTS_VERIFIED")


if __name__ == "__main__":
    main()
