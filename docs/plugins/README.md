# 插件开发

从[插件与 Skill](foundations.md)开始，了解如何导出只面向插件的能力、配置调用权限和发现 Skill。可直接打包[最小 TypeScript 示例](../../examples/typed-actions/plugin/)。

## 按任务查找

| 要做的事 | 先看这里 |
| --- | --- |
| 找到可用的 Skill、检查激活状态或读取方法签名 | [技能与设置](skills-settings.md#skills) |
| 声明 Skill、订阅 Hook、授权 Asset | [Actions 与资源](actions-assets.md) |
| 查看调用方身份、控制会话、查询房间和世界日期 | [Harness 与 Sessions](harness.md) |
| 让状态变化触发通知、展示和更新卡片 | [从事件到界面](automation.md) |
| 维护旧版插件、核对更新后的安装版本 | [升级旧插件](packaging.md#升级旧插件) |

- [Code Mode](codemode.md) 介绍 Agent 如何执行代码、复用变量和定位错误。
- [插件 SDK](sdk.md) 介绍插件端类型声明和运行时辅助函数。

## 基础知识

- [开始开发插件](getting-started.md)从草稿编写 Skill、声明权限并验证已安装的插件。
- [运行环境与生命周期](runtime.md)介绍插件执行、清单与本地化。
- [容器、文件与 Library](library.md)介绍文件句柄、资源授权、事务和索引。
- [状态与卡片](state.md)介绍作用域、修订和变更通知。
- [打包、安装和验证](packaging.md)介绍签名包和实际入口的测试。

## 内置能力

[内置 Skill 索引](host-skills.md)按用途列出全部内置插件 API、权限及文档 Library。Agent 在 Code Mode 中用 `await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))` 打开文档库，读取 `knowledge` 表的 `skills` 记录。插件直接调用 `await api.Skills.list()`，从获准使用的条目取得文档地址。在对应文档 Library 读取 `actions/<名称>`、`hooks/<名称>` 或 `exportedTypes/<package.Skill.Type>`。

[SDK 类型](../../sdk/javascript/index.d.ts) · [清单 Schema](../../sdk/javascript/manifest.schema.json) · [预设设计](../presets/README.md)

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/README.md) · [English](../i18n/en/plugins/README.md) · [日本語](../i18n/ja/plugins/README.md) · [한국어](../i18n/ko/plugins/README.md) · [Español](../i18n/es/plugins/README.md) · [Français](../i18n/fr/plugins/README.md) · [Deutsch](../i18n/de/plugins/README.md)
<!-- /doc-languages -->
