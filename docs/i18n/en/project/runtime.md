<a id="topic-1"></a>

# Runtime paths

<!-- doc-languages -->
[简体中文](../../../project/runtime.md) · [繁體中文](../../zh-TW/project/runtime.md) · **English** · [日本語](../../ja/project/runtime.md) · [한국어](../../ko/project/runtime.md) · [Español](../../es/project/runtime.md) · [Français](../../fr/project/runtime.md) · [Deutsch](../../de/project/runtime.md)
<!-- /doc-languages -->

Clients handle the UI, network and system I/O. HarnessCore maintains sessions and task ordering and streams events after receiving a command. Model response chunks and platform I/O responses can reach the core directly during long tasks. Android uses JNI and desktop uses the same C ABI.

A history handle opened with `api.Storage.getLibrary("chats", {view:"history", chat})` stays bound to that chat and its membership history boundary. New messages do not invalidate the handle. If removal and rejoining change the earliest visible message, reopen the Library. Changing the Copilot view never redirects an existing handle.

Ordinary conversations are Rooms with one ChatAgent and one Chat. All Rooms share the same lifecycle. Public chats and in-story direct messages feed the character’s persistent session. Out-of-character messages carry an explicit label. In the `Communications` Skill, use `api.Communications.chatSend` to post in a Chat and `api.Communications.sendMessage` to reach another Agent in the Room. The private message page shows a single trace for the character.

ChatAgent and EnvAgent use the `chats` Library to read a Chat’s history, search for phrases, and use `next_before` to page back. In ordinary conversations the current Chat is the default. In an ensemble, a ChatAgent can read group messages posted since it gained access and its own direct messages with the player. Reading history requires no presence. EnvAgent can query active public Chats in the Room.

<a id="topic-2"></a>

## Agent runtime

- Chat, Env, Preset, Search, Fetch, Plugin, Temporary and short plugin generation all create sessions via `AgentSession.Factory`. Roles declare identity, model routing, storage scope, domain Skills and host permissions. Ensembles supply participant scope. Short plugin generation uses a per-turn in-memory session with an empty domain tool catalog.

- When a preset has a nonempty `default_room_name`, a new Room starts with that title. EnvAgent submits title updates for ordinary and ensemble Rooms through the `title` field of the `world` Library. After the first completed turn in an unnamed ordinary Room, EnvAgent is notified to name it. Users can also ask EnvAgent to name the Room in the World conversation or rename it manually in chat settings. Until a title is committed, the interface shows the localized new-conversation label. An explicit unnamed branch shows a localized branch label, and a retry uses the source Room title. Aim for about 4–12 Chinese or Japanese characters, 3–8 Korean syllables or 2–5 short words in the conversation language, adapting naturally for other writing systems.
- A Session persists the conversation context and Inbox. It has at most one active Run, which executes on the agent service thread. When the host withdraws foreground authorization, execution stops. Recorded inputs, traces and tool results remain recoverable. If a tool’s outcome is unknown after an interruption, check its effects before calling it again.
- Calls in a batch can run concurrently. Action Promises resolve with the declared type or reject, even after five seconds or an Inbox notification. Legacy deferred receipts remain readable. Session notes are read by key. Commits validate and write only changed records. Compaction branches have read-only access to memory and history and cannot write through Ripgrep.
- Before every model request, `AgentSession` refreshes the Skill directory, keeps previously activated Skills that remain authorized and uses `SessionInstructions` to generate change frames for the system prompt, Skills and tool definitions. It estimates actual model input, evaluates and applies compaction, then uses one loop for streaming replies, tool calls, steering input, cancellation and persistence. Resumable sessions can pregenerate a background checkpoint after commit. Single-turn tasks also undergo pre-request usage and compaction checks.
- Applying a background checkpoint replaces the complete trigger snapshot with the summary and retains messages added after that snapshot. Foreground compaction retains inputs the model has yet to process. Original messages remain available through session history and the compaction archive.
- A task continues processing replies and tool calls until it finishes, is canceled or fails. There is no fixed turn or tool-call count that ends a task. Model settings can reduce the context window. Leave the field empty to use the provider’s reported window, or the existing fallback if the provider does not report one. The provider configuration sets the single-reply limit.
- Model sending is private to `AgentSession`. The compactor calls the session’s branch callback to generate a checkpoint with the ordinary session loop and original model. A temporary branch reuses normal branch DB snapshots, appends a specialized system message and exposes only session memory and history read tools. Estimation and sending share one protocol request builder. The host provides networking and platform I/O. Domain agents supply task definitions and domain exit conditions. The runtime handles each model turn.
- Session creation, branching and plugin reads use paths from `SessionFiles`. Ordinary and ensemble conversations share attachment preprocessing and interactive turn finalization. Session message projections consistently omit internal instruction change frames and hidden records. Plugins use their existing authorization. Raw SQLite history, current model context and user-visible transcripts serve distinct purposes.
- Selected reply text becomes a `{id, kind: "quote", text}` message attachment. Quoted text is saved with conversations, branches and exports. Model requests identify it as quoted material. Ensemble characters receive the quotation with the original message.
- The turn’s model snapshot governs the request, attachment sampling, tool-result truncation and checkpoints. Plugin tool authorization applies both when building the tool directory and on execution. Steering input already received is saved even if the turn fails. Ensemble Room message IDs prevent redelivery to characters that have consumed a message.
- Code Mode is active by default. The system prompt includes instructions, and `exec` runs JavaScript or erasable TypeScript in PsychoScript from the first model request. Find Skill URLs with `api.Skills.list()` and pass them in the separate model tool `activateSkill`’s `names` array. The activated Skills are available on the next request. Use `api.Skills.inspect(url)` to see authorized Actions and Hooks. Open a callable service with `api.Skills.open(url)`, then invoke Actions or read Hook fields on its Stub. See the [Code Mode guide](../plugins/codemode.md) for examples.
- Hosts that implement the Run-scoped Code Mode VM protocol bind the V8 isolate lifetime to the current Run. Every successful `exec` still persists a complete PsychoScript snapshot. A warm session is reused only if the authoritative snapshot and current Skill directory match and the interpreter is safe to reuse. Bounded loading and restoration can overlap model I/O without executing model code or domain tools. Reset replaces the Context, and the end of the Run releases the isolate. Hosts without this protocol continue to use an independent isolate for each call.
- Tool failure receipts include `diagnostic`. `tool` identifies the actual tool, `skill` its currently identifiable owner, `code` and `phase` its error category and stage, and `next_step` a suggested next diagnostic step. Argument parsing failures, inactive Skills, permission errors, platform timeouts and plugin handler failures have distinct diagnostics. Original tool errors and exit status remain available. Explicit cancellation still ends the current task.

