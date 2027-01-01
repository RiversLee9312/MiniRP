# 智能体容器

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/project/agent-container.md) · [English](../i18n/en/project/agent-container.md) · [日本語](../i18n/ja/project/agent-container.md) · [한국어](../i18n/ko/project/agent-container.md) · [Español](../i18n/es/project/agent-container.md) · [Français](../i18n/fr/project/agent-container.md) · [Deutsch](../i18n/de/project/agent-container.md)
<!-- /doc-languages -->

Windows、Linux、macOS 使用本机无界面 QEMU，Android 使用单 APK 内的 PRoot。四端共用 ARM64 Alpine 3.25 用户空间和 LayerFS 文件级版本库。各工作区持久保存一个独立文件目录，桌面通过 VirtIO 9p 映射，Android 由 PRoot 访问。 ChatAgent、PresetAgent 可以激活 `Workspace`。PresetAgent 使用预设共享的工作目录和已授权的 Asset。声明 `workspace.execute` 的插件可通过 `api.Storage.getContainerAssetURL("workspace", {})` 取得当前 Linux 工作容器的 ContainerURL。宿主的 FFmpeg 和 cURL 无需启动虚拟机，通常更快，FFmpeg 也有机会使用硬件加速。

`Workspace.shell(input)` 在本次执行等待结果，stdout 和 stderr 合并并完整交付到 guest 输出上限；超限会明确失败。`Workspace.startShell(input)` 返回 `ValueTask<ShellController,ShellOutput>`。Shell 作业由发起会话的 Outbox 托管，创建它的 `exec` 结束不会取消该作业。用 `task.watch()` 取得 `SharedFlow<ShellOutput>`，用 `task.readHistory({cursor?,limit?})` 读取历史（省略参数读取默认历史），用 `task.controller.cancel()` 请求取消；用 `const outbox = await api.Skills.open("Outbox")` 后可通过 `outbox.listTasks()` 和 `outbox.getTask({id})` 取得同一任务引用。终态继续提供创建时确定、写入完整输出的固有 AssetURL，受资源授权限制；输出值不会按大小改为 Asset。旧的 `waitShell`、`watchShell` 和 `cancelShell` 已移除，`startShell` 不再公开 `StateFlow`。

`shell`、`Curl`、`FFmpeg` 和 `FFprobe` 的 `seconds` 参数用于设置可选的执行期限，留空时运行到完成或取消。
- 镜像内含 Alpine 的 `apk`、BusyBox、Bash、curl、Node.js、npm、Python 3、pip、Git、jq、ripgrep（`rg`）、`sqlite3`、`pdftotext`、`unzip`、`zstd` 和 GNU diffutils。桌面 QEMU 使用相同的用户态网络，Android PRoot 使用宿主网络，工具参数共用。
- 会话文件与 Linux 工作区之间的复制 (`Assets`, `container`).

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
- 智能体可单独激活 `Curl` Skill，使用 `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`。`args` 是原始 curl 参数数组，省略命令名。把命令里的文件参数写成 Asset URL，并在 `readAssets` 或 `writeAssets` 中声明。`-o` 等显式目的地只在 curl 成功后提交。标准输入可来自 `stdinAsset`，标准输出保存为 Asset。可用 `assetUrl` 指定已有的可写文件。单个 Asset 上限为 128 MiB。宿主内置单独从 curl 源码构建的工具，启动 Skill 时无需等待 Room 虚拟机。

## Android 工作容器

Android 的 Linux 工作容器使用单 APK 内的 PRoot，复用 Android 内核、应用系统身份和宿主网络，包括本机回环地址。每次运行使用独立根目录、工作目录和临时目录。应用级路径及进程限制适用于信任的命令和已授权的插件，PRoot 不提供独立来宾内核的安全域。

