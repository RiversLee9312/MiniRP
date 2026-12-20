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
# Reuse an explicitly supplied desktop build when creating both installer
# formats from the same verified host payload. The normal entry builds it.
if [ -n "${MINIRP_LINUX_DESKTOP_PREBUILT:-}" ]; then
    prebuilt=$(realpath "$MINIRP_LINUX_DESKTOP_PREBUILT")
    test -f "$prebuilt/minirp.deps.json"
    test "$prebuilt" != "$(realpath -m "$payload/usr/lib/minirp")"
    python3 - "$prebuilt/minirp.deps.json" "$version" <<'PY_VERSION'
import json
import sys
with open(sys.argv[1], encoding="utf-8") as source:
    libraries = json.load(source)["libraries"]
if f"minirp/{sys.argv[2]}" not in libraries:
    raise SystemExit("The prebuilt Linux desktop has a different version.")
PY_VERSION
    mkdir -p "$payload/usr/lib/minirp"
    cp -a "$prebuilt/." "$payload/usr/lib/minirp/"
else
    PATH="$MINIRP_NODE_RUNTIME/bin:$PATH" MINIRP_DESKTOP_NO_SYMBOLS=1 sh eng/build-desktop.sh "$payload/usr/lib/minirp"
fi
image="$payload/usr/lib/minirp/container-image"
for marker in ROOM_VM ARM64_VIRT HOST_FFMPEG LAYERFS_WORKSPACE SHA256SUMS; do
    test -f "$image/$marker" || { echo "Build the shared ARM64 Alpine image before packaging MiniRP." >&2; exit 1; }
done
# A distro QEMU package supplies the executable when MiniRP does not carry
# a native runtime. For the minimal bundled build, declare its linked host
# libraries directly and avoid pulling a second full emulator into the package.
qemu_bundled=0
qemu_glib=0
qemu_slirp=0
qemu_depends=''
qemu_recommends=', qemu-system-arm'
qemu="$payload/usr/lib/minirp/qemu/qemu-system-aarch64"
if [ -x "$qemu" ]; then
    qemu_bundled=1
    qemu_recommends=''
    needed=$(readelf -d "$qemu")
    if printf '%s\n' "$needed" | grep -Fq '[libglib-2.0.so.0]'; then
        qemu_glib=1
        qemu_depends="$qemu_depends, libglib2.0-0t64 | libglib2.0-0"
    fi
    if printf '%s\n' "$needed" | grep -Fq '[libslirp.so.0]'; then
        qemu_slirp=1
        qemu_depends="$qemu_depends, libslirp0"
    fi
fi
v8="$payload/usr/lib/minirp/ClearScriptV8.linux-$node_arch.so"
for file in "$v8" "$v8.pem" "$v8.sig"; do
    test -s "$file" || { echo "Missing ClearScript native library or signature file." >&2; exit 1; }
done
if ! test -x "$payload/usr/lib/minirp/curl/minirp-curl"; then
    echo "Build the native Curl runtime before packaging MiniRP." >&2
    exit 2
fi
if ! test -x "$payload/usr/lib/minirp/ffmpeg/ffmpeg" || ! test -x "$payload/usr/lib/minirp/ffmpeg/ffprobe"; then
    echo "Build the shared FFmpeg runtime before packaging MiniRP." >&2
    exit 2
fi
source_digest=$(sha256sum "$ffmpeg_runtime/ffmpeg-source.zip" | cut -d ' ' -f1)
if [ "$(cut -d ' ' -f1 "$payload/usr/lib/minirp/ffmpeg/ffmpeg-source.sha256")" != "$source_digest" ]; then
    echo "The desktop FFmpeg build does not match its corresponding source archive." >&2
    exit 2
