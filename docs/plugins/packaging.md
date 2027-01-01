# 打包、安装与调试

## 清单存储

草稿和签名包都使用单个 SQLite 文件 `manifest.library`，其中 `manifest` 对象仓库的 `root` 键保存清单对象。文档中的 JSON 示例展示该对象的字段。发布时重新生成只读清单，原始草稿保留 TypeScript 入口。安装时先核验整个 ZIP 的签名，再打开清单。旧版第三方插件无法加载，请让预设 Agent 协助迁移源码并重新发布。

仓库示例使用可审阅的 `manifest.jsonl`、`guide.jsonl` 等开发源。构建步骤把示例编译到 `artifacts/libraries/examples/<示例名>/plugin`，下方 `pack` 命令会自动选择该目录。自有项目应先将开发源编译到独立打包目录，再对包含 `manifest.library` 的目录执行 `pack`。应用内草稿直接通过 Library 编辑，避免把 JSONL 当成运行时清单。

SDK 的通用 Library 导入命令可以将已有文档转成新库。把旧 JSON 放在插件目录外，目标文件必须尚不存在。

    dotnet run --project sdk/MiniRP.Plugin.Tool -- library import manifest source.json plugin/manifest.library
    dotnet run --project sdk/MiniRP.Plugin.Tool -- library export manifest plugin/manifest.library

## 创建证书、打包和验签

