#!/bin/sh
set -eu
workspace=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$workspace"
case "$(uname -s):$(uname -m)" in
    Linux:x86_64) runtime=linux-x64 ;;
    Linux:aarch64) runtime=linux-arm64 ;;
    Darwin:arm64) runtime=osx-arm64 ;;
    *) echo "Unsupported desktop OS or architecture." >&2; exit 2 ;;
esac
output=$(python3 -c 'import pathlib, sys; print(pathlib.Path(sys.argv[1]).resolve())' "${1:-$workspace/artifacts/desktop/$runtime}")
platform=linux
suffix=so
if [ "$runtime" = osx-arm64 ]; then
    platform=macos
    suffix=dylib
fi
compat_exec=false
case "${MINIRP_MACOS_COMPAT_EXEC:-0}" in
    0) ;;
    1) test "$platform" = macos || { echo 'The macOS compatibility launcher requires macOS.' >&2; exit 2; }; compat_exec=true ;;
    *) echo 'MINIRP_MACOS_COMPAT_EXEC must be 0 or 1.' >&2; exit 2 ;;
esac
bundle_host=false
if [ "$platform" = macos ] && [ "${MINIRP_MACOS_BUNDLE_HOST:-0}" = 1 ]; then bundle_host=true; fi
sha256_files() {
    if [ "$platform" = macos ]; then shasum -a 256 "$@"; else sha256sum "$@"; fi
}
native="$workspace/artifacts/native/$runtime"
build_intermediates="$workspace/artifacts/dotnet-$runtime"
nuget_root=${NUGET_PACKAGES:-"$HOME/.nuget/packages"}
set --
if [ "${MINIRP_DESKTOP_NO_SYMBOLS:-}" = 1 ]; then
    build_intermediates="$build_intermediates-package"
    set -- -p:DebugType=none "-p:PathMap=$workspace=/_/MiniRP"
fi
if [ -n "${MINIRP_MANAGED_BUILD_STAGE:-}" ]; then
    native="$MINIRP_MANAGED_BUILD_STAGE/native"
    build_intermediates="$MINIRP_MANAGED_BUILD_STAGE/dotnet"
else
    check_storage() {
        python3 eng/build-storage.py check --space 'checkout and build intermediates' "$workspace" 4096 \
            --space 'desktop output' "$output" 2048 --space 'compiler temporary files' "${TMPDIR:-/tmp}" 1024 \
            --space 'NuGet packages' "$nuget_root" 1536 --space 'npm cache' "${npm_config_cache:-$HOME/.npm}" 512 "$@"
    }
    if [ "$platform" = linux ]; then
        check_storage --space 'CEF SDK' "${MINIRP_CEF_SDK_CACHE:-$workspace/artifacts/browser-sdk}" 3072
    else
        check_storage
    fi
fi
dotnet publish src/MiniRP.Core -r "$runtime" -c Release -o "$native" --artifacts-path "$build_intermediates" "$@"
dotnet publish src/MiniRP.Desktop -r "$runtime" -c Release --self-contained true -o "$output" --artifacts-path "$build_intermediates" "$@" "-p:MiniRPMacOSCompatibilityExec=$compat_exec" "-p:MiniRPMacOSBundleHost=$bundle_host"
cp "$native/libminirpcore.$suffix" "$output/"
cp "$nuget_root/sqlitepclraw.lib.e_sqlite3/3.53.3/runtimes/$runtime/native/libe_sqlite3.$suffix" "$output/"
if [ "$platform" = macos ] && [ "${MINIRP_DESKTOP_NO_SYMBOLS:-}" = 1 ]; then
    sh eng/strip-macos-core.sh "$output/libminirpcore.dylib"
fi

if [ -n "${MINIRP_WEB_PREBUILT:-}" ]; then
    test -f "$MINIRP_WEB_PREBUILT/index.html"
    test -f "$MINIRP_WEB_PREBUILT/openui/index.html"
    mkdir -p "$output/wwwroot"
    cp -R "$MINIRP_WEB_PREBUILT/." "$output/wwwroot/"
else
    web="$workspace/apps/desktop-web"
    openui="$workspace/apps/android/genui"
    npm ci --prefix "$web" --ignore-scripts --no-audit --no-fund
    npm ci --prefix "$openui" --ignore-scripts --no-audit --no-fund
    node "$web/node_modules/vite/bin/vite.js" build "$web" --outDir "$output/wwwroot"
    node "$openui/build.mjs" "$output/wwwroot" --desktop
fi

cp package.json package-lock.json .env.example README.md LICENSE THIRD_PARTY_NOTICES.md "$output/"
npm ci --prefix "$output" --omit=dev --ignore-scripts --no-audit --no-fund
if [ "$platform" = linux ]; then
    python3 eng/browser/cef/build.py "$output/browser"
else
    sh eng/browser/macos/build.sh "$output/browser"
    sh eng/media/macos/build.sh "$output/media"
    if [ "$compat_exec" = true ]; then sh eng/process/macos/build.sh "$output/process"; fi
fi

