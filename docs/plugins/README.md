# 插件开发

从[插件与 Skill](foundations.md)开始，了解如何导出只面向插件的能力、配置调用权限和发现服务。可直接打包[最小 TypeScript 示例](../../examples/typed-actions/plugin/)。

## 基础知识

- [开始开发插件](getting-started.md)从草稿编写服务、声明权限并验证已安装的插件。
- [运行环境与生命周期](runtime.md)介绍插件执行、清单与本地化。
- [容器、文件与 Library](library.md)介绍文件句柄、资源授权、事务和索引。
- [状态与卡片](state.md)介绍作用域、修订和变更通知。
- [打包、安装和验证](packaging.md)介绍签名包和实际入口的测试。

## 内置能力

[内置 Skill 索引](host-skills.md)按用途列出全部内置插件 API、权限及文档 Library。应用内可以从 `read_manual` 的 `skills` 主题进入。查看单个方法时，按名称从对应文档的 `methods` 仓库读取。

[SDK 类型](../../sdk/javascript/index.d.ts) · [清单 Schema](../../sdk/javascript/manifest.schema.json) · [预设设计](../presets/README.md)

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/README.md) · [English](../i18n/en/plugins/README.md) · [日本語](../i18n/ja/plugins/README.md) · [한국어](../i18n/ko/plugins/README.md) · [Español](../i18n/es/plugins/README.md) · [Français](../i18n/fr/plugins/README.md) · [Deutsch](../i18n/de/plugins/README.md)
<!-- /doc-languages -->
