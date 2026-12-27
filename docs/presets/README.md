# 预设

选择「创建预设」，告诉 PresetAgent 想体验什么，也可以直接发角色卡或设定文档。它会询问还没确定的玩法、玩家操控方式和搜索偏好。想一次完成时，可以明确说明哪些选择由它决定。

> 创建一个雨夜旅馆的单角色预设。你扮演店主，我自己决定旅客的行动。客人进门时，店主递出一把没有房号的钥匙。关闭 Copilot 和网页搜索。其他细节由你决定，直接创建并完成。

- [制作与升级预设](preset-creation.md)对应内置手册 `preset-creation`，含文件、字段、提交顺序、群像示例和旧版修复方法。
- [角色与旁白写作](roleplay-dialogue.md)对应内置手册 `roleplay-dialogue`，介绍角色声线、对白节奏、开场和玩家自主权。
- [对话方式与房间](modes.md)介绍单角色、群像和桌游主持，以及如何分配角色、场景和可见信息。
- [网页搜索](search.md)解释预设搜索开关、统一查证方式和角色视角。
- [世界与插件联动](workflows.md)介绍开场、日期、世界状态和互动卡片。

## 导入与升级

导入角色卡时，先确认开场和角色口吻。旁白、GM 裁决和幕后世界交给 EnvAgent。导入带 Copilot 的群像时，把不同场景和交流范围拆成同一房间内的多条聊天，让同一人物在各处延续自己的记忆。

旧存档格式会在启动时自动迁移。若预设还需要人工检查，点「升级预设」进入预设编辑器。空输入框会预填可修改的提示，已有草稿会保留。发送后，PresetAgent 检查模板和依赖，自行打开需要修复的插件草稿，沿用原包身份、签名者、作用域和部署记录。旧 `PluginAgent` 工作进程保留为只读历史。通过校验后再开始新聊天。若缺少素材或签名，请保留旧项目和存档，并提供缺失的源文件，勿将密钥发进聊天。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/presets/README.md) · [English](../i18n/en/presets/README.md) · [日本語](../i18n/ja/presets/README.md) · [한국어](../i18n/ko/presets/README.md) · [Español](../i18n/es/presets/README.md) · [Français](../i18n/fr/presets/README.md) · [Deutsch](../i18n/de/presets/README.md)
<!-- /doc-languages -->