fi
(cd "$image" && sha256sum -c SHA256SUMS)
layerfs_runtime=${MINIRP_LAYERFS_RUNTIME:-"$workspace/artifacts/layerfs-runtime/linux"}
python3 eng/container/layerfs/stage-runtime.py "$layerfs_runtime" "$payload/usr/lib/minirp/layerfs" linux --verify-only
if [ -n "${MINIRP_LINUX_DESKTOP_PREBUILT:-}" ]; then
    container_image=${MINIRP_CONTAINER_IMAGE:-"$workspace/artifacts/container-image"}
    cmp "$image/SHA256SUMS" "$container_image/SHA256SUMS"
    inputs=$(sha256sum eng/container/init eng/container/guest.py "$container_image/initrd.img" "$container_image/root.squashfs")
    test "$(cat "$container_image/guest.sha256")" = "$(printf '%s\n' "$inputs" | cut -d ' ' -f1)"
    curl_runtime=${MINIRP_CURL_RUNTIME:-"$workspace/artifacts/curl-runtime/linux"}
    cmp "$payload/usr/lib/minirp/curl/minirp-curl" "$curl_runtime/minirp-curl"
    if [ -n "${MINIRP_QEMU_RUNTIME:-}" ]; then
        cmp "$qemu" "$MINIRP_QEMU_RUNTIME/qemu-system-aarch64"
    fi
    for binary in "$ffmpeg_runtime/ffmpeg" "$ffmpeg_runtime/ffprobe" "$ffmpeg_runtime/"*.so.*; do
        cmp "$payload/usr/lib/minirp/ffmpeg/${binary##*/}" "$binary"
    done
fi
install -m 755 "$node_binary" "$payload/usr/lib/minirp/browser/node"
# Strip only the staged Node executable. Keep signed native libraries byte-for-byte intact.
strip --strip-unneeded "$payload/usr/lib/minirp/browser/node"
"$payload/usr/lib/minirp/browser/node" -e 'require(process.argv[1]).chromium.executablePath()' "$payload/usr/lib/minirp/node_modules/playwright"
install -m 644 "$node_license" "$payload/usr/lib/minirp/browser/node-LICENSE.txt"
nuget_root=${NUGET_PACKAGES:-"$HOME/.nuget/packages"}
python3 eng/packaging/copy-dotnet-notices.py "$payload/usr/lib/minirp/minirp.deps.json" \
    "$workspace/src/MiniRP.Core/packages.lock.json" "$nuget_root" "$payload/usr/lib/minirp/licenses" "linux-$node_arch"
find "$payload" -name '*.pdb' -delete
install -D -m 755 eng/packaging/minirp "$payload/usr/bin/minirp"
install -D -m 644 eng/packaging/minirp.desktop "$payload/usr/share/applications/minirp.desktop"
install -D -m 644 assets/branding/launcher.png "$payload/usr/share/icons/hicolor/256x256/apps/minirp.png"
# Sources on a Windows-mounted build/cache filesystem may appear as 0777.
# Installed application files must never be writable by unrelated users.
find "$payload" \( -type f -o -type d \) -exec chmod go-w '{}' +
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
Depends: libc6 (>= 2.38), libgcc-s1, libstdc++6 (>= 13.2), libatomic1, libgomp1, libva2, libva-drm2, libldap2, ca-certificates, zlib1g, libssl3t64 | libssl3, libicu78 | libicu76 | libicu74 | libicu72 | libicu70$qemu_depends
Recommends: xdg-utils, zenity, libgtk-3-0t64 | libgtk-3-0, libnss3, libnspr4, libcups2t64 | libcups2, libgbm1, libasound2t64 | libasound2, ffmpeg, poppler-utils, img2pdf$qemu_recommends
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
        --define "minirp_version $version" --define "minirp_payload $payload" \
        --define "minirp_qemu_bundled $qemu_bundled" --define "minirp_qemu_glib $qemu_glib" \
        --define "minirp_qemu_slirp $qemu_slirp" eng/packaging/MiniRP.spec
    cp -R "$stage/rpm-output/." "$output/"
fi
