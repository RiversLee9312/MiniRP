# 智能体容器

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/project/agent-container.md) · [English](../i18n/en/project/agent-container.md) · [日本語](../i18n/ja/project/agent-container.md) · [한국어](../i18n/ko/project/agent-container.md) · [Español](../i18n/es/project/agent-container.md) · [Français](../i18n/fr/project/agent-container.md) · [Deutsch](../i18n/de/project/agent-container.md)
<!-- /doc-languages -->

Android、Windows 和 Linux 共用同一份 x86-64 Alpine 镜像，各自使用本机的无界面 QEMU。ChatAgent、PresetAgent 和 PluginAgent 可以激活 `Workspace`。PresetAgent 和所属 PluginAgent 共享预设的工作目录和已授权的 Asset。声明 `workspace.execute` 的插件可通过 `api.Storage.getContainer("workspace")` 取得当前 Linux 工作容器的 ContainerURL。宿主的 FFmpeg 和 cURL 无需启动虚拟机，通常更快，FFmpeg 也有机会使用硬件加速。

- `api.Workspace.shell({command, seconds?, memoryMiB?, async?})` 在 `/workspace` 执行 Bash，返回退出码和合并输出。同步调用向 Code Mode 返回最多 1 MiB 的 UTF-8 文本。截断时返回 `outputTruncated` 和 `outputBytes`。异步 Shell 返回 `dbKey` 和输出 `assetUrl`。在同一会话中，从 Workspace 服务 Stub 读取 `shellJobs` 字段。用 `stateFlow` 收集作业快照，或用 `current()` 查看最近状态，再按 `dbKey` 找到结果。关闭读取器后任务继续运行。
- 需要跨回合接收 Shell 结果时，用 `await api.Hooks.watch(workspace.shellJobs)` 订阅。终态通知进入当前会话的 Inbox，包含作业的 `dbKey`。
  通过 `api.Hooks.watch({key})` 订阅下一轮模型调用前的更新，用 `api.Library.openDB(await api.Storage.getLibrary("memory"))` 读取 `running`、`failed` 或 `success`。非零退出码、超时、输出达到 128 MiB 上限以及执行中断都会标记为 `failed`，可读取已捕获的输出。

`shell`、`Curl`、`FFmpeg` 和 `FFprobe` 的 `seconds` 参数用于设置可选的执行期限，留空时运行到完成或取消。
- 镜像内含 Alpine 的 `apk`、BusyBox、Bash、curl、Node.js、npm、Python 3、pip、Git、jq、ripgrep（`rg`）、`sqlite3`、`pdftotext`、`unzip`、`zstd` 和 GNU diffutils。三端提供相同的用户态网络和工具参数。
- 会话文件与 Linux 工作区之间的复制 (`assets`, `container`).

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
- 智能体可单独激活 `Curl` Skill，使用 `api.Curl.run({args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?})`。`args` 是原始 curl 参数数组，省略命令名。把命令里的文件参数写成 Asset URL，并在 `readAssets` 或 `writeAssets` 中声明。`-o` 等显式目的地只在 curl 成功后提交。标准输入可来自 `stdinAsset`，标准输出保存为 Asset。可用 `assetUrl` 指定已有的可写文件。单个 Asset 上限为 128 MiB。宿主内置单独从 curl 源码构建的工具，启动 Skill 时无需等待 Room 虚拟机。

## 宿主媒体技能

`FFmpeg` 和 `FFprobe` 独立激活，参数与 `Curl` 使用同一套 Asset 授权。`args` 使用原版命令参数，省略命令名。输入用 `readAssets` 声明，可写输出用 `writeAssets` 声明。使用 `stdinAsset` 和 `pipe:0` 提供标准输入。使用 `pipe:1` 写标准输出，结果包含其 `assetUrl`。命令成功后才提交声明的输出文件。

```ts
await api.FFmpeg.run({args, readAssets, writeAssets})
await api.FFprobe.run({args: ["-v", "error", "-show_format", "-of", "json", url], readAssets: [url]})
```

宿主提供 FFmpeg 运行时时，ChatAgent、EnvAgent、PresetAgent、SearchAgent、BrowserAgent、PluginAgent 和插件创建的 TemporaryAgent 均可激活这两个技能。TemporaryAgent 可通过标准输出在本会话内生成临时 Asset。

`image2` 输入通过 `minirp:frame-%d` 按 `readAssets` 的声明顺序读取图片，从 0 开始计数。导出单张 JPEG 时，将 `image2` 输出指向一个已声明的可写 Asset。`lavfi` 可直接生成测试画面和测试音。

外部滤镜资源同样通过 Asset 提供。Whisper 的 `model` 需要 whisper.cpp 模型，`arnndn` 的 `model` 需要降噪模型，OCR 的 `datapath` 接收与 `language` 匹配的单个 traineddata 文件。`drawtext` 的 `fontfile` 和字幕滤镜的 `fontsdir` 都接收字体文件 Asset。

