#!/bin/sh
set -eu

here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repo=$(CDPATH= cd -- "$here/../../.." && pwd)
cache=${MINIRP_PROOT_CACHE:-"$repo/artifacts/proot-android-qa/upstream"}
work=${MINIRP_PROOT_WORK:?Choose a fresh Linux build directory.}
output=${MINIRP_PROOT_RUNTIME:?Choose an unused Android runtime staging directory.}
ndk=${ANDROID_NDK_ROOT:?Set the Linux Android NDK r30 directory.}
image=${MINIRP_CONTAINER_IMAGE:?Set the verified ARM64 Alpine image directory.}
toolchain="$ndk/toolchains/llvm/prebuilt/linux-x86_64/bin"
cc="$toolchain/aarch64-linux-android26-clang"
patchelf=${MINIRP_PROOT_PATCHELF:-patchelf}
jobs=${MINIRP_BUILD_JOBS:-2}
test ! -e "$work"
test ! -e "$output"
test -f "$image/ARM64_VIRT"
test -f "$image/LAYERFS_WORKSPACE"
case "$jobs" in ''|*[!0-9]*|0) echo 'Invalid build concurrency.' >&2; exit 2;; esac

python3 "$here/../probes/android-proot/fetch-upstream.py" --cache "$cache"
(cd "$image"; sha256sum -c SHA256SUMS)

mkdir -p "$work/dependencies" "$work/source" "$output/jniLibs/arm64-v8a" "$output/assets/proot"
for package in libtalloc_2.6.0_aarch64.deb libandroid-shmem_0.7_aarch64.deb; do
    dpkg-deb -x "$cache/$package" "$work/dependencies"
done
prefix="$work/dependencies/data/data/com.termux/files/usr"
native="$output/jniLibs/arm64-v8a"
unzip -q "$cache/proot-v5.1.107.105.zip" -d "$work/source"
source="$work/source/proot-5.1.107.105"
(cd "$source"; patch -p1 --fuzz=0 < "$here/proot-exitkill.patch")
(cd "$source"; patch -p1 --fuzz=0 < "$here/proot-real-metadata.patch")
(cd "$source"; patch -p1 --fuzz=0 < "$here/proot-persistent-control.patch")
(cd "$source"; patch -p1 --fuzz=0 < "$here/proot-signal-scope.patch")
(cd "$source"; patch -p1 --fuzz=0 < "$here/proot-link-scope.patch")
cp "$here/proot-control.h" "$source/src/tracee/minirp_control.h"
cp "$here/proot-tracee-guard.h" "$source/src/tracee/minirp_tracee_guard.h"

# The signed repository supplies matching Bionic ARM64 headers and libraries.
# Relocate copied library metadata to Android's APK native library directory.
cp "$prefix/lib/libtalloc.so.2.6.0" "$native/libtalloc.so"
cp "$prefix/lib/libandroid-shmem.so" "$native/libandroid-shmem.so"
"$patchelf" --set-soname libtalloc.so --set-rpath '$ORIGIN' "$native/libtalloc.so"
"$patchelf" --set-rpath '$ORIGIN' "$native/libandroid-shmem.so"

# Keep upstream build-time option discovery and the unbundled static loader.
make -C "$source/src" -j "$jobs" \
    CC="$cc" STRIP="$toolchain/llvm-strip" \
    OBJCOPY="$toolchain/llvm-objcopy" OBJDUMP="$toolchain/llvm-objdump" \
    PROOT_UNBUNDLE_LOADER=/nonexistent PROOT_WITH_LIBANDROID_SHMEM=true \
    CPPFLAGS="-D_FILE_OFFSET_BITS=64 -D_GNU_SOURCE -DARG_MAX=131072 -DVERSION=\\\"5.1.107.105\\\" -I. -I$prefix/include" \
    LDFLAGS="-L$native -ltalloc -landroid-shmem -Wl,-z,noexecstack -Wl,-z,max-page-size=16384"
cp "$source/src/proot" "$native/libminirp_proot.so"
cp "$source/src/loader/loader" "$native/libminirp_proot_loader.so"
"$toolchain/llvm-strip" --strip-debug "$native/libminirp_proot.so" "$native/libminirp_proot_loader.so"
"$patchelf" --set-rpath '$ORIGIN' "$native/libminirp_proot.so"
"$cc" -std=c17 -O2 -Wall -Wextra -Werror -fPIE -pie \
    -Wl,-z,max-page-size=16384 -o "$native/libminirp_proot_exec.so" "$here/supervisor.c" "$here/sandbox.c"
mkdir -p "$output/assets/licenses"
python3 "$here/collect-source.py" --cache "$cache" --output "$output/proot-source-android.zip" \
    --licenses "$output/assets/licenses"

# The flattened immutable root contains exactly the regular file bytes from
# the shared image. Android app data may not create the zipinfo hard link.
# Mutable workspaces are persistent directories managed by LayerFS.
unsquashfs -processors "$jobs" -d "$work/root" "$image/root.squashfs" > "$work/root-extraction.log"
test -z "$(find "$work/root" \( -type b -o -type c -o -type s -o -type p \) -print -quit)"
install -m644 "$repo/eng/container/guest.py" "$work/root/usr/share/minirp/guest.py"
install -m644 "$here/worker.py" "$work/root/usr/share/minirp/worker.py"
for node in null zero random urandom; do
    placeholder="$work/root/dev/$node"
    test ! -L "$placeholder"
    if test -e "$placeholder"; then
        test -f "$placeholder"
        test ! -s "$placeholder"
    else
        touch "$placeholder"
    fi
done
test ! -e "$work/root/proc/cmdline"
touch "$work/root/proc/cmdline"
(cd "$work/root"; tar --format=posix --numeric-owner --hard-dereference -cf - .) | gzip -1 > "$output/assets/proot/rootfs.tar.gz"

for file in "$native/"*.so; do
    "$toolchain/llvm-readelf" -h "$file" | grep -q AArch64
    chmod 755 "$file"
done
(cd "$image"; sha256sum root.squashfs) > "$output/ROOTFS.SHA256"
cp "$image/SHA256SUMS" "$output/assets/proot/image.sha256"
rootfs_hash=$(gzip -dc "$output/assets/proot/rootfs.tar.gz" | sha256sum)
printf '%s  rootfs.tar\n' "${rootfs_hash%% *}" > "$output/assets/proot/rootfs.sha256"
(cd "$work/root/usr/share/minirp"; sha256sum guest.py worker.py) > "$output/WORKER.SHA256"
(cd "$output"; sha256sum jniLibs/arm64-v8a/*.so assets/proot/* assets/licenses/*.txt ROOTFS.SHA256 WORKER.SHA256 > SHA256SUMS)
printf '%s\n' 'MINIRP_ANDROID_PROOT_RUNTIME' > "$output/ARM64_PROOT"
