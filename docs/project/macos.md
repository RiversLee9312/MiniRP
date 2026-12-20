# macOS（Apple Silicon）

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/project/macos.md) · [English](../i18n/en/project/macos.md) · [日本語](../i18n/ja/project/macos.md) · [한국어](../i18n/ko/project/macos.md) · [Español](../i18n/es/project/macos.md) · [Français](../i18n/fr/project/macos.md) · [Deutsch](../i18n/de/project/macos.md)
<!-- /doc-languages -->

macOS ARM64 桌面版使用原生 .NET 宿主和 NativeAOT 核心，复用 React WebUI、SQLite Library 与 ClearScript V8。独立窗口使用系统 Cocoa 和 WebKit，BrowserAgent 使用经过验证的 Chromium 运行时。

## 从源码构建

在 Apple Silicon Mac 上准备 macOS 15 或更新版本、Xcode Command Line Tools、.NET SDK 10.0.405、Node.js 26 LTS 和 Python 3.11+。从仓库根目录运行：

```sh
sh eng/build-desktop.sh
./artifacts/desktop/osx-arm64/minirp --user-workspace
```

自定义工作区须使用已创建目录的物理绝对路径。macOS 的 `/tmp` 和 `/var` 为系统别名，直接传入这些路径会被工作区祖先链接校验拒绝。可用以下方式创建独立目录。执行临时工作区测试时，也可将 `TMPDIR` 设置为相同的物理路径。

```sh
workspace=$(cd "$(mktemp -d)" && pwd -P)
./artifacts/desktop/osx-arm64/minirp --web --no-open "$workspace"
```

默认产物在 `artifacts/desktop/osx-arm64`，可通过构建脚本的第一个参数指定输出目录。传入 `minirp` 的工作区路径可打开指定的数据。使用 `--user-workspace` 启动时默认在 `~/Library/Application Support/MiniRP`。使用 `--web` 可打开系统浏览器，使用 `--no-open` 只运行本机 WebUI 服务。该服务在前台进程内运行，打印仅供本机访问的登录链接，按 Ctrl+C 或发送 SIGTERM 即可停止并释放工作区。构建 NativeAOT 核心需要 macOS 的 SDK 和链接器。

需要 `.app` 时，请使用官方 macOS ARM64 Node.js 26 LTS 发行包，将 `NODE_RUNTIME_DIR` 设为其解压目录。

```sh
MINIRP_NODE_RUNTIME="$NODE_RUNTIME_DIR" sh eng/package-macos.sh
open artifacts/installers/MiniRP.app
```

默认保存 `MiniRP.app` 至 `artifacts/installers`。本地构建的应用采用临时签名，可在 Finder 中启动，也可移动到 Applications。再次打包时请指定另一个输出目录。可用 `MINIRP_WEB_PREBUILT` 复用之前生成的 `wwwroot`，并用 `MINIRP_BUILD_SCRATCH` 指定空间充足的暂存卷。

在 macOS 上，Cocoa/WebKit 窗口在默认桌面进程的主线程运行，本地服务在同一进程内运行。窗口关闭或按下 ⌘Q 时，服务退出并释放工作区。登录链接直接传给本机窗口。通过 Finder 启动 `.app` 时，默认工作区为 `~/Library/Application Support/MiniRP`。

标准构建直接使用系统进程启动。在已验证 `exec` 保留 `FD_CLOEXEC` 描述符的本地 Darwin 兼容环境，可以为独立构建显式设置 `MINIRP_MACOS_COMPAT_EXEC=1`。此选项会为宿主打包并签名一个受控的本地工具启动器。

应用包的入口是 `Contents/MacOS/minirp`。原生库位于 `Contents/Frameworks`，工具位于 `Contents/Helpers`，托管运行时和 WebUI 位于 `Contents/Resources/runtime`。从终端向入口传入参数时，仍可使用 `--web --no-open` 和指定的工作区。 NativeAOT 从主程序所在目录查找 SQLite，因此 `Contents/MacOS/libe_sqlite3.dylib` 是指向同一 `Frameworks` 库的相对链接。

## 浏览器与可选工具