四端使用同一个 LayerFS Store、Project、Branch 和 Commit 协议。暂停并确认运行中的来宾或 PRoot 进程全部停止后，从持久目录增量提交。无变化复用当前 Commit，干净重开同一版本不需要复制目录。正常完成的后台任务可继续运行，超时或取消会停止本次任务的后代并保留成功检查点，再恢复其它任务。关闭时停止全部后代。PRoot 的 `memoryMiB` 是每个子进程的地址空间限制。

遇到无法无损表达的元数据、权限或 I/O 错误时，拒绝发布新 Commit 并保留最近保存的版本。原旧盘用于只读迁移与独立恢复。



<a id="workspace-recovery"></a>

## 旧版工作区恢复

首次访问旧版 ext4 检查点时，校验原始块并通过只读迁移器导入真实文件及元数据，验证 LayerFS 版本后更新引用。保留原旧盘、历史分支及回退副本。旧 ELF、Python 或 npm 原生依赖按需重建。已验证的旧签名插件禁用保留，所属预设修复前不会自动运行。其它预设仍可使用。

关闭应用并保留原工作区备份后，可用仓库当前 SDK 和以下命令核验升级前检查点或创建独立恢复副本。`source` 是完整原工作区路径，`newWorkspace` 是独立副本路径。`preset` 和 `room` 使用标准 UUID；共享预设工作区将 `room` 设为 `preset`。新目录必须不存在且位于原目录之外。旧插件由已验证的原签名所有者更新时，宿主保留原包作为回退副本。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- verify-container-rollback "$source" "$preset" "$room"
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- recover-container-rollback "$source" "$preset" "$room" "$newWorkspace"
```

为离线恢复原始旧盘，可在关闭应用后使用以下命令。目标目录须不存在，输出 `workspace.raw`、`checkpoint.json`、`SHA256SUMS` 及存在的 preARM 副本，仅用于迁移和独立恢复。

```sh
dotnet run --project src/MiniRP.Core -p:LibrarySourceTool=true --artifacts-path artifacts/library-tool -- export-container-original "$source" "$preset" "$room" "$newDirectory"
```

## 宿主媒体技能

`FFmpeg` 和 `FFprobe` 独立激活，参数与 `Curl` 使用同一套 Asset 授权。`args` 使用原版命令参数，省略命令名。输入用 `readAssets` 声明，可写输出用 `writeAssets` 声明。使用 `stdinAsset` 和 `pipe:0` 提供标准输入。使用 `pipe:1` 写标准输出，结果包含其 `assetUrl`。命令成功后才提交声明的输出文件。

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url.href], readAssets: [url]})
```

宿主提供 FFmpeg 运行时时，ChatAgent、EnvAgent、PresetAgent 和 TemporaryAgent 均可激活这两个技能。TemporaryAgent 可通过标准输出在本会话内生成临时 Asset。

`image2` 输入通过 `minirp:frame-%d` 按 `readAssets` 的声明顺序读取图片，从 0 开始计数。导出单张 JPEG 时，将 `image2` 输出指向一个已声明的可写 Asset。`lavfi` 可直接生成测试画面和测试音。

外部滤镜资源同样通过 Asset 提供。Whisper 的 `model` 需要 whisper.cpp 模型，`arnndn` 的 `model` 需要降噪模型，OCR 的 `datapath` 接收与 `language` 匹配的单个 traineddata 文件。`drawtext` 的 `fontfile` 和字幕滤镜的 `fontsdir` 都接收字体文件 Asset。

- 探测媒体时可以传入 `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`。`ffprobe` 同时返回短文本结果和标准输出 Asset。
- 转码时可先创建可写 Asset，再传入 `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`。Asset URL 没有扩展名，使用 `-f` 指定输出格式。
- 编码 H.264 MP4 时可用 `-c:v libx264 -pix_fmt yuv420p -f mp4`。可用 `-preset` 和 `-crf` 调整速度和质量。两遍编码可用 `-passlogfile <log-asset-url> -x264-params mbtree=0`，在第一遍声明可写日志 Asset，第二遍将同一 URL 声明为输入。