- 探测媒体时可以传入 `["-v","error","-show_streams","-show_format","-of","json","<input-asset-url>"]`。`ffprobe` 同时返回短文本结果和标准输出 Asset。
- 转码时可先创建可写 Asset，再传入 `["-nostdin","-y","-i","<input-asset-url>","-ar","24000","-f","wav","<output-asset-url>"]`。Asset URL 没有扩展名，使用 `-f` 指定输出格式。
- 编码 H.264 MP4 时可用 `-c:v libx264 -pix_fmt yuv420p -f mp4`。可用 `-preset` 和 `-crf` 调整速度和质量。两遍编码可用 `-passlogfile <log-asset-url> -x264-params mbtree=0`，在第一遍声明可写日志 Asset，第二遍将同一 URL 声明为输入。

宿主在独立进程运行 FFmpeg CLI。CLI 使用共享库的 AVIO 回调读写二进制流。已声明的文件从 Asset 流分块暂存，供 CLI 和 x264 随机读写。随包的 FFmpeg 运行时包含 `libx264`，整体采用 GPL 3.0 或更高版本。可用的格式、编解码器和滤镜以 `-formats`、`-encoders`、`-decoders`、`-filters` 为准。使用 `curl` 下载远程媒体。设备采集、网络协议和直接读写宿主路径的滤镜及分段格式不在随包构建中。

首次访问工作区时才启动虚拟机，打开 Room 不会创建工作盘。系统盘是只读的 XZ SquashFS。智能体的主目录 `/workspace` 是独立的稀疏 ext4 工作盘。后续调用复用来宾内核、进程和临时目录。可将后台输出重定向到工作目录。保存检查点时短暂冻结 ext4，离开 Room 后保存工作盘并关闭虚拟机。

每个 Room 的来宾内存上限为 2 GiB。QEMU 使用按需分配的内存后端。来宾支持 cgroup v2 内存控制时，可用 `memoryMiB` 为单条命令及其子进程设置更低的上限。镜像重建与 Alpine 包对应的 musl，将默认 pthread 栈设为 8 MiB。Android ARM64 使用 microVM 和 TCG。Windows x64 优先使用可用的 WHPX，并可使用 TCG。