curl_runtime=${MINIRP_CURL_RUNTIME:-"$workspace/artifacts/curl-runtime/$platform"}
if [ -f "$curl_runtime/minirp-curl" ]; then
    mkdir -p "$output/curl"
    install -m 755 "$curl_runtime/minirp-curl" "$output/curl/minirp-curl"
    find "$curl_runtime" -maxdepth 1 -name '*-license.txt' -exec cp '{}' "$output/curl/" ';'
    if [ "$platform" = macos ]; then
        for notice in mozilla-ca-cacert.pem mozilla-ca-license.txt mozilla-ca-source.txt; do
            if ! test -s "$curl_runtime/$notice"; then
                echo 'Rebuild the macOS Curl runtime with its certificate source and license.' >&2
                exit 1
            fi
            install -m 644 "$curl_runtime/$notice" "$output/curl/$notice"
        done
        lipo -verify_arch arm64 "$output/curl/minirp-curl"
        "$output/curl/minirp-curl" --version >/dev/null
    fi
fi
ffmpeg_runtime=${MINIRP_FFMPEG_RUNTIME:-"$workspace/artifacts/ffmpeg-complete-runtime/$platform"}
if [ -d "$ffmpeg_runtime" ]; then
    test -x "$ffmpeg_runtime/ffmpeg"
    test -x "$ffmpeg_runtime/ffprobe"
    archive=ffmpeg-source.tar.xz
    attachment=ffmpeg-source-$platform.tar.xz
    if test -f "$ffmpeg_runtime/ffmpeg-source.zip"; then
        archive=ffmpeg-source.zip
        attachment=$archive
    fi
    test -f "$ffmpeg_runtime/$archive"
    test -f "$ffmpeg_runtime/ffmpeg-license.txt"
    test -f "$ffmpeg_runtime/LIBX264"
    mkdir -p "$output/ffmpeg"
    if [ "$ffmpeg_runtime" -ef "$output/ffmpeg" ]; then echo "Use a separate FFmpeg runtime directory." >&2; exit 1; fi
    rm -f "$output/ffmpeg/ffmpeg-source.tar.xz" "$output/ffmpeg/ffmpeg-source.zip"
    find "$ffmpeg_runtime/." -mindepth 1 -maxdepth 1 ! -name ffmpeg-source.tar.xz ! -name ffmpeg-source.zip -exec cp -R {} "$output/ffmpeg/" \;
    digest=$(sha256_files < "$ffmpeg_runtime/$archive")
    printf '%s  %s\n' "${digest%% *}" "$attachment" > "$output/ffmpeg/ffmpeg-source.sha256"
    if [ "$platform" = macos ]; then
        for binary in "$output/ffmpeg/ffmpeg" "$output/ffmpeg/ffprobe" "$output/ffmpeg/"*.dylib; do
            lipo -verify_arch arm64 "$binary"
            codesign --verify --strict "$binary"
        done
        "$output/ffmpeg/ffmpeg" -version >/dev/null
        "$output/ffmpeg/ffprobe" -version >/dev/null
    fi
fi
container_image=${MINIRP_CONTAINER_IMAGE:-"$workspace/artifacts/container-image"}
if [ -f "$container_image/ROOM_VM" ]; then
    test -f "$container_image/ARM64_VIRT" && test -f "$container_image/HOST_FFMPEG" && test -f "$container_image/LAYERFS_WORKSPACE" || { echo "Rebuild the ARM64 Alpine image without FFmpeg." >&2; exit 1; }
    inputs=$(sha256_files eng/container/init eng/container/guest.py "$container_image/initrd.img" "$container_image/root.squashfs")
    if [ ! -f "$container_image/guest.sha256" ] || [ "$(cat "$container_image/guest.sha256")" != "$(printf '%s\n' "$inputs" | cut -d' ' -f1)" ]; then
        echo "Rebuild the Alpine image with the current guest scripts." >&2
        exit 1
    fi
    mkdir -p "$output/container-image"
    for name in kernel initrd.img root.squashfs SHA256SUMS ROOM_VM ARM64_VIRT HOST_FFMPEG LAYERFS_WORKSPACE; do
        cp "$container_image/$name" "$output/container-image/"
    done
fi
if [ -n "${MINIRP_QEMU_RUNTIME:-}" ]; then
    test -x "$MINIRP_QEMU_RUNTIME/qemu-system-aarch64" || { echo "Build the ARM64 guest QEMU runtime first." >&2; exit 1; }
    if [ -e "$output/qemu/qemu-system-x86_64" ] || [ -d "$output/qemu/firmware" ]; then
        echo "Use a fresh desktop output directory for the ARM64 guest." >&2
        exit 1
    fi
    mkdir -p "$output/qemu"
    cp -R "$MINIRP_QEMU_RUNTIME/." "$output/qemu/"
    if [ "$platform" = macos ] && [ "$compat_exec" = true ]; then
        node eng/container/verify-macos.mjs "$output/qemu/qemu-system-aarch64" "$output/process/minirp-exec"
    else
        node eng/container/verify-macos.mjs "$output/qemu/qemu-system-aarch64"
    fi
fi

layerfs_runtime=${MINIRP_LAYERFS_RUNTIME:-"$workspace/artifacts/layerfs-runtime/$platform"}
python3 eng/container/layerfs/stage-runtime.py "$layerfs_runtime" "$output/layerfs" "$platform"
