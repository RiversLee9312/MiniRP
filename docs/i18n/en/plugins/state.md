<a id="topic-1"></a>

# Database and structured state

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · **English** · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.Storage.getContainer("plugin")
const file = await api.ContainerFS.getFile(volume, "settings.library")
const asset = await api.ContainerFS.open(file, ["read"])
try {
    const db = await api.Library.openDB(asset)
    try {
        const tx = db.transaction("settings", "readonly")
        const flag = await tx.store.get("flag")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(asset) }
```

After an update using the same package identity and signing certificate, `api.Storage.getContainer("plugin", scope)` migrates data from the old `db` API on first access. Open `data.library` through `api.ContainerFS`. The `entries` store keeps the original keys and each record has `content`, `revision` and `updatedAt`. You can edit the new Library. The host verifies the migration and keeps the old database for rollback.

<a id="topic-3"></a>

## Structured state and cards

`api.environment` can supply `session`, `chat`, `room`, `preset`, `agent` and, in ensembles, `participant`. Fields can be absent or `null` when their object is unavailable for the event. Structured state supports `session`, `room`, `chat` and `preset`. In ordinary conversations `room` and `chat` refer to the same storage scope. An ensemble Room scope covers all its Chats. The host isolates Chat scopes by Room and Chat.

| API | Arguments and result |
| --- | --- |
| `db.transaction("state", "readonly").store.get(key)` | `{key,value,revision}` |
| `const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | After saving a new value, send `{name:"state.changed",key,scope,value,previous,revision}` to a Hook in this package. Writing the same value retains the revision. |
| `skills[].stateEntries` | Read state through the authorized Skill’s read-only Library. Use plugin actions for changes. `api.Skills.inspect(skillUrl)` → `stateLibrary` → `state` → `db_key` → `api.Hooks.watch({key})`. |
| `skills[].cards` | Allow specified roles to reference cards declared by this plugin. The state bound to a card is read from the current scope. |

For entries declaring `onChange`, the host reserves a notification queue slot before writing to SQLite. If the queue is full, `tx.done` returns an error and leaves the value and revision intact. The caller can retry later with the current revision.

```js
const container = await api.Storage.getContainer("plugin", "room")
const file = await api.ContainerFS.getFile(container, "state.library")
const url = await api.ContainerFS.open(file, ["read", "write"])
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

See the [plugin integration guide](automation.md) for all fields, example programs, subscription behavior and event deduplication.

<a id="topic-4"></a>

### Localizing cards

Declare translatable text in `cards[].labels`. Each card can declare 1–48 text keys. Keys start with an English letter, are at most 48 characters long and may contain English letters, digits and underscores. Each text value is limited to 240 characters.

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

Cards declaring `labels` automatically receive `$labels`, `$title` and `$locale`. Avoid these three keys in bound state. When a card opens or the UI language changes, the host resolves its text again using the [manifest localization rules](runtime.md#topic-6), retaining the saved state and the same signed program. State fields such as user input and report content keep their original text. [Tool trace cards](skills-settings.md#topic-3) also support this declaration.

Handlers that generate language-dependent content can use the SDK’s `defineI18n`. A tool can include a translation in its result for the result card to reference via `$data`. Determine the text for the current language on each callback. Put standalone field labels that must immediately follow the UI language in `cards[].labels`.
