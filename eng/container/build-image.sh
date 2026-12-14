#!/bin/sh
# Run as root on an x86-64 Linux builder with curl, cpio, kmod, xz and squashfs-tools.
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
trap 'rm -rf -- "$temporary"' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
cd "$temporary"
base=https://dl-cdn.alpinelinux.org/alpine
release=3.24.4
series=v3.24
archive=alpine-minirootfs-$release-x86_64.tar.gz
curl -fsSLO "$base/$series/releases/x86_64/$archive"
curl -fsSLO "$base/$series/releases/x86_64/$archive.sha256"
sha256sum -c "$archive.sha256"
mkdir root initrd
tar -xzf "$archive" -C root
cp -L /etc/resolv.conf root/etc/resolv.conf
printf '%s\n' "$base/$series/main" "$base/$series/community" >root/etc/apk/repositories
# Alpine 3.24 ships Node 24. Only opt the LTS runtime and its required ABI
# dependencies into the tagged repository. Keep the base and kernel on 3.24.
printf '@node %s\n' "$base/v3.25/main" >>root/etc/apk/repositories
chroot root /sbin/apk add --no-cache \
    apk-tools linux-virt busybox-static bash curl 'nodejs@node~26' python3 e2fsprogs e2fsprogs-extra \
    jq ripgrep sqlite py3-pip npm git poppler-utils unzip zstd diffutils
chroot root /sbin/apk --version
chroot root /usr/bin/node -e 'if (!process.release.lts || process.versions.node.split(".")[0] !== "26") process.exit(1)'
chroot root /usr/bin/npm --version
test -x root/usr/sbin/resize2fs
test ! -e root/usr/bin/ffmpeg && test ! -e root/usr/bin/ffprobe
sh "$scripts/build-musl.sh" "$temporary/root"
chroot root /usr/sbin/adduser -D -H -u 1000 -h /workspace -s /bin/bash agent
rm root/etc/resolv.conf
touch root/etc/resolv.conf
kernel=$(basename root/lib/modules/*)
mkdir -p initrd/bin initrd/dev initrd/proc initrd/sys initrd/root initrd/modules
cp root/bin/busybox.static initrd/bin/busybox
cp "$scripts/init" initrd/init
chmod 755 initrd/init
for driver in virtio_pci virtio_mmio virtio_blk virtio_net squashfs ext4; do
    modprobe -d "$temporary/root" -S "$kernel" --show-depends "$driver"
done > module-deps
awk '/^insmod / && !seen[$2]++ {print $2}' module-deps > module-paths
while read -r module; do
    name=$(basename "$module" .gz)
    gzip -dc "$module" >"initrd/modules/$name"
    printf '%s\n' "$name"
done < module-paths > initrd/modules/load-order
mkdir -p "$destination"
cp root/boot/vmlinuz-virt "$destination/kernel"
cp "$scripts/guest.py" root/minirp-guest.py
mkdir -p root/workspace root/run root/tmp root/proc root/sys root/dev
rm -rf root/lib/modules root/boot root/usr/lib/firmware
rm -f root/bin/busybox.static
(cd initrd && find . -print0 | cpio --null -o -H newc --quiet) > initrd.cpio
# The Alpine kernel unpacks XZ with the x86 BCJ filter and CRC32 before /init.
xz --check=crc32 --x86 --lzma2=dict=4MiB -c initrd.cpio > "$destination/initrd.img"
python3 "$scripts/store-wheel.py" root
chroot root /usr/bin/python3 -IB - < "$scripts/cold-bytecode.py" > cold-bytecode
mksquashfs root "$destination/root.squashfs" -noappend -comp xz -b 1M -always-use-fragments -Xbcj x86 \
    -ef cold-bytecode -processors 2 -quiet
touch "$destination/MICROVM"
touch "$destination/ROOM_VM"
touch "$destination/HOST_FFMPEG"
(
    cd "$destination"
    sha256sum kernel initrd.img root.squashfs > SHA256SUMS
    sha256sum "$temporary/initrd/init" "$temporary/root/minirp-guest.py" initrd.img root.squashfs > "$temporary/input-hashes"
    cut -d' ' -f1 "$temporary/input-hashes" > guest.sha256
)
