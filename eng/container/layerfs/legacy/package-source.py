#!/usr/bin/env python3
"""Create the corresponding source bundle for the read-only legacy migrator."""
import argparse
import hashlib
from pathlib import Path
import zipfile

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path, help="Official e2fsprogs 1.47.4 tar.gz")
    parser.add_argument("output", type=Path)
    args = parser.parse_args()
    expected = "9f82eaa7002673291629077b80ee005cadfcd49854907a22007fed70b0ef596e"
    with args.source.open("rb") as data:
        if hashlib.file_digest(data, "sha256").hexdigest() != expected:
            raise ValueError("Legacy source checksum mismatch")
    scripts = Path(__file__).resolve().parent
    files = {"upstream/e2fsprogs-1.47.4.tar.gz": args.source,
             **{f"eng/container/layerfs/legacy/{name}": scripts / name
                for name in ("prepare.py", "convert.c", "build.sh", "verify.py", "package-source.py")}}
    with zipfile.ZipFile(args.output, "x", compression=zipfile.ZIP_DEFLATED) as archive:
        checksums = []
        for name, path in sorted(files.items()):
            data = path.read_bytes()
            archive.writestr(name, data)
            checksums.append(f"{hashlib.sha256(data).hexdigest()}  {name}\n")
        archive.writestr("SHA256SUMS", "".join(checksums))
    with args.output.open("rb") as data:
        checksum = hashlib.file_digest(data, "sha256").hexdigest()
    args.output.with_suffix(".zip.sha256").write_text(f"{checksum}  {args.output.name}\n", encoding="ascii")

if __name__ == "__main__":
    main()
