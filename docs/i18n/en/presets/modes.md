<a id="topic-1"></a>

# Conversation modes and rooms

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

Ensemble presets use a different conversation structure from ordinary presets. To switch structures after choosing a type, create a new preset. Single-character and tabletop modes both use the ordinary structure.

<a id="topic-3"></a>

## Characters and state in ensemble presets

An ensemble room needs at least two characters and one Chat. PresetAgent gives each character a stable `id`, a display name, a personal motivation and a perspective. It specifies member IDs for each Chat. The app assigns separate UUIDs to the new Room and each Chat. By default, create a small number of shared chats arranged by scene. A character can appear in several scenes. A late-night diner might have a kitchen and a dining room: the owner belongs to both, while customers talk in the dining room.

**Each character in a Room has its own ChatAgent.** The room prepares the characters and their optional SearchAgents concurrently. While the user stays in the Room, characters continue to receive messages from the scenes they belong to and independently decide whether to act, speak or wait. They continue working when the user changes scenes or returns to the room overview. Characters use `chat_send` to speak in a Chat they belong to. EnvAgent manages the world and membership and informs the relevant characters through chats or private messages.

A character’s conversation, memory and skill state are identified by **Room and character ID**. Reopening the Room resumes each character’s saved session. A new Room starts from the preset’s initial definitions. Chat messages retain their source and sender and reach authorized characters. A character may later tell others what it witnessed. The preset should use its rules to define whether this is permitted and what consequences it has.

A new Room opens once all characters are ready and have completed their openings. Characters report progress with `room_progress` and confirm with `room_ready` that they have absorbed their character settings and rules. If opening instructions are present, each character completes one opening per room, uses `my_chats` to inspect the group chats it belongs to and uses `chat_send` to speak in zero, one or several of them. Later messages identify their source, and characters still choose where to speak. A plugin manifest can declare the maximum preparation progress for each role. [Declaring plugin progress](../plugins/runtime.md#topic-5)

EnvAgent uses `create_ensemble_chat` to create group chats, `set_chat_members` to change membership and `delete_ensemble_chat` to archive chats that have left the story. Archiving preserves messages and execution traces, removes the chat from the active list and stops pending replies triggered by it. Users viewing the chat return to the room overview when it is archived. [Guiding EnvAgent with plugins](../plugins/harness.md#topic-3)

In the WebUI or Android room overview, choose More → Archived group chats to read the history. Going back returns to the archive list.

The scene page shows public messages and which characters are thinking. Choose a character under Private messages at the bottom right of the room for a private conversation. The private chat also provides access to that character’s detailed execution trace.

PresetAgent can use `configure_experience` to set `ensemble.direct_messages_in_story`. With `true`, private messages take place inside the story. With `false`, the entry point shows an out-of-character (OOC) notice and private chats accept only system messages. Older presets without the field keep the in-story behavior.

PresetAgent uses `configure_experience` and its `ensemble.loading_messages` field to supply 3–6 rotating lines in the user’s language. Draw each brief image from the world’s places, everyday sights, sounds or objects. Avoid secrets, future events and invented loading progress. For a space station: “Outside the observation window, a row of beacons drifts past.” “Last night’s duty roster is still clipped to the board by the cargo bay.” The UI shows actual room preparation progress.

When designing an ensemble, PresetAgent should first identify who owns each piece of state, who can change or see it, and how it stays in sync.

- **Room state** records shared facts, task stages and public events. Use the preset plugin’s `room` state as the authoritative record. Authorized characters confirm and change it with the plugin’s domain tools. Define initial values for new Rooms and the conditions that advance the scene.
- **Chat state and messages** hold agreements, local clues and communication among the members of one Chat. Use the plugin’s `chat` state for structured data. Characters send messages to their chats with `chat_send`. EnvAgent targets its announcements with `notify_chat`. Stable Chat IDs distinguish channels with the same name.
- **Private character information** belongs in the character’s session, private messages or plugin state explicitly restricted to that character. Keep secrets specific to a Chat within that Chat’s scope. Preset scope suits rules and starting templates shared by Rooms.
- **Synchronization:** the plugin validates and commits a revision, then publishes a Chat message identifying its source to the characters who should know. Recipients can read and subscribe to structured state through a plugin Skill and verify key facts against the latest revision before their next action. Give retried events stable identifiers. Use revisions to detect concurrent changes. On conflict, reread before deciding how to proceed.

To implement shared state, give the preset’s PluginAgent the fields, scopes, read/write permissions, events and test scenarios. Test at least two Chats in one Room: shared members should carry state across chats, nonmembers should not receive local information, and repeated delivery of one event should commit it only once. Also verify state restoration after reopening and isolation between Rooms. See the [plugin integration guide](../plugins/automation.md).
