<a id="topic-1"></a>

# Agent containers

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · **English** · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Android, Windows and Linux share one x86-64 Alpine image and use platform-specific headless QEMU builds. ChatAgent, PresetAgent and PluginAgent can activate `Workspace`. PresetAgent and its PluginAgent share a preset workspace and authorized Assets. Plugins with `workspace.execute` can request the current Linux ContainerURL via `api.Storage.getContainer("workspace")`. Host FFmpeg and cURL work without a VM, often run faster and can give FFmpeg access to hardware acceleration.

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})` runs Bash in `/workspace` and returns the exit code and combined output. A synchronous call returns up to 1 MiB of UTF-8 text to Code Mode. A shortened result includes `outputTruncated` and `outputBytes`. An asynchronous Shell call returns `dbKey` and the output `assetUrl`. Read `shellJobs` on the Workspace service Stub in the same session. Collect snapshots with `stateFlow` or read the latest snapshot with `current()`, then match `dbKey`. Closing the collector leaves the job running.
- To receive Shell outcomes across turns, subscribe with `await api.Hooks.watch(workspace.shellJobs)`. The Inbox notification includes the job’s `dbKey`.
  Read the same URL when the command finishes. Subscribe with `api.Hooks.watch({key})` for updates before the next model call and read `running`, `failed` or `success` with `api.Library.openDB(await api.Storage.getLibrary("memory"))`. A nonzero exit code, timeout, 128 MiB output limit or interruption sets `failed`. Captured output remains available.

For `shell`, `Curl`, `FFmpeg` and `FFprobe`, `seconds` sets an optional deadline. Omit it to run until completion or cancellation.
- The image includes Alpine `apk`, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` and GNU diffutils. All three hosts expose the same user-mode networking and tool parameters.
- Copy between session files and the Linux workspace (`assets`, `container`).

```js
const root = await api.Storage.getContainer("workspace");
const file = await api.ContainerFS.getFile(root, path, {create:true});
const output = await api.ContainerFS.open(file, ["write"]);
try {
    const input = await api.Assets.open(source);
    try { await api.Assets.write(output, input.body); }
    finally { await input.close(); }
} finally { await api.ContainerFS.close(output); }
```

- `api.ContainerFS.open(file, ["read"])` → `api.Assets.open(url)` → `api.Assets.write(target, input.body)`.
- Agents can activate `Curl` independently and call `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`. Supply native curl arguments in `args` without the executable name. Use Asset URLs for file arguments and declare them in `readAssets` or `writeAssets`. Explicit destinations such as `-o` are committed only on success. `stdinAsset` supplies stdin. Stdout is saved as an Asset; use `assetUrl` to select an existing writable file. Each Asset is limited to 128 MiB. The host ships a separately built curl and can run it without waiting for the Room VM.

<a id="topic-2"></a>

## Host media skills

Activate `FFmpeg` and `FFprobe` separately. They use the same Asset authorization as `Curl`. `args` takes native arguments without the program name. Declare inputs in `readAssets` and writable outputs in `writeAssets`. Feed stdin with `stdinAsset` and `pipe:0`. Write stdout to `pipe:1` to receive its `assetUrl`. Output files are committed only after success.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

When the host provides FFmpeg, ChatAgent, EnvAgent, PresetAgent, SearchAgent, BrowserAgent, PluginAgent and plugin-created TemporaryAgents can activate both skills. A TemporaryAgent can use stdout to create a temporary Asset in its session.

`image2` reads `minirp:frame-%d` starting at zero in the order given by `readAssets`. For a single JPEG, direct `image2` output to a declared writable Asset. `lavfi` generates test images and audio.

Provide external filter resources as Assets. Whisper `model` takes a whisper.cpp model, `arnndn` `model` a denoising model, and OCR `datapath` one traineddata file matching `language`. Both `drawtext` `fontfile` and the subtitle filters’ `fontsdir` take font file Assets.

- Probe media with `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`. `ffprobe` returns a short text result and a stdout Asset.
- For transcoding, create a writable Asset and pass `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`. Asset URLs have no extension, so specify the output format with `-f`.
- Use `-c:v libx264 -pix_fmt yuv420p -f mp4` for H.264 MP4. Tune speed and quality with `-preset` and `-crf`. For two passes use `-passlogfile <log-asset-url> -x264-params mbtree=0`, declaring a writable log Asset on the first pass and the same URL as input on the second.

The host runs the FFmpeg CLI in a separate process. Shared-library AVIO callbacks carry binary streams. Declared Assets are staged in chunks for random access by the CLI and x264. The bundled FFmpeg runtime includes `libx264`; the combined runtime is distributed under GPL 3.0 or later. Inspect `-formats`, `-encoders`, `-decoders` and `-filters` for supported features. Download remote media with `curl`. Device capture, network protocols and filters or segment formats that access host paths directly are excluded.

The VM boots on first workspace use. Opening a Room alone creates no work disk. The system disk is read-only XZ-compressed SquashFS. The agent’s home, `/workspace`, is a separate sparse ext4 disk. Calls reuse the guest kernel, processes and temporary directory. Redirect background output to the workspace. Checkpoints briefly freeze ext4. Leaving the Room saves the disk and shuts down the VM.

