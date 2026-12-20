#!/bin/sh
# Build the desktop QEMU runtime from an extracted release.
set -eu
platform=${1:?windows, linux or macos}
absolute_path() { python3 -c 'import pathlib, sys; print(pathlib.Path(sys.argv[1]).resolve())' "$1"; }
source=$(absolute_path "${2:?QEMU source directory}")
build=$(absolute_path "${3:?build directory}")
scripts=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
python3 "$scripts/../build-storage.py" check \
    --space 'QEMU build directory' "$build" 4096 --space 'compiler temporary files' "${TMPDIR:-/tmp}" 1024
linker_flags='-Wl,--gc-sections'
case "$platform" in
    windows)
        executable=qemu-system-aarch64.exe
        size_cflags=''
        test "$(cat "$source/VERSION")" = 11.1.4 || { echo 'Use QEMU 11.1.4 for the Windows VirtFS backend.' >&2; exit 2; }
        # QEMU upstream does not yet provide a Windows host VirtFS backend.
        # Use the pinned QCW patches plus the MiniRP metadata and path fixes.
        final_patch="$scripts/qemu-windows-9p-fixes.patch"
        if ! (cd "$source" && patch -p1 --fuzz=0 --reverse --dry-run < "$final_patch" >/dev/null 2>&1); then
            for windows_patch in "$scripts"/qcw-windows-9p/*.patch "$final_patch"; do
                (cd "$source" && patch -p1 --fuzz=0 --forward < "$windows_patch")
            done
        fi
        set -- --cross-prefix="${CROSS_PREFIX:-x86_64-w64-mingw32-}" --enable-fdt=internal --enable-virtfs
        ;;
    linux)
        test "$(uname -s):$(uname -m)" = Linux:x86_64 || { echo "Use a Linux x64 build host." >&2; exit 2; }
        executable=qemu-system-aarch64
        size_cflags=''
        set -- --disable-kvm --enable-fdt=internal --enable-virtfs --enable-attr
        ;;
    macos)
        test "$(uname -s):$(uname -m)" = Darwin:arm64 || { echo "Use an Apple Silicon macOS build host." >&2; exit 2; }
        executable=qemu-system-aarch64
        size_cflags=''
        linker_flags='-Wl,-dead_strip'
        export MACOSX_DEPLOYMENT_TARGET=15.0
        set -- --cpu=aarch64 --disable-hvf --enable-fdt=internal --enable-virtfs
        if [ "${MINIRP_QEMU_MACOS_COMPAT:-0}" = 1 ]; then
            test "$(cat "$source/VERSION")" = 11.1.4 || { echo 'Use QEMU 11.1.4 for this compatibility build.' >&2; exit 2; }
            for compat_patch in "$scripts/qemu-macos-arm64-stack.patch" "$scripts/qemu-macos-arm64-signals.patch"; do
                if (cd "$source" && patch -p1 --forward --dry-run < "$compat_patch" >/dev/null 2>&1); then
                    (cd "$source" && patch -p1 --forward < "$compat_patch")
                elif ! (cd "$source" && patch -p1 --reverse --dry-run < "$compat_patch" >/dev/null 2>&1); then
                    echo 'Use an unmodified, verified QEMU source tree for the compatibility build.' >&2
                    exit 2
                fi
            done
            set -- "$@" --disable-kvm --disable-cocoa --with-coroutine=darwin-arm64-stack --with-pkgversion='MiniRP macOS ARM64 compatibility'
        fi
        ;;
    *) echo "Unknown QEMU host platform: $platform" >&2; exit 2 ;;
esac
mkdir -p "$build"
cp "$scripts/qemu-devices.mak" "$source/configs/devices/aarch64-softmmu/minirp.mak"
cd "$build"
"$source/configure" "$@" \
    --target-list=aarch64-softmmu --without-default-features --enable-tcg --enable-slirp \
    --without-default-devices --with-devices-aarch64=minirp \
    --disable-docs --disable-tools --disable-guest-agent --disable-debug-info --disable-install-blobs \
    --extra-cflags="${CFLAGS:-} -Os $size_cflags -ffile-prefix-map=$source=./qemu -ffile-prefix-map=$build=./build" \
    --extra-ldflags="${LDFLAGS:-} $linker_flags"
ninja -j "${JOBS:-8}" "$executable"
if [ "$platform" = macos ] && [ "${MINIRP_QEMU_MACOS_COMPAT:-0}" = 1 ]; then
    ninja -j "${JOBS:-8}" tests/unit/test-coroutine tests/unit/test-darwin-arm64-signals
    tests/unit/test-coroutine
    tests/unit/test-darwin-arm64-signals
fi

if [ "$platform" = windows ]; then
    # Match prepare-windows.ps1's distribution layout without copying a full MinGW prefix.
    stage="$build/windows"
    mkdir -p "$stage"
    strip="${CROSS_PREFIX:-x86_64-w64-mingw32-}strip"
    "$strip" -o "$stage/$executable" "$executable"
    if [ -f subprojects/slirp/libslirp-0.dll ]; then
        "$strip" -o "$stage/libslirp-0.dll" subprojects/slirp/libslirp-0.dll
    fi
    cp "$source/COPYING" "$source/COPYING.LIB" "$stage/"
elif [ "$platform" = linux ]; then
    stage="$build/linux"
    mkdir -p "$stage"
    # Meson removes build-time library RUNPATH during normal runtime installation.
    pyvenv/bin/meson install --no-rebuild --tags runtime --destdir "$build/runtime-install"
    install -m 755 "$build/runtime-install/usr/local/bin/$executable" "$stage/$executable"
    strip --strip-unneeded "$stage/$executable"
    cp "$source/COPYING" "$source/COPYING.LIB" "$stage/"
    "$stage/$executable" --version
elif [ "$platform" = macos ]; then
    # A developer runtime. Its linked host dependencies must be available on
    # the same Mac; separately verify and provide them for redistribution.
    stage="$build/macos"
    mkdir -p "$stage"
    install -m 755 "$executable" "$stage/$executable"
    cp "$source/COPYING" "$source/COPYING.LIB" "$stage/"
    codesign --force --sign - "$stage/$executable"
    lipo -verify_arch arm64 "$stage/$executable"
    "$stage/$executable" --version
fi
