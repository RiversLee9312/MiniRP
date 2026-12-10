<a id="topic-1"></a>

# Connect agents, events and interfaces with plugins

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · [繁體中文](../../zh-TW/plugins/automation.md) · **English** · [日本語](../../ja/plugins/automation.md) · [한국어](../../ko/plugins/automation.md) · [Español](../../es/plugins/automation.md) · [Français](../../fr/plugins/automation.md) · [Deutsch](../../de/plugins/automation.md)
<!-- /doc-languages -->

When a user says “The gate on the bridge might close,” ChatAgent can stay in character and use a skill to report the risk. EnvAgent decides whether anything changes in the world. A state card displays the result. Dialogue is the entry point, with separate responsibilities for rules, state and presentation.

<a id="topic-2"></a>

## An end-to-end example

Start with the [terminal status example](../../../../examples/room-status/plugin/). It maintains a duty status within a room and illustrates the following flow.

1. ChatAgent or EnvAgent activates `room-status-status`. The Skill supplies three tools to read state, display a card and report changes.
2. The agent calls `plugin_room-status_report` with a brief new status. The JavaScript handler reads the current revision, validates the input and invokes `api.state.set`.
3. After the save succeeds, the host schedules `state.changed`. The handler compares the event’s previous and current values and uses `harness.send` to ask EnvAgent whether to advance the world. This API returns a queue receipt.
4. EnvAgent decides the actual update under the world rules. In ordinary conversations enable the example plugin’s `room-status-notifications` and invoke `plugin_room-status_notify_status`. The plugin sends a system message to ChatAgent through `harness.insertSystemMessage`. In ensembles, use `ensemble-chats`’s `chat_send` to notify a chat or `ensemble-chats`’ `send_message` to contact another Agent in the same Room. The example uses Room scope so multiple Chats in a Room read the same terminal status.
5. The agent calls `plugin_room-status_status-card` and Android displays an OpenUI card. Subsequent state changes update the open card. Reopening an old chat reads current state from the plugin.

