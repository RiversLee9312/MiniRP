# 网页搜索

## 网页搜索是什么

预设的 `search_enabled` 是整份预设共用的网页搜索开关，默认开启。开启后，聊天角色、EnvAgent 和 PresetAgent 可以使用统一的 `Search` 技能查询真实网页。它们共用同一套搜索与抓取配置和缓存，不再委派给单独的搜索智能体。关闭后，`Search` 技能、`search` 和 `openUrl` 不再可用；已经存在的搜索缓存仍可按 Room 或预设读取，重新开启后继续使用。

搜索只向配置的搜索 API（DeepSeek、Tavily、Exa 或 Brave Search）请求，未配置或失败时尝试 Mwmbl 免密钥搜索。宿主不会改写查询，也不会用本地浏览器驱动搜索引擎。`search({query, limit?})` 返回完整结果记录，`limit` 是最大返回条数（1–50，默认 8），实际返回可能更少；Tavily 和 Brave Search 每次请求最多返回 20 条。结果和网页正文会写入只读 `searchCache` Library 与受管 Asset，Agent 和插件不能直接写入缓存。

`openUrl({url, backend?})` 读取网页 Markdown。默认的 `auto` 先复用缓存，再按宿主抓取策略先调用配置的抓取 API（DeepSeek、Tavily 或 Exa）；只有 API 失败、返回空正文或明确报告截断时，才回退到无模型的本地浏览器。`backend` 可显式选择 `api`、`local` 或 `api_then_local`。本地浏览器会执行页面 JavaScript 并采集完整正文，不会让模型点击、滚动、驱动搜索引擎或编造页面内容。本地抓取会在有限时间内等待正文 DOM 与同源嵌入框架稳定；无法读取的嵌入框架标记为 `partial`，等待超时标记为 `unknown`，两者都不宣称完整。桌面版为本地抓取使用隔离浏览器配置；Android 当前不提供隔离浏览器配置，自动抓取只调用 API，并拒绝显式 `local`。桌面版本地正文提取使用 Defuddle 0.19.13 清理模板噪声，保留 GFM 表格、绝对链接和完整长正文；同源嵌入框架的正文会追加到结果末尾。

PresetAgent 在创建预设时询问用户是否允许网页搜索，并把选择写入 `preset.library` 的 `search_enabled` 布尔字段。已有明确选择或授权时直接采用，尚未决定时再询问。旧预设的 `agentic_search` 无论原先为 true 还是 false 都曾允许搜索，读取时迁移为 `search_enabled = true`，并保留原文件备份。

### 配置范围

- `templates/chat.library → template → root → instructions` 写角色或主持人的行为、表达方式、可以做的决定和与玩家的边界。
- 搜索结果和网页是外部证据，世界设定由 `world.summary`、`world.rules`、`canon` 和阶段策略记录；给聊天角色的指令从角色视角写，把幕后设定留在世界和预设配置中。
- `search_enabled` 是整份预设共用的唯一网页搜索开关，不再按角色或模式分别委派。关闭后已有搜索缓存仍可读取，重新开启即可继续搜索。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/presets/search.md) · [English](../i18n/en/presets/search.md) · [日本語](../i18n/ja/presets/search.md) · [한국어](../i18n/ko/presets/search.md) · [Español](../i18n/es/presets/search.md) · [Français](../i18n/fr/presets/search.md) · [Deutsch](../i18n/de/presets/search.md)
<!-- /doc-languages -->
