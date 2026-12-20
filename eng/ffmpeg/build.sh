#!/bin/sh
set -eu
platform=${1:?android, linux, macos or windows}
absolute_path() { python3 -c 'import pathlib, sys; print(pathlib.Path(sys.argv[1]).resolve())' "$1"; }
source=$(absolute_path "${2:?verified upstream FFmpeg 8.1.4 source directory}")
work=$(absolute_path "${3:?build directory}")
out=$(absolute_path "${4:?runtime output directory}")
x264=$(absolute_path "${5:?x264 source directory}")
scripts=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
jobs=${MINIRP_BUILD_JOBS:-8}
test "$(cat "$source/RELEASE")" = 8.1.4 || { echo "Use FFmpeg 8.1.4 source." >&2; exit 2; }
# Incremental builds refresh patched files only. Never mix an older work
# tree with the release used to generate the corresponding source archive.
if [ -d "$work/source" ] && ! cmp -s "$source/RELEASE" "$work/source/RELEASE"; then
    echo "Use a fresh FFmpeg build directory when changing releases." >&2
    exit 2
fi
storage_script="$scripts/../build-storage.py"
if [ ! -f "$storage_script" ]; then storage_script="$scripts/build-storage.py"; fi
python3 "$storage_script" check --space 'FFmpeg build directory' "$work" 4096 \
    --space 'runtime and source archive output' "$out" 2048 --space 'compiler temporary files' "${TMPDIR:-/tmp}" 1024

case "$platform" in
    android)
        : "${ANDROID_NDK_ROOT:?point to a Linux-host Android NDK}"
        tools="$ANDROID_NDK_ROOT/toolchains/llvm/prebuilt/linux-x86_64/bin"
        export PATH="$tools:$PATH"
        x264_host=aarch64-linux-android
        cc=aarch64-linux-android26-clang
        ar=llvm-ar
        ranlib=llvm-ranlib
        strip=llvm-strip
        # Static dependency metadata includes explicit -lc++. Resolve it to the same
        # NDK runtime selected by clang++ -static-libstdc++, including libc++abi.
        mkdir -p "$work/cxx-runtime"
        cp "$tools/../sysroot/usr/lib/aarch64-linux-android/26/libc++.a" "$work/cxx-runtime/"
        ln -sf "$("$cc" -print-file-name=libomp.a)" "$work/cxx-runtime/libomp.a"
        set -- --enable-cross-compile --arch=aarch64 --target-os=android \
            --cc="$cc" --ld=aarch64-linux-android26-clang++ --extra-ldflags="-L../cxx-runtime -static-libstdc++" --ar="$ar" --nm=llvm-nm --ranlib="$ranlib" --strip="$strip" \
            --extra-ldflags=-Wl,-z,max-page-size=16384 --enable-zlib --enable-jni --enable-mediacodec
        ;;
    windows)
        cross=${CROSS_PREFIX:-x86_64-w64-mingw32-}
        x264_host=x86_64-w64-mingw32
        cc="${cross}gcc"
        ar="${cross}ar"
        ranlib="${cross}ranlib"
        strip="${cross}strip"
        mingw_notice=${MINIRP_MINGW_LICENSE:-/usr/share/doc/mingw-w64-x86-64-dev/copyright}
        test -f "$mingw_notice" || { echo "Set MINIRP_MINGW_LICENSE to the toolchain's runtime license notices." >&2; exit 2; }
        set -- --enable-cross-compile --arch=x86_64 --target-os=mingw32 --cross-prefix="$cross" \
            --ld="${cross}g++" --extra-ldflags="-static -static-libgcc -static-libstdc++" --extra-libs=-lws2_32 --enable-zlib --enable-d3d11va --enable-dxva2 --enable-mediafoundation
        ;;
    linux)
        x264_host="$(uname -m)-linux-gnu"
        cc=${CC:-cc}
        ar=${AR:-ar}
        ranlib=${RANLIB:-ranlib}
        strip=${STRIP:-strip}
        set -- --enable-zlib --enable-vaapi --ld="${CXX:-c++}" --cc="$cc" --ar="$ar" --ranlib="$ranlib" --strip="$strip"
        ;;
    macos)
        test "$(uname -s):$(uname -m)" = Darwin:arm64 || { echo "Use an Apple Silicon macOS build host." >&2; exit 2; }
        export MACOSX_DEPLOYMENT_TARGET=15.0
        x264_host=aarch64-apple-darwin
        cc=${CC:-clang}
        ar=${AR:-ar}
        ranlib=${RANLIB:-ranlib}
        strip=${STRIP:-strip}
        set -- --arch=aarch64 --target-os=darwin --enable-zlib --enable-videotoolbox --enable-audiotoolbox \
            --ld="${CXX:-clang++}" --cc="$cc" --ar="$ar" --ranlib="$ranlib" --strip="$strip" \
            --install-name-dir=@rpath --extra-ldflags=-Wl,-rpath,@loader_path
        ;;
    *) echo "Unknown FFmpeg host platform: $platform" >&2; exit 2 ;;
