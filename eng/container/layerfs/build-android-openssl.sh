#!/bin/sh
# Build the Cargo.lock-pinned OpenSSL source without embedding the build prefix.
set -eu
archive=${1:?Pass openssl-src-300.6.1+3.6.3.crate from the verified Cargo cache}
work=${2:?Choose an unused build directory}
ndk=${ANDROID_NDK_ROOT:?Set the Linux-host Android NDK r30 directory}
expected=46eb8fb9fb3b61ce1c0f8a026c4c1a0714d3a9e138e7fbde78753ce2babc3846
actual=$(python3 -c 'import hashlib,sys; f=open(sys.argv[1],"rb"); print(hashlib.file_digest(f,"sha256").hexdigest())' "$archive")
test "$actual" = "$expected"
test ! -e "$work"
mkdir -p "$work"
work=$(CDPATH='' cd -- "$work" && pwd)
tar -xzf "$archive" -C "$work"
source="$work/openssl-src-300.6.1+3.6.3/openssl"
cd "$source"
tools="$ndk/toolchains/llvm/prebuilt/linux-x86_64/bin"
export PATH="$tools:$PATH"
export CC=aarch64-linux-android35-clang AR=llvm-ar RANLIB=llvm-ranlib
export CFLAGS='-O3 -fPIC -ffunction-sections -fdata-sections'
# Match openssl-src's default Android static feature set. Only the configured
# installation prefixes are fixed, while actual installation stays in DESTDIR.
perl Configure linux-aarch64 --prefix=/usr/local/minirp --openssldir=/etc/ssl --libdir=lib \
  no-shared no-module no-tests no-comp no-zlib no-zlib-dynamic no-legacy no-ssl3 \
  no-md2 no-rc5 no-weak-ssl-ciphers no-camellia no-idea no-seed no-stdio
make -j"${MINIRP_BUILD_JOBS:-2}" build_libs
make -j"${MINIRP_BUILD_JOBS:-2}" DESTDIR="$work/stage" install_dev
prefix="$work/stage/usr/local/minirp"
test -s "$prefix/lib/libcrypto.a"
test -s "$prefix/lib/libssl.a"
printf '%s\n' "$prefix"
