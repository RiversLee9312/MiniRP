#!/bin/sh
set -eu
source_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
if [ "$(uname -s):$(uname -m)" != Darwin:arm64 ]; then
    echo 'Use an Apple Silicon macOS build host.' >&2
    exit 2
fi
output=${1:?Specify the desktop media output directory.}
mkdir -p "$output"
xcrun clang -arch arm64 -mmacosx-version-min=15.0 -fobjc-arc -O2 \
    "-ffile-prefix-map=$source_dir=/_/MiniRP/Media" \
    -framework Foundation -framework CoreGraphics -framework ImageIO \
    "$source_dir/pdf.m" -o "$output/minirp-pdf"
codesign --force --sign - "$output/minirp-pdf"
codesign --verify --strict "$output/minirp-pdf"
