#!/bin/sh
set -eu
workspace=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$workspace"
format=${1:-deb}
output=$(realpath -m "${2:-artifacts/installers}")
case "$format" in
    deb|rpm) ;;
    *) echo "Usage: sh eng/package-linux.sh [deb|rpm] [output directory]" >&2; exit 2 ;;
esac
ffmpeg_runtime=${MINIRP_FFMPEG_RUNTIME:-"$workspace/artifacts/ffmpeg-complete-runtime/linux"}
if ! test -f "$ffmpeg_runtime/ffmpeg-source.zip" || ! test -s "$ffmpeg_runtime/ffmpeg-source.zip"; then
    echo "Packaging requires ffmpeg-source.zip. Run eng/ffmpeg/package-source.py after building all three runtimes." >&2
    exit 2
fi
if [ -z "${MINIRP_MANAGED_BUILD_STAGE:-}" ]; then
    case "$format" in deb) scratch_mib=6144 ;; rpm) scratch_mib=8192 ;; esac
    exec python3 "$workspace/eng/build-storage.py" run \
        --scratch "${MINIRP_BUILD_SCRATCH:-${TMPDIR:-/tmp}}" --scratch-mib "$scratch_mib" \
        --space 'checkout and web dependencies' "$workspace" 1024 \
        --space 'CEF SDK' "${MINIRP_CEF_SDK_CACHE:-$workspace/artifacts/browser-sdk}" 3072 \
        --space 'NuGet packages' "${NUGET_PACKAGES:-$HOME/.nuget/packages}" 1536 \
        --space 'npm cache' "${npm_config_cache:-$HOME/.npm}" 512 \
        --space 'package output' "$output" 1024 \
        -- sh "$workspace/eng/package-linux.sh" "$format" "$output"
fi
case "$format" in
    deb) command -v dpkg-deb >/dev/null ;;
    rpm) command -v rpmbuild >/dev/null ;;
esac
case "$(uname -m)" in
    x86_64) deb_arch=amd64; rpm_arch=x86_64; node_arch=x64 ;;
    aarch64) deb_arch=arm64; rpm_arch=aarch64; node_arch=arm64 ;;
    *) echo "Unsupported Linux architecture." >&2; exit 2 ;;
esac
if [ "$format" = deb ] && [ "$deb_arch" = amd64 ]; then
    command -v ar >/dev/null
    command -v xz >/dev/null
fi
if [ -z "${MINIRP_NODE_RUNTIME:-}" ]; then
    node_path=$(node -p 'process.execPath')
    MINIRP_NODE_RUNTIME=$(dirname "$(dirname "$node_path")")
fi
MINIRP_NODE_RUNTIME=$(realpath -m "$MINIRP_NODE_RUNTIME")
node_binary="$MINIRP_NODE_RUNTIME/bin/node"
node_license="$MINIRP_NODE_RUNTIME/LICENSE"
if ! test -x "$node_binary" || ! test -f "$node_license" ||
    ! "$node_binary" -e 'if (process.platform !== "linux" || process.arch !== process.argv[1] ||
        !process.release.lts || Number(process.versions.node.split(".")[0]) !== 26) process.exit(1)' "$node_arch"; then
    echo "Set MINIRP_NODE_RUNTIME to an official Linux Node.js 26 LTS distribution for this architecture with bin/node and LICENSE." >&2
    exit 2
fi
version=$(dotnet msbuild src/MiniRP.Desktop/MiniRP.Desktop.csproj -getProperty:Version)
stage=$MINIRP_MANAGED_BUILD_STAGE
payload="$stage/payload"
PATH="$MINIRP_NODE_RUNTIME/bin:$PATH" MINIRP_DESKTOP_NO_SYMBOLS=1 sh eng/build-desktop.sh "$payload/usr/lib/minirp"
v8="$payload/usr/lib/minirp/ClearScriptV8.linux-$node_arch.so"
for file in "$v8" "$v8.pem" "$v8.sig"; do
    test -s "$file" || { echo "Missing ClearScript native library or signature file." >&2; exit 1; }
done
if ! test -x "$payload/usr/lib/minirp/ffmpeg/ffmpeg" || ! test -x "$payload/usr/lib/minirp/ffmpeg/ffprobe"; then
    echo "Build the shared FFmpeg runtime before packaging MiniRP." >&2
    exit 2
fi
install -m 755 "$node_binary" "$payload/usr/lib/minirp/browser/node"
# Strip only the staged Node executable. Keep signed native libraries byte-for-byte intact.
strip --strip-unneeded "$payload/usr/lib/minirp/browser/node"
"$payload/usr/lib/minirp/browser/node" -e 'require(process.argv[1]).chromium.executablePath()' "$payload/usr/lib/minirp/node_modules/playwright"
install -m 644 "$node_license" "$payload/usr/lib/minirp/browser/node-LICENSE.txt"
find "$payload" -name '*.pdb' -delete
install -D -m 755 eng/packaging/minirp "$payload/usr/bin/minirp"
install -D -m 644 eng/packaging/minirp.desktop "$payload/usr/share/applications/minirp.desktop"
install -D -m 644 assets/branding/launcher.png "$payload/usr/share/icons/hicolor/256x256/apps/minirp.png"
mkdir -p "$output"

if [ "$format" = deb ]; then
    install -D -m 644 LICENSE "$payload/usr/share/doc/minirp/copyright"
    mkdir "$payload/DEBIAN"
    cat > "$payload/DEBIAN/control" <<EOF
Package: minirp
Version: $version
Section: utils
Priority: optional
Architecture: $deb_arch
Maintainer: MiniRP
Depends: libc6 (>= 2.38), libgcc-s1, libstdc++6 (>= 13.2), libgomp1, libva2, libva-drm2, zlib1g, libssl3t64 | libssl3, libicu78 | libicu76 | libicu74 | libicu72 | libicu70
Recommends: xdg-utils, zenity, libgtk-3-0t64 | libgtk-3-0, libnss3, libnspr4, libcups2t64 | libcups2, libgbm1, libasound2t64 | libasound2, ffmpeg, poppler-utils, img2pdf
Description: MiniRP chat workspace
 MiniRP desktop app with a local WebUI.
EOF
    name="minirp_${version}_${deb_arch}.deb"
    if [ "$deb_arch" = amd64 ]; then
        # Use XZ's reversible x86 branch filter on the archive. This compresses V8
        # machine code without modifying the signed ELF or adding an install hook.
        mkdir "$stage/deb"
        dpkg-deb -Znone --root-owner-group --build "$payload" "$stage/deb/plain.deb"
        (
            cd "$stage/deb"
            ar x plain.deb debian-binary control.tar data.tar
            unset XZ_DEFAULTS XZ_OPT
            xz -T1 -9 control.tar
            xz -T1 --x86 --lzma2=preset=9 data.tar
            ar rcD "../$name" debian-binary control.tar.xz data.tar.xz
        )
    else
        dpkg-deb -Zxz -z9 --threads-max=2 --root-owner-group --build "$payload" "$stage/$name"
    fi
    cp "$stage/$name" "$output/"
else
    install -D -m 644 LICENSE "$payload/usr/share/licenses/minirp/LICENSE"
    rpmbuild -bb --target "$rpm_arch" --buildroot "$stage/rpm-root" \
        --define "_topdir $stage/rpm" --define "_rpmdir $stage/rpm-output" \
        --define "_tmppath $stage/temp" \
        --define "minirp_version $version" --define "minirp_payload $payload" eng/packaging/MiniRP.spec
    cp -R "$stage/rpm-output/." "$output/"
fi
