# MiniRP ARM64 QEMU corresponding source

QEMU 11.1.4 runs the shared AArch64 Alpine 3.25 guest with ARM virt, GICv3,
cortex-a72, TCG, VirtIO MMIO block, 9p and network devices, and direct kernel and
initrd boot. The Windows and Linux host binaries remain x64; the
macOS host binary is ARM64.

Check SHA256SUMS before using the sources. Verify the upstream QEMU detached
signature, unpack separate source trees per platform, and use fresh out-of-tree
build directories. Set QEMU_SOURCE, BUILD_DIR and OUTPUT to those directories.

## Windows x64

Use a MinGW-w64 x64 compiler, Ninja, Python 3, pkg-config, GLib and zlib. The
MSYS2 source packages and recipes are in msys2/. Put the verified QEMU-pinned
DTC and libslirp archives in subprojects/dtc and subprojects/slirp in the
extracted QEMU tree. The Windows recipe applies the pinned QCW patches and
MiniRP's Windows VirtFS fixes (source under eng/container/qcw-windows-9p).

    export PKG_CONFIG=pkg-config
    export PKG_CONFIG_SYSROOT_DIR="$MINGW_SYSROOT"
    export PKG_CONFIG_LIBDIR="$MINGW_SYSROOT/mingw64/lib/pkgconfig"
    sh eng/container/build-qemu.sh windows "$QEMU_SOURCE" "$BUILD_DIR"

On Windows use eng/container/prepare-windows.ps1 with the cross-built
windows directory, the matching MinGW bin directory and a fresh output
directory. It recursively collects dependent DLLs.

## Linux x64 and macOS ARM64

Use Python 3, Ninja, pkg-config, GLib, libslirp, libattr (Linux), Pixman and zlib development
libraries. The QEMU-pinned DTC source goes in subprojects/dtc. On a Linux x64
host or on Apple Silicon (with Xcode Command Line Tools), respectively:

    sh eng/container/build-qemu.sh linux "$QEMU_SOURCE" "$BUILD_DIR"
    sh eng/container/build-qemu.sh macos "$QEMU_SOURCE" "$BUILD_DIR"

For the explicit Darwin ARM64 compatibility variant only, set
MINIRP_QEMU_MACOS_COMPAT=1. This uses the included direct coroutine stack bootstrap and normal POSIX signal delivery patches for the minimal headless AArch64 TCG emulator. The compatibility build runs its coroutine and genuine signal tests. Where macOS libraries are bundled, the corresponding source and
recipes used to produce them are in macos/. In a system-library Linux build,
install the matching host runtime dependencies from the distribution.

For macOS redistribution, run `python3 eng/container/prepare-macos.py <QEMU>
<new-runtime-directory> --licenses <actual-library-license-directory>`. This
collects the resolved non-system dylibs in a flat signed runtime suitable for
the MiniRP application bundle. Use `--launcher <signed-minirp-exec>` only when
explicitly building the compatible variant. The tool runs the QMP smoke before
publishing the local runtime directory.

Run the ARM virt, TCG, QMP, disk and restricted-network check on each desktop
target with the actual assembled runtime executable:

    node eng/container/verify-macos.mjs "$QEMU"

The shared Linux guest is distributed with its separate corresponding-source
archive. Refer to the matching MiniRP release's container and macOS guides for
the host runtime layout and application packaging.
