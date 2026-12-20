#!/bin/sh
# Build the upstream curl CLI against a static Mbed TLS installation.
set -eu
platform=${1:?android, linux, macos or windows}
absolute_path() { python3 -c 'import pathlib, sys; print(pathlib.Path(sys.argv[1]).resolve())' "$1"; }
source=$(absolute_path "${2:?curl 8.23.0 source directory}")
tls=$(absolute_path "${3:?Mbed TLS 3.6.8 source directory}")
ca=$(absolute_path "${4:?Mozilla CA bundle from curl.se}")
work=$(absolute_path "${5:?build directory}")
out=$(absolute_path "${6:?output directory}")
ssh=$(absolute_path "${7:?libssh2 source directory}")
http2=$(absolute_path "${8:?nghttp2 source directory}")
zlib=$(absolute_path "${9:?zlib source directory}")
scripts=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
jobs=${MINIRP_BUILD_JOBS:-8}
python3 "$scripts/../build-storage.py" check --space 'curl build directory' "$work" 2048 \
    --space 'runtime output' "$out" 512 --space 'compiler temporary files' "${TMPDIR:-/tmp}" 1024
case "$platform" in
    android)
        : "${ANDROID_NDK_ROOT:?point to a Linux-host Android NDK}"
        ldap=$(realpath "${10:?OpenLDAP source directory}")
        set -- "-DCMAKE_TOOLCHAIN_FILE=$ANDROID_NDK_ROOT/build/cmake/android.toolchain.cmake" \
            -DANDROID_ABI=arm64-v8a -DANDROID_PLATFORM=26 -DANDROID_SUPPORT_FLEXIBLE_PAGE_SIZES=ON
        binary=jniLibs/arm64-v8a/libminirp_curl.so
        built=curl
        ;;
    windows)
        set -- -DCMAKE_SYSTEM_NAME=Windows "-DCMAKE_C_COMPILER=${CROSS_PREFIX:-x86_64-w64-mingw32-}gcc"
        binary=minirp-curl.exe
        built=curl.exe
        ;;
    linux)
        set --
        binary=minirp-curl
        built=curl
        ;;
    macos)
        test "$(uname -s):$(uname -m)" = Darwin:arm64 || { echo "Use an Apple Silicon macOS build host." >&2; exit 2; }
        export MACOSX_DEPLOYMENT_TARGET=15.0
        set -- -DCMAKE_OSX_ARCHITECTURES=arm64 -DCMAKE_OSX_DEPLOYMENT_TARGET=15.0
        binary=minirp-curl
        built=curl
        ;;
    *) echo "Unknown curl host platform: $platform" >&2; exit 2 ;;
esac
mkdir -p "$work" "$out/$(dirname "$binary")"
python3 "$scripts/prepare.py" "$source"
# The NDK toolchain can discard CFLAGS from the environment. Pass the
# diagnostic path mappings directly to CMake for all static libraries.
flags="${CFLAGS:-} -ffile-prefix-map=\"$tls/=\" -ffile-prefix-map=\"$http2/=\""
set -- "$@" "-DCMAKE_C_FLAGS=$flags"
cmake -S "$tls" -B "$work/tls" -G Ninja "$@" -DCMAKE_BUILD_TYPE=MinSizeRel -DCMAKE_INSTALL_PREFIX="$work/prefix" \
    -DENABLE_PROGRAMS=OFF -DENABLE_TESTING=OFF -DUSE_SHARED_MBEDTLS_LIBRARY=OFF
cmake --build "$work/tls" --parallel "$jobs"
cmake --install "$work/tls"
cmake -S "$ssh" -B "$work/ssh" -G Ninja "$@" -DCMAKE_BUILD_TYPE=MinSizeRel -DCMAKE_INSTALL_PREFIX="$work/prefix" \
    -DCMAKE_PREFIX_PATH="$work/prefix" -DCRYPTO_BACKEND=mbedTLS -DBUILD_SHARED_LIBS=OFF \
    -DBUILD_EXAMPLES=OFF -DBUILD_TESTING=OFF
cmake --build "$work/ssh" --parallel "$jobs"
cmake --install "$work/ssh"
cmake -S "$http2" -B "$work/http2" -G Ninja "$@" -DCMAKE_BUILD_TYPE=MinSizeRel -DCMAKE_INSTALL_PREFIX="$work/prefix" \
    -DENABLE_LIB_ONLY=ON -DBUILD_SHARED_LIBS=OFF -DBUILD_STATIC_LIBS=ON -DBUILD_TESTING=OFF
cmake --build "$work/http2" --parallel "$jobs"
cmake --install "$work/http2"
cmake -S "$zlib" -B "$work/zlib" -G Ninja "$@" -DCMAKE_BUILD_TYPE=MinSizeRel -DCMAKE_INSTALL_PREFIX="$work/prefix" \
    -DZLIB_BUILD_SHARED=OFF -DZLIB_BUILD_TESTING=OFF -DZLIB_BUILD_STATIC=ON
