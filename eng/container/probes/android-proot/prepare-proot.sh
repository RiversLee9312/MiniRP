#!/bin/sh
set -eu
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
repo=$(CDPATH= cd -- "$here/../../../.." && pwd)
cache=${MINIRP_PROOT_CACHE:-"$repo/artifacts/proot-android-qa/upstream"}
work=${MINIRP_PROOT_WORK:?Choose a fresh Linux build directory.}
image=${MINIRP_CONTAINER_IMAGE:-"$repo/artifacts/container-image-aarch64-final"}
out=${MINIRP_PROOT_INPUTS:-"$repo/artifacts/proot-android-qa/inputs"}
official="$work/data/data/com.termux/files/usr"
patchelf=${MINIRP_PROOT_PATCHELF:-patchelf}
test ! -e "$out"
test ! -e "$work"
python3 "$here/fetch-upstream.py" --cache "$cache"
mkdir -p "$work"
for package in "$cache/proot_5.1.107.105_aarch64.deb" "$cache/libtalloc_2.6.0_aarch64.deb" "$cache/libandroid-shmem_0.7_aarch64.deb"; do
    dpkg-deb -x "$package" "$work"
done
mkdir -p "$out/lib/arm64-v8a" "$out/assets"
native="$out/lib/arm64-v8a"
cp "$official/bin/proot" "$native/libproot.so"
cp "$official/libexec/proot/loader" "$native/libproot_loader.so"
cp "$official/lib/libtalloc.so.2.6.0" "$native/libtalloc.so"
cp "$official/lib/libandroid-shmem.so" "$native/libandroid-shmem.so"
# Standard APK native-library placement requires .so suffixes. Keep the
# unmodified signed-repository packages separately; only fix load metadata.
"$patchelf" --replace-needed libtalloc.so.2 libtalloc.so --set-rpath '$ORIGIN' "$native/libproot.so"
"$patchelf" --set-soname libtalloc.so --set-rpath '$ORIGIN' "$native/libtalloc.so"
"$patchelf" --set-rpath '$ORIGIN' "$native/libandroid-shmem.so"
for file in "$native/"*.so; do
    readelf -h "$file" | grep -q 'AArch64'
    chmod 755 "$file"
done
(cd "$image"; sha256sum -c SHA256SUMS)
test ! -e "$work/root"
unsquashfs -processors 2 -d "$work/root" "$image/root.squashfs" > "$out/root-extraction.log"
test -z "$(find "$work/root" \( -type b -o -type c -o -type s -o -type p \) -print -quit)"
(cd "$work/root"; tar --format=posix --numeric-owner -cf - .) | gzip -1 > "$out/assets/rootfs.tar.gz"
# Only a test materialization of hardlinked regular files; stock Android
# SELinux rejected the unzip/zipinfo hardlink in the ordinary companion UID.
(cd "$work/root"; tar --format=posix --numeric-owner --hard-dereference -cf - .) | gzip -1 > "$out/assets/rootfs-flat.tar.gz"
(cd "$out"; sha256sum lib/arm64-v8a/*.so assets/rootfs*.tar.gz > INPUT.SHA256SUMS)
