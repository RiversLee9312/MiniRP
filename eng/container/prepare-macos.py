"""Prepare a signed, movable ARM64 QEMU runtime for the MiniRP macOS bundle."""

import argparse
import hashlib
from pathlib import Path
import re
import shutil
import subprocess
import tempfile


def prepare(executable, destination, licenses, dependency_dirs, node, launcher):
    executable = executable.resolve(strict=True)
    destination = destination.resolve()
    if executable.name != "qemu-system-aarch64" or destination.exists():
        raise ValueError("Choose qemu-system-aarch64 and an unused output directory.")
    if not licenses.is_dir():
        raise ValueError("Provide the licenses for the actual linked libraries.")
    if launcher:
        launcher = launcher.resolve(strict=True)

    def run(program, *args):
        tool = shutil.which(str(program))
        if not tool:
            raise ValueError(f"Missing required tool: {program}")
        command = [tool, *(str(arg) for arg in args)]
        if launcher:
            command.insert(0, str(launcher))
        try:
            return subprocess.run(command, check=True, capture_output=True,
                                  text=True, timeout=90).stdout
        except subprocess.CalledProcessError as error:
            raise RuntimeError(f"{Path(tool).name} failed: {error.stderr.strip()}") from error

    def signature(path):
        run("lipo", "-verify_arch", "arm64", path)
        run("codesign", "--verify", "--strict", path)

    def load_commands(path):
        libraries = []
        for line in run("otool", "-L", path).splitlines()[1:]:
            name, separator, _ = line.strip().partition(" (compatibility version ")
            if separator:
                libraries.append(name)
        if path.suffix == ".dylib":
            install_id = run("otool", "-D", path).splitlines()[1:]
            if len(install_id) != 1 or not libraries or libraries.pop(0) != install_id[0].strip():
                raise ValueError(f"Invalid install name: {path.name}")
        rpaths = re.findall(r"\bpath (.+?) \(offset \d+\)",
                            run("otool", "-l", path))
        return libraries, rpaths

    def expand(value, owner):
        for prefix, directory in (("@loader_path/", owner.parent),
                                  ("@executable_path/", executable.parent)):
            if value.startswith(prefix):
                return directory / value[len(prefix):]
        return Path(value) if value.startswith("/") else None

    def resolve(name, owner, rpaths):
        if name.startswith(("/System/Library/", "/usr/lib/")):
            return None
        if name.startswith("@rpath/"):
            suffix = name[len("@rpath/"):]
            locations = [expand(value, owner) for value in rpaths]
            locations.extend(expand(value, executable) for value in executable_rpaths)
            candidates = [root / suffix for root in locations if root is not None]
        else:
            direct = expand(name, owner)
            candidates = [direct] if direct else []
        if not any(path.is_file() for path in candidates):
            candidates += [directory / Path(name).name for directory in dependency_dirs]
        paths = {path.resolve(strict=True) for path in candidates if path.is_file()}
        if len(paths) != 1:
            raise ValueError(f"Missing or ambiguous QEMU dependency: {Path(name).name}")
        path = paths.pop()
        if path.suffix != ".dylib":
            raise ValueError(f"Expected a standalone dylib: {path.name}")
        return path

    _, executable_rpaths = load_commands(executable)
    libraries = {}
    names = {}
    pending = [executable]
    while pending:
        owner = pending.pop()
        if owner in libraries:
            continue
        if owner.name in names:
            raise ValueError(f"Duplicate native library name: {owner.name}")
        names[owner.name] = owner
        signature(owner)
        dependencies, rpaths = load_commands(owner)
        resolved = {}
        for dependency in dependencies:
            target = resolve(dependency, owner, rpaths)
            if target:
                resolved[dependency] = target.name
                pending.append(target)
        libraries[owner] = (resolved, rpaths)

    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as directory:
        stage = Path(directory) / "runtime"
        stage.mkdir()
        for source, (dependencies, rpaths) in libraries.items():
            target = stage / source.name
            shutil.copy2(source, target)
            changes = []
            for old, name in dependencies.items():
                new = "@loader_path/" + name
                if old != new:
                    changes.extend(("-change", old, new))
            for rpath in dict.fromkeys(rpaths):
                changes.extend(("-delete_rpath", rpath))
            if source.suffix == ".dylib":
                changes.extend(("-id", "@loader_path/" + target.name))
            if changes:
                run("install_name_tool", *changes, target)
                run("codesign", "--force", "--sign", "-", target)
            signature(target)

        for target in (stage / name for name in names):
            dependencies, rpaths = load_commands(target)
            if rpaths:
                raise ValueError(f"Unexpected RPATH: {target.name}")
            for dependency in dependencies:
                if dependency.startswith(("/System/Library/", "/usr/lib/")):
                    continue
                if (not dependency.startswith("@loader_path/") or
                        dependency[len("@loader_path/"):] not in names):
                    raise ValueError(f"Unresolved bundle load path: {target.name}")

        for name in ("COPYING", "COPYING.LIB"):
            shutil.copyfile(executable.parent / name, stage / name)
        for path in sorted(licenses.rglob("*")):
            if path.is_symlink() or not (path.is_file() or path.is_dir()):
                raise ValueError("Provide ordinary license files and directories.")
            if path.is_file():
                target = stage / "licenses" / path.relative_to(licenses)
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(path, target)
        if not (stage / "licenses").is_dir():
            raise ValueError("The dependency license directory is empty.")

        check = Path(__file__).with_name("verify-macos.mjs")
        args = [check, stage / executable.name]
        if launcher:
            args.append(launcher)
        print(run(node, *args).strip())
        entries = []
        for file in sorted(stage.rglob("*")):
            if file.is_file():
                digest = hashlib.sha256(file.read_bytes()).hexdigest()
                entries.append(f"{digest}  {file.relative_to(stage).as_posix()}\n")
        (stage / "SHA256SUMS").write_text("".join(entries), encoding="utf-8")
        stage.rename(destination)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("executable", type=Path)
    parser.add_argument("destination", type=Path)
    parser.add_argument("--licenses", type=Path, required=True)
    parser.add_argument("--dependency-directory", type=Path, action="append", default=[])
    parser.add_argument("--node", default="node")
    parser.add_argument("--launcher", type=Path, help="Explicit macOS compatibility exec launcher.")
    args = parser.parse_args()
    prepare(args.executable, args.destination, args.licenses, args.dependency_directory,
            args.node, args.launcher)