宿主在独立进程运行 FFmpeg CLI。CLI 使用共享库的 AVIO 回调读写二进制流。已声明的文件从 Asset 流分块暂存，供 CLI 和 x264 随机读写。随包的 FFmpeg 运行时包含 `libx264`，整体采用 GPL 3.0 或更高版本。可用的格式、编解码器和滤镜以 `-formats`、`-encoders`、`-decoders`、`-filters` 为准。使用 `curl` 下载远程媒体。设备采集、网络协议和直接读写宿主路径的滤镜及分段格式不在随包构建中。

首次访问工作区时启动桌面 QEMU。只读 SquashFS 系统和 ARM64 来宾通过 VirtIO 9p 访问持久 `/workspace` 目录。后续命令复用内核、进程和临时目录。保存检查点冻结来宾，退出 Room 时确认保存并关机。

使用 QEMU 时，每个 Room 的来宾内存上限为 2 GiB。QEMU 使用按需分配的内存后端。来宾支持 cgroup v2 内存控制时，可用 `memoryMiB` 为单条命令及其子进程设置更低的上限。镜像重建与 Alpine 包对应的 musl，将默认 pthread 栈设为 8 MiB。桌面平台统一使用 ARM virt、GICv3、cortex-a72、VirtIO MMIO 和 TCG，直接加载内核与 initrd。

工作区历史由真实 LayerFS Commit 指向不可变内容树，文件对象去重并保存分支引用。作用域存档只携带选中的历史和必要祖先，检查原始内容及身份。分支从对应历史版本恢复，持久目录仅应用差异；打包前用 `guest.sha256` 核对当前来宾脚本与镜像。

显式导入存档时，在同一卷的私有候选 Store 中完成重放和校验，再原子发布。预留目标 Store 数据库及输入存档的临时空间。普通提交、历史切换和干净重开均不复制整个 Store。

历史版本保存会话原始记录与世界快照，恢复时重建全文索引。删除会话的回收期限仍适用，持久工作目录不做自动淘汰，原始盘和已引用的 LayerFS 历史保留。

## 构建

