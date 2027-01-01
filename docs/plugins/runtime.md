# 运行时、清单与事件

在插件 Action 和 Code Mode 中，Promise 只在一次 Execution 内等待和结算。宿主持有 `AbortController`，通过只读的 `api.Harness.signal` 提供 `AbortSignal`，C# 接收 `CancellationToken`。常规 Action 返回 `Promise<Result>`。进度 Action 以 `async *` 实现，在 Action 记录中声明 `kind:"stream"` 和单项结果类型，宿主按需拉取并逐项校验。生命周期从标准 Hooks Skill 的只读 `onXxx` 字段发布，本包回调使用 `{handler}` 绑定。

清单和 API 的结构化 URL 使用 `{type, href}`，优先保留 API 返回的 URL 对象。SDK 的 `parseURL(text, type)` 校验文本 URL。聊天内容、Markdown 链接和命令文字仍是文本，宿主另外核对资源访问权限。打包器在签名清单写入 `skillContractVersion: 5`。

## 生命周期与执行

内置的 `base` 插件随 MiniRP 发布，提供应用设置、预设创建引导和开源许可证页。

- 启动时宿主加载已安装包，验证签名，随后向启用的插件投递 `app.ready`。内置插件随应用发布，拥有保留身份。启用的插件在手动安装、更新或由 PresetAgent 通过 `PluginDev` 发布后收到 `plugin.enabled`，重新启用时也会收到该事件。如果当前预设在允许的范围内，事件会使用它的上下文。限定预设的插件没有匹配上下文时，宿主会使用一个允许的预设。作用域为空时，启用事件可以运行，但无法访问工作区。停用、更新和卸载都会取消旧实例的调用、关闭它的 Asset 句柄并拒绝它仍在排队的 Harness 写入。已提交的数据按包名和证书指纹保留。停用状态由宿主持久化，签名包仍可导出。当前没有卸载 Hook。
- 每个已加载插件按需创建一个 V8 isolate。入口脚本每次 isolate 初始化执行一次，用 `globalThis.skills` 注册 Skill 实现，用 `globalThis.handlers` 注册本包处理器。使用方法或处理器收到的 `api`，不要把它存在全局变量里。两个调用可能在等待异步操作时交错，身份、作用域和资源授权都属于当前调用。同一 isolate 内可以复用全局缓存和内存状态，升级、卸载、应用退出或 isolate 因异常重建时会丢失它们。
- 每个插件有独立且有界的事件队列。普通 Hook 和 Actions 按入队顺序运行。技能工具、附件处理和动态资源由各自的调用方等待，可以在同一 isolate 内和普通 Hook 交错执行。每次调用拥有自己的参数、环境和待完成 Promise。单次 V8 执行仍是单线程，两个调用可在 `await` 边界交错。
- V8 步骤和宿主 I/O 在后台运行。一个插件等待模型、文件选择或网络时，别的插件照常接收事件。动态资源在首次拉取时执行。打开的 Asset 句柄 5 分钟后过期。单次 V8 步骤和 JS 清理均有 2 秒执行限制。取消宿主 I/O 后，宿主会清理对应调用。同一个 isolate 上的 V8 执行如果被中断、超时或未能完成清理，宿主会关闭它并在下一次调用时重新加载入口脚本。独立 isolate 继续运行。队列容量为 128。静态 Hook 订阅在发布前预留队列位置，队列已满时发布失败而不会静默跳过；宿主流式事件在队列满时仍可能被丢弃，Actions 有明确的接受回执。
- JavaScript 基线是 ECMAScript 2022，宿主提供 WHATWG Streams。可以用原生 `Uint8Array`、`ArrayBuffer`、`DataView` 和 Promise。运行环境是内嵌 V8，可用能力以本文所列为准。HTTP、文件选择、模型和持久化通过各自的宿主 API 完成。

### Web Crypto

插件可直接使用全局 `crypto`，包括入口脚本同步初始化时。访问随机数和加密运算无需额外清单权限。

