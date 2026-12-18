<a id="topic-1"></a>

# World and plugin integration

<!-- doc-languages -->
[简体中文](../../../presets/workflows.md) · [繁體中文](../../zh-TW/presets/workflows.md) · **English** · [日本語](../../ja/presets/workflows.md) · [한국어](../../ko/presets/workflows.md) · [Español](../../es/presets/workflows.md) · [Français](../../fr/presets/workflows.md) · [Deutsch](../../de/presets/workflows.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Set an opening for new conversations

Tell PresetAgent on the preset page how a conversation should begin. For example: “When I start a chat, welcome the newly arrived player in the innkeeper’s voice and offer a lead.” PresetAgent saves the instruction in `chat_agent.greeting_system_message`. Set it to an empty string to disable it. The field accepts up to 16,000 characters.

With an opening configured, the Android home screen shows “New conversation.” On creation, ChatAgent receives the instruction as a hidden system message and generates a visible greeting. Each ensemble character gets one opening per Room. A character may speak in several group chats it belongs to or remain silent. Reopening the Room resumes unfinished openings.

<a id="topic-3"></a>

To give new conversations a consistent initial name, tell PresetAgent, for example, “Start every new room with the title Harbor.” PresetAgent saves it in `default_room_name`. Leaving it empty keeps automatic naming. EnvAgent can update the current Room's title as the story progresses.

## Choose where dates come from

Tell PresetAgent how dates should advance. For example: “Follow the real date,” or “Start on February 29, 2032 and have the plugin advance one day at the end of each act.” PresetAgent saves the date source and initial date for new Rooms using `date_mode`.

- **Real date** follows the device’s local calendar and is the default for new presets.
- **Plugin-controlled dates:** each Room stores its own date. Plugins read and write it through the `sessions` Library’s `worldDate` view. Reopening a Room, branching, exporting a save and importing it again all preserve the corresponding timeline. Existing presets retain their simulated dates.

To change the date manually, tell EnvAgent the date. It sets the current Room using the `sim_date` field in the `world` Library. The format is `YYYY-MM-DD`. In real-date mode the override lasts until the local date changes. With delegated search, EnvAgent and SearchAgent know the world date, while ChatAgent’s `{date}` still refers to the real date. A plugin Skill or EnvAgent can tell the character the world date when needed.

<a id="topic-4"></a>

## Make the world respond to actions

Characters can invoke plugin skills. A plugin can change state, emit an event or ask EnvAgent to update the world. EnvAgent decides what changes under the rules and notifies affected characters with system messages. Use this for shift handovers, team investigations, resource allocation, puzzles, match reviews or a shared task list.

Keep rules, state, events and UI separate. Let EnvAgent or explicit plugin logic apply the rules. Store state in the plugin’s own persistent storage and have state cards read from that one source. Agents that need to monitor state can subscribe to its DB projection. For a complete example, see the [plugin integration guide](../plugins/automation.md).
