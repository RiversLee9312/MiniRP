# 数据库与结构化状态

## Library

下例是插件代码，假设已创建 `settings.library` 和 `settings` 仓库。首次创建请使用 [Library 的版本升级示例](library.md#创建和修改)。读取单条记录可直接调用 `db.get`。

```ts
const volume = await api.Storage.getContainer("plugin")
const file = await api.ContainerFS.getFile(volume, "settings.library")
const asset = await api.ContainerFS.open(file, ["read"])
try {
    const db = await api.Library.openDB(asset)
    try {
        const flag = await db.get("settings", "flag")
        return flag
    } finally { await db.close() }
} finally { await api.ContainerFS.close(asset) }
```

用同一包身份和签名证书更新后，`api.Storage.getContainer("plugin", scope)` 首次访问作用域时自动迁移旧 `db` API 的数据。通过 `api.ContainerFS` 打开 `data.library`。`entries` 仓库保留原键，记录包含 `content`、`revision` 和 `updatedAt`。新 Library 可编辑。宿主验证迁移结果，并保留旧数据库供回退。

## 结构化状态与卡片

`api.environment` 可提供 `session`、`chat`、`room`、`preset`、`agent` 和群像中的 `participant`。如果本次事件没有相应对象，其字段可缺失或为 `null`。结构化状态支持 `session`、`room`、`chat` 和 `preset`。普通对话中 `room` 与 `chat` 指同一个存储作用域；群像的 Room scope 覆盖其内所有 Chat，Chat scope 由宿主按 Room 与 Chat 两级隔离。

| API | 参数与结果 |
| --- | --- |
| `db.transaction("state", "readonly").store.get(key)` | `{key,value,revision}` |
| `const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | 保存新值后，向本包 Hook 发送 `{name:"state.changed",key,scope,value,previous,revision}`。写入相同值沿用原修订。 |
| `skills[].stateEntries` | 通过授权 Skill 的只读 Library 读取状态，用插件业务操作修改。 `api.Skills.inspect(skillUrl)` → `stateLibrary` → `state` → `db_key` → `api.Hooks.watch({key})`. |
| `skills[].cards` | 允许指定角色引用本插件声明的卡片。卡片绑定的状态通过当前作用域读取。 |

声明了 `onChange` 的条目会在写入 SQLite 前为通知预留队列位置。队列满时，`tx.done` 返回错误，值和修订号保留。调用方可稍后用当前修订号重试。

下例要求清单已在 `room` 作用域声明 `station`。插件通过 `getLibrary("state", scope)` 获得可写句柄，依次关闭数据库与句柄。并发更新发生修订冲突时，重新读取最新值，合并后再写入。

```js
const url = await api.Storage.getLibrary("state", "room")
try {
    const db = await api.Library.openDB(url)
    try {
        const tx = db.transaction("state", "readwrite")
        const {revision} = await tx.store.get("station")
        await tx.store.put({revision, value: {line: "Ready"}}, "station")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(url) }
```

Agent 读取已激活 Skill 的状态时，先取得 `const info = await api.Skills.inspect(skillId)`，确认存在 `info.stateLibrary`，再用 `api.Library.openDB` 打开。用 `const row = await db.get("state", "station")` 读取，订阅时传 `await api.Hooks.watch({key:row.db_key})`。收到变更后重新打开视图并读取，结束观察后调用 `api.Hooks.unwatch`。状态视图只读，修改操作走导出该状态的业务 Skill。

完整字段、示例程序、订阅行为及事件防重见 [插件联动指南](automation.md)。

### 卡片本地化

在 `cards[].labels` 中声明要翻译的文案。每张卡片可声明 1–48 个文案键。键以英文字母开头，最多 48 个字符，可包含英文字母、数字和下划线。每条文案最多 240 个字符。

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

声明 `labels` 的卡片自动获得 `$labels`、`$title` 和 `$locale`，因此绑定卡片的状态需要避开这三个键。打开卡片或切换界面语言时，宿主按[清单本地化规则](runtime.md#本地化)重新解析文案，沿用已保存的状态以及同一份签名程序。用户输入、报告内容等状态字段仍以原文显示。[工具轨迹卡片](skills-settings.md#工具轨迹展示)也可使用此声明。

处理器需要生成随语言变化的内容时，可使用 SDK 的 `defineI18n`。例如，工具可以在返回值中附加译文，再由结果卡片通过 `$data` 引用。每次回调应按当次语言计算文本。需要随界面语言即时变化的独立字段标签应放在 `cards[].labels` 中。

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/state.md) · [English](../i18n/en/plugins/state.md) · [日本語](../i18n/ja/plugins/state.md) · [한국어](../i18n/ko/plugins/state.md) · [Español](../i18n/es/plugins/state.md) · [Français](../i18n/fr/plugins/state.md) · [Deutsch](../i18n/de/plugins/state.md)
<!-- /doc-languages -->