- `crypto.getRandomValues(view)` 同步使用平台安全随机源填充整数类型的 TypedArray，返回同一个视图。每次最多 65,536 字节。
- `crypto.randomUUID()` 同步返回随机 UUID v4。
- `crypto.subtle` 提供异步摘要、密钥生成与导入导出、加密解密、签名验签、密钥派生、包装和解包。桌面使用随包的 Node.js 提供器，Android 使用系统 WebView 的原生 Web Crypto。算法和实验扩展取决于平台提供器。可参考 [Web Crypto 规范](https://www.w3.org/TR/webcrypto/) 和 [Node.js Web Crypto 算法表](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html)。

`CryptoKey` 可在同一插件 isolate 的后续调用中继续使用。只有允许导出的密钥可以用 `exportKey` 导出后再持久化。插件卸载、停用或运行时重建时，内存密钥会随 isolate 释放。TypeScript 项目可用 `DOM` 类型库取得标准 `Crypto` 和 `CryptoKey` 类型。

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

## 清单

`manifest.library` 位于 ZIP 根目录，UTF-8 编码，只读，由包签名覆盖。完整示例见 [示例清单](../../examples/stream-assets/plugin/manifest.jsonl)。

| 字段 | 类型和含义 |
| --- | --- |
| `id` | 宿主 UI、插件命令和技能工具前缀使用的短 ID。小写字母开头，允许小写字母、数字、连字符和下划线，至多 48 字符。 |
| `packageName` | URL 和签名身份使用的包名。使用 1 至 150 个 ASCII 小写字母、数字或点，首尾须为字母或数字。保留名称见[公开名称](foundations.md#公开名称)。 |
| `name` | 安装界面显示的名称，1–120 字符。 |
| `apiVersion` | 宿主契约版本，当前为 `2`。 |
| `entry` | ZIP 内的 UTF-8 入口路径。`.js` 是单脚本，最大 2 MiB。`.mjs` 是 ES 模块入口，包内 `.js` 和 `.mjs` 文件合计至多 2 MiB。 |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | 使用 HTTP 时列出精确 HTTP(S) origin，例如 `{type:"web", href:"https://example.com/"}`。路径、通配符和自动重定向不参与授权。 |
| `actions` | `handlers` 绑定本地回调，`subscriptions` 用 `{source: HookURL, target: {skill: SkillURL, method: string}}` 把事件交给本包的 Action。 |
| `hooks` | 本地生命周期回调绑定。跨 Skill 订阅使用 `actions.subscriptions`。 |
| `roomLoading` | 可选。声明群像角色的准备进度上限。 |
| `assets` | 资源声明数组，详见 Assets。 |
| `skills` | 本包公开、只读的 Skill Library AssetURL 数组，每个库描述一个 Skill。 |
| `stateEntries` | 插件维护的结构化状态声明，可按角色技能投影为会话 DB 的只读项。 |
| `dependencies` | 可选的运行时依赖包名数组。调用依赖包的 Skill 时仍须授权。 |
| `attachments` | 附件类型声明数组。 |
| `settings` | 设置节点数组。 |
| `i18n` | 可选。按语言覆盖清单中已声明的可翻译文本。 |

宿主的本地回调以 `handlers[导出名](event, api)` 被调用，可返回 Promise。`actions.handlers` 记录本包的 JS 导出名，用于兼容宿主事件和注册附件、动态 Asset 等本地处理器。静态订阅调用本包在 Skill 中声明的 Action。

`actions.handlers` 将处理器 ID（例如 `show-count`）映射到 `globalThis.handlers` 中的 JS 名（例如 `showCount`）。JS 名最多 64 字符，可用 ASCII 字母、数字、`_` 和 `$`。处理器在第二个参数接收 `api`。Skill的注册与 Hook 字段见[基础概念](foundations.md)。

模块在各自的 isolate 中按包内路径加载。同一文件在一个 isolate 中只求值一次，入口负责将回调登记到 `globalThis.handlers`。使用静态 `import` 和 `export`，用 `./` 或 `../` 指向同一签名包内的 `.js` 或 `.mjs` 文件，保留扩展名和大小写。包外依赖可在本地打包进输出。模块顶层用于同步初始化，异步宿主 API 放在回调里调用。见[多文件 JavaScript](getting-started.md#多文件-javascript)。

`api.environment` 是调用时的只读快照，可能含有 `locale`、`session`、`room`、`chat`、`preset`、`agent` 和群像角色 `participant`。无上下文的字段可能为 `null` 或缺失，例如 `app.ready` 没有会话。普通会话的 Chat 和 Room 使用同一个 UUID。群像的 Env 会话属于 Room，每个角色的 Chat 和 Search 会话也保存在 Room 内，事件的 `chat` 则指当前发生交互的那条 Chat。Preset 会话按预设共享，Fetch 和临时智能体按任务建立会话。作用域详见 [数据库与状态](state.md)。

用户可在插件管理中设置预设作用域。第三方插件默认在所有预设中运行，可仅启用所选预设，也可排除所选预设。仅启用所选预设时，插件也会跳过无预设上下文的事件。排除模式仍接收无预设上下文的事件。内置插件固定为全局。宿主保存此配置，签名包及其 `manifest.library` 保持只读。

作用域适用于事件、技能、附件、设置和通过 URL 调用的 Hook 与 Asset。插件使用 Harness API 显式指定预设时，宿主也检查目标预设。`api.Storage.getLibraryAssetURL("sessions", {view: "presets"})` 按作用域分页。预设删除后，插件的作用域不会自动扩大。

### 群像准备进度

在签名清单中写入以下配置。键是预设里的角色 ID，值是该角色从 0 开始的整数进度上限。

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

宿主在打开群像房间时读取已启用且对当前预设生效的插件清单。只计入房间已有的角色。同一角色在多个插件中声明的上限相加。角色只能用 `api.RoomLoading.roomProgress({progress})` 上报本轮自己的进度，上报值可以持平或增加。角色上报各自的进度上限时即完成准备。插件未声明上限的角色用 `api.RoomLoading.roomProgress({percent})` 上报，满进度是 100。角色自行决定何时上报进度。预设有开场指令时，角色须完成开场再报满。房间进度按各角色上报值之和除以各角色上限之和计算。上例中，Ada 报 3、Bryn 报 5，房间进度为 `(3 + 5) / 17`。

有有效声明时，未声明的角色仍会确认就绪。房间会等所有角色就绪且开场结束后开放。如果没有匹配的声明，沿用每个角色、每个开场等权的进度计算。

## 本地化

在清单中保留源文案，将翻译放在 `i18n.locales` 里。每项使用区分大小写的 RFC 6901 JSON Pointer，数组下标从 0 开始。指针的路径片段用 `~1` 表示斜杠，用 `~0` 表示波浪号。以下片段来自 [房间值班状态示例](../../examples/room-status/plugin/manifest.jsonl)。

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

宿主只接受指向已有字符串字段的指针。`i18n.locales` 至少有一份非空字典。每条译文须包含非空白字符，并满足目标字段的长度限制。支持以下字段。

- 顶层 `name` 和 `description`。
- 附件类型的 `name` 和 `description`，卡片的 `title` 与 `labels` 中的各项文案，状态条目的 `description`。
- 任意层级设置节点的 `title`、`description`、内联 `markdown`，以及选项的 `title`。
- Skill 的 `title`、`description`、`important`，以及 `display` 中的方法标题。例如 `/skills/0/display/report/title` 翻译 report 的显示名称。详细说明放在文档 Library。

标识符、权限、URL、选项值、模式约束、程序和独立 Asset 内容沿用清单原值。在 [OpenUI 卡片](state.md#卡片本地化)中引用 `$title` 和 `$labels`，或将运行时翻译写入卡片数据。

语言标签用 BCP 47（最多 128 个字符），比对忽略大小写。每个字段依次尝试请求的完整标签及其父标签、MiniRP 界面语言别名、`defaultLocale` 及其父标签、清单源文案。例如 `zh-TW`、`zh-HK` 和 `zh-MO` 可回退到 `zh-Hant`，`zh-CN` 和 `zh` 可回退到 `zh-Hans`，`pt-PT` 和 `pt` 可回退到 `pt-BR`。中文标签已指定简繁文字时，以指定文字为准。带扩展的 `en-US-u-ca-gregory` 依次尝试 `en-US-u-ca`、`en-US`、`en`。空缺或无效的请求语言从默认语言开始。若节点仍使用旧的 `titles` 映射，宿主先采用新字典中命中的设置标题，再按原方式查 `titles` 和源标题。切换界面语言后宿主按新语言重新解析这些文本，签名清单保持原样。

### 在处理器中翻译文本

每次回调从 `api.environment.locale` 读取语言。设置和 Action 使用宿主界面语言，智能体调用优先使用本次回合的语言，继而使用最近保存的会话或界面语言，最后使用英语。启动事件和旧宿主的语言可能为空或缺失。可在 isolate 内复用字典，翻译在每次需要文本时执行。

JavaScript SDK 的 `defineI18n` 用于运行时生成的通知、错误和卡片文本。在插件项目中把 [SDK 运行时](sdk.md) 复制到 `lib/minirp-sdk.mjs`，从模块入口按相对路径导入。`getLocale(api, fallback?)` 读取当前回调的语言，缺失或无效时使用所给语言，省略时用英语。在生成清单时可用 `localePointer("cards", 0, "labels", "status")` 构造翻译路径并处理字符转义。

```js
import { defineI18n, getLocale } from "./lib/minirp-sdk.mjs";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

运行时按同样的语言顺序逐键匹配。缺失或空白译文继续回退，最终使用可选 `source` 字典的原文或键本身。空键或全空白键返回空字符串。编号占位符从 `{1}` 开始，允许重排和重复。缺失、`null` 或 `undefined` 参数保留对应占位符。数值和布尔值按字符串插入。插入的文本保持原样，在将结果放进 HTML、Markdown 或 OpenUI 代码时，应用相应格式的转义。

## 宿主事件

宿主事件均含 `name`。聊天、工具等事件的详细 payload 需要 `harness.read`。没有该权限时仍能得到名称及环境。应用保留的权限和事件用在内置扩展中。

| 名称 | 触发时机和主要载荷 |
| --- | --- |
| `onAppReady` | 插件加载完成。无聊天上下文。 |
| `onPluginEnabled` | 启用的包成功安装、更新，或用户重新启用本包。 |
| `onPluginCommand` | 用户在 Android 或桌面 WebUI 的插件详情中点按「运行」。 |
| `onChatLoaded` | 打开普通聊天或群像 Room 中的一条 Chat。群像提供 `room`、`chat` 和 `preset`。 |
| `onRoomLoaded` | 群像 Room 已准备完成并可进入各场景。提供 `room`、`preset`、`chats` 和 `config`。 |
| `onChatChanged` | 打开首页或切换预设，`preset`、`config`。 |
| `onChatTitle` | 标题生成或更新，`id`、`name`。 |
| `onRoomTitle` | 群像 Room 的标题生成或更新，`id`、`preset`、`name`。 |
| `onLibraryChanged` | 会话或预设目录变化，可能有 `preset`。 |
| `onPresetChanged` | 当前预设配置变更，`config`。 |
| `onPresetCreated` | 预设建档后。事件环境带新预设 ID。拥有 `harness.read` 时还可读取 `preset` 和 `title`。 |
| `onMessageUser` | 用户消息已写入，`agent`、`block`、`text`，可附检查点或附件。 |
| `onMessageSystem` | 系统消息已写入，`agent`、`block`、`text`。 |
| `onMessageCompleted` | 智能体完成回复，`agent`、`text`。 |
| `onTurnStarted` | 开始一次模型请求，`agent`、`block`。 |
| `onTurnDelta` | 流式正文增量，`block`、`text`。 |
| `onTurnFinished` | 模型请求结束，`agent`、`block`、`interrupted`。 |
| `onTurnCancelled` | 工作区操作取消，可含 `request`。 |
| `onToolStarted` | 工具执行开始，`agent`、`block`、`name`（事件名覆盖原字段）、`arguments`。 |
| `onToolFinished` | 工具结束，`agent`、`block`、`text`。 |
| `onContextCompacted` | 智能体历史完成压缩。 |
| `onWorldChanged` | Room 世界状态已保存，`calendar` 为 `{mode,date}`。由 Harness 日期写入触发时，`request` 与排队结果对应。 |
| `onSkillActivated` | 模型首次通过 `activateSkill` 显式激活 Skill；获准 `harness.read` 时，载荷包含 `agent` 和类型为 SkillURL 的 `skill`。 |
| `onSettingsChanged` | 本包设置保存，`key`、`value`。 |

模型回合与工具生命周期，以及 Skill 激活，均通过标准 `Hooks` 发布。默认激活与从会话恢复的激活不会重复产生 `onSkillActivated`。若 OpenUI 已因卡片默认活跃，首次显式激活其流式模式也会触发该 Hook。

附件处理和动态资源通过各自的本包回调声明投递，事件名称为 `attachment.process` 和 `asset.requested`。

可监听 Asset 的 `asset.changed` 通过 Actions 订阅路由投递。参见 [监听 Asset 变更](actions-assets.md#监听-asset-变更)。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/runtime.md) · [English](../i18n/en/plugins/runtime.md) · [日本語](../i18n/ja/plugins/runtime.md) · [한국어](../i18n/ko/plugins/runtime.md) · [Español](../i18n/es/plugins/runtime.md) · [Français](../i18n/fr/plugins/runtime.md) · [Deutsch](../i18n/de/plugins/runtime.md)
<!-- /doc-languages -->
