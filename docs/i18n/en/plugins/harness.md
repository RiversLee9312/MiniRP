<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · [繁體中文](../../zh-TW/plugins/harness.md) · **English** · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

Every function returns a Promise. Optional target IDs default to those in `environment`. Calls reject if the required context is missing. Read methods accept `offset` (zero-based) and `limit` (default 30, range 1–100). Messages have the shape `{role,agent,text}`. Only user, assistant and system messages are returned. Text is limited to 8,192 UTF-16 code units per message.

Presets, Rooms and Chats use standard lowercase UUIDs, for example `7844467a-14ae-48eb-8ef7-9c34d21b484d`. An ordinary conversation’s Room and Chat share a UUID. In an ensemble, each Chat has its own UUID and the Room has a separate one. Obtain IDs from the Environment or a list API. Use the SDK’s `workspaceId(value)` to validate stored or externally supplied values. Plugin APIs reject legacy short IDs. Human-readable names are suitable for display and user selection.

| API | Permission | Arguments and result |
| --- | --- | --- |
| `harness.listPresets` | `harness.read` | `{offset?,limit?}` → `[{id,name}]`。 |
| `harness.listChats` | `harness.read` | `{preset?,room?,offset?,limit?}` → chats in an ordinary preset, or `[{id,name,members}]` in an ensemble Room. `members` contains character IDs. |
| `harness.getPreset` | `harness.read` | `{preset?}` → preset configuration JSON. |
| `harness.readChat` | `harness.read` | `{preset?,room?,chat?,offset?,limit?}` → `{id,room,preset,name,messages}`. Ensemble messages can include `participant` and `speaker`. |
| `harness.listRooms` | `harness.read` | `{preset?,offset?,limit?}` → Rooms in the preset, `[{id,name}]`. An ordinary preset’s Room and Chat share an ID. |
| `harness.readRoom` | `harness.read` | `{preset?,room?,offset?,limit?}` → `{id,preset,name,chats}`, where `chats` lists the Chats in that Room. |
| `harness.getWorldDate` | `harness.read` | `{preset?,room?}` → `{mode,date}`. `mode` is `real` or `plugin`, and `date` is `YYYY-MM-DD`. |
| `harness.setWorldDate` | `harness.write` | `{preset?,room?,date}` → `{queued:true,request}`. Targets the open Room in a preset using `plugin` date mode. |
| `harness.readSession` | `harness.read` | `{preset?,room?,chat?,agent?,id?,participant?,offset?,limit?}` → messages visible in the specified agent’s current context. Ensemble Chat/Search sessions are located by Room and character ID `participant`. Fetch and temporary agents can supply a task ID. Temporary sessions are accessible only to their owner. |
| `harness.getSessionInfo()` | `harness.read` | Returns `{model,provider,contextWindow,usedTokens,remainingTokens}` when the current callback is bound to a model session, or `null` when no session with a calculated context is available. |
| `harness.createChat` | `harness.write` | `{preset?}` → create and select a chat in an ordinary preset. |
| `harness.createRoom` | `harness.write` | `{preset?}` → create an ensemble Room and initialize its characters and Chats from the preset. EnvAgent can create, edit and archive group chats in the Room. |
| `harness.createPreset` | `harness.write` | `{name?}` → create a preset draft with the default name if omitted. PresetAgent completes setup when opened. |
| `harness.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → send a message and request a model reply. Agent choices are `chat`, `env` and `preset`. EnvAgent decides whether to advance according to the request and preset rules. Older plugins can still use `stage:true` to ask EnvAgent to consider advancing. When addressing `chat` in an ensemble, specify the room or inherit it from the event. Attachments require authorization in the current call. |
| `harness.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`. Queue a message in the active room’s agent inbox. In an ensemble, send it to enabled participants present in the selected Chat. An active model stream is interrupted and tools already running may finish. PresetAgent must already be generating. |
| `harness.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → insert a system message while an ordinary agent is generating, returning `{accepted:true}`. When idle, queue it for the history. For `chat` in an ensemble, target one character with `participant` or notify the room with `room`. |
| `harness.renameChat` | `harness.write` | `{room?,chat?,name}` → manually update the title of an ordinary Chat or a specified Chat in an ensemble Room. |
| `harness.renameRoom` | `harness.write` | `{room?,name}` → manually update a Room title. |
| `harness.generateTitle` | `harness.write` | `{chat?}` → ask EnvAgent to rename the current room with the `world-state` skill’s `set_room_title` tool. |
| `harness.setSearchMode` | `harness.write` | `{chat?,enabled}` → update the current preset’s agent search toggle. |
| `harness.setPrompt` | `harness.write` | `{chat?,agent?,text}` → save the agent’s system prompt, up to 16,000 characters. Also supports `search`, `fetch` and `title`. |
| `harness.branchChat` | `harness.write` | `{chat?,block}` → branch from the ID of a user message with a checkpoint and replay that message. |
| `harness.createTemporarySession` | `harness.write` | `{}` → `{id}`. Create an in-memory session using the current Chat model. It does not appear in the session list. Host-wide limit: 16. |
| `harness.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`. Run in the plugin’s own temporary session, retaining earlier context from that session. |
| `harness.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`. Release the session. Its ID is no longer usable. |
| `harness.generate` | `model` | `{text,system?}` → `{text}`. Run independent generation with the Chat model, up to 384 output tokens, without a session or tools. |

