"""Let SquashFS compress ensurepip across wheel members, keeping the offline installer intact."""

from pathlib import Path
from zipfile import ZipFile, ZIP_STORED
import copy
import sys


def repack(wheel):
    output = wheel.with_suffix(".new")
    with ZipFile(wheel) as source, ZipFile(output, "w") as target:
        target.comment = source.comment
        for entry in source.infolist():
            target.writestr(copy.copy(entry), source.read(entry), compress_type=ZIP_STORED)
    with ZipFile(wheel) as source, ZipFile(output) as check:
        if source.namelist() != check.namelist() or any(source.read(name) != check.read(name) for name in source.namelist()):
            raise ValueError("ensurepip wheel content changed")
    output.chmod(wheel.stat().st_mode)
    output.replace(wheel)


for wheel in Path(sys.argv[1]).glob("usr/lib/python*/ensurepip/_bundled/pip-*.whl"):
    repack(wheel)