Each Room has up to 2 GiB of guest memory, allocated on demand by QEMU. With a guest cgroup v2 memory controller, `memoryMiB` can limit a command and its children further. The image rebuilds Alpine’s matching musl with an 8 MiB default pthread stack. Android ARM64 uses microVM and TCG. Windows x64 prefers WHPX when available and can use TCG.

Linux user-mode reserves guest virtual addresses with `-R`. The high x86-64 vsyscall page lies outside `-R 4G`, so the Android ARM64 PRoot prototype fails at startup. [QEMU user-mode options](https://www.qemu.org/docs/master/user/main.html) · [x86-64 loader source](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

Checkpoints store nonzero 256 KiB work disk pages, including ext4 metadata, deduplicated by content hash and compressed with Brotli. Full archives include pages referenced by preset sessions, chats and branches. Import verifies sizes and SHA-256. Branching restores the selected message’s checkpoint. Packaging checks `eng/container/guest.py` against `guest.sha256`. Rebuild the shared image after changing the script.

Revisions store raw session records and world snapshots. Restore rebuilds full-text indexes. The live index covers notes and recallable messages. An archive prefix queries the original text. Revisions are compressed locally without changing the export layout. Deleted sessions stay in compressed trash for 30 days. Cleanup preserves referenced revisions and expires abandoned VM workspaces and temporary Android import/export files.

<a id="topic-3"></a>

## Building

1. Run `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` as root on x86-64 Linux or WSL. Install curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, a C compiler, make, binutils and patch. Android, Windows and Linux use the same image, checksum manifest and `ROOM_VM` marker from this build. The read-only image retains Python sources and bytecode for startup and common imports. Other bytecode caches are omitted only when the corresponding source is present.
2. For Android, extract headless QEMU and its dependencies from signed Termux aarch64 packages, or build a minimal runtime with `eng/container/build-qemu.sh android`. Apply the matching Termux patches and `eng/container/qemu-android-bionic.patch` to that QEMU release. Set up the NDK compiler and Termux dependency paths. Run `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android` with readelf and patchelf available. Select a custom executable with `--executable`. Build with `eng/build-android.ps1`. Package release APKs from clean Gradle outputs to avoid gaps left by older images. The APK serves SquashFS directly as a read-only disk and caches the kernel and initrd in reclaimable storage.
3. On Windows, install or extract QEMU from a Windows distribution listed by QEMU. Run `eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows`, then `eng/build-desktop.ps1`. The desktop build copies the x86-64 target, dependencies and image. Extract into a new directory and launch to check that no QEMU installation on PATH is needed. For a smaller runtime, build QEMU 11.1.4 on Linux with MinGW-w64 (including WHPX VMX definitions), GLib, zlib and cross-target pkg-config using `sh eng/container/build-qemu.sh windows <source> <build>`. On Windows run `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless`. Pass `-QemuRuntime artifacts/qemu-headless` to the packaging script. Existing distribution builds remain supported.
4. Build host curl with `eng/curl/build.sh` using curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 and the Mozilla CA bundle. Android also needs OpenLDAP 2.6.16 and the Linux-host NDK. Linux uses system OpenLDAP development libraries and may use `eng/curl/build.sh linux`. Place outputs under `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` or `artifacts/curl-runtime/linux` for the target. Inspect supported protocols and features with `--version`.
5. Linux hosts can use the distribution’s `qemu-system-x86_64` or bundle a compatible QEMU via `MINIRP_QEMU_RUNTIME`. Build the Linux desktop WebUI with `eng/build-desktop.sh` and the same Alpine image.
6. Verify and extract [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) and use [x264](https://www.videolan.org/developers/x264.html) revision `31e19f92f00c7003fa115047ce50978bc98c3a0d`. Pin vcpkg to `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`. Set `VCPKG_ROOT`, run `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` and set `MINIRP_FFMPEG_DEPS` to the resulting target prefix. Install Python 3.11+, CMake, Ninja, Autotools including autoconf-archive, pkg-config and the target C/C++ toolchain. Run `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`. Linux requires zlib, libva and libdrm development packages. Windows uses MinGW-w64 and accepts `MINIRP_MINGW_LICENSE` for the runtime license text. Android uses the Linux-host NDK at `ANDROID_NDK_ROOT`. All targets package from `artifacts/ffmpeg-complete-runtime/<platform>` by default. Override with `-FfmpegRuntime` on Windows and Android or `MINIRP_FFMPEG_RUNTIME` on Linux. Installers include the GPL license and `ffmpeg-source.sha256`. After building all three runtimes and before packaging the apps, run `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`. Attach the shared `ffmpeg-source.zip` to the same GitHub Release and verify each installer’s checksum file. Open About to download the source.

See [QEMU invocation](https://www.qemu.org/docs/master/system/invocation.html), [WHPX acceleration](https://www.qemu.org/docs/master/system/whpx.html), [Termux headless QEMU](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless) and the [ext4 journal](https://docs.kernel.org/filesystems/ext4/journal.html).
