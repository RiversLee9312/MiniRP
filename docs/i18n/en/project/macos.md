# macOS (Apple Silicon)

<!-- doc-languages -->
[简体中文](../../../project/macos.md) · [繁體中文](../../zh-TW/project/macos.md) · **English** · [日本語](../../ja/project/macos.md) · [한국어](../../ko/project/macos.md) · [Español](../../es/project/macos.md) · [Français](../../fr/project/macos.md) · [Deutsch](../../de/project/macos.md)
<!-- /doc-languages -->

MiniRP's ARM64 macOS desktop build uses a native .NET host and the NativeAOT core, with the shared React WebUI, SQLite Libraries and ClearScript V8. The application window uses Cocoa and WebKit. Local page fetching uses a verified Chromium runtime.

## Build from source

On an Apple Silicon Mac, prepare macOS 15 or later, Xcode Command Line Tools, .NET SDK 10.0.405, Node.js 26 LTS and Python 3.11+. From the repository root run the following.

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

For a custom workspace, pass the physical absolute path of an existing directory. macOS uses `/tmp` and `/var` as system aliases; workspace ancestor-link validation rejects these alias paths. Create an isolated directory as follows. For temporary workspace tests, set `TMPDIR` to its physical path as well.

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

The default output is `artifacts/desktop/osx-arm64`. Pass a different output directory as the first argument to the build script. To open specific data, pass a workspace path to `minirp`. With `--user-workspace`, the default workspace is `~/Library/Application Support/MiniRP`. Use `--web` to open the system browser or `--no-open` to start the local WebUI service. The service runs in the foreground process, prints a local-only access link, and releases the workspace when stopped with Ctrl+C or SIGTERM. Publishing the NativeAOT core requires the macOS SDK and linker.

To build an `.app`, use the official macOS ARM64 Node.js 26 LTS distribution and set `NODE_RUNTIME_DIR` to its extracted directory.

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

The script writes the locally ad-hoc signed `MiniRP.app` to `artifacts/installers` by default. Open it in Finder or move it to Applications. For subsequent builds, specify a different output directory. Use `MINIRP_WEB_PREBUILT` to reuse a previously built `wwwroot` and `MINIRP_BUILD_SCRATCH` to choose a staging volume with sufficient capacity.

On macOS, the Cocoa/WebKit window runs on the main thread of the normal desktop process, with the local service in the same process. Closing the window or pressing ⌘Q stops the service and releases the workspace. The access link is passed directly to the native window. Opening the `.app` from Finder uses `~/Library/Application Support/MiniRP` by default.

The standard build uses the system process launcher directly. For a separate local Darwin compatibility build where `exec` has been verified to retain `FD_CLOEXEC` descriptors, explicitly set `MINIRP_MACOS_COMPAT_EXEC=1`. This option packages and signs a controlled native tool launcher for the host.

The bundle entry point is `Contents/MacOS/minirp`. Native libraries are in `Contents/Frameworks`, tools in `Contents/Helpers`, and the managed runtime and WebUI in `Contents/Resources/runtime`. From Terminal, the entry point also accepts `--web --no-open` and a workspace path. NativeAOT looks for SQLite beside the main executable, so `Contents/MacOS/libe_sqlite3.dylib` is a relative link to the same library in `Frameworks`.

## Browser and optional tools

