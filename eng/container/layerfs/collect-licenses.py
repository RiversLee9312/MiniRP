#!/usr/bin/env python3
"""Collect license texts for the actual four-target LayerFS normal dependency closure."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import zipfile


def collect(metadata, trees, rust_docs, objc_license):
    # Cargo metadata provides exact package versions, manifests and repositories;
    # target trees exclude development and unrelated workspace-only dependencies.
    packages = json.loads(metadata.read_text(encoding="utf-8"))
    selected = set()
    for path in trees:
        for line in path.read_text(encoding="utf-8").splitlines():
            match = re.match(r"(\S+) v(\S+)", line)
            if match:
                selected.add(match.groups())
    root = Path(packages["workspace_root"])
    entries = {"LayerFS 2.0.0": (root / "LICENSE").read_bytes()}
    inventory = []
    for package in packages["packages"]:
        identity = package["name"], package["version"]
        if identity not in selected and package["name"] != "openssl-src":
            continue
        if package["name"].startswith("layerfs-") or package["name"] == "minirp-layerfs":
            continue
        source = Path(package["manifest_path"]).parent
        files = sorted(path for path in source.iterdir()
                       if path.is_file() and re.match(r"(?i)(license|licence|copying|copyright|notice)", path.name))
        if package["name"] == "openssl-src":
            files.append(source / "openssl" / "LICENSE.txt")
        if package["name"] == "zstd-sys":
            files.extend((source / "zstd" / "LICENSE", source / "zstd" / "COPYING"))
        if files:
            notice = b"\n\n".join(path.read_bytes() for path in files)
        elif package["name"].startswith("objc2-"):
            # These pinned utility crates omit the common repository notice in
            # their crate archives. Use the separately verified upstream notice.
            if hashlib.sha256(objc_license.read_bytes()).hexdigest() != "7f976f7e9cb2d87df7230606feb932c3f21ac0e664045a775b600046ff850c54":
                raise ValueError("Unexpected objc2 upstream license")
            notice = (objc_license.read_bytes() +
                      b"\n\nApache-2.0 (one upstream offered license):\n" +
                      (rust_docs / "licenses" / "Apache-2.0.txt").read_bytes())
        else:
            raise ValueError(f"Missing license text for {identity}")
        if package["name"] == "libsqlite3-sys":
            sqlite = source / "sqlite3" / "sqlite3.c"
            if sqlite.exists():
                notice += (b"\n\nSQLite upstream public-domain notice:\n" +
                           sqlite.read_bytes()[:1600].split(b"** This file is an amalgamation")[0])
        label = f"LayerFS / {identity[0]} {identity[1]}"
        entries[label] = notice
        inventory.append((*identity, package.get("license") or "See upstream license",
                          package.get("repository") or "https://crates.io/crates/" + identity[0],
                          hashlib.sha256(notice).hexdigest()))
    entries["LayerFS / Rust standard library 1.101.0-nightly"] = (
        (rust_docs / "COPYRIGHT-library.html").read_bytes() + b"\n\n" +
        b"\n\n".join(path.read_bytes() for path in sorted((rust_docs / "licenses").glob("*.txt"))))
    return entries, inventory


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--metadata", type=Path, required=True)
    parser.add_argument("--target-tree", type=Path, required=True, action="append")
    parser.add_argument("--rust-docs", type=Path, required=True)
    parser.add_argument("--objc2-license", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    entries, inventory = collect(args.metadata, args.target_tree, args.rust_docs, args.objc2_license)
    with zipfile.ZipFile(args.output, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for label, body in entries.items():
            archive.writestr(label.replace("/", "-") + ".txt", body)
        archive.writestr("dependencies.tsv", "name\tversion\tlicense\trepository\tlicense_sha256\n" +
                         "\n".join("\t".join(row) for row in sorted(inventory)) + "\n")


if __name__ == "__main__":
    main()
