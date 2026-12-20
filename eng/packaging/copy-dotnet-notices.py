"""Copy distribution notices for the actual desktop .NET and NativeAOT packs."""

import json
from pathlib import Path
import shutil
import sys

deps, core_lock, nuget, output = map(Path, sys.argv[1:5])
runtime = sys.argv[5]
packages = []
for library in json.loads(deps.read_text(encoding="utf-8"))["libraries"]:
    name, version = library.split("/", 1)
    name = name.removeprefix("runtimepack.")
    if not (name.startswith(("Microsoft.NETCore.App.Runtime.", "Microsoft.AspNetCore.App.Runtime.", "Microsoft.ClearScript."))):
        continue
    packages.append((name, version))

# The standalone NativeAOT library has its own runtime dependencies, which are
# absent from the managed host's deps.json. Use the core's locked ILC version.
native_version = json.loads(core_lock.read_text(encoding="utf-8-sig"))["dependencies"]["net10.0"]["Microsoft.DotNet.ILCompiler"]["resolved"]
packages.extend((name, native_version) for name in (
    f"Microsoft.NETCore.App.Runtime.NativeAOT.{runtime}", f"runtime.{runtime}.Microsoft.DotNet.ILCompiler"))

for name, version in packages:
    package = nuget / name.lower() / version
    for file in package.iterdir():
        if file.is_file() and file.name.lower() in ("license.txt", "third-party-notices.txt"):
            dest = output / name
            dest.mkdir(parents=True, exist_ok=True)
            shutil.copy2(file, dest / file.name)
    if (package / "licenses").is_dir():
        shutil.copytree(package / "licenses", output / name / "licenses", dirs_exist_ok=True)
