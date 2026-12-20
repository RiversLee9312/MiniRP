#!/usr/bin/env python3
"""Keep pinned desktop filter libraries' source diagnostics portable."""

import hashlib
from pathlib import Path
import re
import shutil
import sys


MACOS_PORTS = {
    "fftw3": "0ac186451eeaf0c62403132fed6f41b1977b40dc2c3930018ab2d0ba923f0125",
    "ggml": "83bff199b42ccced66429d291b65c409b43432646ce7b985b99fef65f09b2e53",
    "tesseract": "3a676a0762965f229f31e7df713a61ee877830177e6763569c06b16d199ae643",
    "tiff": "1dc02de54678e64d69396cf809812a945cdcf8954146bacee6b6b9a3cf1e27c0",
    "whisper-cpp": "3799d93029149450d4da86b8990597af7fe3a20ffb92dc135e358aec35dc8ea9",
}

LINUX_PORTS = {name: digest for name, digest in MACOS_PORTS.items() if name != "fftw3"}
LINUX_PORTS["libjpeg-turbo"] = "eda2eca01a6b7d4beee68c82338ca422980880844f920d610e1365eaa49e4e60"


PREFIX_MAP = r'''# Keep source diagnostics relative to the isolated dependency build directory.
get_filename_component(minirp_build_root "${CURRENT_BUILDTREES_DIR}/../.." ABSOLUTE)
string(APPEND VCPKG_C_FLAGS " \"-ffile-prefix-map=${minirp_build_root}/=./\"")
string(APPEND VCPKG_CXX_FLAGS " \"-ffile-prefix-map=${minirp_build_root}/=./\"")'''


def prepare(registry, overlays, platform="macos"):
    ports = {"macos": MACOS_PORTS, "linux": LINUX_PORTS}[platform]
    for port, expected in ports.items():
        source = registry / "ports" / port
        original = (source / "portfile.cmake").read_bytes().replace(b"\r\n", b"\n")
        if hashlib.sha256(original).hexdigest() != expected:
            raise ValueError(f"Unexpected pinned vcpkg recipe for {port}")
        recipe = original.decode()
        marker = r"^([ \t]*)vcpkg_cmake_configure\("
        recipe, count = re.subn(marker, lambda match: "".join(
            match[1] + line + "\n" for line in PREFIX_MAP.splitlines()) + "\n" + match[0],
            recipe, flags=re.MULTILINE)
        if count != 1:
            raise ValueError(f"Expected one CMake configure call for {port}")
        target = overlays / port
        target_recipe = target / "portfile.cmake"
        if target.exists():
            if not target_recipe.is_file() or target_recipe.read_text() != recipe:
                raise ValueError(f"Conflicting desktop filter overlay for {port}")
            continue
        shutil.copytree(source, target)
        target_recipe.write_text(recipe, encoding="utf-8", newline="\n")
        (target / "MiniRP-path-map.txt").write_text(
            "Pinned vcpkg registry ed403b337098c6dab8fbdf4dfdba9ec89612eb27\n"
            f"Original portfile.cmake SHA-256 (LF normalized): {expected}\n"
            "Only C/C++ compiler path mapping changes.\n", encoding="utf-8")


if __name__ == "__main__":
    prepare(Path(sys.argv[1]), Path(sys.argv[2]), *sys.argv[3:])
