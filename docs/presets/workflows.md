# 世界与插件联动

## 为新对话设置开场

在预设页对 PresetAgent 说明你想要的开场。例如「新建对话时，请用旅馆老板的口吻欢迎刚抵达的玩家，并给一个行动线索」。PresetAgent 将引导保存到 `chat_agent.greeting_system_message`，设为空字符串即可关闭。开场字段只写这次欢迎时要做的事，长期角色指令写入 `templates/chat.library`。

创建新对话后，ChatAgent 以隐藏的系统消息收到引导，再生成用户可见的欢迎语。群像模式让每个角色在同一 Room 内开场一次。角色可在已加入的多个群聊发言，也可以保持安静。重开 Room 时继续未完成的开场。

如要给新建对话统一初始名称，向 PresetAgent 说明，例如「每次新建房间时先叫海港」。它会将名称保存到 `default_room_name`。留空时沿用自动命名。EnvAgent 可随后根据剧情更新当前 Room 标题。

## 选择日期来源

在预设对话里告诉 PresetAgent 日期应该怎样变化。例如「跟随现实日期」，或「从 2032 年 2 月 29 日开始，每次结束一幕由插件推进一天」。PresetAgent 用 `date_mode` 选择 `real` 或 `plugin`。插件模式用 `sim_date` 指定新 Room 的起始日期，格式为 `YYYY-MM-DD`。

- **真实日期**随设备本地日历更新，是新预设的默认值。
- **由插件推进**时，每个 Room 保存自己的日期。插件通过 `sessions` Library 的 `worldDate` 视图读写日期。关闭并重开 Room、分支、导出存档和再导入都会保留对应的时间线。旧预设的模拟日期会沿用。

需要手动改日期时，向 EnvAgent 指定日期。它通过 `world` Library 的 `sim_date` 字段设置当前 Room，格式为 `YYYY-MM-DD`。真实日期模式下，这次手动覆盖持续到下一个本地日期。EnvAgent 持有世界日期，ChatAgent 的 `{date}` 仍指现实日期。需要告诉角色世界日期时，可由插件 Skill 或 EnvAgent 通知。

## 让世界对行动有反应

角色可以触发插件技能，插件可以改变一项状态、发出事件，或请 EnvAgent 更新世界。EnvAgent 根据规则决定实际变化，再用系统消息告知受影响的角色。这样可以做值班交接、分组调查、资源调度、解谜、比赛复盘或共同维护一份任务清单。

建议把规则、状态、事件和界面分开。规则判断可以交给 EnvAgent 或插件的明确逻辑，状态放在插件自己的持久化设施里，状态卡只读这一份数据。需要持续跟进时，由插件提供授权的 Hook，智能体按权限订阅。完整示例见 [插件联动指南](../plugins/automation.md)。

## 让玩家看懂变化

例如调查任务推进后，让 EnvAgent 在聊天中发送一张 OpenUI 卡片，显示刚发现的线索和下一步可选行动。插件负责读取当前玩家有权查看的状态、计算差异并复用布局。只传变化字段，避免每轮重新生成整个面板。不要显示 GM 笔记、其他分组私密线索或未揭晓的结局。

由 PresetAgent 先用草稿卡片预览检查，再用小型测试房间验证已安装卡片。重点验证窄屏、大字号、从右向左布局、无障碍文本和切换语言后的状态保留。提交动作时重新核对权限与当前版本，重复点击只生效一次。若新版插件不可用，请 PresetAgent 打开同一项目中的草稿并逐项修复，保留原项目、签名和作用域。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/presets/workflows.md) · [English](../i18n/en/presets/workflows.md) · [日本語](../i18n/ja/presets/workflows.md) · [한국어](../i18n/ko/presets/workflows.md) · [Español](../i18n/es/presets/workflows.md) · [Français](../i18n/fr/presets/workflows.md) · [Deutsch](../i18n/de/presets/workflows.md)
<!-- /doc-languages -->