- The application window uses macOS WebKit. By default, local page fetching looks for full Google Chrome, Microsoft Edge and Chromium installations in `/Applications` and then `~/Applications`, followed by optionally bundled Playwright Chromium and the Playwright cache. Set `MINIRP_BROWSER` to `chrome`, `msedge` or `chromium` to prefer that family. Each candidate must pass the Chromium 135+ version check and sandboxed MCP probe. The default `.app` does not bundle a third-party browser. Install a system browser separately, or explicitly set `MINIRP_MACOS_BUNDLE_CHROMIUM=1` to bundle Playwright Chromium and verify its original signatures and the completed app bundle.
- PDF metadata, page and region rendering, and image-to-PDF conversion use the native CoreGraphics and ImageIO tool built with the application. Poppler and img2pdf are unnecessary.
- Linux Workspace uses ARM64 QEMU TCG, VirtIO 9p with mapped-xattr and the shared Alpine image. Set `MINIRP_CONTAINER_IMAGE`, `MINIRP_QEMU_RUNTIME` and `MINIRP_LAYERFS_RUNTIME` to the verified image, emulator and signed LayerFS tools. See the [container guide](agent-container.md) and [LayerFS guide](../../../../eng/container/layerfs/README.md).
- With Python, Ninja, pkg-config, GLib, Pixman and libslirp installed, you can also build verified QEMU 11.1.4 source with `sh eng/container/build-qemu.sh macos <source-dir> <build-dir>`. For local development, set `MINIRP_QEMU` to `<build-dir>/macos/qemu-system-aarch64` and run `node eng/container/verify-macos.mjs "$MINIRP_QEMU"` to check QMP, TCG and the network device. Distribution requires collecting and verifying the linked dependencies and their licenses.
- For redistribution or app bundling, run `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <new-runtime-directory> --licenses <actual-library-license-directory>` to collect, relocate and sign copies in an independent runtime. After its QMP check succeeds, set `MINIRP_QEMU_RUNTIME` to that output. The explicit compatibility build can add `--launcher <signed-minirp-exec>`. The signed application bundle repeats the QMP check.
- For a Darwin ARM64 compatibility build with incomplete thread-signal delivery, use dedicated QEMU 11.1.4 source and build directories and set `MINIRP_QEMU_MACOS_COMPAT=1` when running the build script. Keep local QEMU runtimes that use nested relative dylib paths in their external directories and select the executable with `MINIRP_QEMU`. Before bundling a runtime, verify its actual load paths against the app’s native code layout.
- This explicit compatibility build is limited to the minimal headless ARM64 TCG system emulator. It uses genuine POSIX signal delivery and runs `test-coroutine` and `test-darwin-arm64-signals`. Normal Apple Silicon uses QEMU’s default coroutine and signal implementation.
- The host Curl, FFmpeg and FFprobe skills use MiniRP's Asset I/O builds. Prepare the source and dependencies at the versions in the [container build guide](agent-container.md), then run `eng/curl/build.sh macos`, `eng/ffmpeg/dependencies.sh macos` and `eng/ffmpeg/build.sh macos` on an Apple Silicon Mac. Pass the same remaining arguments as for Linux. Also install CMake, Ninja and pkg-config. Source archives use the tar supplied with macOS. Place the results in `artifacts/curl-runtime/macos` and `artifacts/ffmpeg-complete-runtime/macos`, or set `MINIRP_CURL_RUNTIME` and `MINIRP_FFMPEG_RUNTIME`. Use the dedicated binaries for Asset I/O. When distributing complete runtimes, pass `--macos` to `eng/ffmpeg/package-source.py` to include the macOS corresponding source alongside the other three targets. To use Unix Makefiles for the macOS CMake dependency ports, run `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <build-directory>` in a new dependency build directory, then set `MINIRP_FFMPEG_DEPS` to its `installed/arm64-minirp-osx-make` directory. The default generator remains available, and Meson ports still use Ninja. The actual Mac triplet is included with the corresponding source.
- An existing matching `ffmpeg-source.zip` can be reused with `python3 eng/ffmpeg/reuse-source.py <archive> <new-directory>` to recover and verify FFmpeg, x264 and cached dependency source archives. Set `VCPKG_DOWNLOADS` to the recovered `downloads` directory to avoid duplicate downloads.

## Verification

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

The WebUI smoke test uses a temporary workspace and a local mock model. Set `MINIRP_TEST_BROWSER=chrome` to use an installed Chrome. Verify first calls to packaged native libraries and tools on the target Mac, covering SQLite, V8, browser retrieval, attachments, Curl, FFmpeg and the Linux workspace with both available and unavailable runtime dependencies.

Run `node eng/media/macos/verify-browser.mjs <runtime directory containing node_modules> <absolute browser executable>` to verify sandboxed MCP navigation, evaluation and closure on `about:blank` with an isolated profile. Run `dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary` to check actual system-browser discovery and complete capture of a local long page.
