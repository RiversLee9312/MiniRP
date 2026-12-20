#!/bin/sh
set -eu
source_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ "$(uname -s)" != Darwin ] || [ "$(uname -m)" != arm64 ]; then
    echo 'The MiniRP WebKit window requires Apple Silicon macOS.' >&2
    exit 2
fi
output=${1:?Specify the desktop browser output directory.}
mkdir -p "$output"
library="$output/libminirp-webkit.dylib"
xcrun clang -arch arm64 -mmacosx-version-min=15.0 -fobjc-arc -O2 -fvisibility=hidden -dynamiclib \
    "-ffile-prefix-map=$source_dir=/_/MiniRP/WebKit" \
    -Wl,-install_name,@rpath/libminirp-webkit.dylib \
    -framework Cocoa -framework CoreFoundation -framework WebKit "$source_dir/main.m" -o "$library"
codesign --force --sign - "$library"
codesign --verify --strict "$library"

branding="$source_dir/../../../assets/branding/launcher-1024.png"
iconset=$(mktemp -d)/MiniRP.iconset
mkdir "$iconset"
trap 'rm -r "$iconset"; rmdir "$(dirname "$iconset")"' EXIT HUP INT TERM
for size in 16 32 128 256 512; do
    sips -z "$size" "$size" "$branding" --out "$iconset/icon_${size}x${size}.png" >/dev/null
    double=$((size * 2))
    sips -z "$double" "$double" "$branding" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil --convert icns --output "$output/MiniRP.icns" "$iconset"

# Optional standalone host for compatibility with older local launcher scripts.
if [ "${MINIRP_BUILD_LEGACY_MAC_HELPER:-}" = 1 ]; then
    bundle="$output/MiniRP Window.app"
    mkdir -p "$bundle/Contents/MacOS" "$bundle/Contents/Resources"
    cp "$source_dir/Info.plist" "$bundle/Contents/Info.plist"
    cp "$output/MiniRP.icns" "$bundle/Contents/Resources/MiniRP.icns"
    xcrun clang -arch arm64 -mmacosx-version-min=15.0 -fobjc-arc -O2 -DMINIRP_STANDALONE_WINDOW \
        "-ffile-prefix-map=$source_dir=/_/MiniRP/WebKit" \
        -framework Cocoa -framework CoreFoundation -framework WebKit "$source_dir/main.m" -o "$bundle/Contents/MacOS/minirp-webkit"
    codesign --force --sign - "$bundle"
    codesign --verify --strict "$bundle"
fi
