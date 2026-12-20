#!/bin/sh
# Remove the Darwin linker debug map from the project's own release library.
set -eu
core=${1:?Specify the staged NativeAOT Core library.}
test "$(uname -s):$(uname -m)" = Darwin:arm64
test "$(basename "$core")" = libminirpcore.dylib
test -f "$core"
xcrun lipo -verify_arch arm64 "$core"
before=$(xcrun nm -gUj "$core" | LC_ALL=C sort)
test -n "$before"
xcrun strip -S "$core"
after=$(xcrun nm -gUj "$core" | LC_ALL=C sort)
if [ "$before" != "$after" ]; then
    echo 'Stripping the NativeAOT Core changed its exported symbols.' >&2
    exit 1
fi
for path in "${PWD:-}" "${HOME:-}"; do
    if [ -n "$path" ] && [ "$path" != / ] && LC_ALL=C grep -a -F -q -- "$path" "$core"; then
        echo 'The stripped NativeAOT Core still contains a local build path.' >&2
        exit 1
    fi
done
codesign --force --sign - "$core"
codesign --verify --strict "$core"
