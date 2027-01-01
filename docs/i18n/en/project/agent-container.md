<a id="topic-1"></a>

# Agent containers

<!-- doc-languages -->
[简体中文](../../../project/agent-container.md) · [繁體中文](../../zh-TW/project/agent-container.md) · **English** · [日本語](../../ja/project/agent-container.md) · [한국어](../../ko/project/agent-container.md) · [Español](../../es/project/agent-container.md) · [Français](../../fr/project/agent-container.md) · [Deutsch](../../de/project/agent-container.md)
<!-- /doc-languages -->

Windows, Linux and macOS use headless QEMU, while Android uses PRoot inside one APK. All four share Alpine 3.25 ARM64 userland and LayerFS file-level versioning. Each workspace has a persistent directory, shared through VirtIO 9p on desktop and accessed through PRoot on Android. ChatAgent and PresetAgent can activate `Workspace`. PresetAgent uses the preset’s shared workspace and authorized Assets. Plugins with `workspace.execute` can request the current Linux ContainerURL via `api.Storage.getContainerAssetURL("workspace", {})`. Host FFmpeg and cURL work without a VM, often run faster and can give FFmpeg access to hardware acceleration.

`Workspace.shell(input)` waits within the current execution, merging stdout and stderr and delivering the complete output up to the guest limit; exceeding the limit fails clearly. `Workspace.startShell(input)` returns `ValueTask<ShellController,ShellOutput>`. The Shell job is managed by the originating session's Outbox; ending the `exec` that created it does not cancel the job. Use `task.watch()` for `SharedFlow<ShellOutput>`, `task.readHistory({cursor?,limit?})` for history (omit arguments for the default history), and `task.controller.cancel()` to request cancellation; with `const outbox = await api.Skills.open("Outbox")`, `outbox.listTasks()` and `outbox.getTask({id})` return the same task reference. The terminal result keeps the fixed inherent AssetURL created at start with the complete output, subject to resource permissions; output values are not replaced by an Asset based on size. The former `waitShell`, `watchShell` and `cancelShell` APIs are removed, and `startShell` no longer exposes a `StateFlow`.

For `shell`, `Curl`, `FFmpeg` and `FFprobe`, `seconds` sets an optional deadline. Omit it to run until completion or cancellation.
- The image includes Alpine `apk`, BusyBox, Bash, curl, Node.js, npm, Python 3, pip, Git, jq, ripgrep (`rg`), `sqlite3`, `pdftotext`, `unzip`, `zstd` and GNU diffutils. Desktop QEMU uses common user-mode networking; Android PRoot uses the host network. Tool parameters are shared.
- Copy between session files and the Linux workspace (`Assets`, `container`).

```js
const root = await api.Storage.getContainerAssetURL("workspace", {});
const file = await api.ContainerFS.getFile(root, path, {create:true});
const output = await api.ContainerFS.open(file, ["write"]);
try {
    const input = await api.Assets.openRead(source);
    try { await input.body.pipeTo(await api.Assets.openWrite(output)); }
    finally { await input.close(); }
} finally { await api.ContainerFS.close(output); }
```

- `api.ContainerFS.open(file, ["read"])` → `api.Assets.openRead(url)` → `input.body.pipeTo(await api.Assets.openWrite(target))`.
- Agents can activate `Curl` independently and call `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`. Supply native curl arguments in `args` without the executable name. Use Asset URLs for file arguments and declare them in `readAssets` or `writeAssets`. Explicit destinations such as `-o` are committed only on success. `stdinAsset` supplies stdin. Stdout is saved as an Asset; use `assetUrl` to select an existing writable file. Each Asset is limited to 128 MiB. The host ships a separately built curl and can run it without waiting for the Room VM.

## Android workspace container

The Android Linux workspace uses PRoot within the app's APK. PRoot shares the Android kernel, the app's system identity and the host network, including loopback addresses. Each run has a separate root, workspace and temporary directory. Its application-level path and process restrictions are intended for trusted commands and authorized plugins. PRoot has no separate guest-kernel security domain.

All platforms share LayerFS Store, Project, Branch and Commit semantics. Checkpoints freeze the guest or traced PRoot processes and commit the persistent tree incrementally. Unchanged content reuses its Commit. A clean reopen at the same revision needs no tree copy. Background descendants survive ordinary commands; cancellation or timeout stops the affected descendants before saving and resuming other tasks. Closing stops all descendants. PRoot enforces `memoryMiB` as a per-process address space limit.

