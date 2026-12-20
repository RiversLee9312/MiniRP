# MiniRP

<!-- doc-languages -->
**简体中文** · [繁體中文](README.zh-TW.md) · [English](README.en.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Español](README.es.md) · [Français](README.fr.md) · [Deutsch](README.de.md)
<!-- /doc-languages -->

MiniRP 是一款角色扮演应用。你可以用自己的话描述一个世界，也可以发来已有的角色卡或设定文档。智能体会和你一起定下角色与开场，还能把你想玩的规则写成插件，让它们在对话里生效。

[下载 Android、Windows 或 Linux 版](https://github.com/RiversLee9312/MiniRP/releases) · [预设指南](docs/presets/workflows.md) · [插件开发](docs/plugins/getting-started.md)

## 试玩《最后一班潮渡》

_本次试玩中的智能体回复和插件由 DeepSeek V4.1 Flash 1017（Android 上的 OpenCode Go）使用简体中文生成。这里展示的是简体中文原版。_

> 我是守灯人，今夜要把一艘迷航的小船引进港。

玩家希望摆渡人阿澜隔着雾，用无线电跟自己说话。预设智能体据此写好了角色和开场，也把无线电的限制写进了设定：阿澜听得见守灯人的话，看不见灯屋里的动作。

玩家又想给这趟夜航加一点难度：

> 每局开始有三格灯油，小船离港两段。跟阿澜说“点灯”就花一格油、靠近一段；到了港口才可以“靠岸”，提前靠岸要拦住。

玩家还希望下次能翻到上一趟的记录。预设智能体把这些要求交给插件子智能体。它写出「潮渡灯油」，试了一次提前靠岸：插件拦住了船，再查仍是三格油、两段航程。测试过的插件随后装进了这个预设。

<p>
  <img src="docs/screenshots/tide-preset.webp" width="32%" alt="Android 创建预设：智能体列出已保存的角色、无线电规则和故事开场。" />
  <img src="docs/screenshots/tide-request.webp" width="32%" alt="玩家在同一段对话里说明灯油、航程、靠岸和保存进度的要求。" />
  <img src="docs/screenshots/tide-plugin.webp" width="32%" alt="预设智能体报告插件测试：提前靠岸被拦住，回读灯油、距离和局数均未改变。" />
</p>

进了房间，玩家故意让阿澜提前靠岸。无线电里传来一句：「……试了。靠不上。」等守灯人第一次点灯，阿澜才看见右舷的光。此时问她还剩多少油，对话里就能看到灯塔的状态：两格油，离岸一段。

<img src="docs/screenshots/tide-light.webp" width="340" alt="Android 聊天里的灯油状态卡显示剩余两格油、距岸一段，阿澜在卡片下方确认第一次点灯已算数。" />

第二次灯号把阿澜引进了港。玩家把手机存档导入桌面 WebUI，翻开值班簿，第一趟航程还在：两次点灯，靠岸时剩一格油。

![桌面 WebUI 中的值班簿，记录了提前靠岸被拦、两次点灯、成功靠岸和下一局的初始状态。](docs/screenshots/tide-log.webp)

## 安装

- **Android ARM64** 下载 `MiniRP.apk`。首次打开时按引导添加模型提供商并选择默认模型。已有版本可覆盖升级。
- **Windows x64** 使用 MSI 安装。从开始菜单打开「MiniRP」进入独立窗口，工作区默认在 `%LOCALAPPDATA%\MiniRP`。
- **Linux x86-64** 在 Debian 或 Ubuntu 上运行 `sudo apt install ./minirp_<版本>_amd64.deb`，在 RPM 系发行版上运行 `sudo dnf install ./minirp-<版本>-1.x86_64.rpm`。桌面工作区使用 `$XDG_DATA_HOME/minirp`，通常位于 `~/.local/share/minirp`。
- **macOS ARM64** 可从源码构建 `MiniRP.app`。默认工作区在 `~/Library/Application Support/MiniRP`。见 [macOS 构建与运行](docs/project/macos.md)。

桌面版可传入已有工作区路径，继续使用原来的对话、预设和模型配置。旧版 ZIP 和 TAR.GZ 可解压运行。已有的 `MINICHAT_*` 配置键仍可读取，新配置使用 `MINIRP_*`。

## 对话与玩法

- **查资料。** 聊天中的角色可以委托搜索智能体查找来源。展开工具轨迹，就能看到它搜索或读过哪些网页。
- **改变世界。** 在世界面板告诉智能体「港口停电了，推进到下一班岗」，它会根据预设规则更新事实和剧情进度。
- **操作界面。** Android 和桌面 WebUI 都支持在回复中直接显示 OpenUI 组件，用来查状态、填表或调整数值。
- **尝试另一条剧情。** 从有快照的消息创建分支，可以带上当时的世界和智能体状态继续玩。正在生成的回复也可以随时停止。在 Android 和桌面 WebUI 中，点「重试」可从发送前的状态生成另一条回复。用序号两侧的箭头切换本机已有的重试分支，切换不会再次请求模型。显式创建的分支以当前会话或预设标题命名，例如「分支·海港」。重试变体在侧栏合并成一个入口，仍可在原消息处用重试箭头切换。

## 智能体如何分工

- **ChatAgent**：主对话，调用 agentic 搜索和网页工具；system prompt 可按预设配置，支持 `{date}`。
- **EnvAgent**：根据对话、已确认的事实和预设规则判断何时推进剧情。它可以编辑事实、世界状态和剧情日期，完成后提交修改。
- **PresetAgent**：用精确工具编辑预设，也能读取设定文档和角色卡，整理角色、世界规则和开场。在 Android 或桌面预设对话中，用附件按钮选择并发送文件。未完成的预设打开时会继续进入 PresetAgent，直到它调用工具完成设置。
- **SearchAgent**：每轮完成一次搜索或网页请求，自主决定是否搜索、搜索多少轮、抓取哪些页面，以及召回、编辑和缓存哪些材料。最终结果数量不设上限。
- **BrowserAgent**：临时浏览器智能体，操作网页、采集全文、在 DB 中精修 Markdown，再提交正文和单独的摘要。
- **PluginAgent**：接手 PresetAgent 委派的插件开发，编写、调试、签名和部署属于该预设的插件。

智能体共用 `AgentSession` 的流式事件、工具循环、取消、上下文压缩和记忆工具。UI 展开/折叠只影响展示，不修改模型请求中的思考设置。

ChatAgent、PresetAgent 和 PluginAgent 可激活 `Workspace` 技能运行 ARM64 Alpine 3.25 命令，并在 Asset 和客户机文件间传递数据。同一预设下的 PresetAgent 和 PluginAgent 共用 Asset URL 和容器工作目录。Android 随包提供 PRoot，Windows x64 使用带 VirtIO 9p 的 QEMU，四端统一通过 LayerFS 管理持久工作目录、分支与历史存档。构建前准备同一份 [智能体容器镜像和各平台运行时](docs/project/agent-container.md)。

智能体可分别激活 `FFprobe` 和 `FFmpeg`，读取媒体元数据或转码、裁剪媒体。两个技能在宿主运行，直接交换会话 Asset。 [宿主媒体技能](docs/project/agent-container.md#宿主媒体技能)

## 运行桌面版

在 Windows 和 Linux 上，直接运行 `minirp` 会打开独立的 WebUI 窗口。`minirp --web` 使用系统默认浏览器。加 `--no-open` 可只启动本机服务并显示访问链接，适用于无桌面环境或通过 WSL 访问。每次启动会分配本机回环端口，同一工作区同时只能由一个桌面后端打开。用 `Ctrl+C` 停止从命令行启动的服务。

构建需要 .NET SDK 10.0.405、Node.js 26 LTS、Python 3 和 CMake。Windows 另需 Visual Studio 的 C++ 桌面生成工具。Linux 或 WSL 需要 clang、zlib 开发包和标准 C/C++ 链接工具。构建脚本使用固定版本的 CEF SDK 编译薄宿主，安装包包含宿主程序。使用 API 或缓存时无须启动抓取浏览器。

### 构建桌面安装包

打包 MSI、DEB、RPM 或正式 APK 前，请按[容器与媒体构建说明](docs/project/agent-container.md)准备各平台运行时，在每个平台的 FFmpeg 目录放入同一份 `ffmpeg-source.zip`。

Windows 用 WiX Toolset 6 构建 MSI。脚本从当前 Node.js x64 发行包复制运行时和许可证，可用 `-NodeRuntime` 指定发行包目录。

```powershell
dotnet tool install --global wix --version 6.0.2
pwsh -File eng/package-windows.ps1
```

Linux 在目标架构上用 `dpkg-deb` 或 `rpmbuild` 构建，RPM 应在目标发行版上构建。安装包默认输出到 `artifacts/installers`。Windows 和 Linux x64 的自包含 Release 构建会裁剪 .NET 宿主。构建 amd64 DEB 还需 GNU `ar` 和 `xz`，用于无损压缩 ClearScript V8 等原生代码。

```sh
sh eng/package-linux.sh deb
sh eng/package-linux.sh rpm
```

两种安装包可复用同一份当前源码生成、已验证的 Linux Release 桌面产物。将 `MINIRP_LINUX_DESKTOP_PREBUILT` 指向 `eng/build-desktop.sh` 的输出目录，并继续提供相同的 Node.js、容器与媒体运行时。打包仍会核对版本、共享镜像及 FFmpeg 对应源码。

打包脚本会先检查暂存目录、安装包输出和依赖缓存所在磁盘的可用空间，空间不足会在构建前停止。Windows 和 Android 打包默认使用 `artifacts/.scratch`，Linux 打包默认使用 `TMPDIR` 或 `/tmp`。可以设置 `MINIRP_BUILD_SCRATCH`，把暂存移到空间更多的磁盘。该变量也适用于核心和桌面冒烟测试，它们默认使用系统临时目录。打包和核心测试会在结束时回收本次暂存，下次运行时会清理超过一天且未被占用的暂存。Android 的 PowerShell 打包入口和核心测试构建也需要 Python 3。在 WSL 无法调用 Windows 程序时，可以用 `MINIRP_WSL_HOST_PATH` 指定虚拟磁盘所在的 Windows 挂载点，例如 `/mnt/c`，一并检查宿主空间。

### 从源码直接运行

桌面版的图像和音视频转换使用随应用打包的 `ffmpeg`、`ffprobe`，PDF 元数据和页面渲染使用 `pdfinfo`、`pdftoppm`，从图片生成 PDF 使用 `img2pdf`。文本读取和 Asset URL 传递可以独立使用。

```powershell
pwsh -File eng/build-desktop.ps1
.\artifacts\desktop\win-x64\minirp.exe .
.\artifacts\desktop\win-x64\minirp.exe --web .
```

在 Linux 或 WSL 中构建和运行：

```sh
sh eng/build-desktop.sh
./artifacts/desktop/linux-x64/minirp .
./artifacts/desktop/linux-x64/minirp --web .
```

Windows 和 Linux 的构建脚本都可用 `MINIRP_WEB_PREBUILT` 指定已生成的静态资源目录。该目录需包含 WebUI 的 `index.html` 和桌面 OpenUI 的 `openui/index.html`。

Linux ARM64 的输出目录是 `linux-arm64`。构建会收录已准备的 Alpine Room 镜像和 Linux 独立 curl。用 `MINIRP_CONTAINER_IMAGE`、`MINIRP_QEMU_RUNTIME`、`MINIRP_LAYERFS_RUNTIME` 和 `MINIRP_CURL_RUNTIME` 指定已核验输入。Linux 可用支持 VirtIO 9p 和 mapped-xattr 的 `qemu-system-aarch64`，Windows 须使用项目固定补丁构建的 QEMU。镜像、运行时及旧盘迁移器的准备步骤见[智能体容器](docs/project/agent-container.md)。

WebUI 窗口与 BrowserAgent 共用经过验证的浏览器二进制，每个窗口和每个抓取任务使用各自的浏览器配置、Cookie 和缓存。Windows 优先使用 WebView2 Evergreen，再尝试系统 Chrome、Edge。Linux 优先复用完整的 Playwright Chromium，再尝试系统 Chromium、Chrome 或 Edge，包含可正常启动的 Snap Chromium。独立的 headless shell 无法提供应用窗口。用普通 Linux 用户启动，以便启用浏览器沙盒。

找不到合适的运行时时，MiniRP 会先查找本地兼容的 CEF。首次下载会显示用途和大小，确认后显示进度，可随时取消。校验成功后保存到用户目录的版本化缓存，并继续刚才的操作。选「稍后」可以在下一次需要时再确认。Linux 图形化安装提示使用 Zenity。`MINIRP_BROWSER` 可设置首选项，`MINIRP_BROWSER=cef` 直接使用 CEF。便携环境可用绝对路径环境变量 `MINIRP_BROWSER_DATA_DIR` 指定缓存根目录。

首次运行时创建或导入预设。在 WebUI 的设置中管理模型和提供商，配置保存在工作区的 `.minirp-desktop.json`。旧版 `.env` 仍可作为环境提供商的配置来源，格式见 `.env.example`。API Key 字段会遮盖显示。

用 `npm ci` 安装仓库的 Playwright 依赖后，可运行 `node tests/desktop-web-smoke.mjs <minirp 路径>`，在隔离工作区验证打包后的 WebUI。测试使用本地模拟模型，默认使用 Playwright Chromium，也可通过 `MINIRP_TEST_BROWSER=chrome` 选择已安装的 Chrome。

## Android

当前提供 Android ARM64 构建。需要 Android Studio 或 JDK 25、SDK 37、NDK 30.0.16248370 和 Node.js 26 LTS。通过 `JAVA_HOME` 或 PATH 选择 JDK，通过 `ANDROID_HOME` 指定 Android SDK。Gradle 根据锁文件构建随 APK 分发的 OpenUI 资源。

```powershell
pwsh -File eng/build-android.ps1 -Install
```

连接多个设备时，先用 `adb devices` 查看序列号，再用 `-Device` 选择目标。加上 `-Optimized` 可生成使用调试签名、启用发布版代码和资源裁剪的 APK，便于覆盖安装验证。

输出 `artifacts/MiniRP.apk`。也可用 Android Studio 打开 `apps/android`；先运行 `eng/build-native.ps1 -Runtime linux-bionic-arm64` 生成本地库。

Android 的世界和预设对话使用全屏页面。对话页支持流式 Markdown、可折叠的工具轨迹和附件；搜索轨迹缩进展示。长按支持分支的用户消息可从发送前的世界与智能体状态创建新对话。旧消息没有历史快照，不能分支。普通与群像房间的标题由 EnvAgent 通过世界 Library 更新。普通未命名房间完成首轮对话后由 EnvAgent 命名，也可以在世界对话中要求更新标题，或在聊天设置中手动编辑。

预设可以给 ChatAgent 配置一条隐藏的开场系统消息。有开场的预设在首页使用「新建对话」按钮，创建后由 ChatAgent 生成欢迎语。详见 [为新对话设置开场](docs/presets/workflows.md#为新对话设置开场)。

ChatAgent 可按需激活 `OpenUI` 技能，在 Markdown 中插入流式交互界面。支持图表、表格、表单、本地计算、筛选、图片和地图。可以试试「做一个可以调整人数和天数的旅行预算计算器」。界面随对话保存，单次运行期间的输入会在滚动和展开时保留。详见 [Android 生成式 UI](docs/android/generated-ui.md)。

首次打开 Android 版时，引导会带你添加提供商、获取模型列表并选好默认模型。点「我不懂」可复制模型服务或搜索与网页抓取的求助提示词，请助手查找当地可用的服务、核对订阅和 API 的费用，再按官方文档指导接入。

在「提供商」设置名称、协议、地址和 API 密钥；在「模型」自动获取可用模型、保存常用模型、为智能体指定模型。对话输入框下也可切换该页相关的智能体模型。提供商配置存入 DataStore，密钥用 Android Keystore AES-GCM 加密。文件选择器可附加任意类型的普通文件，智能体通过 Asset URL 访问。图片、音频、PDF 和视频能否作为原生媒体直接传给模型，取决于协议和模型。对话抽屉使用 Paging 3 按预设分页，默认打开聊天列表，收起预设列表。

Android 界面使用字符串资源，语言列表由 AGP 自动生成。可以在系统中单独设置应用语言，旧版系统通过 AppCompat 适配。支持 RTL，方向图标会镜像。界面图标使用 Google Fonts Material Symbols 官方子集。`assets/branding` 保存了应用图标原稿和各平台导出使用的资源。

.NET 的 Android/bionic NativeAOT 目前仍是实验支持。Android 与桌面的网络和浏览器请求由各平台适配层执行，智能体编排、协议转换和存储由 C# 核心处理。项目已验证 Windows x64、WSL Linux x64 和 Android ARM64 的产物。Linux 和 macOS 核心使用各自的 NativeAOT 工具链。

## 提供商

原生协议包含 OpenAI Responses、OpenAI Chat Completions、Anthropic Messages、Gemini 和 Ollama。OpenAI 兼容配置覆盖 DeepSeek、OpenRouter、Groq、Mistral、xAI、Together、Fireworks、SiliconFlow、Alibaba Cloud、Moonshot、Z.ai、Cerebras、SambaNova、Perplexity、NVIDIA、GitHub Models、LM Studio，以及自定义地址。

Android 和桌面 WebUI 都可在提供商设置中选择 [Coding Plan、Agent Plan 和模型订阅模板](docs/project/provider-plans.md)。

在 Android 或桌面 WebUI 的「设置 → 智能体」分别选择图像描述模型和音频描述模型。MiniRP 根据对话模型已知的输入能力和协议，默认启用它不支持的媒体类型的描述功能。配置好对应的描述模型后，对话模型会收到文字描述和原附件链接。

音频描述包含可辨认的语音和相关声音。音频描述模型使用 Gemini 或支持音频输入的 OpenAI Chat Completions 兼容接口。音频需要转换时，描述可能只涵盖开头最多 30 秒，模型会收到片段范围。

对话模型的输入能力未知时，只要配置了对应的描述模型，默认就会生成描述。可在对话模型设置中单独关闭图像或音频描述。描述请求只包含对应的附件和描述指令。

兼容程度取决于服务实际支持的模型、工具调用和思考参数。协议回归使用本地夹具验证，没有逐个使用真实服务密钥联调。平台专有的云账号登录和签名认证不在当前密钥配置范围内。

网页搜索支持 DeepSeek、Tavily、Exa 和 Brave Search。网页抓取支持 DeepSeek、Tavily 和 Exa。Android 和 WebUI 可在「设置 → 搜索和抓取 API → 供应商」分别选择两项服务并填写密钥。同一服务的密钥可用于搜索和抓取。DeepSeek 默认沿用已保存模型提供商的密钥。

桌面版也支持用 `MINIRP_SEARCH_PROVIDER` 与 `MINIRP_FETCH_PROVIDER` 选择服务。密钥分别使用 `MINIRP_SEARCH_API_KEY`（DeepSeek）、`MINIRP_TAVILY_API_KEY`、`MINIRP_EXA_API_KEY` 或 `MINIRP_BRAVE_SEARCH_API_KEY`。

搜索和网页抓取密钥可选。`realSearch` 在所选服务未配置、失败或没有结果时尝试 [Mwmbl 的免密钥搜索 API](https://developer.mwmbl.org/)。Mwmbl 也没有可用结果时，BrowserAgent 用现有的本地浏览器顺序尝试搜索网站。中国大陆尝试百度和 Bing，其他地区尝试 Google、DuckDuckGo 和 Bing。所有来源沿用相同的搜索结果格式。默认网页抓取策略会在 API 不可用时使用本地浏览器 Fetch。

## 网页工作流

预设的 `agentic_search` 默认开启。开启时，ChatAgent 的 `Search` 技能通过 `search` 和 `openUrl` 委托 SearchAgent。EnvAgent、PresetAgent 和 PluginAgent 也只得到这两个工具，直接使用各自作用域中的搜索和网页缓存。关闭时，ChatAgent 使用 `SearchFull` 自行处理研究，EnvAgent 可以为当前世界补充搜索指引。

`realFetch({ url, backend })` 保持同一工具接口：

- `api`：只调用所选网页抓取 API。
- `local`：显式使用临时 BrowserAgent；可用于重抓疑似截断的页面。
- `api_then_local`：API 出错、超时或返回空正文时使用本地浏览器。
- `auto`：采用配置的默认策略。

API 没有可靠的完整性字段时记录为 `unknown`。本地采集不加正文字符上限：原文完整归档，编辑稿存入 `page/markdown`，长内容通过 DB 分页读取。摘要保存在独立字段。无法访问的嵌入框架会被标记，避免宣称已完整采集。

通过 `api.Library.read(await api.Storage.getLibrary("research"))` 打开当前会话的研究缓存，在授权范围内读取和编辑候选结果。SearchAgent 用 `SearchWorkflow` 提交所选结果。分支和存档会保留缓存版本。

BrowserAgent 使用 `Browser` 操作和采集当前网页。抓取任务通过 `BrowserFetchWorkflow` 提交正文，结果页任务通过 `BrowserSearchWorkflow` 提交结果。BrowserAgent 也可使用 `SearchFull` 调用配置的 API 或查询缓存，本地网页操作由当前浏览器任务完成。

智能体可用 `api.ContainerFS` / `api.Assets` 创建和管理会话文件，并在回答中提供 Markdown 下载链接。Android 的 OpenUI 卡片也支持 Asset 图片和下载链接。

浏览器工具通过快照中的元素引用定位页面内容：`browserNavigate`、`browserSnapshot`、`browserClick`、`browserType`、`browserPressKey`、`browserScroll`、`browserWait`，再用 `capturePage` / `finishFetch` 提交。桌面复用官方 Playwright MCP 和 C# MCP SDK；Android 用 WebView 实现相同平台接口。页面 JavaScript 仅由固定采集代码执行，模型没有宿主代码执行工具。

相关设计来源：[Playwright MCP](https://playwright.dev/mcp/introduction)、[快照和引用](https://playwright.dev/mcp/snapshots)、[agent-browser](https://github.com/vercel-labs/agent-browser)、[browser-use](https://docs.browser-use.com/open-source/tools)、[Microsoft UFO MCP](https://microsoft.github.io/UFO/mcp/overview/)、[OpenAI computer-use 驱动](https://developers.openai.com/api/docs/guides/tools-computer-use-sdk-drivers)。

## 上下文与存储

ChatAgent、EnvAgent、SearchAgent 的会话和 SQLite DB 分别保存在 `conversations/<preset>/<chat>/agents`，彼此独立。PresetAgent 的会话和 DB 保存在 `preset_sessions/<preset>`，供该预设的所有聊天共享。临时 BrowserAgent 的 DB 保存在该对话的 `fetch` 目录。

用 `api.Storage.getLibrary("memory")` 获取当前智能体的记忆库地址，再用 `api.Library.read(url)` 打开 `notes`。历史库 `history` 的 `messages` 只读。优先用 `api.Ripgrep.search` 定位记录，用 `api.Ripgrep.replace` 局部修改可写字段。事务提交后，即使停止生成或重置代码环境，修改也会保留。

所有智能体都会被提示主动记录值得保留的信息，并及时更新过期笔记。`api.Library.read(await api.Storage.getLibrary("history"))` 用于在自己的会话中搜索和分页读取原始消息，无需依赖模型的上下文。压缩会滚动更新任务、事实、引用和 DB key 的摘要。后台压缩应用后，用摘要替换检查点覆盖的全部历史，并接回此后新增的消息。前台压缩保留尚未处理的输入。应用摘要时会归档被替换的历史和上一个检查点。世界进度和搜索缓存按聊天隔离，分支时恢复对应版本。

各智能体通过同一会话路径构建请求、估算输入和应用压缩。输入估算基于协议实际会发送的指令、消息、附件和工具定义。提供商返回输入 token 数时，后续请求沿用仍然匹配的用量基准，只估算新增内容。压缩、历史改写和模型切换会使旧用量基准失效。PresetAgent 用 `api.Storage.getContainer("preset")` → `preset.library` 读取当前配置，预设快照留在预设存储中。

异步压缩默认开启。用量到上下文窗口的 70% 时后台生成检查点，到 80% 时可应用已完成的检查点，并接回这期间新增的消息。检查点仍在生成时，默认继续回复，达到 95% 才等待。同步和异步压缩都从当前会话分支，用会话所选的模型续跑，并在分支末尾附加生成检查点的系统消息。分支保留模型窗口能容纳的原始消息前缀，可只读检索会话笔记和归档，生成的检查点会提示后续智能体关注相关事实和准确的 DB key。前缀能否命中缓存取决于模型提供商。

应用检查点后会按保留内容重新估算。在 Android 和桌面 WebUI 的已保存模型设置中，可调低上下文窗口、调整压缩阈值和切换异步压缩。留空或重置窗口字段时使用模型 API 上报的大小，未上报时使用提供商配置的回退值。调度会预留模型输出空间。

旧 Python 格式的对话会自动导入，并把原档备份到对话目录的 `migration/python-v1.json`。旧 `world_state.json` 保留；导入时迁移该预设的世界进度和缓存。Python 运行时已从主线移除，最后可运行的 Python 检查点为 Git 提交 `24a52c2`。

### 导出与导入

- 从右上角更多选项中的「聊天设置」选择图片或恢复默认头像。普通聊天和群像房间内的各个群聊都能单独设置。侧栏聊天列表只显示名称等列表信息，头像仍用于消息等相应位置。
- 群像房间的聊天气泡可在 Android 和桌面 WebUI 预览你在场的其他群聊。关闭 Copilot 后可直接回复。在 Android 上开启跨应用悬浮，并允许 MiniRP 显示在其他应用上层，切到后台后就能继续使用同一套悬浮控件。此时可查看所有在场群聊，启用 Copilot 时只显示 Copilot。新消息通知可单独开关，开启需要通知权限。
- 仅在「专业模式」下，点分支旁的 ⓘ 查看「回复详情」，或从右上角打开「会话详情」。Token 用量按模型请求累计，缓存命中和推理已包含在对应的输入、输出中。上下文窗口显示最近一次请求的输入占用，估算值会单独标注。
- Android 可从普通聊天和群像聊天的「更多选项」导出 JSONL 转录。世界、预设和插件子智能体转录页的下载按钮也可导出。插件子智能体导出当前选中的运行。该转录中的回复或工具仍在生成时，等它完成或停止后再导出。桌面在当前对话或面板的输入框运行 `/export-transcript 文件名.jsonl`。
- JSONL 使用 UTF-8。首行记录转录类型和来源，之后每行记录一条消息、思考过程、工具调用与回执、卡片或子智能体状态。附件只附带文件名与媒体类型。导出的内容可能包含私人对话，分享前请检查。
- 在 Android 聊天列表长按 Room 导出单个 Room，群像 Room 包含其中所有聊天。
- 在 Android 预设列表长按预设可导出预设或存档。预设文件包含配置和归属插件。存档还包含该预设的 Room、会话、附件、分支快照和作用域内的插件数据。
- 在 Android 或桌面 WebUI 打开预设选择器，从底部的「导入…」选择文件类型或查看说明。桌面 WebUI 可直接导入 `.minirp-room` 聊天档案。
- 桌面可在选定预设或 Room 后运行 `/export-room <文件>`、`/export-preset <文件>`、`/export-save <文件>`。恢复使用 `/import-preset <文件>` 或 `/import-save <文件>`。

导入保留原 UUID 和插件签名。标识相同且内容冲突时停止导入，保留本地数据。分享存档可能会分享私人聊天和附件。应用的提供商凭据、插件签名私钥和未发布草稿不随包导出。

## 插件

Android 和桌面使用同一种签名 `.plugin` 包，每个插件复用自己的 V8 isolate。清单声明 Actions、Assets、Skill、附件和设置。Actions 通过 URL 投递事件，Assets 以 WHATWG 字节流读取，跨包访问按资源可见性和签名证书校验。内置 `base` 插件提供应用设置、预设创建引导、开源许可证页和资源查看、编辑工具。智能体通过 Asset URL 接收附件和工具资源，获准使用的智能体默认启用 `Assets`。

[开发、签名与安装](docs/plugins/getting-started.md) · [完整 API 参考](docs/plugins/README.md) · [插件 SDK](sdk/javascript/) · [示例插件](examples/stream-assets/plugin/) · [MIT 许可证](LICENSE)

## 代码与验证

MiniRP 的核心使用 .NET 10 和 C#。桌面通过 ASP.NET Core 提供随包的 React WebUI。WebUI 与 Android 共用翻译资源和 OpenUI 卡片渲染器。Android 使用 Kotlin 和 Jetpack Compose Material 3 Expressive。宿主通过 UTF-8 C ABI 调用同一个 NativeAOT 核心。

[项目结构](docs/project/README.md)列出 HarnessCore、桌面、Android、测试、SDK 和构建入口。

NativeAOT 核心通过 `LibraryImport` 生成 P/Invoke，JSON 使用 source generator，SSE 使用 .NET 自带解析器。C ABI 用 `mc_create`、`mc_dispatch`、`mc_poll`、`mc_release`、`mc_destroy` 管理会话和事件，用 `mc_binary_take` 和 `mc_binary_write` 传输原始字节。 支持事件唤醒的宿主可以用 `mc_wait_for_events` 在读线程等待事件，在销毁核心前以 `mc_stop_waiting_for_events` 结束等待。实现 Run 级 Code Mode 虚拟机协议的宿主可通过 `mc_enable_code_mode_run_vm` 注册该能力。

```powershell
dotnet run --project tests/MiniRP.Core.Tests
.\apps\android\gradlew.bat -p apps/android :app:connectedDebugAndroidTest
```
