#!/bin/sh
set -eu
workspace=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$workspace"
case "$(uname -m)" in
    x86_64) runtime=linux-x64 ;;
    aarch64) runtime=linux-arm64 ;;
    *) echo "Unsupported Linux architecture." >&2; exit 2 ;;
esac
output=$(realpath -m "${1:-$workspace/artifacts/desktop/$runtime}")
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
    python3 eng/build-storage.py check --space 'checkout and build intermediates' "$workspace" 4096 \
        --space 'desktop output' "$output" 2048 --space 'compiler temporary files' "${TMPDIR:-/tmp}" 1024 \
        --space 'CEF SDK' "${MINIRP_CEF_SDK_CACHE:-$workspace/artifacts/browser-sdk}" 3072 \
        --space 'NuGet packages' "$nuget_root" 1536 --space 'npm cache' "${npm_config_cache:-$HOME/.npm}" 512
fi
dotnet publish src/MiniRP.Core -r "$runtime" -c Release -o "$native" --artifacts-path "$build_intermediates" "$@"
dotnet publish src/MiniRP.Desktop -r "$runtime" -c Release --self-contained true -o "$output" --artifacts-path "$build_intermediates" "$@"
cp "$native/libminirpcore.so" "$output/"
cp "$nuget_root/sqlitepclraw.lib.e_sqlite3/3.53.3/runtimes/$runtime/native/libe_sqlite3.so" "$output/"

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
python3 eng/browser/cef/build.py "$output/browser"

curl_runtime=${MINIRP_CURL_RUNTIME:-"$workspace/artifacts/curl-runtime/linux"}
if [ -f "$curl_runtime/minirp-curl" ]; then
    install -D -m 755 "$curl_runtime/minirp-curl" "$output/curl/minirp-curl"
    find "$curl_runtime" -maxdepth 1 -name '*-license.txt' -exec cp '{}' "$output/curl/" ';'
fi
ffmpeg_runtime=${MINIRP_FFMPEG_RUNTIME:-"$workspace/artifacts/ffmpeg-complete-runtime/linux"}
if [ -d "$ffmpeg_runtime" ]; then
    test -x "$ffmpeg_runtime/ffmpeg"
    test -x "$ffmpeg_runtime/ffprobe"
    archive=ffmpeg-source.tar.xz
    attachment=ffmpeg-source-linux.tar.xz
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
    find "$ffmpeg_runtime/." -mindepth 1 -maxdepth 1 ! -name ffmpeg-source.tar.xz ! -name ffmpeg-source.zip -exec cp -Rt "$output/ffmpeg/" {} +
    digest=$(sha256sum < "$ffmpeg_runtime/$archive")
    printf '%s  %s\n' "${digest%% *}" "$attachment" > "$output/ffmpeg/ffmpeg-source.sha256"
fi
container_image=${MINIRP_CONTAINER_IMAGE:-"$workspace/artifacts/container-image"}
if [ -f "$container_image/ROOM_VM" ]; then
    test -f "$container_image/HOST_FFMPEG" || { echo "Rebuild the Alpine image without FFmpeg." >&2; exit 1; }
    inputs=$(sha256sum eng/container/init eng/container/guest.py "$container_image/initrd.img" "$container_image/root.squashfs")
    if [ ! -f "$container_image/guest.sha256" ] || [ "$(cat "$container_image/guest.sha256")" != "$(printf '%s\n' "$inputs" | cut -d' ' -f1)" ]; then
        echo "Rebuild the Alpine image with the current guest scripts." >&2
        exit 1
    fi
    mkdir -p "$output/container-image"
    for name in kernel initrd.img root.squashfs SHA256SUMS ROOM_VM; do
        cp "$container_image/$name" "$output/container-image/"
    done
fi
if [ -n "${MINIRP_QEMU_RUNTIME:-}" ]; then
    mkdir -p "$output/qemu"
    cp -R "$MINIRP_QEMU_RUNTIME/." "$output/qemu/"
fi
