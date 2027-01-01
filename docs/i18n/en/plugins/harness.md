<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · **English** · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

`api.Harness.selfUUID` identifies the current principal across executions. `callerUUID` identifies the immediate caller. `execution` and `callerExecution` identify their respective executions. Nested calls inherit no upstream privileges. `getCaller()` describes the immediate caller. `getExecution(id)` accepts only the current or immediate caller’s execution ID and defaults to the current execution.

## Sessions

Queue receipts include `request`. Use `watchCommand`, `waitCommand` and `cancelCommand` for an individual request. Workspace command callbacks cannot wait on their own queue. The host rechecks the originating and target presets and the signed installation. Ensemble character changes return separate transition requests. EnvAgent can observe them with `EnsembleManagement.watchLifecycle` or `waitLifecycle` and cancel an unconfirmed transition with `cancelLifecycle`. Confirmed character changes remain effective.

A queued response confirms receipt only. Before execution the host checks access to both the originating and target presets. Revoking either permission invalidates the queued request. Submit a new request after access is restored.

Plugins see only authorized methods on `api.Sessions`. The host checks permissions again at invocation. Use `api.Storage.getLibraryAssetURL("sessions", scope)` to read authorized views.

Every function returns a Promise. Optional target IDs default to those in `environment`. Calls reject if the required context is missing. Read methods accept `offset` (zero-based) and `limit` (default 30, range 1–100). Messages have the shape `{role,agent,text}`. Only user, assistant and system messages are returned. Paging is controlled only by `offset` and `limit`; message text is not truncated.

Presets, Rooms and Chats use standard lowercase UUIDs, for example `7844467a-14ae-48eb-8ef7-9c34d21b484d`. An ordinary conversation’s Room and Chat share a UUID. In an ensemble, each Chat has its own UUID and the Room has a separate one. Obtain IDs from the Environment or a list API. Use the SDK’s `workspaceId(value)` to validate stored or externally supplied values. Plugin APIs reject legacy short IDs. Human-readable names are suitable for display and user selection.

| API | Permission | Arguments and result |
| --- | --- | --- |
| `api.Sessions.watchCommand` | `harness.write` | `{request} → StateFlow<WorkspaceCommandUpdate>` |
| `api.Sessions.waitCommand` | `harness.write` | `{request} → Promise<WorkspaceCommandUpdate>` |
| `api.Sessions.cancelCommand` | `harness.write` | `{request} → Promise<{requested:boolean}>` |
| `api.Sessions.getSessionInfo()` | `harness.read` | Returns `{model,provider,contextWindow,usedTokens,remainingTokens}` when the current callback is bound to a model session, or `null` when no session with a calculated context is available. |
| `api.Sessions.createChat` | `harness.write` | `{preset?}` → create and select a chat in an ordinary preset. |
| `api.Sessions.createRoom` | `harness.write` | `{preset?}` → create an ensemble Room and initialize its characters and Chats from the preset. EnvAgent can create, edit and archive group chats in the Room. |
| `api.Sessions.createPreset` | `harness.write` | `{name?}` → create a preset draft with the default name if omitted. PresetAgent completes setup when opened. |
| `api.Sessions.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → send a message and request a model reply. Agent choices are `chat`, `env` and `preset`. EnvAgent decides whether to advance according to the request and preset rules. Older plugins can still use `stage:true` to ask EnvAgent to consider advancing. When addressing `chat` in an ensemble, specify the room or inherit it from the event. Attachments require authorization in the current call. |
| `api.Sessions.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`. Queue a message in the active room’s agent inbox. In an ensemble, send it to enabled participants present in the selected Chat. An active model stream is interrupted and tools already running may finish. PresetAgent must already be generating. |
| `api.Sessions.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → insert a system message while an ordinary agent is generating, returning `{accepted:true}`. When idle, queue it for the history. For `chat` in an ensemble, target one character with `participant` or notify the room with `room`. |
| `api.Sessions.branchChat` | `harness.write` | `{chat?,block}` → Branch from the ID of a user message with a checkpoint and replay that message. The retry variant retains the source conversation title, shares its sidebar entry and can be selected at the original message. |
| `api.Sessions.createTemporarySession` | `harness.write` | `{}` → `{id}`. Create an in-memory session using the current Chat model. It does not appear in the session list. Host-wide limit: 16. |
| `api.Sessions.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`. Run in the plugin’s own temporary session, retaining earlier context from that session. |
| `api.Sessions.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`. Release the session. Its ID is no longer usable. |
| `api.Sessions.generate` | `model` | `{text,system?}` → `{text}`. Run independent generation with the Chat model, up to 384 output tokens, without a session or tools. |