esac
x264_asm=
if [ "${x264_host%%-*}" = x86_64 ] && ! command -v nasm >/dev/null 2>&1; then
    x264_asm=--disable-asm
    set -- "$@" --disable-x86asm
fi

mkdir -p "$work/build" "$work/x264-build" "$out"
if [ ! -d "$work/source" ]; then cp -R "$source" "$work/source"; fi
if [ ! -d "$work/x264-source" ]; then cp -R "$x264" "$work/x264-source"; fi
cp -R "$source/fftools/." "$work/source/fftools/"
cp "$x264/common/osdep.h" "$work/x264-source/common/osdep.h"
for file in Makefile af_loudnorm.c vf_paletteuse.c vf_deshake.c af_arnndn.c vf_curves.c vf_selectivecolor.c vf_lut3d.c vf_psnr.c vf_ssim.c vf_drawtext.c vf_subtitles.c af_whisper.c vf_ocr.c textutils.c; do
    cp "$source/libavfilter/$file" "$work/source/libavfilter/$file"
done
cp "$source/libavformat/img2dec.c" "$work/source/libavformat/img2dec.c"
cp "$source/libavcodec/mediacodecdec_common.c" "$work/source/libavcodec/mediacodecdec_common.c"
python3 "$scripts/prepare.py" "$work/source" "$work/x264-source"
(
    cd "$work/x264-build"
    CC="$cc" AR="$ar" RANLIB="$ranlib" STRIP="$strip" "$work/x264-source/configure" \
        --host="$x264_host" --prefix="$work/x264" --enable-static --enable-pic --disable-cli --disable-opencl $x264_asm
    make -j "$jobs"
    make install
)
cd "$work/build"

# The upstream libraries have no path-based protocols. Disable components that
# bypass AVIO and access host paths or devices directly.
filters=firequalizer,asendcmd,sendcmd,fieldhint,haldclut,haldclutsrc,nnedi,signature,ssim360,vmafmotion,xpsnr,cellauto,life
required_filters=loudnorm,paletteuse,drawtext,subtitles,ass,quirc,qrencode,qrencodesrc,deshake,arnndn,rubberband,whisper,ocr,curves,selectivecolor,lut3d,psnr,ssim
deps=${MINIRP_FFMPEG_DEPS:?set to the target prefix containing filter dependencies}
# MinGW zlib installs the static archive as libzs.a. FFmpeg probes -lz.
if [ "$platform" = windows ] && [ -f "$deps/lib/libzs.a" ]; then
    ln -sf "$deps/lib/libzs.a" "$work/x264/lib/libz.a"
    LDFLAGS="${LDFLAGS:-} -L$work/x264/lib"
fi
pkgdirs="$work/x264/lib/pkgconfig:$deps/lib/pkgconfig:$deps/share/pkgconfig"
if [ "$platform" = linux ]; then pkgdirs="$pkgdirs:$(pkg-config --variable pc_path pkg-config)"; fi
# FFmpeg publishes its configure arguments at runtime. Keep build paths out
# of those arguments and map __FILE__ in diagnostics to relative paths.
CFLAGS="${CFLAGS:-} -ffile-prefix-map=$work/source/= -I$deps/include" \
LDFLAGS="${LDFLAGS:-} -L$deps/lib" \
PKG_CONFIG_LIBDIR="$pkgdirs" PKG_CONFIG_PATH="" "$work/source/configure" "$@" \
    --pkg-config=pkg-config --pkg-config-flags=--static --enable-version3 --enable-gpl --enable-libx264 --enable-shared --disable-static --enable-pic \
    --disable-autodetect --disable-doc --disable-debug --disable-ffplay --disable-network \
    --enable-libwebp --enable-libass --enable-libfribidi --enable-libfreetype --enable-libharfbuzz --enable-libquirc --enable-libqrencode \
    --enable-librubberband --enable-whisper --enable-libtesseract --enable-filter="$required_filters" \
    --enable-demuxer=image2 --enable-muxer=image2 --disable-devices --enable-indev=lavfi --disable-protocols --enable-protocol=pipe \
    --disable-muxer=hds,hls,smoothstreaming \
    --disable-decoder=dvdsub --disable-filter="$filters"
