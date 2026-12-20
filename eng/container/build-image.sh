#!/bin/sh
# Run as root on Linux with curl, cpio, kmod, xz, zstd and squashfs-tools.
# An x86-64 builder needs an AArch64 user emulator registered in its build namespace.
set -eu
destination=$(realpath -m "${1:?output directory}")
scripts=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ -z "${MINIRP_MANAGED_BUILD_STAGE:-}" ]; then
    exec python3 "$scripts/../build-storage.py" run \
        --scratch "${MINIRP_BUILD_SCRATCH:-${TMPDIR:-/tmp}}" --scratch-mib 4096 \
        --space 'Alpine image output' "$destination" 1024 \
        -- sh "$scripts/build-image.sh" "$destination"
fi
temporary=$(mktemp -d)
cache=
cleanup() {
    if [ -n "$cache" ] && [ -d "$temporary/root/var/cache/apk" ]; then
        cp -a "$temporary/root/var/cache/apk/." "$cache/apk/" || :
    fi
    rm -rf -- "$temporary"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
cd "$temporary"
base=https://dl-cdn.alpinelinux.org/alpine
release=3.25.1
series=v3.25
architecture=aarch64
archive=alpine-minirootfs-$release-$architecture.tar.gz
cache=$(realpath -m "${MINIRP_ALPINE_CACHE:-$temporary/downloads}")
mkdir -p "$cache/apk"
for name in "$archive" "$archive.sha256"; do
    if [ ! -f "$cache/$name" ]; then
        curl -fsSL --retry 2 "$base/$series/releases/$architecture/$name" -o "$cache/$name.part"
        mv "$cache/$name.part" "$cache/$name"
    fi
done
(cd "$cache"; sha256sum -c "$archive.sha256")
mkdir root initrd
tar -xzf "$cache/$archive" -C root
run_guest() { chroot "$temporary/root" "$@"; }
if [ "$(run_guest /bin/uname -m)" != aarch64 ]; then
    echo "An AArch64 guest executable must run inside the build chroot." >&2
    exit 2
fi
cp -L /etc/resolv.conf root/etc/resolv.conf
printf '%s\n' "$base/$series/main" "$base/$series/community" >root/etc/apk/repositories
mkdir -p root/var/cache/apk
cp -a "$cache/apk/." root/var/cache/apk/
run_guest /sbin/apk add --cache-dir /var/cache/apk --cache-packages=yes --cache-predownload=yes \
    apk-tools linux-virt=7.3.9-r0 busybox-static bash curl 'nodejs~26' python3 tar=1.35-r5 acl-libs=2.3.2-r1 \
    jq ripgrep sqlite py3-pip npm git poppler-utils unzip zstd diffutils scanelf
cp -a root/var/cache/apk/. "$cache/apk/"
find root/var/cache/apk -type f -delete
run_guest /sbin/apk --version
run_guest /usr/bin/node -e 'if (process.arch !== "arm64" || !process.release.lts || process.versions.node.split(".")[0] !== "26") process.exit(1)'
run_guest /usr/bin/npm --version
test -x root/bin/tar
test ! -e root/usr/bin/ffmpeg && test ! -e root/usr/bin/ffprobe
mkdir -p root/usr/share/minirp
(
    printf 'package\tversion\tarchitecture\tlicense\torigin\taports_commit\n'
    awk 'BEGIN { RS=""; FS="\n" }
        {
            package=version=architecture=license=origin=commit=""
            for (i=1; i<=NF; i++) {
                if ($i ~ /^P:/) package=substr($i, 3)
                if ($i ~ /^V:/) version=substr($i, 3)
                if ($i ~ /^A:/) architecture=substr($i, 3)
                if ($i ~ /^L:/) license=substr($i, 3)
                if ($i ~ /^o:/) origin=substr($i, 3)
                if ($i ~ /^c:/) commit=substr($i, 3)
            }
            if (package != "") printf "%s\t%s\t%s\t%s\t%s\t%s\n", package, version, architecture, license, origin, commit
        }' root/lib/apk/db/installed | LC_ALL=C sort
) > root/usr/share/minirp/alpine-packages.tsv
cp root/usr/share/minirp/alpine-packages.tsv "$cache/alpine-packages.tsv"
sh "$scripts/build-musl.sh" "$temporary/root"
run_guest /usr/bin/python3 - <<'PY'
import ctypes

libc = ctypes.CDLL(None)
libc.pthread_self.restype = ctypes.c_void_p
libc.pthread_getattr_np.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
libc.pthread_attr_getstacksize.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_size_t)]
libc.pthread_attr_destroy.argtypes = [ctypes.c_void_p]
callback = ctypes.CFUNCTYPE(ctypes.c_void_p, ctypes.c_void_p)
libc.pthread_create.argtypes = [ctypes.POINTER(ctypes.c_void_p), ctypes.c_void_p,
                               callback, ctypes.c_void_p]
libc.pthread_join.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
stacks = []


@callback
def check_stack(_):
    attrs = ctypes.create_string_buffer(256)
    stack = ctypes.c_size_t()
    if libc.pthread_getattr_np(libc.pthread_self(), attrs) == 0:
        try:
            if libc.pthread_attr_getstacksize(attrs, ctypes.byref(stack)) == 0:
                stacks.append(stack.value)
        finally:
            libc.pthread_attr_destroy(attrs)
    return None


