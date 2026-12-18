<a id="topic-1"></a>

# Conversation modes and rooms

## Copilot automatic play

Ask PresetAgent to turn on Copilot in the preset editor. It uses `copilot` with `enabled` and an optional `player_prompt` describing the player character, their knowledge, and their opening objective. Copilot works in single-chat and ensemble rooms.

Copilot acts within the player’s objective. It pauses at decisions that would change the story’s direction and shows choices above the message field. Select one or type a custom answer. At other times the same field gives Copilot private direction. Copilot briefly acknowledges your message or choice and shares updates as it checks clues, changes scenes, or moves the story forward. Short updates keep the story playing. Longer replies give you time to read.

In an ensemble, Copilot follows the group’s rules when joining and leaving scenes. You can browse other chats while its floating preview shows its current scene. Tap the preview to open Copilot. Back returns to the previous page. In manual play, use Join chat at the bottom and the exit icon in the toolbar. Add a note through More options.

<!-- doc-languages -->
[简体中文](../../../presets/modes.md) · [繁體中文](../../zh-TW/presets/modes.md) · **English** · [日本語](../../ja/presets/modes.md) · [한국어](../../ko/presets/modes.md) · [Español](../../es/presets/modes.md) · [Français](../../fr/presets/modes.md) · [Deutsch](../../de/presets/modes.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Choose a conversation mode

| Mode | What you see | Agent responsibilities |
| --- | --- | --- |
| Single character and evolving world | Talk to one character while the world outside changes. | ChatAgent plays the character. EnvAgent manages established facts and changes. Research stays within what the character could know. |
| Ensemble and evolving world | Open a room and choose a chat within it. A character can belong to several chats in the same room. | Each character keeps separate conversational memory, session and search session. EnvAgent manages the room’s chats and their membership. Members receive each chat’s messages as system messages identifying their source. |
| Tabletop game master | Talk to a game master who describes scenes, explains rules and resolves the consequences of your actions. You choose what to do. | ChatAgent is the game master. EnvAgent manages the world. For dice rolls the game master can call an enabled rules plugin or ask the player for a result. Searches prioritize rules and background material and distinguish original rules from variants. |

Single-character and tabletop rooms have one ChatAgent and one Chat. Ensemble rooms can contain several characters and chats. All three modes share the Room lifecycle. To switch preset types, create a new preset.

<a id="topic-3"></a>

## Characters and state in ensemble presets

An ensemble room needs at least two characters and one Chat. PresetAgent gives each character a stable `id`, a display name, a personal motivation and a perspective. It specifies member IDs for each Chat. The app assigns separate UUIDs to the new Room and each Chat. By default, create a small number of shared chats arranged by scene. A character can appear in several scenes. A late-night diner might have a kitchen and a dining room: the owner belongs to both, while customers talk in the dining room.

PresetAgent declares each group’s `id`, `name` and `singleThreaded` in `ensemble.groups`. Each Chat references its group through `group`. Open groups work like messaging channels. In single-threaded groups, players can view any Chat and explicitly join or leave to interact. A join moves the player from their previous Chat in that group. Both actions accept an optional note. Each group keeps its own location, which is restored when the Room reopens. Older Rooms put their public chats in one open group.

ChatAgents use the `chats` Library to check their presence, and use `api.EnsembleChats.chatJoin` and `api.EnsembleChats.chatLeave` to move with an optional `note`. Ordinary messages in single-threaded chats reach characters present at send time. Presence changes reach eligible characters in the affected chats and EnvAgent, so characters can decide whether to join.

**Each character in a Room has its own ChatAgent.** The room prepares the characters and their optional SearchAgents concurrently. While the user stays in the Room, characters continue to receive messages from the scenes they belong to and independently decide whether to act, speak or wait. They continue working when the user changes scenes or returns to the room overview. Characters use `api.Communications.chatSend` to speak in a Chat they belong to. EnvAgent manages the world and membership and informs the relevant characters through chats or private messages.

The optional `attachments` parameter for `chatSend` and `sendMessage` is an authorized `AssetURL[]`, for example `[assetUrl]`, where each entry is a `{type:"asset",href:...}` object and grants recipients read access. The message body `text` stays textual. Use `assetUrl.href` for a Markdown link in that body.

The ensemble EnvAgent receives ChatAgent posts, private replies and agent messages in its own session and deduplicates them by message ID. EnvAgent uses `api.Communications.sendMessage` to contact a character. Delegated SearchAgent, BrowserAgent and PluginAgent tasks can use `api.Communications.sendMessage({to, text})` to contact their initiator while the original task continues.

A character’s conversation, memory and skill state are identified by **Room and character ID**. Reopening the Room resumes each character’s saved session. A new Room starts from the preset’s initial definitions. Chat messages retain their source and sender and reach authorized characters. A character may later tell others what it witnessed. The preset should use its rules to define whether this is permitted and what consequences it has.

A new Room opens once all characters are ready and have completed their openings. Characters choose when to report progress with `api.RoomLoading.roomProgress`. They report the maximum after finishing all loading work, including any opening the preset specifies. If opening instructions are present, each character completes one opening per room, uses the `chats` Library to inspect the group chats it belongs to and uses `api.Communications.chatSend` to speak in zero, one or several of them. Later messages identify their source, and characters still choose where to speak. A plugin manifest can declare the maximum preparation progress for each role. [Declaring plugin progress](../plugins/runtime.md#topic-5)

EnvAgent creates group chats, changes members and archives inactive chats through the `chats` Library. Archiving preserves messages and execution traces and removes the chat from the active list. Users viewing the chat return to the room overview. [Guiding EnvAgent with plugins](../plugins/harness.md#topic-3)

In the WebUI or Android room overview, choose More → Archived group chats to read the history. Going back returns to the archive list.

The room lists group chats and character debugging channels under their respective groups. Enable Professional mode in Settings → Appearance and behavior to show the Debug characters switch and the model shortcuts in the composer. Character debugging delivers the player's text as an out-of-character system message.

PresetAgent enables private chats through `ensemble.private_chat_group` in `preset.library`. Set its `name`, and use `prompt` to explain the channel to characters, including who can see messages. Set the group to `null` to disable it. Existing private chats migrate with their IDs and history intact. The character defined in `ensemble.player` keeps the same agent ID in manual and Copilot play.

PresetAgent uses `preset.library` and its `ensemble.loading_messages` field to supply 3–6 rotating lines in the user’s language. Draw each brief image from the world’s places, everyday sights, sounds or objects. Avoid secrets, future events and invented loading progress. For a space station: “Outside the observation window, a row of beacons drifts past.” “Last night’s duty roster is still clipped to the board by the cargo bay.” The UI shows actual room preparation progress.

When designing an ensemble, PresetAgent should first identify who owns each piece of state, who can change or see it, and how it stays in sync.

- **Room state** records shared facts, task stages and public events. Use the preset plugin’s `room` state as the authoritative record. Authorized characters confirm and change it with the plugin’s domain tools. Define initial values for new Rooms and the conditions that advance the scene.
- **Chat state and messages** hold agreements, local clues and communication among the members of one Chat. Use the plugin’s `chat` state for structured data. Characters send messages to their chats with `api.Communications.chatSend`. EnvAgent targets its announcements with `api.Communications.chatSend`. Stable Chat IDs distinguish channels with the same name.

In PresetAgent, set EnvAgent’s chat identity to a name such as GM, Narrator, or Status Announcer. `env_agent.chat_identity` stores that name in `env_agent.chat_identity`. EnvAgent then posts under that name with `api.Communications.chatSend` in regular Chats and public ensemble Chats. Clear the name to disable posting. Older presets start with posting disabled. Use this for tabletop game mastering, status updates, and story advancement. Set each Agent’s prompt to define who runs the game and who plays a character.
- **Private character information** belongs in the character’s session, private messages or plugin state explicitly restricted to that character. Keep secrets specific to a Chat within that Chat’s scope. Preset scope suits rules and starting templates shared by Rooms.
- **Synchronization:** the plugin validates and commits a revision, then publishes a Chat message identifying its source to the characters who should know. Recipients can read and subscribe to structured state through a plugin Skill and verify key facts against the latest revision before their next action. Give retried events stable identifiers. Use revisions to detect concurrent changes. On conflict, reread before deciding how to proceed.

To implement shared state, give the preset’s PluginAgent the fields, scopes, read/write permissions, events and test scenarios. Test at least two Chats in one Room: shared members should carry state across chats, nonmembers should not receive local information, and repeated delivery of one event should commit it only once. Also verify state restoration after reopening and isolation between Rooms. See the [plugin integration guide](../plugins/automation.md).