Expand the tool trace for `report` to see the report and the value actually saved. Two read-only cards display them. Raw arguments and results remain available to copy. Cards receive the data for that tool invocation. See [tool trace presentation](skills-settings.md#topic-3).

Package and sign the example source, then enable it in the preset. To have an agent do it, ask PresetAgent to delegate to PluginAgent, with instructions to read this page, create a project, debug and deploy as requested. For manual packaging see the [development guide](packaging.md).

The example uses `manifest.json` and its `i18n` to provide Simplified Chinese settings, card titles and Skill text. It uses the callback’s `api.environment.locale` at runtime to generate errors for invalid status input. See [manifest and runtime localization](runtime.md#topic-6).

<a id="topic-3"></a>

## Declare state and cards

In the top-level `manifest.json`, each entry under `stateEntries` declares `key`, `scope`, `description`, `initial` and optional `onChange`. `initial` is a JSON object whose initial revision is 0. The description tells the agent what the state represents and when to consult it. Validate changes in the domain handler.

Each `cards` entry declares `id`, `title`, `program` and optional `state` and `labels`. Set `state` to the state entry’s `key` string. The OpenUI Lang program uses `$line` to reference the `line` field in that entry’s value. The example supplies `$title` and `$labels.current` through [card localization](state.md#topic-4).

```json
{
  "stateEntries": [
    {"key":"station","scope":"room","description":"最新值班状态","initial":{"line":"尚无变化。"}}
  ],
  "cards": [
    {"id":"station","title":"值班状态","state":"station","program":"root = Col([Title(\"值班状态\", \"md\"), Text($line)])\n$line = \"尚无变化。\""}
  ]
}
```

Use components supported by the renderer. Forms and buttons can return the user’s selection to the agent through OpenUI’s continue-conversation action. The agent then calls a plugin domain tool. The renderer manages temporary form state. The plugin confirms and persists long-lived state.

List declarations accessible to the Skill in `skills[].stateEntries` and `skills[].cards`. The host generates `plugin_<id>_<skill>-state({key})` and `plugin_<id>_<skill>-card({id})` respectively. The state read tool also returns `db_key`. Declare domain operations separately under `skills[].tools` and bind their own Actions URLs.

<a id="topic-4"></a>

## Debug cards in a draft

After activating `plugin-dev`, PluginAgent can complete the following loop independently on Android.

1. Use `plugin_card_catalog` to look up component signatures. The catalog is generated from the Android renderer’s component library and supports pagination with `next_offset`.
2. Write the card into the draft’s `manifest.json` and preview the declared card with `plugin_card_preview({id})`. Preview signs and loads the draft and reports OpenUI diagnostics, rendered text, dimensions, horizontal overflow and controls. Specify `width` and `dark` to test layouts and light/dark themes.
3. Add `handler` and `event` to run an Action from the draft first and populate bound state with test data. Ordinary sessions use the same virtual Chat and Room ID. `ensemble: true` uses different IDs. Each preview starts with independent temporary storage.
4. Take control labels from the preview and use `steps` to replay up to six steps. Omitting `value` clicks the control. Native inputs that support direct assignment also accept `value`. Check each interaction, rendered output and state. Form submission and link opening record the action and arguments for inspecting the actual payload.
5. Models with image input can pass `screenshot: true`. The host captures the card after interaction and attaches the PNG to the next model request. For long cards it captures the first screen. The result includes `cropped`.
6. Get the source Asset URL with `plugin-dev`, correct the source through `assets` and rerun the same preview. If the delegation requests deployment, submit a standalone Action test with `plugin_publish`. Display the card via the corresponding Skill in a chat under the target preset and observe a real interaction. See [verifying a deployed plugin](packaging.md#topic-6) for test roles and entry points.

The preview reuses Android’s chat WebView and OpenUI components. It returns structured results offline. Remote images and map tiles need network access in actual use. The desktop WebUI opens the interactive preview in the browser.

<a id="topic-5"></a>

## Read, update and subscribe

- `api.state.get({key})` returns `{key,scope,value,revision}`. The host locates the persistent storage using the event environment and declaration.
- `api.state.set({key,value,expected_revision})` replaces the JSON object and returns a new revision. Read current state first. On a revision conflict, reread it and decide whether the operation still applies. Writing the same value retains the original revision.
- Optional `onChange` uses a Hook URL from this package. The event contains `name:"state.changed"`, `key`, `scope`, `revision`, `value` and `previous`. It fires after successful persistence. Keep repeated actions idempotent and deduplicate external side effects by processed revision or domain ID.
- Agents use `db_read` to read the read-only projection identified by `db_key`. Subscribe with `db_watch({key,enabled:true})` and unsubscribe with `enabled:false`. Before the next model request, a system message reports changes and the agent can read the latest value. Consecutive changes may coalesce to the latest revision. Agents can also watch ordinary DB entries they create.
- Agents request writes through plugin domain tools. After validating the conditions, the plugin writes to its own storage. The session DB projection supports reading and subscriptions. Plugin state is authoritative.

<a id="topic-6"></a>

## Choose the right scope

| Scope | What to store | Example |
| --- | --- | --- |
| `session` | Private working state for one agent. | One character’s investigative leads. |
| `room` | Data shared by all Chats in an ensemble Room. Same as Chat for ordinary conversations. | Gate status for the room. |
| `chat` | Data private to one chat. | Investigation records for the bridge Chat alone. |
| `preset` | Configuration or reference material shared by a preset. | List of available maps. |

In ensembles `api.environment.room` is the enclosing Room ID, `chat` is the current Chat ID inside it and `participant` is the current character. The room list can have `room` without `chat`. Characters use `chat_send` to speak in their chats. EnvAgent manages membership with `set_chat_members`.

A character keeps one session within a Room. Its current Chat changes with the interaction. Use Room, Chat and character IDs to identify events and scopes. The plugin writes shared structured facts by revision. Commit state before notifying any Chat entitled to know. Keep local Chat data in Chat scope. Project fields readable by a character through its Skill and use `db_watch` to receive revision changes before the next model request. See [designing ensemble characters and state](../presets/modes.md#topic-3).

<a id="topic-7"></a>

## Design maintainable integrations

Name events for their domain meaning, such as “handover confirmed” or “lead verified.” The triggering tool validates input and permissions. Keep rules known only to EnvAgent in the environment layer. Tell a character the consequences it needs to know and their source. Exchange cross-plugin events and content through `api.actions.publish` and signed Assets. Bind UI buttons to existing domain operations so selection, presentation and agent calls share the same rules.

Test at least a normal update, duplicate input, concurrent writes, missing room context, identically named keys in two Chats in one Room, scope revocation and reopening an existing chat. Check actual state and visible outcomes: a queued receipt only confirms delivery to the queue. For ensemble boundaries use two Chats in one Room and at least one character belonging to only one of them.

Ensemble characters and their optional SearchAgents prepare concurrently. While the Room is open, characters process messages in their scenes and can invoke tools even if the user switches scenes or leaves the scene view. Declare shared preparation and opening state in the manifest or initialize it idempotently in the first tool that uses it. `room.loaded` is delivered asynchronously after openings finish and suits operations that should start only then. Handle concurrent updates by revision. Different characters’ start and end events may arrive in different orders.
