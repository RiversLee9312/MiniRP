#!/usr/bin/env python3
"""Collect the corresponding source of the pinned Android PRoot runtime."""
import argparse
import base64
import hashlib
import json
from pathlib import Path
import subprocess
import tarfile
from urllib.request import Request, urlopen
import zipfile


HERE = Path(__file__).resolve().parent
DEPS = {
    "talloc-2.6.0.tar.gz": (
        "https://www.samba.org/ftp/talloc/talloc-2.6.0.tar.gz",
        "26e4cfaaf37ef924b453079fcc08ef5deb612caf6579b11fe29ebedd6f60d93d",
    ),
    "libandroid-shmem-0.7.tar.gz": (
        "https://github.com/termux/libandroid-shmem/archive/refs/tags/v0.7.tar.gz",
        "1e5ff8459bc0a8c229dd8a94b27d119987e09ef3414331c2b5ebfff20b98e867",
    ),
}
RECIPES = {
    "libtalloc/build.sh": "1f70369ea513a9d654b836ce742d36c455bcaf23",
    "libandroid-shmem/build.sh": "07fe946b7a06806e44055c5ba329f9f3a73be49f",
    "proot/build.sh": "f62485f40bc72d48c158488f78deeb1a0a2912b8",
    "proot/termux-chroot": "ce57067e01f6d6f53cb95ed7db789f7dabf10fe7",
}


def download(url):
    with urlopen(Request(url, headers={"User-Agent": "MiniRP source build"}), timeout=90) as response:
        return response.read()


def checked_file(path, url, sha):
    data = path.read_bytes() if path.exists() else download(url)
    if hashlib.sha256(data).hexdigest() != sha:
        raise ValueError(f"Source checksum mismatch: {path.name}")
    path.write_bytes(data)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--licenses", type=Path)
    args = parser.parse_args()
    cache = args.cache.resolve()
    cache.mkdir(parents=True, exist_ok=True)
    subprocess.run(["python3", str(HERE / "../probes/android-proot/fetch-upstream.py"),
                    "--cache", str(cache)], check=True)
    for name, (url, sha) in DEPS.items():
        checked_file(cache / name, url, sha)
    for name, blob in RECIPES.items():
        path = cache / "recipes" / name
        path.parent.mkdir(parents=True, exist_ok=True)
        if path.exists():
            data = path.read_bytes()
        else:
            obj = json.loads(download("https://api.github.com/repos/termux/termux-packages/git/blobs/" + blob))
            data = base64.b64decode(obj["content"])
        if hashlib.sha1(f"blob {len(data)}\0".encode() + data).hexdigest() != blob:
            raise ValueError(f"Recipe checksum mismatch: {name}")
        path.write_bytes(data)

    with zipfile.ZipFile(args.output, "x", compression=zipfile.ZIP_DEFLATED) as archive:
        for name in ["proot-v5.1.107.105.zip", *DEPS]:
            archive.write(cache / name, "upstream/" + name)
        for name in RECIPES:
            archive.write(cache / "recipes" / name, "upstream/termux-packages/" + name)
        for name in ["build-android.sh", "proot-exitkill.patch", "proot-real-metadata.patch",
                     "proot-persistent-control.patch", "proot-signal-scope.patch", "proot-link-scope.patch", "proot-control.h", "proot-tracee-guard.h",
                     "supervisor.c", "supervisor-control.h", "sandbox.h", "sandbox.c",
                     "collect-source.py", "worker.py", "README.md"]:
            archive.write(HERE / name, "minirp/eng/container/proot/" + name)
        archive.write(HERE / "../guest.py", "minirp/eng/container/guest.py")
        archive.write(HERE / "../probes/android-proot/fetch-upstream.py",
                      "minirp/eng/container/probes/android-proot/fetch-upstream.py")
    if args.licenses:
        args.licenses.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(cache / "proot-v5.1.107.105.zip") as archive:
            (args.licenses / "proot-license.txt").write_bytes(archive.read("proot-5.1.107.105/COPYING"))
        for filename, member, license_name in [
            ("talloc-2.6.0.tar.gz", "talloc-2.6.0/LICENSE", "proot-talloc-license.txt"),
            ("libandroid-shmem-0.7.tar.gz", "libandroid-shmem-0.7/LICENSE", "proot-android-shmem-license.txt"),
        ]:
            with tarfile.open(cache / filename) as archive:
                (args.licenses / license_name).write_bytes(archive.extractfile(member).read())
        digest = hashlib.sha256(args.output.read_bytes()).hexdigest()
        (args.licenses / "proot-source.sha256.txt").write_text(f"{digest}  proot-source-android.zip\n", encoding="ascii")


if __name__ == "__main__":
    main()
