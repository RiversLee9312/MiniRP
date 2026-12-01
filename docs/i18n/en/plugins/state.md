<a id="topic-1"></a>

# Database and structured state

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · [繁體中文](../../zh-TW/plugins/state.md) · **English** · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## DB

SQLite provides persistence. A plugin can open only its own `session`, `room`, `chat` or `preset` partitions. The default is `session`. Every method requires `db` permission. Keys are strings of 1–500 characters. Writes and replacements accept up to 256 Ki UTF-16 code units of text. Use `revision` to avoid overwriting changes already committed by another call.

| API | Arguments and result |
| --- | --- |
| `db.get` | `{scope?,key,start?,length?}` → `{missing:true}` if not found, otherwise `{key,revision,content,total_chars,start,next_offset}`. `length` defaults to 12000, maximum 64000. `next_offset:null` indicates the end. |
| `db.put` | `{scope?,key,content,expected_revision?}` → `{key,revision,total_chars}`. Existing keys require the current revision. Pass `0` on creation. |
| `db.patch` | `{scope?,key,old_string,new_string,replace_all?,expected_revision?}` → `{key,revision,total_chars}`. By default `old_string` must be unique. Rejects on no match or conflict. |
| `db.delete` | `{scope?,key,expected_revision}` → `{deleted:true,key}`。 |
| `db.list` | `{scope?,prefix?,after?,limit?,notes_only?}` → `{entries,next_after}`. `entries` includes `key,revision,chars,snippet`. Use the preceding page’s `next_after` as the next page’s `after`. |
| `db.search` | `{scope?,query,match?,prefix?,offset?,limit?,newest_first?,notes_only?}` → `{matches,next_offset,algorithm}`. Set `match` to `all`, `keys` or `content` for SQLite FTS5 trigram or literal search. |

For `db.list` and `db.search`, `limit` defaults to 30 and accepts 1–200. `notes_only` can exclude records whose keys start with an underscore.
<a id="topic-3"></a>

## Structured state and cards

`api.environment` can supply `session`, `chat`, `room`, `preset`, `agent` and, in ensembles, `participant`. Fields can be absent or `null` when their object is unavailable for the event. Both the DB API and structured state support `session`, `room`, `chat` and `preset`. In ordinary conversations `room` and `chat` refer to the same storage scope. An ensemble Room scope covers all its Chats. The host isolates Chat scopes by Room and Chat.

| API | Arguments and result |
| --- | --- |
| `state.get` | `{key}` → `{key,scope,value,revision}`. Read only entries declared by this plugin for which the current context exists. |
| `state.set` | `{key,value,expected_revision}` → same result as above. The revision must match. `value` is a JSON object of at most 32,768 characters. |
| `stateEntries[].onChange` | After saving a new value, send `{name:"state.changed",key,scope,value,previous,revision}` to a Hook in this package. Writing the same value retains the revision. |
| `skills[].stateEntries` | Allow specified roles to read entries declared by this plugin. The generated read tool returns `db_key` for `db_read` and `db_watch`. The plugin’s domain tools handle changes. |
| `skills[].cards` | Allow specified roles to reference cards declared by this plugin. The state bound to a card is read from the current scope. |

For entries declaring `onChange`, the host reserves a notification queue slot before writing to SQLite. If the queue is full, `state.set` returns an error and leaves the value and revision intact. The caller can retry later with the current revision.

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
