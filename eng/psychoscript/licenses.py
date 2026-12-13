"""Merge the runtime dependencies from esbuild's input graph into the About catalog."""
import hashlib
import json
from pathlib import Path
import sys
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED

root = Path(__file__).resolve().parent
catalog = root.parents[1] / "src/MiniRP.Core/BasePlugin/licenses.zip"
with ZipFile(catalog) as archive:
    files = {key: archive.read(key) for key in archive.namelist()}
index = json.loads(files.pop("index.json"))
for name in sys.argv[1:]:
    package = root / "node_modules" / name
    version = json.loads((package / "package.json").read_text(encoding="utf-8"))["version"]
    license_text = next(package.glob("LICENSE*")).read_bytes()
    digest = hashlib.sha256(license_text).hexdigest()
    files[digest] = license_text
    label = "PsychoScript" if name == "psychoscript" else name
    index[f"{label} {version}"] = digest

assert all(hashlib.sha256(files[key]).hexdigest() == key for key in index.values())
files["index.json"] = json.dumps(index, ensure_ascii=False, sort_keys=True, separators=(",", ":")).encode()
temp = catalog.with_suffix(".zip.tmp")
with ZipFile(temp, "w") as archive:
    for key in sorted(files):
        entry = ZipInfo(key)
        entry.create_system = 3
        archive.writestr(entry, files[key], compress_type=ZIP_DEFLATED, compresslevel=9)
temp.replace(catalog)
