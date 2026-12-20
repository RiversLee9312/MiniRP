"""Collect corresponding sources from the actual Alpine ARM64 package inventory."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import csv
import hashlib
import json
from pathlib import Path, PurePosixPath
import re
import shutil
import subprocess
import tarfile
import tempfile
from urllib.parse import urlparse
import zipfile


RECIPE_BASE = "https://gitlab.alpinelinux.org/alpine/aports/-/archive/"
DISTFILES = "https://distfiles.alpinelinux.org/distfiles/v3.25/"
IMAGE_FILES = (
    "alpine-packages.tsv", "musl-source.sha512", "musl-build.txt",
    "musl-compiler-runtime-notice.txt", "guest.sha256", "9p-build.txt",
    "workspace-gate-source.sha256",
)
BUILD_FILES = (
    "build-image.sh", "build-musl.sh", "extract-arm64-kernel.py", "init",
    "guest.py", "cold-bytecode.py", "store-wheel.py", "package-image-source.py",
    "9p-nanosecond-timestamps.patch", "build-9p-module.sh", "workspace-gate.c",
)
CHECKSUM = re.compile(r"\b([0-9a-f]{128})[ \t]+([^\s\"']+)", re.I)


def digest_file(path, algorithm):
    with path.open("rb") as source:
        return hashlib.file_digest(source, algorithm).hexdigest()


def fetch(url, output):
    temporary = output.with_suffix(output.suffix + ".part")
    command = ["curl", "--fail", "--location", "--silent", "--show-error",
               "--connect-timeout", "20", "--max-time", "1800", "--retry", "2",
               "--output", str(temporary), url]
    if temporary.exists() and temporary.stat().st_size and output.name != "recipe.tar.gz":
        command[1:1] = ["--continue-at", "-"]
    result = subprocess.run(command, capture_output=True, text=True)
    if result.returncode != 0:
        raise OSError(f"Download failed: {output.name}: {result.stderr.strip()}")
    temporary.replace(output)


def inventory(image):
    for marker in ("ARM64_VIRT", "ROOM_VM", "HOST_FFMPEG", "LAYERFS_WORKSPACE"):
        if not (image / marker).is_file():
            raise ValueError("Use the final shared ARM64 Alpine image.")
    checked = set()
    for line in (image / "SHA256SUMS").read_text().splitlines():
        digest, name = line.split("  ", 1)
        if (name not in ("kernel", "initrd.img", "root.squashfs") or name in checked or
                digest_file(image / name, "sha256") != digest):
            raise ValueError(f"Image checksum mismatch: {name}")
        checked.add(name)
    if checked != {"kernel", "initrd.img", "root.squashfs"}:
        raise ValueError("Incomplete image checksum manifest.")
    scripts = Path(__file__).resolve().parent
    guest_inputs = (scripts / "init", scripts / "guest.py", image / "initrd.img", image / "root.squashfs")
    if (image / "guest.sha256").read_text().splitlines() != [digest_file(path, "sha256") for path in guest_inputs]:
        raise ValueError("Current guest sources no longer match this image.")
    if (image / "workspace-gate-source.sha256").read_text().strip() != digest_file(scripts / "workspace-gate.c", "sha256"):
        raise ValueError("Current workspace gate source no longer matches this image.")
    origins = {}
    with (image / "alpine-packages.tsv").open(encoding="utf-8") as source:
        for row in csv.DictReader(source, delimiter="\t"):
            if row["architecture"] not in ("aarch64", "noarch"):
                raise ValueError("Unexpected guest package architecture.")
            key = (row["origin"], row["version"], row["aports_commit"])
            if not all(field not in (".", "..") and re.fullmatch(r"[A-Za-z0-9_.+-]+", field)
                       for field in key):
                raise ValueError("Invalid package source identity.")
            if not re.fullmatch(r"[0-9a-f]{40}", key[2]):
                raise ValueError(f"Missing source revision: {key[0]}")
            origins.setdefault(key, set()).add(row["license"])
    return origins


def previous_index(previous):
    members = {}
    if previous:
        with zipfile.ZipFile(previous) as archive:
            for item in archive.infolist():
                if not item.is_dir():
                    members.setdefault(PurePosixPath(item.filename).name, []).append(item.filename)
    return members


def reuse_source(previous, members, name, digest, target):
    if not previous:
        return False
    for member in members.get(name, ()):
        with zipfile.ZipFile(previous) as archive, archive.open(member) as data:
            if hashlib.file_digest(data, "sha512").hexdigest() != digest:
                continue
        with zipfile.ZipFile(previous) as archive, archive.open(member) as data, target.open("wb") as output:
            shutil.copyfileobj(data, output)
        return True
    return False


def recipe_files(recipe, origin, revision):
    with tarfile.open(recipe, "r:gz") as archive:
        local = {}
        apkbuild = None
        for item in archive.getmembers():
            path = PurePosixPath(item.name)
            if path.is_absolute() or ".." in path.parts:
                raise ValueError(f"Unsafe aports recipe: {origin}")
            if not item.isfile():
                continue
            if revision not in path.parts[0] or origin not in path.parts:
                raise ValueError(f"Unexpected recipe revision: {origin}")
            with archive.extractfile(item) as data:
                if path.name == "APKBUILD":
                    if apkbuild is not None:
                        raise ValueError(f"Ambiguous APKBUILD: {origin}")
                    apkbuild = data.read().decode("utf-8")
                else:
                    local[path.name] = hashlib.file_digest(data, "sha512").hexdigest()
        if apkbuild is None:
            raise ValueError(f"Missing APKBUILD: {origin}")
        return apkbuild, local


def collect_recipe(key, cache, previous):
    origin, version, revision = key
    directory = cache / f"{origin}-{version}"
    directory.mkdir(parents=True, exist_ok=True)
    recipe = directory / "recipe.tar.gz"
    revision_path = directory / "revision.txt"
    if not recipe.is_file() and previous:
        with zipfile.ZipFile(previous) as archive:
            old = directory.name + "/revision.txt"
            if old in archive.namelist() and revision in archive.read(old).decode():
                recipe.write_bytes(archive.read(directory.name + "/recipe.tar.gz"))
                revision_path.write_bytes(archive.read(old))
    if not recipe.is_file():
        for repo in ("main", "community"):
            url = f"{RECIPE_BASE}{revision}/aports-{revision}.tar.gz?path={repo}/{origin}"
            try:
                fetch(url, recipe)
                recipe_files(recipe, origin, revision)
                revision_path.write_text(url + "\n", encoding="utf-8")
                break
            except (OSError, ValueError, tarfile.TarError):
                recipe.unlink(missing_ok=True)
        else:
            raise ValueError(f"Cannot retrieve pinned recipe: {directory.name}")
    if revision not in revision_path.read_text():
        raise ValueError(f"Recipe cache revision mismatch: {directory.name}")
    apkbuild, local = recipe_files(recipe, origin, revision)
    print("Recipe verified:", directory.name, flush=True)
    return directory, apkbuild, local


def source_entries(key, licenses, cache, previous, members, known):
    origin, version, revision = key
    directory, apkbuild, local = collect_recipe(key, cache, previous)
    checksum_pairs = CHECKSUM.findall(apkbuild)
    required = any("GPL" in license or "MPL" in license for license in licenses)
    records = []
    for digest, name in checksum_pairs:
        digest = digest.lower()
        if name in (".", "..") or PurePosixPath(name).name != name or "\\" in name:
            raise ValueError(f"Invalid source filename in {origin}.")
        if name in local:
            if local[name] != digest:
                raise ValueError(f"Local recipe source mismatch: {origin}/{name}")
            continue
        target = directory / name
        candidates = [DISTFILES + name]
        # APKBUILD can name a release URL with simple package variables.
        variables = {"pkgname": origin, "pkgver": version.rsplit("-r", 1)[0]}
        for variable, value in re.findall(r'^([a-zA-Z_]\w*)="?([^\s"\n]+)"?$', apkbuild, re.M):
            if "$" not in value:
                variables[variable] = value
        for raw in re.findall(r"https://[^\s\"']+", apkbuild):
            url = re.sub(r"\$\{(\w+)\}|\$(\w+)",
                         lambda match: variables.get(match[1] or match[2], match[0]), raw)
            if "$" not in url and (urlparse(url).path.endswith("/" + name) or
                                   name + "::" + raw in apkbuild):
                candidates.append(url)
        if not required:
            # Check that the exact unmodified source is anonymously available.
            previous_record = known.get((f"{directory.name}/{name}", digest))
            if previous_record and not previous_record["required"]:
                url = previous_record["url"]
            else:
                for url in dict.fromkeys(candidates):
                    result = subprocess.run(["curl", "--fail", "--location", "--silent",
                                             "--head", "--max-time", "30", url],
                                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                    if result.returncode == 0:
                        break
                else:
                    raise ValueError(f"Cannot verify upstream source URL: {directory.name}/{name}")
            records.append({"file": f"{directory.name}/{name}", "url": url,
                            "sha512": digest, "required": False})
            continue
        url = candidates[0]
        if not target.is_file() and not reuse_source(previous, members, name, digest, target):
            for url in dict.fromkeys(candidates):
                try:
                    fetch(url, target)
                    break
                except OSError:
                    if url != candidates[-1]:
                        target.with_suffix(target.suffix + ".part").unlink(missing_ok=True)
            else:
                raise ValueError(f"Cannot retrieve corresponding source: {directory.name}/{name}")
        if digest_file(target, "sha512") != digest:
            raise ValueError(f"Upstream source mismatch: {directory.name}/{name}")
        print("Corresponding source verified:", directory.name, name, flush=True)
        records.append({"file": f"{directory.name}/{name}", "url": url,
                        "sha512": digest, "required": True})
    return records


def package(image, cache, output, previous, jobs):
    sources = inventory(image)
    members = previous_index(previous)
    cache.mkdir(parents=True, exist_ok=True)
    prior_records = cache / "source-records.json"
    known = {(record["file"], record["sha512"]): record
             for record in json.loads(prior_records.read_text())} if prior_records.is_file() else {}
    records = []
    failures = []
    with ThreadPoolExecutor(max_workers=jobs) as workers:
        results = {key: workers.submit(source_entries, key, licenses, cache, previous, members, known)
                   for key, licenses in sources.items()}
        for key, result in results.items():
            try:
                records.extend(result.result())
            except (OSError, ValueError, tarfile.TarError) as error:
                failures.append((key[0], key[1], str(error)))
    (cache / "source-records.json").write_text(json.dumps(records, indent=2) + "\n")
    (cache / "source-failures.json").write_text(json.dumps(failures, indent=2) + "\n")
    if failures:
        raise ValueError(f"Corresponding source collection incomplete: {len(failures)} origins. See source-failures.json.")
    repository = Path(__file__).resolve().parents[2]
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as staging:
        archive_path = Path(staging) / output.name
        checksums = {}
        with zipfile.ZipFile(archive_path, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
            def add_file(name, path):
                archive.write(path, name)
                checksums[name] = digest_file(path, "sha256")

            for origin, version, revision in sorted(sources):
                directory = cache / f"{origin}-{version}"
                for name in ("recipe.tar.gz", "revision.txt"):
                    add_file(f"{directory.name}/{name}", directory / name)
            for record in records:
                if record["required"]:
                    add_file(record["file"], cache / record["file"])
            for name in IMAGE_FILES:
                add_file(name, image / name)
            add_file("image.sha256", image / "SHA256SUMS")
            add_file("upstream.json", cache / "source-records.json")
            for name in BUILD_FILES:
                add_file("eng/container/" + name, repository / "eng/container" / name)
            add_file("eng/build-storage.py", repository / "eng/build-storage.py")
            add_file("README.md", repository / "eng/container/alpine-source.md")
            archive.writestr("SHA256SUMS", "".join(f"{value}  {name}\n"
                                                    for name, value in sorted(checksums.items())))
        with zipfile.ZipFile(archive_path) as archive:
            for name, digest in checksums.items():
                with archive.open(name) as data:
                    if hashlib.file_digest(data, "sha256").hexdigest() != digest:
                        raise ValueError(f"Archive verification failed: {name}")
        archive_path.replace(output)
    output.with_suffix(output.suffix + ".sha256").write_text(
        f"{digest_file(output, 'sha256')}  {output.name}\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("image", type=Path)
    parser.add_argument("cache", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--previous", type=Path)
    parser.add_argument("--jobs", type=int, default=4)
    args = parser.parse_args()
    package(args.image, args.cache, args.output, args.previous, args.jobs)