Linux user-mode 的 `-R` 参数预留来宾虚拟地址区间。x86-64 的高地址 vsyscall 页超出 `-R 4G` 的范围，Android ARM64 上的 PRoot 原型会因此在启动阶段失败。 [QEMU user-mode 参数](https://www.qemu.org/docs/master/user/main.html) · [x86-64 装载器源码](https://gitlab.com/qemu-project/qemu/-/blob/v11.1.4/linux-user/x86_64/elfload.c)

检查点只保存工作盘的非零页。每页 256 KiB，按内容哈希去重并用 Brotli 压缩，包含 ext4 元数据。完整存档携带预设会话、各聊天及历史分支引用的页，导入时校验大小和 SHA-256。历史分支恢复所选消息的检查点。打包前用 `guest.sha256` 核对 `eng/container/guest.py`，来宾程序改变后须重建共用镜像。

历史版本只保存会话原始记录和世界快照，恢复时从原始记录重建全文索引。当前会话索引普通笔记和可召回消息，指定归档前缀时直接查原文。版本在本地压缩，导出仍使用原有的归档布局。已删除的会话进入压缩回收目录，保留 30 天。自动清理会保留仍被活动对话或回收记录引用的版本，并回收超期的中断 VM 工作目录和 Android 导入、导出临时文件。

## 构建

1. 在 x86-64 Linux 或 WSL 中以 root 运行 `sh eng/container/build-image.sh <repo-root>/artifacts/container-image`。需要 curl、cpio、kmod、squashfs-tools, xz-utils、Python 3、C 编译器、make、binutils 和 patch。Android、Windows 和 Linux 共用同一次生成的镜像、校验清单和 `ROOM_VM` 标记。保留 Python 源码和启动、常用导入所需的字节码缓存，其他有对应源码的缓存不写入只读镜像。
2. Android 从经 Termux 软件源签名验证的 aarch64 软件包中解包无界面 QEMU 和依赖，也可用 `eng/container/build-qemu.sh android` 构建精简运行时。在相同版本的 QEMU 源码上应用 Termux 补丁与 `eng/container/qemu-android-bionic.patch`，设置 Android NDK 编译器与 Termux 依赖路径。运行 `python3 eng/container/prepare-android.py <termux-prefix> artifacts/container-runtime/android`，用 `--executable` 选择自编译产物，需要 readelf 和 patchelf。用 `eng/build-android.ps1` 构建。分发前从干净的 Gradle 输出构建 APK，以免增量打包留下旧镜像的空洞。APK 中的 SquashFS 直接作为只读磁盘打开，内核和 initrd 放入可回收缓存。
3. Windows 从 QEMU 项目列出的 Windows 分发源安装或解包 QEMU。运行 `eng/container/prepare-windows.ps1 -Qemu <qemu-dir> -Destination artifacts/container-runtime/windows`，再运行 `eng/build-desktop.ps1`。构建把 QEMU 的 x86-64 目标、依赖和镜像复制到桌面产物。检查软件包时用新目录解压启动，确认无需系统 PATH 中的 QEMU。 精简版使用 QEMU 11.1.4。在 Linux 上配置 MinGW-w64（含 WHPX VMX 定义）、GLib、zlib 和交叉编译用的 pkg-config，运行 `sh eng/container/build-qemu.sh windows <source> <build>`。在 Windows 上运行 `eng/container/prepare-windows.ps1 -Qemu <build>/windows -DependencyDirectory <mingw>/bin -Destination artifacts/qemu-headless`。后续用 `-QemuRuntime artifacts/qemu-headless` 指定这个新目录。仍可使用已有的发行版运行时。
4. 用 `eng/curl/build.sh` 构建宿主 curl。准备 curl 8.23.0、Mbed TLS 3.6.8、libssh2 1.11.1、nghttp2 1.71.0、zlib 1.4 和 Mozilla CA bundle。Android 还使用 OpenLDAP 2.6.16 和 Linux 主机版 NDK。Linux 目标使用系统 OpenLDAP 开发库，可选 `eng/curl/build.sh linux`。构建输出放入对应的 `artifacts/curl-runtime/android`、`artifacts/curl-runtime/windows` 或 `artifacts/curl-runtime/linux`。协议和可选特性可通过对应产物的 `--version` 查看。
5. Linux 宿主可使用发行版的 `qemu-system-x86_64`，或通过 `MINIRP_QEMU_RUNTIME` 随包放入兼容的 QEMU。用 `eng/build-desktop.sh` 和相同的 Alpine 镜像构建带 WebUI 的 Linux 产物。
6. 验证并解包 [FFmpeg 8.1.4 源码](https://ffmpeg.org/download.html#releases)，准备 [x264 源码](https://www.videolan.org/developers/x264.html)的修订 `31e19f92f00c7003fa115047ce50978bc98c3a0d`。滤镜依赖使用固定的 vcpkg 修订 `ed403b337098c6dab8fbdf4dfdba9ec89612eb27`。设置 `VCPKG_ROOT`，运行 `sh eng/ffmpeg/dependencies.sh <android|windows|linux> <deps-build-dir>`，将输出的目标前缀设为 `MINIRP_FFMPEG_DEPS`。构建环境需要 Python 3.11+、CMake、Ninja、Autotools（含 autoconf-archive）、pkg-config 和对应的 C/C++ 工具链。运行 `sh eng/ffmpeg/build.sh <android|windows|linux> <ffmpeg-source> <build-dir> <runtime-dir> <x264-source>`。Linux 构建使用 zlib、libva 和 libdrm 开发包。Windows 使用 MinGW-w64，可通过 `MINIRP_MINGW_LICENSE` 指定工具链的运行时许可文本。Android 用 Linux 主机版 NDK，路径通过 `ANDROID_NDK_ROOT` 指定。三端默认从 `artifacts/ffmpeg-complete-runtime/<platform>` 打包，可通过 Windows 和 Android 的 `-FfmpegRuntime` 参数或 Linux 的 `MINIRP_FFMPEG_RUNTIME` 指定位置。安装包保留 GPL 许可文本和 `ffmpeg-source.sha256`。三端构建完成后、打包应用前，运行 `python3 eng/ffmpeg/package-source.py artifacts/ffmpeg-complete-runtime`。将三端共用的 `ffmpeg-source.zip` 附到同一 GitHub Release，核对安装包中的校验值。可从「关于」下载对应源码。

Windows 桌面构建会在仅保留系统目录的 PATH 下运行已发布的宿主媒体采样器，验证视频探测、转码、音频截取、抽帧、PNG 预览和 JPEG、PNG、WebP 编码，同时检查 curl 与 QEMU 的固件、网络设备和初始化。可用 `dotnet run --file eng/packaging/VerifyWindowsTools.cs -- <安装目录>` 单独复测。更新旧运行时时，先重新构建带 zlib、libwebp 的 FFmpeg，并用 `eng/container/prepare-windows.ps1` 收集 QEMU 的递归依赖和 firmware 目录。

相关实现见 [QEMU 启动参数](https://www.qemu.org/docs/master/system/invocation.html)、[WHPX 加速](https://www.qemu.org/docs/master/system/whpx.html)、[Termux 无界面 QEMU](https://github.com/termux/termux-packages/tree/master/packages/qemu-system-x86-64-headless)和 [ext4 日志](https://docs.kernel.org/filesystems/ext4/journal.html)。
