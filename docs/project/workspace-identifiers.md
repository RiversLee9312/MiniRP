# 工作区标识与旧档迁移

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/project/workspace-identifiers.md) · [English](../i18n/en/project/workspace-identifiers.md) · [日本語](../i18n/ja/project/workspace-identifiers.md) · [한국어](../i18n/ko/project/workspace-identifiers.md) · [Español](../i18n/es/project/workspace-identifiers.md) · [Français](../i18n/fr/project/workspace-identifiers.md) · [Deutsch](../i18n/de/project/workspace-identifiers.md)
<!-- /doc-languages -->

核心为每个 Preset、Room 和 Chat 分配小写 UUID。普通对话的 Room 和 Chat 共用 UUID。群像每个 Room 有自己的 UUID，内部各条 Chat 在创建时也各自获得 UUID。插件通过 [Harness API](../plugins/harness.md) 或 Environment 获取实际 ID。名称和角色标签用于显示与搜索。

旧版工作区首次启动时，宿主在打开目录数据库、会话和插件前迁移。迁移计划保存在工作区的 `identity-migration.json`，完成后会标记。宿主移动会话文件与 SQLite 恢复文件，更新分支、预设会话、世界、作用域、卡片与订阅的已知引用，并从迁移后的记录重建列表索引。改写前的 JSON 保存在 `identity-backup/`。重新启动会继续未完成的计划。

宿主能识别并迁移它管理的存储位置和字段。插件业务数据如果自己保存了旧 ID，作者可以通过列表接口或当前事件上下文重新取得 UUID，再更新业务条目。遇到同名数据库冲突或无法确定归属时，宿主会保留原文件，归属由插件作者结合数据恢复。

## 破坏性升级的隔离边界

以单个预设、插件项目和存储格式为迁移单位。先验证版本、所有权和可读性，再写入临时副本。读回并核对后才切换，保留旧源供回退。一个预设或工作进程的损坏不能阻止打开其他预设和修复工具。升级期间暂停该预设的普通聊天，允许进入预设编辑器、配置模型、切换预设和恢复已经开始的修复。

兼容性检查必须覆盖运行入口、角色模板及所引用的插件资源。升级程序自身应只依赖当前宿主提供的内置能力，不能要求先加载待升级插件。新增不兼容格式时同时更新识别条件、迁移与回退路径、导出元数据及重开测试。模拟缺失依赖、畸形输入、断电、并发访问和重复运行，确认没有重复发布或误改其他预设。

## 活动房间与可移植存档

活动房间保存在 `conversations/<preset>/<room>.library`。`RoomLibrary` 在同一 SQLite 事务中更新 `head`、`blocks`、`messages` 和 `ruler`。`blocks` 和 `messages` 每页最多 80 条，保存时按哈希跳过未变的页。打开时先读房间头和页摘要，按需读取记录并校验修订号。写入或导出完整文档仍可能读取全部历史。

首次选择旧 JSON 房间时，`Workspace.Select` 会写入临时库，读回并核对文档，验证通过后才发布，保留原修改时间。原文件移至房间目录下的 `migration/room-v1.json`，旧 Python 格式还会在转换前备份到 `migration/python-v1.json`。若中断后同名 JSON 和库并存，以库为准。库损坏时应保留两份文件供恢复，避免用旧副本覆盖新编辑。

导出房间或完整存档时，房间主文档仍是 `conversations/<preset>/<room>.json`。导入时在临时目录重建库，旧 Python 文档保留到首次选择时再转换。遇到同 ID 的房间，以文档内容检查冲突，不能用 SQLite 文件的字节布局判定两份存档是否一致。

## 分支存储与回退

房间和预设的历史版本使用同一套内容寻址存储。每个文件的清单按顺序引用 32 KiB 数据块，记录原长度和校验值。相同块跨版本复用，恢复任意分支不依赖父分支仍然存在。首次维护原始文件或 gzip 快照时，先逐字节验证重建结果再发布清单，并保留原文件。

执行日志与快照共用版本边界。普通分支继承历史调用和回执，分叉时仍在运行的调用标记为中断。暂停后追加消息时，发送前快照还要保留暂存修改、待恢复回合和通知消费状态。不能继承父分支的活动运行标记、订阅或外部提供商会话。压缩临时库继续隔离运行日志。

包含分支的导出使用 v2 格式，每个内容块只打包一次。导入时检查文件范围、清单、哈希和展开大小。旧客户端无法读取 v2，请在升级前保留原存档。当前版本仍可导入 v1。升级修复期间，旧 `PluginAgent` 工作进程及其记录只保留为只读历史，原工作库保留供核对，旧调用不会自动重放。宿主把可识别的旧草稿登记为当前预设的迁移项目副本。PresetAgent 用 `PluginDev` 打开并修复受影响的草稿，保留原签名者和作用域。
