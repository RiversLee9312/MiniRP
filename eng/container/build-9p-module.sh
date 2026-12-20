#!/bin/sh
# Build the precise 9P2000.L timestamp fix against signed Alpine kernel headers.
# Run on Linux with an AArch64 chroot capability, in a private build namespace.
set -eu
scripts=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
miniroot=$(realpath "${1:?Alpine 3.25.1 minirootfs archive}")
linux_source=$(realpath "${2:?Official Linux 7.3 source archive}")
linux_stable=$(realpath "${3:?Official Linux 7.3.9 stable patch}")
developer=$(realpath "${4:?Signed linux-virt-dev 7.3.9-r0 APK}")
output=$(realpath -m "${5:?Unused module output directory}")
test ! -e "$output"
printf '%s  %s\n' \
    87363c24f10e06321eb362765521094e94471f6bff8bce2d6b3e40f39f004953 "$linux_source" \
    de88e42186c6c93eef0a79ee6893fd3516c1094664be347a7cc04c323c66914c "$linux_stable" \
    c475fb6aa41e70f456b401a22d3793d13240ce5e3357fb6d32186254ee9c2a5e "$developer" | sha256sum -c -
(cd "$(dirname "$miniroot")"; sha256sum -c "$(basename "$miniroot").sha256")

temporary=$(mktemp -d)
trap 'rm -rf -- "$temporary"' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
mkdir "$temporary/root" "$temporary/source"
tar -xzf "$miniroot" -C "$temporary/root"
root="$temporary/root"
test "$(chroot "$root" uname -m)" = aarch64
cp -L /etc/resolv.conf "$root/etc/resolv.conf"
printf '%s\n' https://dl-cdn.alpinelinux.org/alpine/v3.25/main https://dl-cdn.alpinelinux.org/alpine/v3.25/community > "$root/etc/apk/repositories"
cp "$developer" "$root/tmp/linux-virt-dev.apk"
chroot "$root" /sbin/apk verify /tmp/linux-virt-dev.apk
chroot "$root" /sbin/apk add --no-cache gcc=15.2.0-r9 make musl-dev=1.2.6-r7 pahole /tmp/linux-virt-dev.apk
tar -xJf "$linux_source" -C "$temporary/source" linux-7.3/fs/9p
(
    cd "$temporary/source/linux-7.3"
    xz -dc "$linux_stable" | git apply --include='fs/9p/**'
    patch -p1 --fuzz=0 < "$scripts/9p-nanosecond-timestamps.patch"
)
cp -a "$temporary/source/linux-7.3/fs/9p" "$root/tmp/minirp-9p-module"
cp "$scripts/workspace-gate.c" "$root/tmp/workspace-gate.c"
chroot "$root" /usr/bin/gcc -std=c17 -O2 -Wall -Wextra -Werror -fPIE -pie \
    -Wl,-z,noexecstack -s -o /tmp/workspace-gate /tmp/workspace-gate.c
touch "$root/dev/urandom"
# The kernel's latent entropy GCC plugin uses the real build system's entropy.
# Restrict the mount to this build command's private mount namespace.
unshare --mount --propagation private sh -eu -c '
    mount --bind /dev/urandom "$1/dev/urandom"
    chroot "$1" make -C /usr/src/linux-headers-7.3.9-0-virt M=/tmp/minirp-9p-module \
        KCFLAGS=-ffile-prefix-map=/tmp/minirp-9p-module=./fs/9p -j "${2}"
' sh "$root" "${MINIRP_BUILD_JOBS:-2}"

mkdir -p "$output"
llvm-strip --strip-debug -o "$output/9p.ko" "$root/tmp/minirp-9p-module/9p.ko"
install -m 755 "$root/tmp/workspace-gate" "$output/workspace-gate"
test "$(modinfo -F name "$output/9p.ko")" = 9p
test "$(modinfo -F vermagic "$output/9p.ko")" = '7.3.9-0-virt SMP preempt mod_unload modversions aarch64'
(
    cd "$output"
    sha256sum 9p.ko workspace-gate > SHA256SUMS
    printf '%s\n' 'Alpine linux-virt-dev 7.3.9-r0; GCC 15.2.0-r9; GPL' > 9p-build.txt
    sha256sum < "$scripts/9p-nanosecond-timestamps.patch" | cut -d' ' -f1 >> 9p-build.txt
    sha256sum < "$scripts/workspace-gate.c" | cut -d' ' -f1 > workspace-gate-source.sha256
)
