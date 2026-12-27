<a id="topic-1"></a>

# Connect agents, events and interfaces with plugins

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · [繁體中文](../../zh-TW/plugins/automation.md) · **English** · [日本語](../../ja/plugins/automation.md) · [한국어](../../ko/plugins/automation.md) · [Español](../../es/plugins/automation.md) · [Français](../../fr/plugins/automation.md) · [Deutsch](../../de/plugins/automation.md)
<!-- /doc-languages -->

When a user says “The gate on the bridge might close,” ChatAgent can stay in character and use a skill to report the risk. EnvAgent decides whether anything changes in the world. A state card displays the result. Dialogue is the entry point, with separate responsibilities for rules, state and presentation.

<a id="topic-2"></a>

## An end-to-end example

Start with the [terminal status example](../../../../examples/room-status/plugin/). It maintains a duty status within a room and illustrates the following flow.

1. ChatAgent or EnvAgent activates `minirp://skills/example.minichat.roomstatus/Status` to read authorized state, show cards and call `report` to record changes.
2. The agent calls `report` with a brief new status. The JavaScript handler reads the current revision, validates the input and invokes `Library.transform`.
3. After the save succeeds, the host schedules `state.changed`. The handler compares the event’s previous and current values and uses `api.Sessions.send` to ask EnvAgent whether to advance the world. This API returns a queue receipt.
4. EnvAgent decides the actual update under the world rules. In ordinary conversations enable the example plugin’s `minirp://skills/example.minichat.roomstatus/Notifications` and invoke `notifyStatus`. The plugin sends a system message to ChatAgent through `api.Sessions.insertSystemMessage`. In ensembles, use `Communications`’s `api.Communications.chatSend` to notify a chat or `Communications`’ `api.Communications.sendMessage` to contact another Agent in the same Room. The example uses Room scope so multiple Chats in a Room read the same terminal status.
5. The agent calls `api.OpenUI.show({skill: parseURL("minirp://skills/example.minichat.roomstatus/Status", "skill"), id: "station"})` and Android displays an OpenUI card. Subsequent state changes update the open card. Reopening an old chat reads current state from the plugin.

