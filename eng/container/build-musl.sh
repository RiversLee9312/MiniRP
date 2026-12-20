#!/bin/sh
# Rebuild the AArch64 loader from the exact Alpine revision installed in the image.
set -eu
root=$(realpath "${1:?Alpine rootfs directory}")
loader="$root/lib/ld-musl-aarch64.so.1"
test -f "$loader" && test ! -L "$loader"
source_info=$(awk 'BEGIN { RS=""; FS="\n" }
    /(^|\n)P:musl(\n|$)/ {
        for (i=1; i<=NF; i++) {
            if ($i ~ /^V:/) version=substr($i, 3)
            if ($i ~ /^c:/) commit=substr($i, 3)
        }
        print version, commit
    }' "$root/lib/apk/db/installed")
set -- $source_info
package=${1:?musl package version}
revision=${2:?musl aports commit}
version=${package%-r*}
series=$(cut -d. -f1,2 "$root/etc/alpine-release")
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cd "$work"
aports="https://raw.githubusercontent.com/alpinelinux/aports/$revision/main/musl"
curl -fsSL --retry 2 "$aports/APKBUILD" -o APKBUILD
grep -qx "pkgver=$version" APKBUILD
grep -qx "pkgrel=${package##*-r}" APKBUILD
archive="musl-$version.tar.gz"
curl -fsSLO --retry 2 "https://distfiles.alpinelinux.org/distfiles/v$series/$archive"
awk -v archive="$archive" '$2 == archive || $2 ~ /\.patch$/ { print $1 "  " $2 }' APKBUILD > SHA512SUMS
grep -q "  $archive\$" SHA512SUMS
patches=$(sed -n '/^source="/,/^[[:space:]]*"/p' APKBUILD | awk '$1 ~ /\.patch$/ { print $1 }')
for name in $patches; do
    curl -fsSLO --retry 2 "$aports/$name"
done
sha512sum -c SHA512SUMS
tar -xf "$archive"
cd "musl-$version"
for name in $patches; do patch -p1 < "$work/$name"; done
printf '%s\n' "$version" > VERSION
sed -i -E 's/^(#define[[:blank:]]+DEFAULT_STACK_SIZE)[[:blank:]]+131072$/\1 (8 * 1024 * 1024)/' src/internal/pthread_impl.h
grep -qE '^#define[[:blank:]]+DEFAULT_STACK_SIZE[[:blank:]]+\(8 \* 1024 \* 1024\)$' src/internal/pthread_impl.h
case "$(uname -m)" in
    aarch64)
        CC=${MINIRP_MUSL_CC:-cc}
        AR=${AR:-ar}
        RANLIB=${RANLIB:-ranlib}
        STRIP=${STRIP:-strip}
        ;;
    x86_64)
        CC=${MINIRP_MUSL_CC:-clang --target=aarch64-linux-musl -fuse-ld=lld}
        AR=${AR:-llvm-ar}
        RANLIB=${RANLIB:-llvm-ranlib}
        STRIP=${STRIP:-llvm-strip}
        ;;
    *) echo "An AArch64 or x86-64 Linux builder is required." >&2; exit 2 ;;
esac
export CC AR RANLIB STRIP
LDFLAGS="${LDFLAGS:-} -Wl,-soname,libc.musl-aarch64.so.1" \
    CFLAGS="${CFLAGS:-} -mno-outline-atomics" \
    ./configure --target=aarch64-linux-musl --prefix=/usr --sysconfdir=/etc
if [ -n "${MINIRP_MUSL_LIBCC:-}" ]; then
    runtime=$(realpath "$MINIRP_MUSL_LIBCC")
    test -f "$runtime"
    test -f "${MINIRP_MUSL_LIBCC_NOTICE:?Provide the static compiler runtime source and license notice}"
    make -j "${JOBS:-8}" LIBCC="$runtime" lib/libc.so
else
    make -j "${JOBS:-8}" lib/libc.so
fi
"$STRIP" --strip-unneeded lib/libc.so
# Verify ELF64, little-endian and AArch64 (EM_AARCH64=183) before replacing the loader.
test "$(od -An -tx1 -j4 -N2 lib/libc.so | tr -d ' \n')" = 0201
test "$(od -An -tx1 -j18 -N2 lib/libc.so | tr -d ' \n')" = b700
install -m 755 lib/libc.so "$loader"
mkdir -p "$root/usr/share/minirp"
printf 'musl %s, aports %s, architecture=aarch64, DEFAULT_STACK_SIZE=8388608\n' "$package" "$revision" > "$root/usr/share/minirp/musl-build.txt"
cp "$work/SHA512SUMS" "$root/usr/share/minirp/musl-source.sha512"
if [ -n "${MINIRP_MUSL_LIBCC:-}" ]; then
    printf 'Static compiler runtime SHA256=%s\n' "$(sha256sum "$runtime" | cut -d ' ' -f1)" \
        >> "$root/usr/share/minirp/musl-build.txt"
    cp "$MINIRP_MUSL_LIBCC_NOTICE" "$root/usr/share/minirp/musl-compiler-runtime-notice.txt"
fi