If metadata cannot be represented without loss, or permissions or I/O fail, the new Commit is rejected and the saved version is retained. Original legacy disks remain available for read-only migration and independent recovery.



<a id="workspace-recovery"></a>

## Recovering an older workspace

On the first access to a legacy ext4 checkpoint, MiniRP verifies its original blocks, imports files and metadata through the read-only migrator, and advances the reference after verifying the LayerFS revision. The original disk, historical branches and rollback copy remain available. Rebuild incompatible ELF, Python and npm native dependencies when needed. Verified old signed plugins remain disabled until their owning preset is repaired. Other presets remain available.

Close MiniRP and keep a backup of the original workspace. Use the current repository SDK to verify a pre-upgrade checkpoint or create a separate recovery workspace. Set `source` to the full original workspace and `newWorkspace` to the independent copy. Supply the preset and room UUIDs, or use `preset` for the room argument to recover the shared preset container. The new directory must be unused and outside the source workspace. When the verified original signer updates a legacy plugin, the host retains the old signed package as a rollback copy.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

For offline recovery, close the app and export the original legacy checkpoint to a new unused directory. The output contains `workspace.raw`, `checkpoint.json`, `SHA256SUMS` and any preARM copy. This is an offline migration and recovery source.

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

<a id="topic-2"></a>

## Host media skills

Activate `FFmpeg` and `FFprobe` separately. They use the same Asset authorization as `Curl`. `args` takes native arguments without the program name. Declare inputs in `readAssets` and writable outputs in `writeAssets`. Feed stdin with `stdinAsset` and `pipe:0`. Write stdout to `pipe:1` to receive its `assetUrl`. Output files are committed only after success.

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

When the host provides FFmpeg, ChatAgent, EnvAgent, PresetAgent and TemporaryAgent can activate both skills. A TemporaryAgent can use stdout to create a temporary Asset in its session.

`image2` reads `minirp:frame-%d` starting at zero in the order given by `readAssets`. For a single JPEG, direct `image2` output to a declared writable Asset. `lavfi` generates test images and audio.

Provide external filter resources as Assets. Whisper `model` takes a whisper.cpp model, `arnndn` `model` a denoising model, and OCR `datapath` one traineddata file matching `language`. Both `drawtext` `fontfile` and the subtitle filters’ `fontsdir` take font file Assets.

- Probe media with `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`. `ffprobe` returns a short text result and a stdout Asset.
- For transcoding, create a writable Asset and pass `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`. Asset URLs have no extension, so specify the output format with `-f`.
- Use `-c:v libx264 -pix_fmt yuv420p -f mp4` for H.264 MP4. Tune speed and quality with `-preset` and `-crf`. For two passes use `-passlogfile <log-asset-url> -x264-params mbtree=0`, declaring a writable log Asset on the first pass and the same URL as input on the second.

The host runs the FFmpeg CLI in a separate process. Shared-library AVIO callbacks carry binary streams. Declared Assets are staged in chunks for random access by the CLI and x264. The bundled FFmpeg runtime includes `libx264`; the combined runtime is distributed under GPL 3.0 or later. Inspect `-formats`, `-encoders`, `-decoders` and `-filters` for supported features. Download remote media with `curl`. Device capture, network protocols and filters or segment formats that access host paths directly are excluded.

Desktop QEMU boots on first workspace use. The read-only SquashFS system and ARM64 guest access the persistent `/workspace` directory via VirtIO 9p. Calls reuse the kernel, processes and temporary directory. The guest freezes for checkpoints, and leaving the Room confirms the save before shutting down.

In QEMU mode, each Room has up to 2 GiB of guest memory, allocated on demand. With a guest cgroup v2 memory controller, `memoryMiB` can limit a command and its children further. The image rebuilds Alpine’s matching musl with an 8 MiB default pthread stack. The desktop platforms use ARM virt, GICv3, cortex-a72, VirtIO MMIO and TCG, booting the kernel and initrd directly.

Workspace revisions use immutable LayerFS content trees, deduplicated file objects and branch references. A scoped archive carries only the selected history and necessary ancestors, verifies content and identity, and restores the selected revision. Materialization applies differences to the persistent directory. Packaging checks the guest scripts and image against `guest.sha256`.

An explicit archive import replays and verifies its contents in a private candidate Store on the same volume, then publishes it atomically. Allow temporary space for the destination Store database and incoming archive. Ordinary commits, revision changes and clean reopens do not copy the entire Store.