# Python may explicitly select a different stack size. Pass NULL attributes
# directly to pthread_create to verify musl's actual default instead.
thread = ctypes.c_void_p()
assert libc.pthread_create(ctypes.byref(thread), None, check_stack, None) == 0
assert libc.pthread_join(thread, None) == 0
assert len(stacks) == 1 and stacks[0] >= 8 * 1024 * 1024, stacks
print("AArch64 musl pthread stack:", stacks[0])
PY
run_guest /usr/bin/node -e 'if (process.arch !== "arm64" || !process.release.lts || process.versions.node.split(".")[0] !== "26") process.exit(1)'
run_guest /usr/sbin/adduser -D -H -u 1000 -h /workspace -s /bin/bash agent
rm root/etc/resolv.conf
touch root/etc/resolv.conf
kernel=$(basename root/lib/modules/*)
mkdir -p initrd/bin initrd/dev initrd/proc initrd/sys initrd/root initrd/modules
cp root/bin/busybox.static initrd/bin/busybox
cp "$scripts/init" initrd/init
chmod 755 initrd/init
for driver in virtio_mmio virtio_blk virtio_net squashfs 9p 9pnet_virtio; do
    modprobe -d "$temporary/root" -S "$kernel" --show-depends "$driver"
done > module-deps
awk '/^insmod / && !seen[$2]++ {print $2}' module-deps > module-paths
while read -r module; do
    name=$(basename "$module")
    case "$name" in
        *.ko.gz) name=${name%.gz}; gzip -dc "$module" >"initrd/modules/$name" ;;
        *.ko.xz) name=${name%.xz}; xz -dc "$module" >"initrd/modules/$name" ;;
        *.ko.zst) name=${name%.zst}; zstd -dc "$module" >"initrd/modules/$name" ;;
        *.ko) cp "$module" "initrd/modules/$name" ;;
        *) echo "Unknown kernel module format: $name" >&2; exit 1 ;;
    esac
    printf '%s\n' "$name"
done < module-paths > initrd/modules/load-order
module=$(realpath "${MINIRP_9P_MODULE:?Build the verified 9P module with eng/container/build-9p-module.sh}")
(cd "$module"; sha256sum -c SHA256SUMS)
test "$(modinfo -F name "$module/9p.ko")" = 9p
test "$(modinfo -F vermagic "$module/9p.ko" | cut -d' ' -f1)" = "$kernel"
expected_patch=$(sha256sum < "$scripts/9p-nanosecond-timestamps.patch" | cut -d' ' -f1)
test "$(tail -n 1 "$module/9p-build.txt")" = "$expected_patch"
cp "$module/9p.ko" initrd/modules/9p.ko
test "$(sha256sum < "$scripts/workspace-gate.c" | cut -d' ' -f1)" = "$(cat "$module/workspace-gate-source.sha256")"
test "$(od -An -tx1 -j4 -N2 "$module/workspace-gate" | tr -d ' \n')" = 0201
test "$(od -An -tx1 -j18 -N2 "$module/workspace-gate" | tr -d ' \n')" = b700
readelf -l "$module/workspace-gate" | grep -Fq 'Requesting program interpreter: /lib/ld-musl-aarch64.so.1'
test "$(readelf -d "$module/workspace-gate" | sed -n 's/.*Shared library: \[\(.*\)\]/\1/p')" = libc.musl-aarch64.so.1
install -m 755 "$module/workspace-gate" root/usr/share/minirp/workspace-gate
mkdir -p "$destination"
cp "$module/9p-build.txt" "$destination/9p-build.txt"
cp "$module/workspace-gate-source.sha256" "$destination/"
# Alpine ships an EFI zboot wrapper on AArch64. QEMU direct boot needs the real Image.
python3 "$scripts/extract-arm64-kernel.py" root/boot/vmlinuz-virt "$destination/kernel"
cp "$scripts/guest.py" root/minirp-guest.py
cp root/usr/share/minirp/alpine-packages.tsv root/usr/share/minirp/musl-build.txt \
    root/usr/share/minirp/musl-source.sha512 "$destination/"
if [ -f root/usr/share/minirp/musl-compiler-runtime-notice.txt ]; then
    cp root/usr/share/minirp/musl-compiler-runtime-notice.txt "$destination/"
fi
mkdir -p root/workspace root/run root/tmp root/proc root/sys root/dev
rm -rf root/lib/modules root/boot root/usr/lib/firmware
rm -f root/bin/busybox.static
(cd initrd && find . -print0 | cpio --null -o -H newc --quiet) > initrd.cpio
# Use the ARM kernel's XZ decoder without an x86-specific branch filter.
xz --check=crc32 --lzma2=dict=4MiB -c initrd.cpio > "$destination/initrd.img"
python3 "$scripts/store-wheel.py" root
run_guest /usr/bin/python3 -IB - < "$scripts/cold-bytecode.py" > cold-bytecode
mksquashfs root "$destination/root.squashfs" -noappend -comp xz -b 1M -always-use-fragments \
    -ef cold-bytecode -processors 2 -quiet
touch "$destination/ARM64_VIRT"
touch "$destination/ROOM_VM"
touch "$destination/LAYERFS_WORKSPACE"
touch "$destination/HOST_FFMPEG"
rm -f "$destination/MICROVM"
(
    cd "$destination"
    sha256sum kernel initrd.img root.squashfs > SHA256SUMS
    sha256sum "$temporary/initrd/init" "$temporary/root/minirp-guest.py" initrd.img root.squashfs > "$temporary/input-hashes"
    cut -d' ' -f1 "$temporary/input-hashes" > guest.sha256
)