插件源文件可以使用 TypeScript。命令行 `pack` 需要 Node.js 来运行随 SDK 提供的编译器。应用内草稿使用同一份编译器，由宿主在调试和发布前运行。两种方式都只把生成的 JavaScript 写入签名包，保留原始草稿。编译检查语法，不执行插件，也不做静态类型检查。完整示例见[TypeScript 开发与发布](getting-started.md#typescript-开发与发布)。

下面的命令在项目根目录执行。为开发签名使用本地证书，正式发布可使用自己的 PKCS#12 证书。在需要让多个插件共享 `protected` Asset 时，在清单中设置相同的 groupId，再用同一张证书签这些包。保持证书与私钥备份，更新已经安装的包时需要同一张证书。

macOS ARM64 的打包工具在内存中读取 PFX。请使用只含目标签名私钥的 PFX，可保留完整证书链。工具会拒绝包含多个签名身份的 PFX，以防更新时选错证书。

1. 在当前终端设置 `MINIRP_SIGNING_PASSWORD`，签名工具从环境变量读取密码。把密钥存放在包目录以外。仓库的 `.gitignore` 会屏蔽 `.keys/` 和 `.pfx`。
2. 准备目录并生成私钥证书。以下为 PowerShell 示例。

       New-Item -ItemType Directory -Force .keys, artifacts/plugins
       dotnet run --project sdk/MiniRP.Plugin.Tool -- certificate .keys/dev.pfx

3. 打包并核对包名和证书的 SHA-256 指纹。

       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/stream-assets/plugin .keys/dev.pfx artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/typed-actions/plugin .keys/dev.pfx artifacts/plugins/typed-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/typed-example.plugin

打包工具拒绝覆盖既有输出。每次打包使用新产物名或移动上一个产物。安装包为 ZIP，压缩后和解包后的大小上限均为 128 MiB，至多 256 个条目。签名为 detached CMS，存放在 `META-INF/minichat.p7s`。签名输入固定为 UTF-8 字节，首行为 `MCPLUGIN/2`，之后按条目名 ordinal 升序，每行是大写 SHA-256 十六进制摘要、TAB、准确条目名、LF，结尾有 LF。签名条目不参与摘要。证书用来证明包的签名身份，允许自签名。

使用 `.mjs` 入口时，将导入的文件放到源码目录的对应位置，草稿项目则关联到对应包内路径。每个模块都参与签名。打包会检查清单和文件限制，运行草稿调试或已安装插件时才会检查导入与执行。调用用到导入代码的 Action，确认实际返回值。见[多文件 JavaScript](getting-started.md#多文件-javascript)。

## 安装和验证

- 在 Android 或桌面 WebUI 打开「设置 → 插件」，选择安装已签名的 `.plugin` 文件。核对确认页上的包名、证书指纹、权限和允许的网络来源，再确认安装。
- 从插件列表打开详情，可启用或停用第三方插件、调整其预设作用域、导出原始签名包或卸载。内置插件保持启用，没有独立安装包。已启用且适用于当前预设的插件如果声明了运行入口，可在详情中点按「运行」。插件声明的设置和 Markdown 页面也可在详情中打开。
- `stream-example` → `sizes.library` → `sizes` → `api.environment.chat + "/last-size"`
- 从旧版包迁移时，使用 `manifest.library`，保留原有包名、短 ID 和签名证书，按[迁移说明](foundations.md)更新 Skill与文档，再重新签名。旧的未签名 DB 与新签名身份分开存储。

## 归属预设

预设自己的插件在签名前把 `presetId` 写入 `manifest.library`，值为预设的小写 UUID。由 PresetAgent 在插件项目中创建和发布的插件由宿主填写该字段。预设包和存档包均携带归属该预设的原始签名包，导入时重新验签，新装插件的作用域默认为该预设。归属决定插件随哪个预设导出，运行作用域继续由宿主管理。旧版已发布草稿可由本地部署记录核对归属和签名。

## 调试与发布

PresetAgent 用 `PluginDev.projectList`、`projectOpen` 或 `projectCreate` 管理当前预设的草稿。如需激活，单独调用 `activateSkill` 并传入 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`，在下一次模型请求中打开要处理的草稿。关闭草稿文件句柄后再切换项目或运行以下检查。

```js
const dev = await api.Skills.open("PluginDev")
return await dev.pluginDebug({})
```

该调用签名、校验并加载草稿。加载成功只能证明入口可加载，还要实际调用 Skill 验证业务行为。调试内部处理函数时，传入草稿声明的 Hook URL 作为 `handler`，并在 `event` 中放入该处理器读取的字段。省略事件名时默认为 `actions.invoke`。返回的 `result` 是这次直接调用处理器的结果。验证公开接口时，在已获授权的插件中用 `api.Skills.open` 打开 Skill 并调用 Action，或由角色匹配的 Agent 激活 Skill 后在 Code Mode 中调用。示例见[在预设的插件项目中开发](getting-started.md#在预设的插件项目中开发)。

调试调用的 `handler` 必须是本包已声明处理器的 HookURL。请使用 `parseURL("minirp://hooks/<owner>/<handler>", "hook")`，替换为实际包名和处理器 ID，或使用已取得的同一 HookURL 对象。宿主会把调试事件的 `event.url` 填为 HookURL 对象。

普通草稿调试提供 `preset` 和本次调用的 `session`。它可以访问隔离的设置、数据库和本项目的资源、Actions。涉及 `chat` 或 `room` 状态的卡片，可在一次 `api.OpenUI.preview` 调用里用 `handler` 写入初始数据再渲染。需要真实网络、文件选择器、模型、Harness 或另一个插件配合的部分，留到安装后从对应入口验证。

截图成功时，`api.OpenUI.preview` 可以返回 PNG 的 `assetUrl`。用 `api.Assets.openRead` 读取，并在使用后关闭。

数据库作用域不可用时，回执会列出请求的作用域和当前事件提供的作用域。需要 `chat` 或 `room` 的 Action 应从具备该上下文的入口验证。测试卡片时可通过卡片预览初始化隔离的聊天数据。

### 验证已部署的插件

1. 用户明确要求发布时，调用 `pluginPublish`。有可独立执行的测试时，传入在草稿中验证过的 `handler`、`event` 和 `expectedResultJson`。宿主用隔离数据测试签名草稿，通过后才安装。省略 `handler` 时，宿主验证脚本能加载。更新保留已有设置，尤其要确认当前预设可以使用这个插件。

   第一次用 `pluginDebug` 省略预期结果，核对实际返回是否满足业务要求。如果回执为 `{"ok":true,"result":{"count":2}}`，发布时传 `"expectedResultJson":"{\"count\":2}"`。宿主解析这段 JSON，再精确比较字段、类型和数组顺序。已有调用也可以用 `expectedResult` 直接传 JSON 值，一次只传其中一个字段。
2. 选一个用户实际会用的入口和一组测试数据。例如技能声明给 ChatAgent 时，在目标预设的测试聊天里让角色报告「已交班」再显示状态卡，看工具轨迹及卡片文字。声明给 PresetAgent 的技能，可由 PresetAgent 激活后调用一次。带 `plugin.command` 的插件可在 Android 或桌面 WebUI 的插件详情中点按「运行」。设置、附件或宿主事件则分别打开设置、选择测试附件、触发相应事件。
3. 检查用户关心的结果。要保存状态就再读一遍，要通知另一个智能体就观察接收方的消息或实际状态变化。记录触发入口、输入、期望值和实测值。`queued` 或 `accepted` 回执只说明请求已排队。

发布返回插件的 `id`、`packageName`、`enabled`、`scope` 和 `verification`。安装后宿主会用新隔离数据复跑同一项检查，在 `verification` 中报告实际测试的 `generation` 和结果。`verification.ok:false` 表示插件已安装，但安装后的检查失败。用 `pluginVerify` 提交同样的参数，可对当前安装版本复测。它读取已安装的代码，也遵守草稿调试的隔离限制。

结果不匹配时，回执会标明失败的阶段，并完整列出预期和实际 JSON 的类型及内容，不截断诊断。核对字段、类型和数组顺序。如果显示预期为字符串、实际为对象或数组，检查是否把序列化文本传给了 `expectedResult`。在 `exec` 中把错误作为结果返回时，只有 `exec` 向模型投影才按预算压缩并提供完整结果的 Asset URL。

部署和项目修复都由同一预设中的 PresetAgent 完成。PresetAgent 可以直接验证自己能用的入口。若入口属于其他角色或需要点按客户端，就说明应在哪个对话或界面操作、预期会看到什么。报告中把等待实测的行为标为待验证。若实测出现偏差，在同一插件项目中按实际返回值或界面现象修复并复测。

### 手动排查

先用打包工具抓清单和签名错误，再分别验证安装、Hook、资源读取和取消。给大资源优先使用 `api.Assets.openRead`，逐块处理并在退出时取消 reader。通过 `api.Library` 保存跨调用或进程的状态，通过模块变量保存可重建的缓存。测试两个插件共享资源时，分别验证同组同证书访问、同组异证书拒绝安装、异组同证书拒绝 protected 访问，以及其他主体拒绝 private 访问。

插件失败由宿主上报 `plugin_error`，错误包含插件短 ID 和失败消息。回调中应显式处理来自宿主 API 的 Promise 拒绝。同一个插件的 Hook 可以与本插件的资源生成交错执行，更新共享状态时要考虑 `await` 间的顺序。升级和复现版本问题时记录 SDK API 版本、包名、证书指纹和相关 Hook URL。

## 升级旧插件

打包器始终在签名清单写入 `skillContractVersion: 5`；普通运行时和包读取在解析旧 guide 或执行 JavaScript 前直接拒绝更低版本。原签名包和签名身份保持不变。若要从可信旧签名包得到可编辑的 v5 草稿，在旧插件保持停用时使用显式离线迁移命令：

```sh
dotnet run --project sdk/MiniRP.Plugin.Tool -- migrate <legacy.plugin> <new-draft-dir> [expected-signer-fingerprint]
```

这个离线命令读取旧 guide，并拒绝坏签名、损坏 guide 和已占用目标。迁移过程中不会执行旧 JavaScript。若旧 Skill 引用了第三方类型，从源码重建该 Skill，并补齐提供方签名包及导入锁定信息。使用原签名者打包并验证草稿，保留原始签名包与数据。旧订阅若缺少当前契约或可验证授权，需要在会话中用标准 Flow 重新登记。已入箱消息保留。旧插件停用期间，该预设的修复和设置入口仍可用，其他预设也可继续使用。

旧 `PluginAgent` 工作进程及其记录只保留为只读历史，不能继续消息、恢复、归档或重新创建，旧 `agent-plugin` 模板也不能用于创建子代理。宿主将可识别的旧草稿登记为副本，保留原包名、源码、签名材料和部署记录，原工作进程目录保持不变。PresetAgent 用 `PluginDev.projectList()` 查找标有 `legacy: true` 的项目，再打开草稿修复。

先检查原项目的源码、包名、签名和预设作用域。旧包保持禁用，不能通过执行旧入口来迁移自身。旧 `manifest.json` 可解析时会转换为 `manifest.library`；清单损坏，或与已有的 `manifest.library` 冲突时，用 ContainerFS 查看、备份并修复，解决冲突前构建会失败。缺少源码时宿主会在登记副本中建立最小修复起点；缺少签名材料时明确报告缺项，保留原包，不要换签或扩大授权来绕过校验。继续使用项目保存的原签名者；发布回到同一插件 ID 和包身份，保留其他插件、用户数据、世界和历史。

引入破坏性变更时，按插件和预设分别迁移。验证新版可读、旧数据可恢复、安装后入口可用，再恢复依赖它的功能。测试应包含损坏包与正常包并存、更新过程中退出和同一升级重复执行。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/packaging.md) · [English](../i18n/en/plugins/packaging.md) · [日本語](../i18n/ja/plugins/packaging.md) · [한국어](../i18n/ko/plugins/packaging.md) · [Español](../i18n/es/plugins/packaging.md) · [Français](../i18n/fr/plugins/packaging.md) · [Deutsch](../i18n/de/plugins/packaging.md)
<!-- /doc-languages -->