Writes generally return `{queued:true,request}`. This means the workspace queued the request. Confirm completion through the corresponding host event or a subsequent read. Ordinary messages are limited to 64,000 characters. Sending a system-role message starts generation. Inserting a system message while idle only writes it to the history.

<a id="topic-3"></a>

### Advance an ensemble room

During an ensemble Room story event, use `api.Sessions.send` to send EnvAgent instructions to advance the story. EnvAgent can inspect group chats and membership, create groups, replace members and archive chats that have left the story. Describe the story events that have occurred and the group changes desired. Verify the result with `api.Storage.getLibraryAssetURL("sessions", {view: "chats"})`. Archived chats remain in the Room save. Active lists and ordinary chat reads use the currently active chats.

```js
async function closeStation(event, api) {
  return api.Sessions.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

To pause or reintroduce a character, the plugin guides EnvAgent through the same `api.Sessions.send`. The existing `EnsembleManagement` Skill provides `api.EnsembleManagement.disableChatAgent({ participant })` and `api.EnsembleManagement.enableChatAgent({ participant, message? })`. The tools asynchronously return `accepted`, `requested` and the current `lifecycle`. Disabling requires `enabled` and enabling requires `disabled`. Duplicate requests, requests during transitions and other invalid states immediately return a tool error. Use `directory.agents` in the `chats` Library to check the character’s `lifecycle` (`enabled`, `stopping`, `disabled` or `starting`). The Room saves this state. The plugin implements story conditions, timing and user interactions.

- On a disable request, the host stops accepting new reply tasks and summarizes in-flight and pending messages in a system notice. If a turn is running, the host delivers the notice through steer. The character decides which messages to handle or set aside and confirms with the temporary `ChatAgentLifecycle` Skill’s `confirmChatAgentStopped` tool before deactivation takes effect. Private and public chats retain their respective visibility boundaries.
- To enable the character, it confirms with `confirmChatAgentEnabled` from the same Skill. The turn then ends and the temporary Skill is removed. The host writes the enabled notification to the character session, appends EnvAgent’s optional `message` and starts accepting messages with an empty reply queue. Membership, private chats and history are preserved.

`getSessionInfo()` takes no target argument. It returns a snapshot of the session that triggered the callback, for example a tool-call or model-turn Hook. `model` is the model ID and `provider` the host-configured provider ID. `contextWindow` is the entire model window. `usedTokens` uses the context-compaction estimate, calibrated against provider-reported input usage when available. `remainingTokens` is the window minus current usage, floored at zero, before reserving space for model output.

The date is stored per Room. To set the next date for a story event, read the current date first, then submit the update. Confirm applied changes using `world.changed` and its `calendar` and `request` fields.

Use `api.Storage.getLibraryAssetURL("sessions", {view, ...target, offset, limit})` to open a scope- and permission-filtered page, then open its `records` store with `api.Library.read`. Views are `presets`, `rooms`, `chats`, `room`, `chat`, `worldDate`, and `session`. Use `Selector.all().select(db.tables.records).result()` for lists and `Selector.where(Selector.key().eq("value")).select(db.tables.records).result()` for a single record. Pages contain at most 100 entries in page order. Only a single record’s `name` or clock `date` can be changed; the host queues the change and rechecks it before execution. Stale pages are rejected. A write-only plugin can specify `writeOnly: true` on a single-record view and write `name` or `date` without reading the existing value.

```js
async function finishScene({ nextDate }, api) {
  const url = await api.Storage.getLibraryAssetURL("sessions", { view: "worldDate" })
  await using edit = await api.Library.modify(url)
  const clock = (await Selector.where(Selector.key().eq("value")).select(edit.tables.records).result())[0]
  if (clock.mode === "plugin" && clock.date !== nextDate) {
    await Transform.set(Selector.value(), {...clock, date: nextDate}).apply(Selector.where(Selector.key().eq("value")).select(edit.tables.records))
    await edit.finish()
  }
}
```