Writes generally return `{queued:true,request}`. This means the workspace queued the request. Confirm completion through the corresponding host event or a subsequent read. Ordinary messages are limited to 64,000 characters. Sending a system-role message starts generation. Inserting a system message while idle only writes it to the history.

<a id="topic-3"></a>

### Advance an ensemble room

During an ensemble Room story event, use `harness.send` to send EnvAgent instructions to advance the story. EnvAgent can inspect group chats and membership, create groups, replace members and archive chats that have left the story. Describe the story events that have occurred and the group changes desired. Verify the result with `harness.listChats`. Archived chats remain in the Room save. Active lists and ordinary chat reads use the currently active chats.

```js
async function closeStation(event, api) {
  return api.harness.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

To pause or reintroduce a character, the plugin guides EnvAgent through the same `harness.send`. The existing `ensemble-management` Skill provides `disable_chat_agent({ participant })` and `enable_chat_agent({ participant, message? })`. The tools asynchronously return `accepted`, `requested` and the current `lifecycle`. Disabling requires `enabled` and enabling requires `disabled`. Duplicate requests, requests during transitions and other invalid states immediately return a tool error. Use `inspect_chats` to check the character’s `lifecycle` (`enabled`, `stopping`, `disabled` or `starting`). The Room saves this state. The plugin implements story conditions, timing and user interactions.

- On a disable request, the host stops accepting new reply tasks and summarizes in-flight and pending messages in a system notice. If a turn is running, the host delivers the notice through steer. The character decides which messages to handle or set aside and confirms with the temporary `chat-agent-lifecycle` Skill’s `confirm_chat_agent_stopped` tool before deactivation takes effect. Private and public chats retain their respective visibility boundaries.
- To enable the character, it confirms with `confirm_chat_agent_enabled` from the same Skill. The turn then ends and the temporary Skill is removed. The host writes the enabled notification to the character session, appends EnvAgent’s optional `message` and starts accepting messages with an empty reply queue. Membership, private chats and history are preserved.

`getSessionInfo()` takes no target argument. It returns a snapshot of the session that triggered the callback, for example a tool-call or model-turn Hook. `model` is the model ID and `provider` the host-configured provider ID. `contextWindow` is the entire model window. `usedTokens` uses the context-compaction estimate, calibrated against provider-reported input usage when available. `remainingTokens` is the window minus current usage, floored at zero, before reserving space for model output.

The date is stored per Room. To set the next date for a story event, read the current date first, then submit the update. Confirm applied changes using `world.changed` and its `calendar` and `request` fields.

```js
async function finishScene({ nextDate }, api) {
  const { mode, date } = await api.harness.getWorldDate();
  if (mode === "plugin" && date !== nextDate) {
    return api.harness.setWorldDate({ date: nextDate });
  }
  return { date };
}
```
