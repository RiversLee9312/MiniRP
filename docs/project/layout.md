# 项目结构

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/project/layout.md) · [English](../i18n/en/project/layout.md) · [日本語](../i18n/ja/project/layout.md) · [한국어](../i18n/ko/project/layout.md) · [Español](../i18n/es/project/layout.md) · [Français](../i18n/fr/project/layout.md) · [Deutsch](../i18n/de/project/layout.md)
<!-- /doc-languages -->

| 目录 | 内容 |
| --- | --- |
| `src/MiniRP.Core` | HarnessCore 的 C# NativeAOT 实现。负责智能体、模型协议、会话与版本化、SQLite 记忆、插件清单验证、Actions、Assets、事件队列。 |
| `src/MiniRP.Protocol` | 跨项目共用的协议与 JSON 表示。 |
| `src/MiniRP.Desktop` | 内置 ASP.NET Core WebUI 的桌面宿主与平台适配。ClearScript 提供 V8，平台负责 HTTP、浏览器、文件和工具进程。 |
| `apps/desktop-web` | React 桌面界面。使用同一套工作区命令和流式事件，构建时读取 Android 的语言与图标资源。 |
| `apps/android` | Android Studio 工程。Kotlin 和 Compose 页面、Paging 3、JNI 适配、Javet V8、OkHttp、系统 picker 与 WebView。 |
| `tests/MiniRP.Core.Tests` | HarnessCore、模型协议和插件端到端测试。 |
| `apps/android/app/src/androidTest` | Compose UI、Paging 和 JNI 集成测试。 |
| `sdk/javascript` | 插件作者使用的 TypeScript 声明、URL helper 和 manifest Schema。 |
| `sdk/MiniRP.Plugin.Tool` | 生成证书、打包、签名及验签命令。 |
| `examples/stream-assets` | 可签名运行的插件示例。 |
| `eng` | NativeAOT、桌面和 Android 构建入口。 |
| `assets/branding` | 品牌图片及图标来源记录。 |

在 `sdk/javascript/declarations/` 维护类型声明，在 `skill-types.mjs` 指定所属 Skill。修改内置契约后，从仓库根目录运行 `npm run generate --prefix sdk/javascript`，更新 `index.d.ts`、按 Skill 分组的 `skill-types.json` 和 C# 投影。运行 `npm run check --prefix sdk/javascript` 和 Core 回归测试验证契约。

智能体在 HarnessCore 中共用一套会话与工具运行机制。UI 通过 C ABI 收发 JSON 命令和事件，大资源通过独立的原始字节传输入口交付。插件声明由同一个核心解析，Android 与桌面仅提供 V8 和平台 I/O。

Android 由 ViewModel 持有界面状态，Compose 随生命周期收集。对话列表用消息和 Markdown 块的稳定 key 定位，抽屉使用 Paging 3 从 SQLite 目录分批读取。页面导航使用 Navigation Compose 类型路由，返回手势由 AndroidX 和 Material3 组件处理。

本地工作区数据、附件、插件包、证书与构建产物均由 [.gitignore](../../.gitignore) 排除。SDK 源码、示例源码、依赖锁文件和构建配置纳入版本控制。

房间文件格式、旧 JSON 转换和备份路径见[工作区迁移](workspace-identifiers.md)。Android 与 WebUI 如何读取和自动补齐历史见[运行路径](runtime.md)。