1. 在 x86-64 Linux 或 WSL 中以 root 运行 `sh eng/container/build-image.sh <repo-root>/artifacts/container-image`。需要 curl、cpio、kmod、squashfs-tools, xz-utils、Python 3、C 编译器、make、binutils 和 patch。Windows、Linux、macOS 使用本次生成的镜像、校验清单和 `ROOM_VM`, `ARM64_VIRT`, `HOST_FFMPEG`, `LAYERFS_WORKSPACE` 标记。Android PRoot 从同一根镜像生成用户空间资源。保留 Python 源码和启动、常用导入所需的字节码缓存，其他有对应源码的缓存不写入只读镜像。 x64 构建机还需在独立构建命名空间内注册 qemu-aarch64-static，使 AArch64 程序可直接在 chroot 中执行，并准备 AArch64 C 交叉编译器和目标编译器运行库。
2. 构建 Android PRoot：按 [PRoot 构建指南](../../eng/container/proot/README.md) 构建验证运行时，再按 [LayerFS 构建说明](../../eng/container/layerfs/README.md) 构建 Android bridge 和只读旧盘迁移器，运行 `eng/build-android.ps1 -ProotRuntime <目录> -LayerfsRuntime <目录>`。APK 不包含 QEMU。
3. Windows x64 使用带固定 QCW 与 MiniRP VirtFS 补丁的 QEMU 11.1.4。在 Linux/WSL 准备 MinGW-w64、GLib、zlib、Ninja 和交叉 pkg-config，运行 `sh eng/container/build-qemu.sh windows <已校验源码> <构建目录>`。在 Windows 执行 `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination <运行时目录>` 收集 DLL。以 `-QemuRuntime <目录> -LayerfsRuntime <目录>` 运行 `eng/build-desktop.ps1`，确认随包工具独立于系统 PATH。
4. 用 `eng/curl/build.sh` 构建宿主 curl。准备 curl 8.23.0、Mbed TLS 3.6.8、libssh2 1.11.1、nghttp2 1.71.0、zlib 1.4 和 Mozilla CA bundle。Android 还使用 OpenLDAP 2.6.16 和 Linux 主机版 NDK。Linux 目标使用系统 OpenLDAP 开发库，可选 `eng/curl/build.sh linux`。构建输出放入对应的 `artifacts/curl-runtime/android`、`artifacts/curl-runtime/windows` 或 `artifacts/curl-runtime/linux`。协议和可选特性可通过对应产物的 `--version` 查看。
5. Linux x64 与 Apple Silicon Mac 使用支持 VirtIO 9p 和 mapped-xattr 的 QEMU，设定 `MINIRP_QEMU_RUNTIME` 和 `MINIRP_LAYERFS_RUNTIME`。详见 [LayerFS 构建说明](../../eng/container/layerfs/README.md) 和 [macOS 指南](macos.md)，运行真实来宾与宿主验收。
6. 验证并解包 [FFmpeg 8.1.4 源码](https://ffmpeg.org/download.html#releases)，准备 [x264 源码](https://www.videolan.org/developers/x264.html)的修订 `31e19f92f00c7003fa115047ce50978bc98c3a0d`。滤镜依赖使用固定的 vcpkg 修订 `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`。设置 `VCPKG_ROOT`，运行 `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>`，将输出的目标前缀设为 `MINIRP_FFMPEG_DEPS`。构建环境需要 Python 3.11+、CMake、Ninja、Autotools（含 autoconf-archive）、pkg-config 和对应的 C/C++ 工具链。运行 `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`。Linux 构建使用 zlib、libva 和 libdrm 开发包。Windows 使用 MinGW-w64，可通过 `MINIRP_MINGW_LICENSE` 指定工具链的运行时许可文本。Android 用 Linux 主机版 NDK，路径通过 `ANDROID_NDK_ROOT` 指定。三端默认从 `artifacts/ffmpeg-complete-runtime/<platform>` 打包，可通过 Windows 和 Android 的 `-FfmpegRuntime` 参数或 Linux 的 `MINIRP_FFMPEG_RUNTIME` 指定位置。安装包保留 GPL 许可文本和 `ffmpeg-source.sha256`。三端构建完成后、打包应用前，运行 `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`。将三端共用的 `ffmpeg-source.zip` 附到同一 GitHub Release，核对安装包中的校验值。可从「关于」下载对应源码。

Windows 桌面构建会在仅保留系统目录的 PATH 下运行已发布的宿主媒体采样器，验证视频探测、转码、音频截取、抽帧、PNG 预览和 JPEG、PNG、WebP 编码，同时检查 curl 与 QEMU 的 VirtIO 磁盘、网络设备和初始化。可用 `dotnet run --file eng/packaging/VerifyWindowsTools.cs -- <安装目录>` 单独复测。更新旧运行时时，先重新构建带 zlib、libwebp 的 FFmpeg，并用 `eng/container/prepare-windows.ps1` 收集 QEMU 的递归依赖。

分发时提供桌面 QEMU 和实际链接库的对应源码 `qemu-source-desktop.zip`、共享 Alpine 镜像对应源码 `container-source-all.zip`、Android PRoot 对应源码 `proot-source-android.zip` 与旧盘只读迁移器对应源码 `legacy-source-all.zip`。归档步骤见 `eng/container/package-source.py`、`eng/container/package-image-source.py`、`eng/container/proot/collect-source.py` 和 `eng/container/layerfs/legacy/package-source.py`；macOS 实际捆绑库另附原始源码输入。



相关实现见 [QEMU 启动参数](https://www.qemu.org/docs/master/system/invocation.html)、[ARM virt](https://www.qemu.org/docs/master/system/arm/virt.html)、[Termux PRoot](https://github.com/termux/proot/tree/v5.1.107.105)和 [ext4 日志](https://docs.kernel.org/filesystems/ext4/journal.html)。
