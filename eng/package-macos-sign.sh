#!/bin/sh
set -eu
app=${1:?Specify the staged macOS application bundle.}
case "$app" in *.app) ;; *) echo 'Expected a staged .app bundle.' >&2; exit 2;; esac
test -f "$app/Contents/MacOS/minirp"
test -d "$app/Contents/Frameworks"
test -d "$app/Contents/Helpers"
# The staged bundle contains public application files. Normalize file modes before
# signing so the archive is usable when unpacked by a different local account.
find "$app" -type d -exec chmod 755 {} +
find "$app" -type f -perm -100 -exec chmod 755 {} +
find "$app" -type f ! -perm -100 -exec chmod 644 {} +
# Verify every nested code object before sealing the app. Keep the original vendor
# signatures, and use a local ad-hoc signature for the outer application only.
for directory in "$app/Contents/Frameworks" "$app/Contents/Helpers"; do
    for item in "$directory"/*; do
        if [ -L "$item" ]; then continue; fi
        codesign --verify --deep --strict "$item"
    done
done
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