Conversation history retains original records and world snapshots, rebuilding text indexes on restore. Deleted conversation retention still applies; persistent workspace directories are never automatically evicted, and referenced LayerFS history is retained.

<a id="topic-3"></a>

## Building

1. Run `sh eng/container/build-image.sh <repo-root>/artifacts/container-image` as root on x86-64 Linux or WSL. Install curl, cpio, kmod, squashfs-tools, xz-utils, Python 3, a C compiler, make, binutils and patch. Windows, Linux and macOS use the image, checksum manifest and `ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` markers from this build. Android PRoot creates its userland asset from the same root image. The read-only image retains Python sources and bytecode for startup and common imports. Other bytecode caches are omitted only when the corresponding source is present. An x64 builder also needs qemu-aarch64-static registered in its dedicated build namespace so AArch64 executables run directly in the chroot, plus an AArch64 C cross-compiler and target compiler runtime.
2. For Android, follow the [PRoot build guide](../../../../eng/container/proot/README.md) and [LayerFS build guide](../../../../eng/container/layerfs/README.md) to build the Android bridge and read-only migrator. Run `eng/build-android.ps1 -ProotRuntime <directory> -LayerfsRuntime <directory>`. The APK does not include QEMU.
3. Windows x64 requires QEMU 11.1.4 with the pinned QCW and MiniRP VirtFS patches. On Linux/WSL prepare MinGW-w64, GLib, zlib, Ninja and cross pkg-config, then run `sh eng/container/build-qemu.sh windows <verified-source> <build-directory>`. On Windows run `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <runtime-directory>` to collect DLLs. Build with `eng/build-desktop.ps1 -QemuRuntime <directory> -LayerfsRuntime <directory>`, and test the bundled tools without relying on system PATH.
4. Build host curl with `eng/curl/build.sh` using curl 8.23.0, Mbed TLS 3.6.8, libssh2 1.11.1, nghttp2 1.71.0, zlib 1.4 and the Mozilla CA bundle. Android also needs OpenLDAP 2.6.16 and the Linux-host NDK. Linux uses system OpenLDAP development libraries and may use `eng/curl/build.sh linux`. Place outputs under `artifacts/curl-runtime/android`, `artifacts/curl-runtime/windows` or `artifacts/curl-runtime/linux` for the target. Inspect supported protocols and features with `--version`.
5. Linux x64 and Apple Silicon Mac need QEMU with VirtIO 9p and mapped-xattr support. Set `MINIRP_QEMU_RUNTIME` and `MINIRP_LAYERFS_RUNTIME`; see the [LayerFS build guide](../../../../eng/container/layerfs/README.md) and [macOS guide](macos.md), then test actual guest and host behavior.
6. Verify and extract [FFmpeg 8.1.4](https://ffmpeg.org/download.html#releases) and use [x264](https://www.videolan.org/developers/x264.html) revision `31e19f92f00c7003fa115047ce50978bc98c3a0d`. Pin vcpkg to `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`. Set `VCPKG_ROOT`, run `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>` and set `MINIRP_FFMPEG_DEPS` to the resulting target prefix. Install Python 3.11+, CMake, Ninja, Autotools including autoconf-archive, pkg-config and the target C/C++ toolchain. Run `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`. Linux requires zlib, libva and libdrm development packages. Windows uses MinGW-w64 and accepts `MINIRP_MINGW_LICENSE` for the runtime license text. Android uses the Linux-host NDK at `ANDROID_NDK_ROOT`. All targets package from `artifacts/ffmpeg-complete-runtime/<platform>` by default. Override with `-FfmpegRuntime` on Windows and Android or `MINIRP_FFMPEG_RUNTIME` on Linux. Installers include the GPL license and `ffmpeg-source.sha256`. After building all three runtimes and before packaging the apps, run `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`. Attach the shared `ffmpeg-source.zip` to the same GitHub Release and verify each installer’s checksum file. Open About to download the source.

For distribution, provide `qemu-source-desktop.zip` for desktop QEMU and its bundled libraries, `container-source-all.zip` for the shared Alpine image, `proot-source-android.zip` for PRoot and `legacy-source-all.zip` for the read-only legacy migrator. Source collectors are `eng/container/package-source.py`, `eng/container/package-image-source.py`, `eng/container/proot/collect-source.py` and `eng/container/layerfs/legacy/package-source.py`. Include actual bundled macOS library sources.



See [QEMU invocation](https://www.qemu.org/docs/master/system/invocation.html), [ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html), [Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105) and the [ext4 journal](https://docs.kernel.org/filesystems/ext4/journal.html).