cmake --build "$work/zlib" --parallel "$jobs"
cmake --install "$work/zlib"
if [ "$platform" = android ]; then
    cc="$ANDROID_NDK_ROOT/toolchains/llvm/prebuilt/linux-x86_64/bin"
    ldap_stage="$work/ldap-stage"
    mkdir -p "$work/ldap"
    if [ ! -f "$ldap_stage/usr/lib/libldap.a" ] || [ ! -f "$ldap_stage/usr/include/ldap.h" ]; then (
        cd "$work/ldap"
        CFLAGS="${CFLAGS:-} -ffile-prefix-map=$ldap/=" CC="$cc/aarch64-linux-android26-clang" AR="$cc/llvm-ar" RANLIB="$cc/llvm-ranlib" \
            "$ldap/configure" --host=aarch64-linux-android --prefix=/usr --sysconfdir=/etc --localstatedir=/var --disable-shared --enable-static \
            --disable-slapd --without-tls --without-cyrus-sasl --without-systemd --without-threads
        make depend -j "$jobs"
        make -j "$jobs" -C libraries
        make -C libraries DESTDIR="$ldap_stage" install
        make -C include DESTDIR="$ldap_stage" install
    ); fi
    cp "$ldap/LICENSE" "$out/openldap-license.txt"
    set -- "$@" "-DLDAP_INCLUDE_DIR=$ldap_stage/usr/include" "-DLDAP_LIBRARY=$ldap_stage/usr/lib/libldap.a" \
        "-DLDAP_LBER_LIBRARY=$ldap_stage/usr/lib/liblber.a;$work/ldap/libraries/liblutil/liblutil.a"
    zlib_archive=libz.a
elif [ "$platform" = windows ]; then
    zlib_archive=libzs.a
else
    zlib_archive=libz.a
fi
export PKG_CONFIG_PATH="$work/prefix/lib/pkgconfig"
linker_flags='-Wl,--gc-sections -s'
if [ "$platform" = macos ]; then linker_flags='-Wl,-dead_strip'; fi
cmake -S "$source" -B "$work/curl" -G Ninja "$@" -DCMAKE_BUILD_TYPE=MinSizeRel -DCMAKE_PREFIX_PATH="$work/prefix" \
    -DMbedTLS_DIR="$work/prefix/lib/cmake/MbedTLS" -DMBEDTLS_INCLUDE_DIR="$work/prefix/include" \
    -DMBEDTLS_LIBRARY="$work/prefix/lib/libmbedtls.a" -DMBEDX509_LIBRARY="$work/prefix/lib/libmbedx509.a" \
    -DMBEDCRYPTO_LIBRARY="$work/prefix/lib/libmbedcrypto.a" -DNGHTTP2_INCLUDE_DIR="$work/prefix/include" \
    -DNGHTTP2_LIBRARY="$work/prefix/lib/libnghttp2.a" -DLIBSSH2_INCLUDE_DIR="$work/prefix/include" \
    -DLIBSSH2_LIBRARY="$work/prefix/lib/libssh2.a" -DZLIB_INCLUDE_DIR="$work/prefix/include" \
    -DZLIB_LIBRARY_RELEASE="$work/prefix/lib/$zlib_archive" -DZLIB_LIBRARY_DEBUG="$work/prefix/lib/$zlib_archive" \
    -DZLIB_USE_STATIC_LIBS=ON \
    -DCURL_USE_MBEDTLS=ON -DCURL_USE_OPENSSL=OFF -DCURL_USE_SCHANNEL=OFF -DCURL_USE_LIBPSL=OFF \
    -DCURL_USE_LIBSSH2=ON -DCURL_USE_LIBSSH=OFF -DUSE_NGHTTP2=ON -DCURL_DISABLE_LDAP=OFF -DCURL_DISABLE_LDAPS=OFF \
    -DENABLE_UNIX_SOCKETS=OFF \
    -DCURL_CA_EMBED="$ca" -DCURL_CA_BUNDLE=none -DCURL_CA_PATH=none \
    -DBUILD_TESTING=OFF -DBUILD_EXAMPLES=OFF -DBUILD_LIBCURL_DOCS=OFF -DBUILD_MISC_DOCS=OFF \
    -DBUILD_SHARED_LIBS=OFF -DBUILD_STATIC_LIBS=ON -DBUILD_STATIC_CURL=ON \
    "-DCMAKE_C_FLAGS=$flags -ffunction-sections -fdata-sections -DNGHTTP2_STATICLIB" "-DCMAKE_EXE_LINKER_FLAGS=$linker_flags"
cmake --build "$work/curl" --parallel "$jobs" --target curl
install -m 755 "$work/curl/src/$built" "$out/$binary"
cp "$source/COPYING" "$out/curl-license.txt"
cp "$tls/LICENSE" "$out/mbedtls-license.txt"
cp "$ssh/COPYING" "$out/libssh2-license.txt"
cp "$http2/COPYING" "$out/nghttp2-license.txt"
cp "$zlib/LICENSE" "$out/zlib-license.txt"
if [ "$platform" = macos ]; then
    # The embedded Mozilla certificate data is distributed under MPL 2.0.
    # Preserve the actual public input and its notice with the licensed tool.
    cp "$ca" "$out/mozilla-ca-cacert.pem"
    cp "$scripts/mozilla-ca-license.txt" "$out/mozilla-ca-license.txt"
    ca_digest=$(shasum -a 256 "$ca")
    printf '%s\n' \
        'The embedded certificate data is from curl’s conversion of the Mozilla certificate store.' \
        'Source and license information: https://curl.se/docs/caextract.html' \
        'The unchanged source used to build this executable is mozilla-ca-cacert.pem.' \
        "SHA-256: ${ca_digest%% *}" \
        'It is licensed under MPL 2.0; see mozilla-ca-license.txt.' > "$out/mozilla-ca-source.txt"
fi
