#!/bin/sh
# Build the static dependency prefix consumed by build.sh with a pinned vcpkg checkout.
set -eu
platform=${1:?android, windows, linux or macos}
work=$(python3 -c 'import pathlib, sys; print(pathlib.Path(sys.argv[1]).resolve())' "${2:?dependency workspace}")
vcpkg=${VCPKG_ROOT:?set VCPKG_ROOT to vcpkg at ed403b337098c6dab8fbdf4dfdba9ec89612eb27}
mkdir -p "$work/triplets" "$work/ports"
case "$platform" in
    android)
        export ANDROID_NDK_HOME=${ANDROID_NDK_ROOT:?set the Linux-host Android NDK path}
        base=triplets/arm64-android.cmake; target=arm64-minirp-android ;;
    windows)
        base=triplets/community/x64-mingw-static.cmake; target=x64-minirp-mingw
        # Older MinGW SDKs expose SetThreadInformation without the power-throttling constants.
        mkdir -p "$work/ports/ggml"
        cp -R "$vcpkg/ports/ggml/." "$work/ports/ggml/"
        python3 - "$work/ports/ggml/portfile.cmake" <<'PY'
import sys
from pathlib import Path
p = Path(sys.argv[1])
s = p.read_text()
marker = "vcpkg_cmake_configure("
assert s.count(marker) == 1
p.write_text(s.replace(marker, '''vcpkg_replace_string("${SOURCE_PATH}/src/ggml-cpu/ggml-cpu.c"
    "#if _WIN32_WINNT >= 0x0602\n        THREAD_POWER_THROTTLING_STATE"
    "#if _WIN32_WINNT >= 0x0602 && defined(THREAD_POWER_THROTTLING_CURRENT_VERSION)\n        THREAD_POWER_THROTTLING_STATE")
''' + marker))
PY
        mkdir -p "$work/ports/tesseract"
        cp -R "$vcpkg/ports/tesseract/." "$work/ports/tesseract/"
        sed -i '/^vcpkg_check_features/i vcpkg_replace_string("${SOURCE_PATH}/CMakeLists.txt" "set(LIB_Ws2_32 Ws2_32)" "set(LIB_Ws2_32 ws2_32)")\n' "$work/ports/tesseract/portfile.cmake"
        mkdir -p "$work/ports/rubberband"
        cp -R "$vcpkg/ports/rubberband/." "$work/ports/rubberband/"
        # Rubber Band provides its own FFT. It avoids mixing SLEEF's SJLJ
        # exception ABI with the x86-64 MinGW SEH runtime in a static binary.
        python3 - "$work/ports/rubberband" <<'PY'
import json
import sys
from pathlib import Path
port = Path(sys.argv[1])
manifest = port / "vcpkg.json"
data = json.loads(manifest.read_text())
data["dependencies"] = [d for d in data["dependencies"] if not isinstance(d, dict) or d["name"] not in {"fftw3", "sleef"}]
manifest.write_text(json.dumps(data, indent=2) + "\n")
recipe = port / "portfile.cmake"
recipe.write_text(recipe.read_text().replace("-Dfft=${FFT_LIB}", "-Dfft=builtin"))
PY
        ;;
    linux)
        case "$(uname -m)" in
            x86_64) arch=x64 ;;
            aarch64|arm64) arch=arm64 ;;
            *) echo "Unsupported Linux architecture" >&2; exit 2 ;;
        esac
        base=triplets/$arch-linux.cmake; target=$arch-minirp-linux ;;
    macos)
        test "$(uname -s):$(uname -m)" = Darwin:arm64 || { echo "Use an Apple Silicon macOS build host." >&2; exit 2; }
        base=triplets/arm64-osx.cmake; target=arm64-minirp-osx
        case "${MINIRP_FFMPEG_CMAKE_GENERATOR:-}" in
            '') ;;
            'Unix Makefiles') target=arm64-minirp-osx-make ;;
            *) echo 'For macOS, use the default CMake generator or Unix Makefiles.' >&2; exit 2 ;;
        esac ;;
    *) exit 2 ;;
esac
cp "$vcpkg/$base" "$work/triplets/$target.cmake"
echo "set(VCPKG_BUILD_TYPE release)" >> "$work/triplets/$target.cmake"
if [ "$platform" = macos ]; then
    echo 'set(VCPKG_OSX_DEPLOYMENT_TARGET "15.0")' >> "$work/triplets/$target.cmake"
    if [ "$target" = arm64-minirp-osx-make ]; then
        echo 'set(VCPKG_CMAKE_GENERATOR "Unix Makefiles")' >> "$work/triplets/$target.cmake"
    fi
    scripts=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
    python3 "$scripts/prepare-macos-ports.py" "$vcpkg" "$work/ports"
fi
if [ "$platform" = linux ]; then
    scripts=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
    python3 "$scripts/prepare-macos-ports.py" "$vcpkg" "$work/ports" linux
fi
if [ "$platform" = android ]; then
    sed -i 's/set(VCPKG_CMAKE_SYSTEM_VERSION 28)/set(VCPKG_CMAKE_SYSTEM_VERSION 26)/' "$work/triplets/$target.cmake"
fi
"$vcpkg/vcpkg" install --classic --allow-unsupported --triplet="$target" \
    --overlay-triplets="$work/triplets" --overlay-ports="$work/ports" --x-install-root="$work/installed" \
    --x-buildtrees-root="$work/buildtrees" --x-packages-root="$work/packages" \
    libwebp zlib freetype harfbuzz libass libqrencode quirc rubberband 'tesseract[core]' whisper-cpp
if [ "$platform" = windows ]; then
    # Leptonica's CMake build names the static MinGW archive like a DLL, while
    # its pkg-config metadata uses the unversioned Unix library name.
    lib="$work/installed/$target/lib"
    # HarfBuzz records the shared GCC unwinder even in a static MinGW triplet.
    sed -i 's/-lgcc_s\b/-lgcc_eh -lgcc/g' "$lib/pkgconfig/harfbuzz.pc"
    for archive in "$lib"/libleptonica-*.dll; do
        if [ -f "$archive" ]; then
            x86_64-w64-mingw32-ar t "$archive" >/dev/null
            ln -sf "$(basename "$archive")" "$lib/libleptonica.a"
        fi
    done
    for archive in "$lib"/ggml*.a; do
        if [ -f "$archive" ]; then
            ln -sf "$(basename "$archive")" "$lib/lib$(basename "$archive")"
        fi
    done
fi
echo "MINIRP_FFMPEG_DEPS=$work/installed/$target"