- 独立窗口直接使用 macOS WebKit。BrowserAgent 默认按 `/Applications`、`~/Applications` 顺序查找完整 Google Chrome、Microsoft Edge 和 Chromium，再查应用内可选的 Playwright Chromium 和 Playwright 缓存。`MINIRP_BROWSER=chrome`、`msedge` 或 `chromium` 可优先选择对应类型；实际候选须通过版本（Chromium 135+）和沙箱 MCP 探针。默认 `.app` 不捆绑第三方浏览器，可独立安装系统浏览器。若明确要捆绑 Playwright Chromium，可设置 `MINIRP_MACOS_BUNDLE_CHROMIUM=1`，并核验其原厂签名及应用包完整性。
- PDF 元数据、指定页与区域渲染及图片转 PDF 使用随应用构建的原生 CoreGraphics 和 ImageIO 工具，无需另外安装 Poppler 或 img2pdf。
- Linux Workspace Skill 使用 ARM64 QEMU TCG、支持 VirtIO 9p 与 mapped-xattr 的运行时和同一份 Alpine 镜像。设置 `MINIRP_CONTAINER_IMAGE`、`MINIRP_QEMU_RUNTIME`、`MINIRP_LAYERFS_RUNTIME` 指向已核验镜像、模拟器和签名 LayerFS 工具。构建见[智能体容器](agent-container.md)与[LayerFS 说明](../../eng/container/layerfs/README.md)。
- 在已准备 Python、Ninja、pkg-config、GLib、Pixman 和 libslirp 的 Mac 上，还可以从经验证的 QEMU 11.1.4 源码运行 `sh eng/container/build-qemu.sh macos <源码目录> <构建目录>`。本机开发设置 `MINIRP_QEMU` 为 `<构建目录>/macos/qemu-system-aarch64`，运行 `node eng/container/verify-macos.mjs "$MINIRP_QEMU"` 检查 QMP、TCG 和网络设备。分发时需另外收集并验证实际链接的依赖及许可证。
- 分发或嵌入应用包时，用 `python3 eng/container/prepare-macos.py "$MINIRP_QEMU" <新运行时目录> --licenses <实际依赖库许可目录>` 收集、相对重定位并签名独立副本，完成 QMP 验证后将输出目录设为 `MINIRP_QEMU_RUNTIME`。兼容构建可追加 `--launcher <已签名 minirp-exec>`。应用包重定位并签名后会再次检查 QMP。
- 在需要兼容不完整线程信号投递的 Darwin ARM64 环境中，使用独立 QEMU 11.1.4 源码及构建目录，执行上述脚本时显式设置 `MINIRP_QEMU_MACOS_COMPAT=1`。保留使用嵌套相对动态库路径的本地 QEMU 运行时目录，用 `MINIRP_QEMU` 选择其中可执行文件。内嵌到应用包之前，需核对实际动态库加载路径与应用包原生代码布局一致。
- 该显式兼容方式限定最小 ARM64 TCG 无界面系统模拟器，使用真实 POSIX 信号递送，并运行 `test-coroutine` 和 `test-darwin-arm64-signals`。正常 Apple Silicon 保留 QEMU 默认信号与协程实现。
- 宿主 Curl、FFmpeg 与 FFprobe 使用 MiniRP 专用 Asset I/O 版本。按[容器文档的依赖与源码版本](agent-container.md#构建)准备源码，在 Apple Silicon Mac 上分别运行 `eng/curl/build.sh macos`、`eng/ffmpeg/dependencies.sh macos` 和 `eng/ffmpeg/build.sh macos`，其余参数与 Linux 相同。额外安装 CMake、Ninja 和 pkg-config，源码归档使用 macOS 自带的 tar。构建结果放在 `artifacts/curl-runtime/macos` 和 `artifacts/ffmpeg-complete-runtime/macos`，或用 `MINIRP_CURL_RUNTIME`、`MINIRP_FFMPEG_RUNTIME` 指定。Asset I/O 必须使用专用二进制。分发完整运行时时，在合并四个目标的源归档时给 `eng/ffmpeg/package-source.py` 添加 `--macos` 参数。 如需让 macOS 的 CMake 依赖端口使用 Unix Makefiles，可在新的依赖构建目录运行 `MINIRP_FFMPEG_CMAKE_GENERATOR='Unix Makefiles' sh eng/ffmpeg/dependencies.sh macos <构建目录>`，之后将 `MINIRP_FFMPEG_DEPS` 指向该目录的 `installed/arm64-minirp-osx-make`。默认生成器保持不变，Meson 端口仍使用 Ninja。实际 Mac triplet 会保留在对应源码中。
- 若已有匹配版本的 `ffmpeg-source.zip`，运行 `python3 eng/ffmpeg/reuse-source.py <归档> <新目录>` 恢复并校验 FFmpeg、x264 及已有的依赖源归档。可将恢复的 `downloads` 目录设为 `VCPKG_DOWNLOADS`，避免重复下载。

## 验证

```sh
dotnet run --project tests/MiniRP.Core.Tests
npm ci
node tests/desktop-web-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-backend-process-smoke.mjs ./artifacts/desktop/osx-arm64/minirp
node tests/desktop-macos-window-smoke.mjs ./artifacts/desktop/osx-arm64/browser/libminirp-webkit.dylib
node tests/desktop-macos-app-smoke.mjs ./artifacts/installers/MiniRP.app/Contents/MacOS/minirp
```

WebUI 冒烟测试使用临时工作区与本地模拟模型。可用 `MINIRP_TEST_BROWSER=chrome` 选择已安装的 Chrome。原生库与工具的首次调用还需要在目标 Mac 上验证，包括 SQLite、V8、浏览器抓取、附件、Curl、FFmpeg 和 Linux 工作容器的成功及缺失依赖路径。

浏览器首调可执行 `node eng/media/macos/verify-browser.mjs <含 node_modules 的实际运行时目录> <浏览器 executable 绝对路径>`，以隔离 profile 验证沙箱 MCP 的 `about:blank` 导航、脚本执行及关闭。使用 `dotnet run --project tests/MiniRP.Core.Tests -- --filter FullyQualifiedName~BrowserTests.PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary` 检查实际 BrowserAgent 系统浏览器发现和本机长页完整抓取。