grep -qx 'CONFIG_LIBX264_ENCODER=yes' ffbuild/config.mak
for filter in $(echo "$required_filters" | tr ',' ' '); do
    symbol=$(echo "$filter" | tr 'a-z' 'A-Z')
    grep -qx "CONFIG_${symbol}_FILTER=yes" ffbuild/config.mak || { echo "Missing filter: $filter" >&2; exit 1; }
done
for symbol in PNG_DECODER PNG_ENCODER LIBWEBP_ENCODER IMAGE2_DEMUXER IMAGE2_MUXER LAVFI_INDEV; do
    grep -qx "CONFIG_$symbol=yes" ffbuild/config.mak || { echo "Missing component: $symbol" >&2; exit 1; }
done
# Invalidate the previous release before replacing any runtime files. If
# installation or source collection fails, packaging must reject this tree.
rm -f "$out/ffmpeg-source.zip" "$out/LIBX264"
if [ "$platform" = android ]; then
    make -j "$jobs" SLIBNAME_WITH_MAJOR='$(SLIBNAME)' SLIB_INSTALL_NAME='$(SLIBNAME)' SLIB_INSTALL_LINKS= all
    destination="$out/jniLibs/arm64-v8a"
    mkdir -p "$destination"
    install -m 755 ffmpeg "$destination/libminirp_ffmpeg.so"
    install -m 755 ffprobe "$destination/libminirp_ffprobe.so"
    for library in libav*/*.so libsw*/*.so; do install -m 755 "$library" "$destination"; done
else
    make -j "$jobs"
    if [ "$platform" = windows ]; then
        install -m 755 ffmpeg.exe ffprobe.exe libav*/*-*.dll libsw*/*-*.dll "$out"
        cp "$mingw_notice" "$out/mingw-runtime-license.txt"
    elif [ "$platform" = macos ]; then
        install -m 755 ffmpeg ffprobe "$out"
        for library in libav*/*.dylib libsw*/*.dylib; do
            stem=${library%.dylib}
            case "${stem#*.}" in
                *.*|"$stem") ;;
                *) install -m 755 "$library" "$out" ;;
            esac
        done
    else
        install -m 755 ffmpeg ffprobe "$out"
        for library in libav*/*.so.* libsw*/*.so.*; do
            case "${library##*.so.}" in
                *.*) ;;
                *)
                    install -m 755 "$library" "$out"
                    # NASM can leave source filenames in local ELF symbols even
                    # in a release build. The dynamic export table is retained.
                    "$strip" --strip-unneeded "$out/${library##*/}"
                    ;;
            esac
        done
    fi
fi
cp "$source/COPYING.GPLv3" "$out/ffmpeg-license.txt"
registry=${VCPKG_ROOT:?set VCPKG_ROOT to the registry used for the filter dependencies}
bundle=$(mktemp -d "$work/filter-sources.XXXXXX")
archive=''
trap 'rm -rf -- "$bundle"; if [ -n "$archive" ]; then rm -f -- "$archive"; fi' EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
archive=$(mktemp "$out/.ffmpeg-source.XXXXXX")
python3 "$scripts/collect-dependencies.py" "$deps" "$registry" "${VCPKG_DOWNLOADS:-$registry/downloads}" "$bundle/filters"
cat "$bundle/filters/notices.txt" >> "$out/ffmpeg-license.txt"
archiver=tar
set -- --exclude-vcs
if [ "$platform" = macos ]; then
    archiver=/usr/bin/tar
    export COPYFILE_DISABLE=1
    set -- "$@" --uid 0 --gid 0 --uname root --gname wheel --options xz:compression-level=1
fi
XZ_OPT="-1 -T2" "$archiver" -cJf "$archive" "$@" \
    -C "$(dirname "$source")" "$(basename "$source")" -C "$(dirname "$x264")" "$(basename "$x264")" \
    -C "$scripts" build.sh dependencies.sh collect-dependencies.py prepare.py prepare-macos-ports.py asset_io.c asset_io.h asset_paths.h x264_asset_io.h \
    -C "$(dirname "$storage_script")" "$(basename "$storage_script")" \
    -C "$bundle" filters
chmod 644 "$archive"
mv -f "$archive" "$out/ffmpeg-source.tar.xz"
touch "$out/LIBX264"