Expand the tool trace for `report` to see the report and the value actually saved. Two read-only cards display them. Raw arguments and results remain available to copy. Cards receive the data for that tool invocation. See [tool trace presentation](skills-settings.md#topic-3).

Package and sign the example source, then enable it in the preset. To have PresetAgent do it, ask it to read this page, open or create a draft in the current preset, and debug and publish it as requested. For manual packaging see the [development guide](packaging.md).

The example uses `manifest.library` and its `i18n` to provide Simplified Chinese settings, card titles and Skill text. It uses the callback’s `api.environment.locale` at runtime to generate errors for invalid status input. See [manifest and runtime localization](runtime.md#topic-6).

<a id="topic-3"></a>

## Declare state and cards

In the top-level `manifest.library`, each entry under `stateEntries` declares `key`, `scope`, `description`, `initial` and optional `onChange`. `initial` is a JSON object whose initial revision is 0. The description tells the agent what the state represents and when to consult it. Validate changes in the domain handler.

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

`skills[].stateEntries` and `skills[].cards` restrict the entries and cards each Skill can expose. After activation, use `api.Skills.inspect` in Code Mode to discover the read-only `stateLibrary` and `cards`. Each record in `state` includes `value`, `revision`, `scope`, `description`. Update state through the business methods exported by `skills[].service`.

```ts
const info = await api.Skills.inspect({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })
await using db = await api.Library.read(info.stateLibrary)
return await db.get("state", "station")
```

<a id="topic-4"></a>

## Debug cards in a draft

After activating `PluginDev` in the current plugin project, PresetAgent can complete the following loop independently on Android.

1. Open the read-only Library at `(await api.Skills.inspect("OpenUI")).catalog`. Read `root` in the `catalog` store, check `available` and search its `text` for component signatures from the Android renderer.
2. Write the card into the draft’s `manifest.library` and preview the declared card with `api.OpenUI.preview({id})`. Preview signs and loads the draft and reports OpenUI diagnostics, rendered text, dimensions, horizontal overflow and controls. Specify `width` and `dark` to test layouts and light/dark themes.
3. Pass the package’s handler HookURL, for example `parseURL("minirp://hooks/<owner>/<handler>", "hook")` with the actual identifiers, as `handler` and supply `event` to run a draft callback and seed test data first. Ordinary sessions use the same virtual Chat and Room ID. `ensemble: true` uses different IDs. Each preview starts with independent temporary storage.
4. Take control labels from the preview and use `steps` to replay up to six steps. Omitting `value` clicks the control. Native inputs that support direct assignment also accept `value`. Check each interaction, rendered output and state. Form submission and link opening record the action and arguments for inspecting the actual payload.
5. Models with image input can pass `screenshot: true`. The host captures the card after interaction and attaches the PNG to the next model request. For long cards it captures the first screen. The result includes `cropped`.
6. Locate the current plugin project with `await api.Storage.getContainer("pluginDraft")`, get the source PathURL with `api.ContainerFS.getFile`, and use `api.Ripgrep.search` and `api.Ripgrep.replace` as needed to locate, edit and rerun the same previews. When publishing is requested, submit a standalone Action test with `pluginPublish`. Display the card via the corresponding Skill in a chat under the target preset and observe a real interaction. See [verifying a deployed plugin](packaging.md#topic-6) for test roles and entry points.

The preview reuses Android’s chat WebView and OpenUI components. It returns structured results offline. Remote images and map tiles need network access in actual use. The desktop WebUI opens the interactive preview in the browser.

<a id="topic-5"></a>

## Read, update and subscribe

- `await api.Storage.getLibrary("state", scope)` → `await api.Library.read(url)` → `await db.get("state", key)` → `{key,value,revision}`
- [`await edit.put("state", {revision,value}, key); await edit.finish()`](state.md)
- Optional `onChange` uses a package-local `{handler}` binding. The event contains `name:"state.changed"`, `key`, `scope`, `revision`, `value` and `previous`. It fires after successful persistence. Keep repeated actions idempotent and deduplicate external side effects by processed revision or domain ID.
- `current()` reads the latest state, or `undefined` before the first emission. `next()` waits for a new value. `api.Hooks.stateFlow(field)` yields current state and conflated updates. `api.Hooks.sharedFlow(field)` yields new events, including duplicates. For cross-turn delivery, pass a host-backed Flow to `api.Communications.subscribeFlow({flow})` and keep its `id` for `unsubscribeFlow({id})`. Reopening the same session restores the subscription. New Inbox entries request a wake-up subject to pause and permission rules.
- Agents request writes through plugin domain tools. After validating the conditions, the plugin writes to its own storage. The session DB projection supports reading and subscriptions. Plugin state is authoritative.

<a id="topic-6"></a>

## Choose the right scope

| Scope | What to store | Example |
| --- | --- | --- |
| `session` | Private working state for one agent. | One character’s investigative leads. |
| `room` | Data shared by all Chats in an ensemble Room. Same as Chat for ordinary conversations. | Gate status for the room. |
| `chat` | Data private to one chat. | Investigation records for the bridge Chat alone. |
| `preset` | Configuration or reference material shared by a preset. | List of available maps. |

In ensembles `api.environment.room` is the enclosing Room ID, `chat` is the current Chat ID inside it and `participant` is the current character. The room list can have `room` without `chat`. Characters use `api.Communications.chatSend` to speak in their chats. EnvAgent manages membership with the `chats` Library.

`current()` reads the latest state, or `undefined` before the first emission. `next()` waits for a new value. `api.Hooks.stateFlow(field)` yields current state and conflated updates. `api.Hooks.sharedFlow(field)` yields new events, including duplicates. For cross-turn delivery, pass a host-backed Flow to `api.Communications.subscribeFlow({flow})` and keep its `id` for `unsubscribeFlow({id})`. Reopening the same session restores the subscription. New Inbox entries request a wake-up subject to pause and permission rules.

<a id="topic-7"></a>

## Design maintainable integrations

Name events for their domain meaning, such as “handover confirmed” or “lead verified.” The triggering tool validates input and permissions. Keep rules known only to EnvAgent in the environment layer. Tell a character the consequences it needs to know and their source. Exchange cross-plugin events and content through `api.Hooks.source<T>(service).ready.emit(value)` and signed Assets. Bind UI buttons to existing domain operations so selection, presentation and agent calls share the same rules.

Test at least a normal update, duplicate input, concurrent writes, missing room context, identically named keys in two Chats in one Room, scope revocation and reopening an existing chat. Check actual state and visible outcomes: a queued receipt only confirms delivery to the queue. For ensemble boundaries use two Chats in one Room and at least one character belonging to only one of them.

Ensemble characters prepare concurrently. While the Room is open, characters process messages in their scenes and can invoke tools even if the user switches scenes or leaves the scene view. Declare shared preparation and opening state in the manifest or initialize it idempotently in the first tool that uses it. `Hooks.onRoomLoaded` is delivered asynchronously after openings finish and suits operations that should start only then. Handle concurrent updates by revision. Different characters’ start and end events may arrive in different orders.
