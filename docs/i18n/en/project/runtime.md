<a id="topic-1"></a>

# Runtime paths

<!-- doc-languages -->
[简体中文](../../../project/runtime.md) · [繁體中文](../../zh-TW/project/runtime.md) · **English** · [日本語](../../ja/project/runtime.md) · [한국어](../../ko/project/runtime.md) · [Español](../../es/project/runtime.md) · [Français](../../fr/project/runtime.md) · [Deutsch](../../de/project/runtime.md)
<!-- /doc-languages -->

Clients handle the UI, network and system I/O. HarnessCore maintains sessions and task ordering and streams events after receiving a command. Model response chunks and platform I/O responses can reach the core directly during long tasks. Android uses JNI and desktop uses the same C ABI.

Ordinary chats have one user-facing ChatAgent. An ensemble Room starts with the preset’s initial chats and cast. Within the Room, characters share EnvAgent and world state but each has a dedicated ChatAgent and optional SearchAgent. On opening, their sessions prepare concurrently and each character confirms readiness with `room_ready`. With opening instructions, each character completes one room-level opening and decides whether to speak in a chat it belongs to. Reopening resumes unfinished openings. Once the room opens, characters independently receive messages from their chats and choose where to speak or whether to wait. EnvAgent creates chats, changes membership and archives chats that leave the story. Selecting a Chat or returning to the room overview changes only the foreground view. Leaving the Room cancels character work and releases runtime resources.

A character’s private messages use a separate conversation and search memory, prepared on demand when opened. Scene pages show character activity. Detailed traces are available from the private message page.

<a id="topic-2"></a>

## Agent runtime

- Chat, Env, Preset, Search, Fetch, Plugin, Temporary, Title and short plugin generation all create sessions via `AgentSession.Factory`. Roles declare identity, model routing, storage scope, domain Skills and host permissions. Ensembles supply participant scope. Title and short plugin generation use a per-turn in-memory session and an empty domain tool catalog.
- Before every model request, `AgentSession` refreshes the Skill directory, keeps previously activated Skills that remain authorized and uses `SessionInstructions` to generate change frames for the system prompt, Skills and tool definitions. It estimates actual model input, evaluates and applies compaction, then uses one loop for streaming replies, tool calls, steering input, cancellation and persistence. Resumable sessions can pregenerate a background checkpoint after commit. Single-turn tasks also undergo pre-request usage and compaction checks.
- A task continues processing replies and tool calls until it finishes, is canceled or fails. There is no fixed turn or tool-call count that ends a task. The provider configuration controls the context window and the single-reply limit.
- Model sending is private to `AgentSession`. The compactor calls the session’s branch callback to generate a checkpoint with the ordinary session loop and original model. A temporary branch reuses normal branch DB snapshots, appends a specialized system message and exposes only session memory and history read tools. Estimation and sending share one protocol request builder. The host provides networking and platform I/O. Domain agents supply task definitions and domain exit conditions. The runtime handles each model turn.
- Session creation, branching and plugin reads use paths from `SessionFiles`. Ordinary and ensemble conversations share attachment preprocessing and interactive turn finalization. Session message projections consistently omit internal instruction change frames and hidden records. Plugins use their existing authorization. Raw SQLite history, current model context and user-visible transcripts serve distinct purposes.
- Selected reply text becomes a `{id, kind: "quote", text}` message attachment. Quoted text is saved with conversations, branches and exports. Model requests identify it as quoted material. Ensemble characters receive the quotation with the original message.
- The turn’s model snapshot governs the request, attachment sampling, tool-result truncation and checkpoints. Plugin tool authorization applies both when building the tool directory and on execution. Steering input already received is saved even if the turn fails. Ensemble Room message IDs prevent redelivery to characters that have consumed a message.
- Tool failure receipts include `diagnostic`. `tool` identifies the actual tool, `skill` its currently identifiable owner, `code` and `phase` its error category and stage, and `next_step` a suggested next diagnostic step. Argument parsing failures, inactive Skills, permission errors, platform timeouts and plugin handler failures have distinct diagnostics. Original tool errors and exit status remain available. Explicit cancellation still ends the current task.

Previously entry points created and patched up sessions independently, Skill refresh depended on an optional callback from the caller, and single-turn generation skipped Skill setup when the task Skill condition was empty. The factory now binds capabilities once, and every turn refreshes Skills unconditionally. Architecture tests check the private send entry point. Role matrix tests verify that the next request carries the same Delta format after tool changes.

[Manifests and Skills](../plugins/skills-settings.md) define how plugins and agents divide responsibilities. Plugins receive [Actions and host events](../plugins/runtime.md) and interact with agents and users through persistent state and cards. Plugin domain tools perform updates. Agents can read and subscribe to authorized projections.
