package com.minirp.app.ui

import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal class WorkspaceEvents(
    private val mutableState: MutableStateFlow<ChatState>,
    private val library: WorkspaceLibrary,
    private val presetEditor: PresetWorkspaceEditor,
    private val modelHelpSession: ModelHelpSession,
    private val modelSettings: WorkspaceModelSettings,
    defaultError: () -> String,
    private val command: (String, JSONObject.() -> Unit) -> Unit,
    private val persist: () -> Unit,
    private val report: (Exception) -> Unit,
) {
    private val turns = WorkspaceTurnEvents(mutableState, defaultError)
    private val room = WorkspaceRoomEvents(mutableState)

    val actions =
        Channel<PluginSettingUrl>(Channel.BUFFERED)
    val copilotFocus = Channel<String>(Channel.CONFLATED)
    val roomBranches = Channel<RoomBranch>(Channel.BUFFERED)
    val playerMessages = Channel<String>(Channel.BUFFERED)

    suspend fun receiveFromCore(event: JSONObject, options: JSONObject) {
        val savedPreset = options.optString("preset")
        when (event.optString("kind")) {
            "storage_migration" -> {
                val progress = StorageMigration(event.optInt("completed"), event.optInt("total"), event.optInt("failed"))
                mutableState.update { if (it.ready) it else it.copy(storageMigration = progress) }
            }
            "ready" -> {
                val showOnboarding = !options.optBoolean(
                    "onboarding_complete",
                    mutableState.value.providers.isNotEmpty() || savedPreset.isNotBlank() ||
                        event.optString("preset").isNotBlank(),
                )
                receiveReady(event, showOnboarding)
                val initial = event.optString("preset")
                if (savedPreset.isNotBlank() && options.optBoolean("preset_editor_open")) {
                    presetEditor.restoreOnHome(savedPreset)
                }
                // Core resolves the saved preset (including a deleted or invalid preference)
                // before publishing ready. Only a draft needs the setup interview.
                if (event.optJSONObject("config").presetSetupPending() && !event.optBoolean("upgrade_required")) {
                    command("home") {
                        put("preset", initial)
                        put("restore", true)
                    }
                } else {
                    presetEditor.restorePresetEditor(initial)
                }
            }
            "preset_opened" -> presetEditor.receiveOpened(event)
            "loaded" -> {
                val decoded =
                    withContext(Dispatchers.Default) {
                        event
                            .getJSONObject("chat")
                            .optJSONArray("blocks")
                            .decodeTranscript()
                            .withLegacyReplyActions()
                    }
                receive(event, decoded)
            }
            "ensemble_chat_loaded" -> {
                val decoded = withContext(Dispatchers.Default) {
                    val private = event.optString("private_participant").takeUnless { event.isNull("private_participant") }
                    event.getJSONArray("blocks").decodeTranscript { !private.isNullOrBlank() || it.isEnsembleMessage() }
                }
                receive(event, decoded)
                if (event.optBoolean("copilot_refocus") && event.optString("preset") == mutableState.value.preset)
                    copilotFocus.trySend(event.getString("chat"))
            }
            else -> receive(event)
        }
    }

    private fun receiveReady(event: JSONObject, showOnboarding: Boolean) {
        val initial = event.optString("preset")
        val config = event.optJSONObject("config")
        library.selectPreset(initial)
        mutableState.update {
            it.copy(
                ready = true,
                storageMigration = null,
                showOnboarding = showOnboarding,
                preset = initial,
                presetUpgradeRequired = event.optBoolean("upgrade_required"),
                presetSetupPending = config.presetSetupPending(),
                presetName = event.optString("preset_name", initial),
                pluginProjects = PluginProjectsState(),
                appearance = config.presetAppearance(),
                chatMode = config?.optString("chat_mode", "character") ?: "character",
                chatGreeting = config.hasChatGreeting(),
                copilotPreset = config?.optJSONObject("copilot")?.optBoolean("enabled") == true,
                catalog = event.optJSONArray("catalog")?.objects()?.map(::decodeProvider).orEmpty(),
            )
        }
        command("plugins_list") {}
        command("plugin_settings") {}
        if (initial.isNotBlank()) command("plugin_projects") { put("preset", initial) }
    }

    suspend fun receive(event: JSONObject, loadedBlocks: List<TraceBlock>? = null) {
        if (turns.receive(event) || room.receive(event, loadedBlocks)) return
        when (event.optString("kind")) {
            "model_help_delta", "model_help_done" -> modelHelpSession.receive(event)
            "library_changed" -> library.invalidate(event.optString("preset"), event.optBoolean("presets_changed"))
            "preset_removed" -> library.removePreset(event.optString("id"), event.optString("fallback", mutableState.value.preset))
            "home" -> {
                val preset = event.getString("preset")
                mutableState.update { it.copy(openingChat = it.openingChat?.takeUnless { pending -> pending.preset == preset }) }
                presetEditor.showHome(event)
                presetEditor.restorePresetEditor(preset)
                if (preset.isNotBlank()) command("plugin_projects") { put("preset", preset) }
            }
            "plugin_projects" -> {
                val projects = decodePluginProjects(event) ?: return
                mutableState.update { if (it.preset != projects.preset) it else it.copy(pluginProjects = projects) }
            }
            "plugin_action" -> PluginSettingUrl.read(event.optJSONObject("url"), "hook")?.let { actions.trySend(it) }
            "plugin_settings" ->
                mutableState.update {
                    if (event.optString("preset") != it.preset) return@update it
                    it.copy(
                        pluginSettings =
                            event.getJSONArray("items").objects().map(::decodePluginSetting)
                    )
                }
            "plugins" ->
                mutableState.update {
                    it.copy(
                        legacyPluginsDisabled = event.optBoolean("upgrade_required"),
                        installedPlugins = event.getJSONArray("items").objects().map(::decodePlugin)
                    )
                }
            "plugin_error" ->
                if (event.optBoolean("upgrade_required"))
                    mutableState.update { it.copy(legacyPluginsDisabled = true) }
                else if (event.optString("plugin") != "base")
                    report(IllegalStateException(event.optString("message")))
            "loaded" -> receiveLoaded(event, loadedBlocks)
            "chat_avatar_changed" -> {
                mutableState.update { it.withChatAvatar(event) }
                library.invalidate(event.getString("preset"), presetsChanged = false)
            }
            "title" ->
                mutableState.update {
                    it.withConversationTitle(event.optString("preset"), event.optString("id"), event.conversationName())
                }
            "preset_config" ->
                mutableState.update {
                    if (event.optString("preset", it.preset) != it.preset) return@update it
                    val config = event.getJSONObject("config")
                    it.copy(
                        presetUpgradeRequired = event.optBoolean("upgrade_required"),
                        presetName = config.optString("name", it.presetName),
                        presetSetupPending = config.presetSetupPending(),
                        appearance = config.presetAppearance(),
                        chatMode = config.optString("chat_mode", "character"),
                        chatGreeting = config.hasChatGreeting(),
                        copilotPreset = config.optJSONObject("copilot")?.optBoolean("enabled") == true,
                    )
                }
            "ensemble_branch_opened" -> roomBranches.trySend(RoomBranch(event.getString("chat"), event.getString("conversation")))
            "player_agent_message" -> {
                if (mutableState.value.chatId == event.optString("chat") && mutableState.value.preset == event.optString("preset"))
                    playerMessages.trySend(event.getString("sender") + "\n" + event.getString("text"))
            }
            "models", "models_error" -> modelSettings.receive(event)
            "steer_queued",
            "ensemble_message" -> receiveEnsembleMessage(event)
            "reply_end" -> mutableState.update { it.copy(blocks = it.blocks + decodeBlock(event)) }
            "user",
            "system" ->
                mutableState.update {
                    it.copy(
                        blocks =
                            it.blocks.withMessage(
                                TraceBlock(
                                    event.getString("block"),
                                    event.getString("agent"),
                                    user = true,
                                    content = event.optString("text"),
                                    speaker = event.optString("speaker").takeUnless { event.isNull("speaker") }.orEmpty(),
                                    sentAtMs = event.optLong("sent_at_ms"),
                                    version = event.optString("version"),
                                    retryBranches = event.retryBranches(),
                                    attachments = event.messageAttachments(),
                                    system = event.optString("kind") == "system",
                                    quotes = event.quoteAttachments(),
                                )
                            )
                    )
                }
            "delta",
            "turn_end",
            "open_ui_delta",
            "open_ui_end",
            "open_ui_card",
            "open_ui_card_update",
            "context_trace",
            "plugin_agent_status",
            "tool_start",
            "tool_end",
            "tool_trace_update" -> withContext(Dispatchers.Default) { applyTrace(event) }
        }
    }

    private suspend fun receiveLoaded(event: JSONObject, loadedBlocks: List<TraceBlock>?) {
        val chat = event.getJSONObject("chat")
        val preset = event.getString("preset")
        val changedPreset = preset != mutableState.value.preset
        if (changedPreset || chat.optString("id") != mutableState.value.chatId) presetEditor.invalidateOpening()
        val config = event.optJSONObject("config")
        library.selectPreset(preset)
        mutableState.update {
            it.copy(
                preset = preset,
                presetUpgradeRequired = event.optBoolean("upgrade_required"),
                presetSetupPending = config.presetSetupPending(),
                presetName = config?.optString("name", preset) ?: preset,
                appearance = config.presetAppearance(),
                chatName = chat.conversationName(),
                untitledBranch = chat.optBoolean("untitled_branch"),
                roomEnsemble = chat.opt("ensemble") as? Boolean,
                chatAvatar = event.chatAvatarUrl(),
                chatId = chat.optString("id"),
                openingChat = it.openingChat?.takeUnless { pending ->
                    pending.preset == preset && pending.chat == chat.optString("id")
                },
                copilot = CopilotState(event.optBoolean("copilot_enabled")),
                roomQuestion = null,
                roomQuestionSpeaker = "",
                roomPaused = false,
                roomNetwork = RoomNetwork.Connected,
                readinessStalled = false,
                ensembleCamera = false,
                conversationViewKey =
                    if (event.optBoolean("from_home_send")) it.conversationViewKey
                    else chat.optString("id"),
                blocks = loadedBlocks.orEmpty(),
                olderTranscripts = event.optJSONObject("history").transcriptCursors(),
                ensembleBlocks = emptyList(),
                ensembleChatId = "",
                ensemblePrivateParticipant = "",
                ensembleActivity = event.optJSONArray("activity")?.objects()?.mapNotNull(::decodeEnsembleActivity).orEmpty(),
                ensembleChats =
                    event
                        .optJSONArray("ensemble_chats")
                        ?.objects()
                        ?.map(::decodeEnsembleChat),
                ensembleGroups = event.optJSONArray("ensemble_groups")?.objects()?.map(::decodeEnsembleGroup).orEmpty(),
                participants =
                    event
                        .optJSONArray("participants")
                        ?.objects()
                        ?.map(::decodeChoice)
                        .orEmpty(),
                chatMode = config?.optString("chat_mode", "character") ?: "character",
                chatGreeting = config.hasChatGreeting(),
                copilotPreset = config?.optJSONObject("copilot")?.optBoolean("enabled") == true,
                branchDraft = event.optJSONObject("draft")?.branchDraft(),
                presetEditor = if (changedPreset) PresetEditorPhase.Closed else it.presetEditor,
                pluginProjects = if (changedPreset) PluginProjectsState() else it.pluginProjects,
                presetBranchDraft = it.presetBranchDraft.takeUnless { changedPreset },
                replyError = null,
                recoverableRuns = if (changedPreset) emptySet() else it.recoverableRuns.intersect(setOf(AgentRole.Preset)),
                presetUpgradePaused = !changedPreset && it.presetUpgradePaused,
            )
        }
        if (changedPreset) command("plugin_settings") {}
        persist()
    }

    private suspend fun receiveEnsembleMessage(event: JSONObject) {
        val conversation = event.optString("conversation")
        val sourcePreset = event.optString("preset")
        val room = event.optString("chat")
        if (conversation.isNotBlank() && event.optString("private_participant").isBlank()) {
            event.optJSONObject("item")?.let(::bubbleMessage)?.let { message ->
                mutableState.update { it.withBubbleMessage(sourcePreset, room, conversation, message) }
            }
        }
        fun ChatState.showsMessage() = chatId == room && (sourcePreset.isEmpty() || preset == sourcePreset) &&
            (conversation.isEmpty() || conversation == ensembleChatId)
        if (!mutableState.value.showsMessage()) return
        val item = event.getJSONObject("item")
        val message = if (item.optInt("reveal_ms") > 0) {
            withContext(Dispatchers.Default) { decodeBlock(item).finishMarkdown() }
        } else decodeBlock(item).deferMarkdown()
        mutableState.update {
            when {
                !it.showsMessage() -> it
                conversation.isEmpty() -> it.copy(
                    blocks = it.blocks.withMessage(message)
                )
                else -> it.copy(ensembleBlocks = it.ensembleBlocks.withMessage(message))
            }
        }
    }

    private fun applyTrace(event: JSONObject) = mutableState.update { projectTrace(it, event) }
}
