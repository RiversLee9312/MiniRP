#!/bin/sh
# Build the isolated legacy reader from the official, pinned e2fsprogs source.
# CC/AR/RANLIB and HOST can select a native or supported cross compiler.
set -eu
source_archive=$(python3 -c 'import pathlib,sys; print(pathlib.Path(sys.argv[1]).resolve(strict=True))' "${1:?Pass e2fsprogs 1.47.4 source tar.gz}")
target=$(python3 -c 'import pathlib,sys; print(pathlib.Path(sys.argv[1]).resolve())' "${2:?Pass a new output directory}")
script=$(CDPATH='' cd -- "$(dirname -- "$0")" && pwd)
expected=9f82eaa7002673291629077b80ee005cadfcd49854907a22007fed70b0ef596e
python3 -c 'import hashlib,sys; f=open(sys.argv[2],"rb"); assert hashlib.file_digest(f,"sha256").hexdigest()==sys.argv[1], "Source checksum mismatch"' "$expected" "$source_archive"
test ! -e "$target"
temporary=$(mktemp -d)
trap 'rm -rf "$temporary"' EXIT HUP INT TERM
tar -xzf "$source_archive" -C "$temporary"
source="$temporary/e2fsprogs-1.47.4"
python3 "$script/prepare.py" "$source"
mkdir "$temporary/obj"
cd "$temporary/obj"
export CFLAGS="${CFLAGS:--O2} -ffile-prefix-map=$temporary=/_/MiniRP/legacy"
host_option=
if [ -n "${HOST:-}" ]; then host_option="--host=$HOST"; fi
"$source/configure" $host_option --disable-nls --disable-fuse2fs --disable-uuidd \
  --disable-resizer --disable-defrag --disable-imager --disable-debugfs \
  --enable-libuuid --enable-libblkid
make -j"${MINIRP_BUILD_JOBS:-2}" libs LIB_SUBDIRS="lib/et lib/e2p lib/uuid lib/blkid lib/support lib/ext2fs"
case "${HOST:-}" in
  *mingw*) make -j"${MINIRP_BUILD_JOBS:-2}" -C e2fsck RDYNAMIC= LDFLAGS_STATIC=-static LDFLAGS="-static ${LDFLAGS:-}" e2fsck;;
  *) make -j"${MINIRP_BUILD_JOBS:-2}" -C e2fsck e2fsck;;
esac
mkdir "$target"
name=minirp-layerfs-legacy
case "${HOST:-}" in
  *mingw*) name="$name.exe";;
  *android*) name=libminirp_layerfs_legacy.so;;
esac
binary=e2fsck/e2fsck
if [ ! -f "$binary" ]; then binary="$binary.exe"; fi
install -m 755 "$binary" "$target/$name"
if [ -n "${STRIP:-}" ]; then "$STRIP" -S "$target/$name"; fi
install -m 644 "$source/NOTICE" "$target/e2fsprogs-NOTICE.txt"
printf 'e2fsprogs 1.47.4 source SHA256 %s\n' "$expected" > "$target/e2fsprogs-source.txt"
(cd "$target" && python3 -c 'import hashlib,sys; print("\n".join(hashlib.file_digest(open(p,"rb"),"sha256").hexdigest()+"  "+p for p in sys.argv[1:]))' "$name" e2fsprogs-*.txt > SHA256SUMS)
