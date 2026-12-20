#!/bin/sh
# Assemble a locally runnable arm64 app from the normal desktop publish.
set -eu
workspace=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
cd "$workspace"
test "$(uname -s):$(uname -m)" = Darwin:arm64 || { echo "Use an Apple Silicon macOS build host." >&2; exit 2; }
output=$(python3 -c 'import pathlib, sys; print(pathlib.Path(sys.argv[1]).resolve())' "${1:-artifacts/installers}")
bundle="$output/MiniRP.app"
if [ -e "$bundle" ]; then echo "Choose an output directory without MiniRP.app." >&2; exit 2; fi

if [ -z "${MINIRP_MANAGED_BUILD_STAGE:-}" ]; then
    exec python3 "$workspace/eng/build-storage.py" run \
        --scratch "${MINIRP_BUILD_SCRATCH:-${TMPDIR:-/tmp}}" --scratch-mib 6144 \
        --space 'checkout and web dependencies' "$workspace" 1024 \
        --space 'NuGet packages' "${NUGET_PACKAGES:-$HOME/.nuget/packages}" 1536 \
        --space 'npm cache' "${npm_config_cache:-$HOME/.npm}" 512 \
        --space 'app output' "$output" 2048 \
        -- sh "$workspace/eng/package-macos.sh" "$output"
fi

if [ -z "${MINIRP_NODE_RUNTIME:-}" ]; then
    node_path=$(node -p 'process.execPath')
    MINIRP_NODE_RUNTIME=$(dirname "$(dirname "$node_path")")
fi
node_binary="$MINIRP_NODE_RUNTIME/bin/node"
node_license="$MINIRP_NODE_RUNTIME/LICENSE"
if ! test -x "$node_binary" || ! test -f "$node_license" ||
    ! "$node_binary" -e 'if (process.platform !== "darwin" || process.arch !== "arm64" ||
       !process.release.lts || Number(process.versions.node.split(".")[0]) !== 26) process.exit(1)'; then
    echo "Set MINIRP_NODE_RUNTIME to an official macOS ARM64 Node.js 26 LTS distribution with bin/node and LICENSE." >&2
    exit 2
fi

stage=$MINIRP_MANAGED_BUILD_STAGE
app="$stage/MiniRP.app"
payload="$app/Contents/Resources/runtime"
resources="$app/Contents/Resources"
mkdir -p "$payload" "$resources"
PATH="$MINIRP_NODE_RUNTIME/bin:$PATH" MINIRP_DESKTOP_NO_SYMBOLS=1 MINIRP_MACOS_BUNDLE_HOST=1 sh eng/build-desktop.sh "$payload"

# Keep the packaged Node and ClearScript Mach-O binaries intact.
install -m 755 "$node_binary" "$payload/browser/node"
install -m 644 "$node_license" "$payload/browser/node-LICENSE.txt"
test -s "$payload/ClearScriptV8.osx-arm64.dylib" || { echo "Missing ClearScript native library." >&2; exit 1; }
find "$payload" -name '*.pdb' -delete

if [ "${MINIRP_MACOS_BUNDLE_CHROMIUM:-}" = 1 ]; then
    PLAYWRIGHT_BROWSERS_PATH="$payload/browser/playwright-browsers" \
        "$payload/browser/node" "$payload/node_modules/playwright/cli.js" install --no-shell chromium
    # Playwright records absolute installation paths for cache management.
    # The bundled revision directories are relocatable without that metadata.
    rm -rf "$payload/browser/playwright-browsers/.links"
fi

nuget_root=${NUGET_PACKAGES:-"$HOME/.nuget/packages"}
python3 eng/packaging/copy-dotnet-notices.py "$payload/minirp.deps.json" "$workspace/src/MiniRP.Core/packages.lock.json" "$nuget_root" "$resources/Licenses" osx-arm64
for binary in minirp libminirpcore.dylib libe_sqlite3.dylib ClearScriptV8.osx-arm64.dylib browser/node \
    browser/libminirp-webkit.dylib media/minirp-pdf; do
    lipo -verify_arch arm64 "$payload/$binary"
done
codesign --verify --strict "$payload/browser/libminirp-webkit.dylib"
codesign --verify --strict "$payload/media/minirp-pdf"
if [ "${MINIRP_MACOS_COMPAT_EXEC:-0}" = 1 ]; then
    lipo -verify_arch arm64 "$payload/process/minirp-exec"
    codesign --verify --strict "$payload/process/minirp-exec"
fi

version=$(dotnet msbuild src/MiniRP.Desktop/MiniRP.Desktop.csproj -getProperty:Version)
cat > "$app/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
    <key>CFBundleName</key><string>MiniRP</string>
    <key>CFBundleDisplayName</key><string>MiniRP</string>
    <key>CFBundleIdentifier</key><string>com.minirp.desktop</string>
    <key>CFBundleExecutable</key><string>minirp</string>
    <key>CFBundleShortVersionString</key><string>$version</string>
    <key>CFBundleVersion</key><string>$version</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleIconFile</key><string>MiniRP.icns</string>
    <key>LSMinimumSystemVersion</key><string>15.0</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSAppTransportSecurity</key><dict>
        <key>NSExceptionDomains</key><dict>
            <key>127.0.0.1</key><dict>
                <key>NSExceptionAllowsInsecureHTTPLoads</key><true/>
            </dict>
        </dict>
    </dict>
</dict></plist>
EOF
plutil -lint "$app/Contents/Info.plist"
cp "$payload/browser/MiniRP.icns" "$resources/MiniRP.icns"
"$node_binary" eng/package-macos-layout.mjs "$app"
sh eng/package-macos-sign.sh "$app"
if [ -d "$payload/ffmpeg" ]; then
    "$app/Contents/Helpers/node" eng/ffmpeg/verify-macos.mjs "$payload/ffmpeg"
fi
if [ -x "$payload/qemu/qemu-system-aarch64" ]; then
    if [ "${MINIRP_MACOS_COMPAT_EXEC:-0}" = 1 ]; then
        "$app/Contents/Helpers/node" eng/container/verify-macos.mjs "$payload/qemu/qemu-system-aarch64" "$payload/process/minirp-exec"
    else
        "$app/Contents/Helpers/node" eng/container/verify-macos.mjs "$payload/qemu/qemu-system-aarch64"
    fi
fi
mkdir -p "$output"
ditto "$app" "$bundle"
codesign --verify --deep --strict "$bundle"
printf '%s\n' "$bundle"