Previously entry points created and patched up sessions independently, Skill refresh depended on an optional callback from the caller, and single-turn generation skipped Skill setup when the task Skill condition was empty. The factory now binds capabilities once, and every turn refreshes Skills unconditionally. Architecture tests check the private send entry point. Role matrix tests verify that the next request carries the same Delta format after tool changes.

[Manifests and Skills](../plugins/skills-settings.md) define how plugins and agents divide responsibilities. Plugins receive [Actions and host events](../plugins/runtime.md) and interact with agents and users through persistent state and cards. Plugin domain tools perform updates. Agents can read and subscribe to authorized projections.

## Room pauses and pending tools

Manual pause, unanswered questions, Copilot processing player input, and reading a `detailed` reply are independent pause conditions tracked by `RoomPacing`. EnvAgent keeps working and receives pause and resume notifications. Answering EnvAgent clears its question. Answering Copilot or messaging it pauses the room while it responds. `temporary` status text does not pause the story. `detailed` replies include time to read plus 750 ms. After `api.EnsembleChats.resumeRoom`, only other currently enabled characters confirm with `api.CopilotReadiness.readyForCopilot`. A disabling character leaves the wait set, and newly enabled characters join the next handoff. Previously waiting characters can be reminded after reopening. While a message is being revealed in the viewed Chat, other `api.Communications.chatSend` calls wait. Other tools and model rounds continue.

Copilot first acknowledges a message or choice with a `temporary` update. It can use the same style for progress and answers. While handling player input, include the current `responseId` in every update. Omit it when advancing the story autonomously. The next `api.EnsembleChats.updateCopilotStatus` replaces `temporary` immediately or waits until `detailed` finishes revealing its text. The extra 750 ms only affects story pacing. Either style allows Copilot to finish with `api.EnsembleChats.resumeRoom` without another reply. Both use the same panel. The default is `temporary`.

Copilot keeps one draft per room across scene changes, questions, updates and handoffs. Sending answers the current question, or messages Copilot if there is none. Selecting an option keeps typed text and includes only attachments and quotes added during that question. A failed submission keeps the draft.

In an ensemble Room with Copilot enabled, EnvAgent receives an Inbox notification to advance the story when all characters, Copilot and EnvAgent are idle and playback is unpaused. If the room is still idle after EnvAgent finishes, it can receive one follow-up. New scene activity or player input resets the count.

## C# Skill contracts

Room questions use `RoomDecisions.askQuestion`. EnvAgent and Copilot share the generated input contract and keep their own room state checks. Roslyn generates bindings and typed stubs from `[Skill]`, `[Action]` and `[Hook]`. Each call still checks activation and authorization for the current turn. See the [declarations and tests](../../../../src/MiniRP.SkillGenerator/README.md).

## Checking chat pictures

Ordinary chats, ensemble rooms and individual chats in a room each have their own picture. The default uses the first character of the name and the same colors as character avatars. On Android and desktop WebUI, open **More options** in the upper right and choose **Chat settings**. Preview a picture and edit the name. Check that cancelling writes nothing, saved changes survive reopening and the default picture can be restored. When the name is fixed, only the picture can change. The title bar should show no chat picture. Switching must protect the previous chat from edits. Check the ensemble chat switcher and bubbles after switching.

Explicit branches have localized names in the sidebar. Retry variants share a single entry and can be selected with the retry controls at the original message. Verify the sidebar chat list has no pictures and the ensemble chat switcher and message bubbles still show relevant pictures.

## Paging and automatic loading in long conversations

`TranscriptProjection` pages backwards from the newest records in each pane. Treat `before` as an opaque cursor bound to that generation of the preset, room, chat and pane. Discard late responses after switching conversations. See [active rooms and migration](workspace-identifiers.md) for the storage format.

WebUI projects up to 80 blocks per page. Ensemble chats show messages only. The reader rechecks its position near the top, when the viewport grows and after each page. Empty and overlapping pages can advance the cursor. Failures and cursor cycles stop loading and offer a retry. The sidebar reveals the next batch of chats near the bottom.

In ordinary Android rooms, the reader expands its local window before requesting earlier records with `transcript_page`. Pages target 80 blocks and can break at user or system input. The first projection can be larger to preserve subagent history or locate the selected branch. This page size does not limit ensemble chats. Archived ensemble chats reuse `TraceLog` to load the previous page automatically through `ensemble_archive` near the top.

Run the WebUI checks from the repository root to verify fast scrolling, reading position, switching and retries. See [Android testing](../android/testing.md) for device checks.

```sh
node tests/conversation-opening-web.mjs
node tests/transcript-pagination-web.mjs
node tests/retry-history-web.mjs
node tests/desktop-transcript-smoke.mjs
```
