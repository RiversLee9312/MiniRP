package com.minirp.app.ui

import android.app.Application
import android.content.Context
import android.net.Uri
import android.widget.FrameLayout
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import androidx.paging.InvalidatingPagingSourceFactory
import androidx.paging.Pager
import androidx.paging.PagingConfig
import androidx.paging.PagingData
import androidx.paging.cachedIn
import com.mikepenz.markdown.model.State as MarkdownState
import com.mikepenz.markdown.model.parseMarkdown
import com.minirp.app.MiniRPApplication
import com.minirp.app.R
import com.minirp.app.core.BrowserHost
import com.minirp.app.core.CoreClient
import com.minirp.app.core.TurnProtection
import com.minirp.app.data.AttachmentStore
import com.minirp.app.data.LibraryPagingSource
import com.minirp.app.data.Preferences
import java.util.UUID
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.lang.ref.WeakReference
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.*
import org.json.JSONArray
import org.json.JSONObject

@OptIn(ExperimentalCoroutinesApi::class)
class ChatViewModel
internal constructor(
    application: Application,
    private val workspace: Context,
    private val preferences: Preferences,
    internal val turnProtection: TurnProtection? = null,
) : AndroidViewModel(application) {
    constructor(application: Application) : this(
        application, application, Preferences(application), (application as? MiniRPApplication)?.turnProtection,
    )

    internal fun authorizeBackgroundTurns(enabled: Boolean) {
        viewModelScope.launch { turnProtection?.authorize(enabled) }
    }

    private val mutableState = MutableStateFlow(ChatState())
    val state = mutableState.asStateFlow()
    private val mutableModelHelp = MutableStateFlow<ModelHelpState?>(null)
    internal val modelHelp = mutableModelHelp.asStateFlow()
    private val attachments = AttachmentStore(workspace)
    internal val presetBackgrounds = PresetBackgroundCache(application.cacheDir, ::savePresetBackground)
    private val browser = BrowserHost(application)
    private var previewWindow: WeakReference<FrameLayout>? = null
    internal fun setPreviewWindow(window: FrameLayout?) {
        previewWindow = window?.let { WeakReference(it) }
    }
    internal val picker = PluginPicker()
    private var openUiInstructions = ""
    private val openUiDrafts = android.util.LruCache<Pair<String, String>, String>(40)
    internal val actions =
        kotlinx.coroutines.channels.Channel<String>(kotlinx.coroutines.channels.Channel.BUFFERED)
    internal val roomBranches = kotlinx.coroutines.channels.Channel<RoomBranch>(kotlinx.coroutines.channels.Channel.BUFFERED)
    internal val playerMessages = kotlinx.coroutines.channels.Channel<String>(kotlinx.coroutines.channels.Channel.BUFFERED)
    private val engine = CompletableDeferred<CoreClient>()
    @Volatile private var core: CoreClient? = null
    private var agentForeground = false
    private var agentRunProtected = false

    internal fun setAgentForeground(visible: Boolean, protectedRun: Boolean) {
        agentForeground = visible
        agentRunProtected = protectedRun
        core?.send(JSONObject().put("op", "agent_foreground").put("visible", visible).put("protected_run", protectedRun))
    }
    private var saveJob: Job? = null
    private var presetEditorToRestore: String? = null
    private var openingHomePreset: String? = null

    internal class LibraryFeed(
        val preset: String,
        val factory: InvalidatingPagingSourceFactory<Int, Choice>,
        scope: CoroutineScope,
    ) {
        private val job = SupervisorJob(scope.coroutineContext[Job])
        val pages: Flow<PagingData<Choice>> =
            Pager(
                    PagingConfig(pageSize = 30, enablePlaceholders = false),
                    pagingSourceFactory = factory,
                )
                .flow
                .cachedIn(CoroutineScope(scope.coroutineContext + job))

        fun close() = job.cancel()
    }

    private val presetFeed = library("", listPresets = true)
    val presets = presetFeed.pages
    private val chatFeed = MutableStateFlow(library(""))
    internal val chatLibrary = chatFeed.asStateFlow()

    private fun selectLibraryPreset(preset: String) {
        val previous = chatFeed.value
        if (previous.preset == preset) return
        chatFeed.value = library(preset)
        previous.close()
    }

    init {
        viewModelScope.launch {
            try {
                turnProtection?.initialize()
                val (profiles, options) = withContext(Dispatchers.IO) { preferences.load() }
                val providers = profiles.objects().map(::decodeProvider)
                val saved =
                    options.optJSONArray("models")?.objects()?.map(::decodeModel)
                        ?: providers
                            .filter { it.model.isNotBlank() }
                            .map {
                                SavedModel(
                                    it.id,
                                    Choice(it.model, it.model, it.contextWindow, it.maxOutput),
                                )
                            }
                fun savedSelection(ref: JSONObject): SavedModel? =
                    saved.find { it.provider == ref.optString("provider") && it.choice.id == ref.optString("id") }
                val assignments =
                    AgentRole.entries
                        .mapNotNull { role ->
                            val ref = options.optJSONObject("assignments")?.optJSONObject(role.id)
                            val selection =
                                if (ref != null) savedSelection(ref)
                                else if (role == AgentRole.Chat)
                                    saved.find {
                                        it.provider == options.optString("provider")
                                    } ?: saved.firstOrNull()
                                else null
                            selection?.let { role to it }
                        }
                        .toMap()
                val tierRefs = options.optJSONObject("model_tiers")
                val tiers = AgentModelTier.entries.mapNotNull { tier ->
                    tierRefs?.optJSONObject(tier.id)?.let(::savedSelection)?.let { tier to it }
                }.toMap()
                val tierMediaRefs = options.optJSONObject("tier_media_assignments")
                val tierMedia = AgentRole.entries
                    .filter { it.descriptionKind != null && tierMediaRefs?.has(it.id) == true }
                    .associateWith { role -> tierMediaRefs?.optJSONObject(role.id)?.let(::savedSelection) }
                val mode = AgentModelMode.entries.firstOrNull { it.id == options.optString("model_assignment_mode") }
                    ?: AgentModelMode.Roles
                val savedPreset = options.optString("preset")
                mutableState.update {
                    it.copy(
                        providers = providers,
                        savedModels = saved,
                        assignments = assignments,
                        modelAssignmentMode = mode,
                        tierAssignments = tiers,
                        tierMediaAssignments = tierMedia,
                        presetHomeHintSeen = options.optBoolean("preset_home_hint_seen"),
                        presetChatHintSeen = options.optBoolean("preset_chat_hint_seen"),
                        copilotMinimizeHintSeen = options.optBoolean("copilot_minimize_hint_seen"),
                        expandThoughts = options.optBoolean("cot"),
                        professionalMode = options.optBoolean("professional_mode"),
                        readingSpeed = options.optInt("reading_speed", 16).coerceIn(4, 80),
                        fetchMode = options.optString("fetch", "api_then_local"),
                        research = decodeResearchSettings(options),
                    )
                }
                val client =
                    withContext(Dispatchers.IO) {
                        openUiInstructions =
                            runCatching {
                                    application.assets
                                        .open("openui/prompt.txt")
                                        .bufferedReader()
                                        .use { it.readText() }
                                }
                                .getOrDefault("")
                        CoreClient(workspace, viewModelScope, preferences = preferences)
                    }
                client.browser = browser::execute
                client.picker = picker::request
                client.previewWindow = { previewWindow?.get() }
                core = client
                setAgentForeground(agentForeground, agentRunProtected)
                engine.complete(client)
                configure()
                command("room_reading_speed") { put("characters_per_second", state.value.readingSpeed) }
                client.events.collect { event ->
                    when (event.optString("kind")) {
                        "ready" -> {
                            val showOnboarding = !options.optBoolean(
                                "onboarding_complete",
                                providers.isNotEmpty() || savedPreset.isNotBlank() ||
                                    event.optString("preset").isNotBlank(),
                            )
                            receiveReady(event, showOnboarding)
                            val initial = event.optString("preset")
                            val preferred = savedPreset.ifBlank { initial }
                            if (savedPreset.isNotBlank() && options.optBoolean("preset_editor_open")) {
                                presetEditorToRestore = savedPreset
                            }
                            if (preferred != initial || event.optJSONObject("config").presetSetupPending()) {
                                command("home") {
                                    put("preset", preferred)
                                    put("restore", true)
                                    put("locale", workspace.resources.configuration.locales[0].toLanguageTag())
                                }
                            } else {
                                restorePresetEditor(initial)
                            }
                        }
                        "preset_opened" -> {
                            if (event.optBoolean("selected")) {
                                presetEditorToRestore = null
                                val blocks = withContext(Dispatchers.Default) {
                                    event.getJSONArray("blocks").decodeTranscript()
                                }
                                showHome(event.getString("preset"), event.getJSONObject("config"), blocks, editPreset = true,
                                    presetDraft = event.optJSONObject("draft")?.branchDraft())
                            } else if (state.value.presetEditor == PresetEditorPhase.Opening ||
                                openingHomePreset == event.optString("request")
                            ) {
                                applyPresetEditorSnapshot(event)
                            }
                        }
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
                        }
                        "generating" -> {
                            turnProtection?.turnChanged(
                                "conversation:${event.optString("agent")}",
                                running = event.optBoolean("value"),
                                interrupted = event.optBoolean("interrupted"),
                                userInitiated = event.optBoolean("user_initiated"),
                            )
                            receive(event)
                        }
                        "plugin_agent_status" -> {
                            val run = event.optString("plugin_run")
                            val status = event.optString("status")
                            if (run.isNotBlank()) {
                                turnProtection?.turnChanged(
                                    run,
                                    running = status == "running",
                                    interrupted = status == "failed",
                                    userInitiated = false,
                                )
                            }
                            receive(event)
                        }
                        else -> receive(event)
                    }
                }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                engine.completeExceptionally(error)
                report(error)
            }
        }
    }

    private fun library(preset: String, listPresets: Boolean = false): LibraryFeed {
        val factory = InvalidatingPagingSourceFactory {
            LibraryPagingSource { offset, limit ->
                if (preset.isEmpty() && !listPresets) return@LibraryPagingSource emptyList()
                withContext(Dispatchers.Default) {
                    val result =
                        engine
                            .await()
                            .query(
                                JSONObject()
                                    .put("op", "library_page")
                                    .put("preset", preset)
                                    .put("offset", offset)
                                    .put("limit", limit)
                            )
                    result.getJSONArray("items").objects().map(::decodeChoice)
                }
            }
        }
        return LibraryFeed(preset, factory, viewModelScope)
    }

    private fun receiveReady(event: JSONObject, showOnboarding: Boolean) {
        val initial = event.optString("preset")
        val config = event.optJSONObject("config")
        selectLibraryPreset(initial)
        mutableState.update {
            it.copy(
                ready = true,
                showOnboarding = showOnboarding,
                preset = initial,
                presetSetupPending = config.presetSetupPending(),
                presetName = event.optString("preset_name", initial),
                appearance = config.presetAppearance(),
                chatMode = config?.optString("chat_mode", "character") ?: "character",
                chatGreeting = config.hasChatGreeting(),
                copilotPreset = config?.optJSONObject("copilot")?.optBoolean("enabled") == true,
                agenticSearch = config?.optBoolean("agentic_search", true) ?: true,
                catalog = event.optJSONArray("catalog")?.objects()?.map(::decodeProvider).orEmpty(),
            )
        }
        command("plugins_list")
        command("plugin_settings")
    }

    private suspend fun receive(event: JSONObject, loadedBlocks: List<TraceBlock>? = null) {
        when (event.optString("kind")) {
            "model_help_delta", "model_help_done" -> receiveModelHelp(event)
            "library_changed" -> {
                val preset = event.optString("preset")
                if (preset.isBlank() || event.optBoolean("presets_changed"))
                    presetFeed.factory.invalidate()
                chatFeed.value.takeIf { it.preset == preset }?.factory?.invalidate()
            }
            "preset_removed" ->
                if (chatFeed.value.preset == event.optString("id"))
                    selectLibraryPreset(event.optString("fallback", state.value.preset))
            "home" -> {
                val preset = event.getString("preset")
                showHome(preset, event.getJSONObject("config"))
                restorePresetEditor(preset)
            }
            "plugin_action" -> actions.trySend(event.getString("url"))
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
                        installedPlugins = event.getJSONArray("items").objects().map(::decodePlugin)
                    )
                }
            "plugin_error" ->
                if (event.optString("plugin") != "base")
                    report(IllegalStateException(event.optString("message")))
            "generating" -> {
                val role = AgentRole.entries.find { it.id == event.optString("agent") } ?: return
                mutableState.update {
                    val active = if (event.optBoolean("value")) it.activeTurns + role else it.activeTurns - role
                    it.copy(generating = it.generating?.takeIf(active::contains) ?: active.firstOrNull(), activeTurns = active)
                }
            }
            "run_recovery" -> {
                val role = AgentRole.entries.find { it.id == event.optString("agent") } ?: return
                mutableState.update {
                    if (it.preset != event.optString("preset") ||
                        (role != AgentRole.Preset && it.chatId != event.optString("chat"))) return@update it
                    val recovery = if (event.optBoolean("available")) it.recoverableRuns + role else it.recoverableRuns - role
                    it.copy(recoverableRuns = recovery)
                }
            }
            "room_loading" -> {
                val messages = event.optJSONArray("messages")?.let { List(it.length(), it::getString) }.orEmpty()
                val loading = if (event.optBoolean("value")) RoomLoading(
                    event.getString("room"),
                    event.getInt("ready"),
                    event.getInt("total"),
                    event.getDouble("progress").toFloat(),
                    messages,
                    declaredProgress = event.optBoolean("declared_progress"),
                    creating = event.optBoolean("creating"),
                ) else null
                mutableState.update { it.copy(roomLoading = loading) }
            }
            "loaded" -> {
                val chat = event.getJSONObject("chat")
                val preset = event.getString("preset")
                val changedPreset = preset != state.value.preset
                val config = event.optJSONObject("config")
                selectLibraryPreset(preset)
                mutableState.update {
                    it.copy(
                        preset = preset,
                        presetSetupPending = config.presetSetupPending(),
                        presetName = config?.optString("name", preset) ?: preset,
                        appearance = config.presetAppearance(),
                        chatName = chat.optString("name"),
                        chatId = chat.optString("id"),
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
                        presetBranchDraft = it.presetBranchDraft.takeUnless { changedPreset },
                        replyError = null,
                        recoverableRuns = if (changedPreset) emptySet() else it.recoverableRuns.intersect(setOf(AgentRole.Preset)),
                        agenticSearch = config?.optBoolean("agentic_search", true) ?: true,
                    )
                }
                if (changedPreset) command("plugin_settings")
                persist()
            }
            "copilot_state" -> mutableState.update {
                if (it.chatId != event.optString("chat") || it.preset != event.optString("preset")) return@update it
                val question = event.roomQuestion(it.copilot.question)
                val notice = event.optString("notice").ifBlank { null }
                val now = android.os.SystemClock.elapsedRealtime()
                val status = event.optString("status")
                val id = event.optString("status_id")
                val update = if (status.isBlank()) null else it.copilot.update?.takeIf { prior -> prior.id == id && prior.text == status }
                    ?: CopilotUpdate(id, status, event.optString("status_style") == "full", event.optInt("status_reveal_ms"),
                        now - event.optLong("status_elapsed_ms").coerceIn(0, (now - 1).coerceAtLeast(0)))
                val preview = event.optString("preview")
                val previewId = event.optString("preview_id")
                val previewUpdate = it.copilot.previewUpdate?.takeIf { prior -> prior.id == previewId && prior.text == preview }
                    ?: event.optInt("preview_reveal_ms").takeIf { duration -> duration > 0 }?.let { duration ->
                        CopilotUpdate(previewId, preview, false, duration,
                            now - event.optLong("preview_elapsed_ms").coerceIn(0, (now - 1).coerceAtLeast(0)))
                    }
                it.copy(copilot = CopilotState(
                    event.optBoolean("enabled"), question, event.optString("scene_name"),
                    preview, event.optBoolean("working"), status,
                    event.optBoolean("awaiting_status"), update, event.optBoolean("response_acknowledged"),
                    waitingForCharacters = event.optBoolean("waiting_for_characters"),
                    responseQueued = event.optBoolean("response_queued"),
                    responseStarted = event.optBoolean("response_started", true),
                    previewUpdate = previewUpdate,
                ), readinessStalled = event.optBoolean("readiness_stalled"), error = notice ?: it.error)
            }
            "room_question" -> mutableState.update {
                if (it.chatId == event.optString("chat") && it.preset == event.optString("preset"))
                    it.copy(roomQuestion = event.roomQuestion(it.roomQuestion), roomQuestionSpeaker = event.optString("speaker"))
                else it
            }
            "room_pause" -> mutableState.update {
                if (it.chatId == event.optString("chat") && it.preset == event.optString("preset"))
                    it.copy(roomPaused = event.optBoolean("paused")) else it
            }
            "room_network" -> mutableState.update {
                if (it.chatId != event.optString("chat") || it.preset != event.optString("preset")) return@update it
                it.copy(roomNetwork = when (event.optString("state")) {
                    "failed" -> RoomNetwork.Disconnected
                    "retrying" -> RoomNetwork.Reconnecting
                    else -> RoomNetwork.Connected
                })
            }
            "title" ->
                mutableState.update {
                    if (it.chatId == event.optString("id"))
                        it.copy(chatName = event.optString("name"))
                    else it
                }
            "preset_config" ->
                mutableState.update {
                    val config = event.getJSONObject("config")
                    it.copy(
                        presetName = config.optString("name", it.presetName),
                        presetSetupPending = config.presetSetupPending(),
                        appearance = config.presetAppearance(),
                        agenticSearch = config.optBoolean("agentic_search", true),
                        chatMode = config.optString("chat_mode", "character"),
                        chatGreeting = config.hasChatGreeting(),
                        copilotPreset = config.optJSONObject("copilot")?.optBoolean("enabled") == true,
                    )
                }
            "busy" ->
                mutableState.update {
                    val busy = event.optBoolean("value")
                    it.copy(
                        busy = busy,
                        blocks =
                            if (busy) it.blocks
                            else
                                it.blocks.map { block ->
                                    if (block.streaming) block.copy(streaming = false) else block
                                },
                    )
                }
            "error" ->
                mutableState.update {
                    val conversation = event.optString("conversation")
                    if (conversation.isNotEmpty() &&
                        (it.chatId != event.optString("chat") || it.ensembleChatId != conversation)
                    ) return@update it
                    val message = event.optString("message").ifBlank { getApplication<Application>().getString(R.string.error) }
                    val agent =
                        AgentRole.entries.find { role ->
                                role.id == event.optString("agent")
                            } ?: it.generating
                    if (agent != null && (it.isGenerating(agent) || event.optBoolean("model_turn")))
                        it.copy(replyError = ReplyError(agent, message, event.optBoolean("preset_interview")))
                    else it.copy(error = message)
                }
            "ensemble_branch_opened" -> roomBranches.trySend(RoomBranch(event.getString("chat"), event.getString("conversation")))
            "player_agent_message" -> {
                if (state.value.chatId == event.optString("chat") && state.value.preset == event.optString("preset"))
                    playerMessages.trySend(event.getString("sender") + "\n" + event.getString("text"))
            }
            "models", "models_error" -> receiveModels(event)
            "ensemble_chat_loaded" ->
                mutableState.update {
                    if (it.chatId != event.optString("chat") || it.preset != event.optString("preset")) it
                    else {
                        val conversation = event.optString("conversation")
                        val selectedActivity = event.optJSONArray("activity")?.objects()?.mapNotNull(::decodeEnsembleActivity)
                        it.copy(
                            ensembleChatId = conversation,
                            ensembleCamera = event.optBoolean("copilot_camera"),
                            ensembleBlocks = loadedBlocks.orEmpty(),
                            ensemblePrivateParticipant = event.optString("private_participant")
                                .takeUnless { event.isNull("private_participant") }.orEmpty(),
                            ensembleActivity = if (conversation.isBlank() || selectedActivity == null) it.ensembleActivity
                                else it.ensembleActivity.filterNot { active -> active.conversation == conversation } + selectedActivity,
                        )
                    }
                }
            "ensemble_activity" ->
                mutableState.update {
                    if (it.chatId != event.optString("chat") || it.preset != event.optString("preset")) return@update it
                    val activity = decodeEnsembleActivity(event) ?: return@update it
                    val others = it.ensembleActivity.filterNot { existing ->
                        existing.conversation == activity.conversation && existing.participant == activity.participant
                    }
                    it.copy(ensembleActivity = if (event.optBoolean("running")) others + activity else others)
                }
            "ensemble_chats" ->
                mutableState.update {
                    val preset = event.optString("preset")
                    if (it.chatId != event.optString("chat") || (preset.isNotEmpty() && preset != it.preset)) it
                    else
                        it.copy(
                            ensembleChats =
                                event.getJSONArray("items").objects().map(::decodeEnsembleChat),
                            ensembleGroups = event.optJSONArray("groups")?.objects()?.map(::decodeEnsembleGroup) ?: it.ensembleGroups,
                            ensembleActivity = it.ensembleActivity.filterNot { active ->
                                active.conversation == event.optString("removed")
                            },
                        )
                }
            "steer_queued",
            "ensemble_message" -> {
                val conversation = event.optString("conversation")
                val sourcePreset = event.optString("preset")
                val room = event.optString("chat")
                fun ChatState.showsMessage() = chatId == room && (sourcePreset.isEmpty() || preset == sourcePreset) &&
                    (conversation.isEmpty() || conversation == ensembleChatId)
                if (!state.value.showsMessage()) return
                val item = event.getJSONObject("item")
                val message = if (conversation.isNotEmpty() && item.optInt("reveal_ms") > 0) {
                    withContext(Dispatchers.Default) { decodeBlock(item).finishMarkdown() }
                } else decodeBlock(item)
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

    private fun List<TraceBlock>.withMessage(block: TraceBlock): List<TraceBlock> {
        val index = indexOfLast { it.id == block.id }
        return if (index < 0) this + block else toMutableList().apply { set(index, block) }
    }

    private fun applyTrace(event: JSONObject) =
        mutableState.update { current ->
            val kind = event.optString("kind")
            val refresh = kind == "tool_trace_update"
            if (event.has("plugin_agent") && event.optString("preset") != current.preset)
                return@update current
            if (refresh) {
                val preset = event.optString("preset").takeUnless { event.isNull("preset") }.orEmpty()
                val room = event.optString("chat").takeUnless { event.isNull("chat") }.orEmpty()
                if (preset.isNotBlank() && preset != current.preset || room.isNotBlank() && room != current.chatId)
                    return@update current
            }
            val id = event.getString("block")
            val inRoom =
                !event.isNull("conversation") && event.optString("conversation").isNotBlank()
            if (
                inRoom &&
                    (event.optString("conversation") != current.ensembleChatId ||
                        event.optString("chat") != current.chatId ||
                        kind != "open_ui_card_update")
            )
                return@update current
            val blocks = if (inRoom) current.ensembleBlocks else current.blocks
            val index = blocks.indexOfLast { it.id == id }
            if (
                index < 0 &&
                    kind in setOf("turn_end", "open_ui_end", "open_ui_card_update", "tool_trace_update")
            )
                return@update current
            val old =
                blocks.getOrNull(index)
                    ?: TraceBlock(
                        id,
                        event.optString("agent"),
                        speaker = event.optString("speaker"),
                        pluginAgentId = event.optString("plugin_agent"),
                        pluginRun = event.optString("plugin_run", event.optString("plugin_agent")),
                        pluginAgentName = event.optString("plugin_agent_name"),
                        parentAgent = event.optString("parent_agent"),
                    )
            val sequence = event.optInt("plugin_sequence")
            // Refresh events can repeat the sequence of the recorded tool call.
            if (!refresh && sequence > 0 && sequence <= old.pluginSequence) return@update current
            val changed =
                when (kind) {
                    "turn_end" -> old.copy(streaming = false).deferMarkdown()
                    "open_ui_delta" ->
                        old.copy(
                            openUiCollapsed = event.optBoolean("open_ui_collapsed", old.openUiCollapsed),
                            openUi = old.openUi.orEmpty() + event.optString("text"),
                            streaming = true,
                        )
                    "open_ui_end" -> old.copy(streaming = false)
                    "plugin_agent_status" -> old.copy(
                        pluginStatus = event.optString("status"),
                        running = event.optString("status") == "running",
                        content = event.optString("text"),
                    )
                    "open_ui_card",
                    "open_ui_card_update" ->
                        old.copy(
                            openUi =
                                event.optString("open_ui").takeUnless {
                                    event.isNull("open_ui") || it.isBlank()
                                },
                            openUiTitle = event.optString("open_ui_title"),
                            openUiState = event.optJSONObject("open_ui_state")?.toString(),
                            openUiRevision = event.optInt("open_ui_revision"),
                            openUiHostAction = event.optString("open_ui_host_action", old.openUiHostAction),
                        )
                    "context_trace" ->
                        old.copy(compaction = true, result = event.optString("text"), running = event.optBoolean("running"))
                    "tool_start" ->
                        old.copy(
                            tool = event.optString("name"),
                            arguments = event.optString("arguments"),
                            running = true,
                        ).withToolTraceMetadata(event)
                    "tool_end" ->
                        old.copy(
                            tool = event.optString("name"),
                            result = event.optString("text"),
                            running = false,
                        ).withToolTraceMetadata(event)
                    "tool_trace_update" -> old.withToolTraceMetadata(event)
                    else ->
                        if (event.optString("type") == "reasoning")
                            old.copy(
                                reasoning = old.reasoning + event.optString("text"),
                                streaming = true,
                            )
                        else
                            old.copy(
                                content = old.content + event.optString("text"),
                                streaming = true,
                            )
                }.let { block ->
                    if (!refresh && sequence > 0) block.copy(pluginSequence = sequence) else block
                }
            if (changed === old) return@update current
            val updated =
                if (index < 0) blocks + changed
                else blocks.toMutableList().apply { set(index, changed) }
            val settled = if (changed.pluginStatus.isNotBlank() && changed.pluginStatus != "running") {
                updated.map { block ->
                    if (block.pluginRun == changed.pluginRun && (block.running || block.streaming))
                        block.copy(running = false, streaming = false)
                    else block
                }
            } else updated
            if (inRoom) current.copy(ensembleBlocks = settled) else current.copy(blocks = settled)
        }

    private fun receiveModels(event: JSONObject) {
        val id = event.optString("provider")
        val before = state.value.savedModels
        mutableState.update { current ->
            val catalog = current.modelCatalogs[id] ?: return@update current
            if (catalog.request != event.optString("request")) return@update current
            if (event.optString("kind") == "models_error") return@update current.copy(
                modelCatalogs = current.modelCatalogs + (id to catalog.copy(
                    loading = false, error = event.optString("message"),
                )),
            )
            val models = event.getJSONArray("items").objects()
            val changed = catalog.copy(
                choices = models.map(::decodeChoice).distinctBy { it.id },
                loading = false,
                error = null,
            )
            val discovered = changed.choices.associateBy { it.id }
            fun refresh(model: SavedModel): SavedModel {
                if (model.provider != id) return model
                val choice = discovered[model.choice.id] ?: return model
                return model.copy(
                    choice = choice.copy(
                        contextWindow = choice.contextWindow.takeIf { it > 0 } ?: model.choice.contextWindow,
                        maxOutput = choice.maxOutput.takeIf { it > 0 } ?: model.choice.maxOutput,
                        effortLevels = choice.effortLevels ?: model.choice.effortLevels,
                        inputModalities = choice.inputModalities ?: model.choice.inputModalities,
                    ),
                    reasoningEffort = model.reasoningEffort.takeIf {
                        choice.effortLevels == null || it in choice.effortLevels
                    }.orEmpty(),
                )
            }
            current.copy(
                modelCatalogs = current.modelCatalogs + (id to changed),
                savedModels = current.savedModels.map(::refresh),
                assignments = current.assignments.mapValues { refresh(it.value) },
                tierAssignments = current.tierAssignments.mapValues { refresh(it.value) },
                tierMediaAssignments = current.tierMediaAssignments.mapValues { it.value?.let(::refresh) },
            )
        }
        if (state.value.savedModels != before) persistConfiguration()
    }

    suspend fun send(
        text: String,
        documents: List<String>,
        role: AgentRole,
        system: Boolean = false,
        pluginAttachment: PluginAttachmentType? = null,
        openUiAction: JSONObject? = null,
        quotes: List<QuoteAttachment> = emptyList(),
    ): Boolean {
        val current = state.value
        if (!current.ready || current.preparing || current.preset.isBlank()) return false
        val sceneDraft = current.branchDraft?.takeIf {
            it.agent == role && it.conversation.isNotBlank() && it.conversation == current.ensembleChatId
        }
        if (role == AgentRole.Chat && current.copilot.enabled && current.ensemblePrivateParticipant.isBlank() && sceneDraft == null) return false
        if (
            role == AgentRole.Chat &&
                current.ensembleChats != null &&
                current.ensembleChatId.isBlank()
        )
            return false
        if (openUiAction != null && current.busy) return false
        if (role == AgentRole.Chat && current.ensembleChats?.any {
                it.id == current.ensembleChatId && it.singleThreaded && !it.playerJoined
            } == true) return false
        if (quotes.size + documents.size > maxMessageAttachments || quotes.any {
                it.text.isBlank() || it.text.length > maxQuoteLength
            }) {
            mutableState.update { it.copy(error = getApplication<Application>().getString(R.string.attachment_too_large)) }
            return false
        }
        if (current.isGenerating(role) && (role != AgentRole.Chat || current.ensembleChats == null)) {
            if (text.isBlank() && documents.isEmpty() && quotes.isEmpty()) return false
            return try {
                val files = attachments.import(documents, pluginAttachment, emptyMap())
                quotes.forEach { files.put(it.toJson()) }
                val result = engine
                    .await()
                    .query(
                        JSONObject()
                            .put("op", "steer")
                            .put("chat", current.chatId)
                            .put("preset", current.preset)
                            .put("conversation", if (role == AgentRole.Chat) current.ensembleChatId else "")
                            .put("agent", role.id)
                            .put("locale", appLocale())
                            .put("role", if (system) "system" else "user")
                            .put("text", text)
                            .put("attachments", files), timeoutMillis = null,
                    )
                result.optString("kind") in setOf("steer_accepted", "message_accepted")
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                report(failure)
                false
            }
        }
        if (current.busy) return false
        val provider = current.providers.find { it.id == current.assigned(role)?.provider }
        if (provider == null) {
            mutableState.update {
                it.copy(
                    error = getApplication<Application>().getString(R.string.no_provider_configured)
                )
            }
            return false
        }
        mutableState.update { it.copy(submitting = role, replyError = null) }
        try {
            val draft = if (role == AgentRole.Preset) current.presetBranchDraft else sceneDraft ?: current.branchDraft?.takeIf {
                it.agent == role && it.conversation.isBlank()
            }
            val imported =
                attachments.import(
                    documents,
                    pluginAttachment,
                    draft?.attachments.orEmpty(),
                )
            quotes.forEach { imported.put(it.toJson()) }
            val action = openUiAction ?: draft?.takeIf { !system && it.text == text }?.openUiAction
            currentCoroutineContext().ensureActive()
            val result =
                engine
                    .await()
                    .query(
                        JSONObject()
                            .put("op", "message")
                            .put("chat", current.chatId)
                            .put("conversation", current.ensembleChatId)
                            .put("preset", current.preset)
                            .put("agent", role.id)
                            .put("locale", appLocale())
                            .put("role", if (system) "system" else "user")
                            .put("text", text)
                            .put("editor_turn", role == AgentRole.Preset)
                            .put("open_ui_action", action)
                            .put("attachments", imported),
                        timeoutMillis = null,
                    )
            val accepted = result.optString("kind") == "message_accepted"
            if (accepted && draft != null) mutableState.update {
                when {
                    it.preset != current.preset -> it
                    role == AgentRole.Preset && it.presetBranchDraft === draft -> it.copy(presetBranchDraft = null)
                    role != AgentRole.Preset && it.chatId == current.chatId && it.branchDraft === draft ->
                        it.copy(branchDraft = null)
                    else -> it
                }
            }
            return accepted
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            report(error)
            return false
        } finally {
            mutableState.update { it.copy(submitting = null) }
        }
    }

    internal suspend fun sendFromPanel(role: AgentRole, draft: ComposerSubmission): Boolean =
        viewModelScope.async { send(draft, role) }.await()

    internal suspend fun send(draft: ComposerSubmission, role: AgentRole): Boolean =
        send(draft.text, draft.files, role, draft.system, draft.pluginAttachment, quotes = draft.quotes)

    internal suspend fun setRoomPaused(room: String, paused: Boolean) {
        val current = state.value
        if (current.chatId != room || current.ensembleChats == null) return
        try {
            engine.await().query(JSONObject().put("op", "set_room_paused").put("preset", current.preset)
                .put("chat", room).put("paused", paused))
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
        }
    }

    internal fun openUiDraft(chatId: String, id: String): String =
        openUiDrafts.get(chatId to id).orEmpty()

    internal fun saveOpenUiDraft(chatId: String, id: String, value: String) {
        if (value.length <= 32768) openUiDrafts.put(chatId to id, value)
    }

    internal fun respondToOpenUi(
        chatId: String,
        id: String,
        text: String,
        data: JSONObject,
    ): Boolean {
        val current = state.value
        if (
            current.chatId != chatId ||
                current.busy ||
                current.preparing ||
                !(if (current.ensembleChats == null) current.blocks else current.ensembleBlocks)
                    .any {
                        it.id == id && it.openUi != null
                    } ||
                text.length !in 1..2000 ||
                data.toString().length > 16384
        )
            return false
        viewModelScope.launch {
            send(
                text,
                emptyList(),
                AgentRole.Chat,
                openUiAction = JSONObject().put("block", id).put("data", data),
            )
        }
        return true
    }

    fun chooseChat(preset: String, id: String = "") =
        command(if (id.isEmpty()) "home" else "select_chat") {
            put("preset", preset)
            put("id", id)
            put("locale", workspace.resources.configuration.locales[0].toLanguageTag())
        }

    fun retryRoomNetwork() = retryRoomOperation("retry_room_network")

    fun retryCopilotReadiness() = retryRoomOperation("retry_copilot_readiness")

    private fun retryRoomOperation(operation: String) {
        val current = state.value
        if (current.chatId.isEmpty()) return
        command(operation) {
            put("preset", current.preset)
            put("chat", current.chatId)
        }
    }

    fun createEnsembleRoom(preset: String = state.value.preset) =
        command("select_chat") {
            put("preset", preset)
            put("locale", workspace.resources.configuration.locales[0].toLanguageTag())
        }

    fun createChat(preset: String = state.value.preset) =
        command("start_chat") {
            put("preset", preset)
            put("locale", workspace.resources.configuration.locales[0].toLanguageTag())
        }

    private fun greetActiveChat(current: ChatState = state.value) {
        if (!current.chatGreeting || current.chatId.isBlank() || current.ensembleChats != null) return
        command("greet_chat") {
            put("chat", current.chatId)
        }
    }

    fun displayEnsemblePage(room: String, conversation: String = "", followCopilot: Boolean = false) {
        val current = state.value
        val scenes = current.ensembleChats ?: return
        if (current.chatId != room || followCopilot && !current.copilot.enabled ||
            conversation.isNotBlank() && scenes.none { it.id == conversation }
        ) return
        command(if (followCopilot) "show_copilot" else "select_ensemble_chat") {
            put("preset", current.preset)
            put("chat", room)
            if (!followCopilot) put("conversation", conversation)
        }
    }

    internal suspend fun sendCopilot(
        room: String, question: String = "", draft: ComposerSubmission? = null, option: Int? = null,
    ): Boolean {
        val current = state.value
        if (!current.copilot.enabled || current.chatId != room ||
            (draft?.text.isNullOrBlank() && draft?.files.isNullOrEmpty() && draft?.quotes.isNullOrEmpty() && option == null)) return false
        val input = JSONObject().put("op", "copilot_input").put("chat", room).put("preset", current.preset)
            .put("question", question).put("text", draft?.text.orEmpty()).put("locale", appLocale())
        if (option != null) input.put("option", option)
        return try {
            if (draft != null) input.put("attachments", attachments.import(draft.files, draft.pluginAttachment, emptyMap()).apply {
                draft.quotes.forEach { put(it.toJson()) }
            })
            engine.await().query(input, timeoutMillis = null).optString("kind") == "copilot_input_accepted"
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
            false
        }
    }

    internal suspend fun answerRoomQuestion(question: CopilotQuestion, draft: ComposerSubmission, option: Int?): Boolean {
        val current = state.value
        if (current.roomQuestion?.id != question.id || draft.text.isBlank() && draft.files.isEmpty() && draft.quotes.isEmpty() && option == null) return false
        val input = JSONObject().put("op", "answer_room_question").put("chat", current.chatId)
            .put("preset", current.preset).put("question", question.id).put("text", draft.text).put("locale", appLocale())
        if (option != null) input.put("option", option)
        return try {
            input.put("attachments", attachments.import(draft.files, draft.pluginAttachment, emptyMap()).apply {
                draft.quotes.forEach { put(it.toJson()) }
            })
            engine.await().query(input, timeoutMillis = null).optString("kind") == "room_question_answered"
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
            false
        }
    }

    internal fun changeReadingSpeed(speed: Int) {
        if (speed == state.value.readingSpeed) return
        mutableState.update { it.copy(readingSpeed = speed) }
        command("room_reading_speed") { put("characters_per_second", speed) }
        persist()
    }

    private fun JSONObject.roomQuestion(previous: CopilotQuestion?) = optJSONObject("question")?.let { question ->
        val id = question.getString("id")
        val now = android.os.SystemClock.elapsedRealtime()
        previous?.takeIf { it.id == id } ?: CopilotQuestion(id, question.getString("question"),
            question.getJSONArray("options").objects().map { option ->
                CopilotChoice(option.getString("label"), option.optString("description"),
                    option.optInt("label_reveal_ms"), option.optInt("description_reveal_ms"))
            }, question.optInt("reveal_ms"),
            now - question.optLong("reveal_elapsed_ms").coerceIn(0, (now - 1).coerceAtLeast(0)))
    }

    internal suspend fun setEnsemblePresence(room: String, conversation: String, join: Boolean, note: String): Boolean {
        val current = state.value
        if (current.chatId != room || current.copilot.enabled) return false
        return try {
            engine.await().query(JSONObject().put("op", "set_ensemble_presence").put("preset", current.preset)
                .put("chat", room).put("conversation", conversation).put("join", join).put("note", note))
            true
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            report(error)
            false
        }
    }

    internal suspend fun archivedChats(preset: String, room: String): List<EnsembleChat> =
        queryArchive(preset, room).getJSONArray("items").objects().map(::decodeEnsembleChat)

    internal suspend fun archivedHistory(preset: String, room: String, chat: String, before: String? = null): ArchivedHistoryPage {
        val response = queryArchive(preset, room, chat, before)
        return withContext(Dispatchers.Default) {
            ArchivedHistoryPage(response.getJSONArray("blocks").decodeTranscript(),
                response.optString("before").takeUnless { response.isNull("before") })
        }
    }

    private suspend fun queryArchive(preset: String, room: String, chat: String = "", before: String? = null): JSONObject =
        engine.await().query(JSONObject().put("op", "ensemble_archive").put("preset", preset)
            .put("room", room).put("conversation", chat).put("before", before).put("locale", appLocale()))

    internal suspend fun loadCopilotHistory(room: String, trace: Boolean, before: Int?): JSONObject {
        val current = state.value
        check(current.chatId == room)
        return engine.await().query(JSONObject().put("op", "copilot_history").put("preset", current.preset)
            .put("chat", room).put("trace", trace).put("before", before).put("locale", appLocale()))
    }

    internal suspend fun loadEnsembleTrace(room: String, participant: String): List<TraceBlock> {
        val current = state.value
        check(current.chatId == room)
        val response = engine.await().query(
            JSONObject().put("op", "ensemble_member_trace")
                .put("preset", current.preset).put("chat", room).put("participant", participant)
        )
        return withContext(Dispatchers.Default) {
            response.optJSONArray("blocks")?.objects().orEmpty()
                .map { decodeBlock(it).copy(running = it.optBoolean("running")).deferMarkdown() }
        }
    }

    fun selectPreset(preset: String) {
        val current = state.value
        if (current.chatId.isNotBlank() || current.preset != preset || current.presetSetupPending) chooseChat(preset)
    }

    private fun restorePresetEditor(preset: String) {
        if (presetEditorToRestore == null) return
        val reopen = preset == presetEditorToRestore
        presetEditorToRestore = null
        if (reopen) openPresetEditor()
    }

    private fun showHome(
        preset: String,
        config: JSONObject,
        blocks: List<TraceBlock> = emptyList(),
        editPreset: Boolean = false,
        presetDraft: BranchDraft? = null,
    ) {
        selectLibraryPreset(preset)
        val changedPreset = preset != state.value.preset
        mutableState.update {
            val keepDraft =
                changedPreset && it.chatId.isBlank() && preset.isNotBlank() && !editPreset
            it.copy(
                chatId = "",
                copilot = CopilotState(),
                roomQuestion = null,
                roomQuestionSpeaker = "",
                roomPaused = false,
                ensembleCamera = false,
                conversationViewKey =
                    if (keepDraft) it.conversationViewKey else "home:${UUID.randomUUID()}",
                chatName = "",
                blocks = blocks,
                ensembleChats = null,
                participants = emptyList(),
                ensembleChatId = "",
                ensembleBlocks = emptyList(),
                ensembleActivity = emptyList(),
                ensemblePrivateParticipant = "",
                chatMode = config.optString("chat_mode", "character"),
                chatGreeting = config.hasChatGreeting(),
                copilotPreset = config.optJSONObject("copilot")?.optBoolean("enabled") == true,
                branchDraft = null,
                roomNetwork = RoomNetwork.Connected,
                readinessStalled = false,
                presetBranchDraft = presetDraft,
                replyError = null,
                recoverableRuns = if (changedPreset) emptySet() else it.recoverableRuns.intersect(setOf(AgentRole.Preset)),
                preset = preset,
                presetSetupPending = config.presetSetupPending(),
                presetName = config.optString("name", preset),
                appearance = config.presetAppearance(),
                presetEditor = if (editPreset) PresetEditorPhase.Open else PresetEditorPhase.Closed,
                agenticSearch = config.optBoolean("agentic_search", true),
            )
        }
        if (changedPreset) command("plugin_settings")
        persist()
    }

    fun openPresetEditor(create: Boolean = false, fromHome: Boolean = false, onFailure: () -> Unit = {}) {
        val current = state.value
        if (!current.ready || current.busy || current.preparing || openingHomePreset != null ||
            (!create && current.presetEditorOpen)
        ) return onFailure()
        if (!create && current.preset.isBlank()) return onFailure()
        val request = UUID.randomUUID().toString()
        if (fromHome) openingHomePreset = request
        else presetTrace("Preset editor set opening") {
            mutableState.update { it.copy(presetEditor = PresetEditorPhase.Opening) }
        }
        viewModelScope.launch {
            try {
                val command =
                    if (create)
                        JSONObject()
                            .put("op", "create_preset")
                            .put("open", true)
                            .put(
                                "name",
                                getApplication<Application>().getString(R.string.create_preset),
                            )
                    else
                        JSONObject()
                            .put("op", "open_preset")
                            .put("preset", current.preset)
                            .put("chat", current.chatId)
                val locale = getApplication<Application>().resources.configuration.locales[0]
                val result = engine.await().query(command.put("locale", locale.toLanguageTag()), requestId = request)
                if (result.optString("kind") != "preset_opened") {
                    if (fromHome) cancelHomePresetRequest(request) else restorePresetEditorPhase(current.presetEditor)
                    onFailure()
                }
            } catch (cancelled: CancellationException) {
                if (fromHome) cancelHomePresetRequest(request) else restorePresetEditorPhase(current.presetEditor)
                throw cancelled
            } catch (error: Exception) {
                if (!fromHome || cancelHomePresetRequest(request)) {
                    if (!fromHome) restorePresetEditorPhase(current.presetEditor)
                    onFailure()
                    report(error)
                }
            }
        }
    }

    private fun cancelHomePresetRequest(request: String): Boolean {
        if (openingHomePreset != request) return false
        openingHomePreset = null
        return true
    }

    private fun restorePresetEditorPhase(previous: PresetEditorPhase) {
        mutableState.update {
            if (it.presetEditor == PresetEditorPhase.Opening) it.copy(presetEditor = previous) else it
        }
    }

    private suspend fun applyPresetEditorSnapshot(event: JSONObject) {
        val preset = event.getString("preset")
        val config = event.getJSONObject("config")
        val draft = event.optJSONObject("draft")?.branchDraft()
        val request = event.optString("request")
        val fromHome = openingHomePreset == request
        val blocks = withContext(Dispatchers.Default) {
            presetTrace("Preset editor decode transcript") { event.getJSONArray("blocks").decodeTranscript() }
        }
        if (event.optBoolean("created")) {
            showHome(preset, config, blocks, editPreset = state.value.presetEditor == PresetEditorPhase.Opening, presetDraft = draft)
        } else {
            if (fromHome && !cancelHomePresetRequest(request)) return
            presetTrace("Preset editor publish snapshot") {
                mutableState.update {
                    if (it.preset != preset || !fromHome && it.presetEditor != PresetEditorPhase.Opening) return@update it
                    it.copy(
                        blocks = it.blocks.filterNot { block -> block.role == AgentRole.Preset } + blocks,
                        replyError = it.replyError?.takeUnless { error -> error.agent == AgentRole.Preset },
                        presetName = config.optString("name", preset),
                        presetSetupPending = config.presetSetupPending(),
                        appearance = config.presetAppearance(),
                        presetEditor = PresetEditorPhase.Open,
                        presetHomeHintSeen = fromHome || it.presetHomeHintSeen,
                        presetBranchDraft = draft,
                        agenticSearch = config.optBoolean("agentic_search", true),
                    )
                }
            }
            if (state.value.presetEditorOpen) persist()
        }
    }

    fun closePresetEditor(): Boolean {
        if (state.value.presetExitLocked) return false
        openingHomePreset = null
        if (state.value.presetEditor == PresetEditorPhase.Closed) return true
        mutableState.update { it.copy(presetEditor = PresetEditorPhase.Closed) }
        persist()
        return true
    }

    internal fun retryRun(role: AgentRole) {
        val current = state.value
        if (role !in current.recoverableRuns || current.busy || current.isGenerating(role)) return
        mutableState.update { it.copy(replyError = it.replyError?.takeUnless { error -> error.agent == role }) }
        command("resume_run") {
            put("agent", role.id)
            put("preset", current.preset)
            if (role != AgentRole.Preset) put("chat", current.chatId)
            put("locale", workspace.resources.configuration.locales[0].toLanguageTag())
        }
    }

    internal fun retryPresetInterview() {
        val current = state.value
        if (!current.presetEditorOpen || !current.presetSetupPending || current.presetWorking ||
            current.replyError?.presetInterview != true) return
        mutableState.update { it.copy(replyError = null) }
        resumePresetInterview(current.preset)
    }

    private fun resumePresetInterview(preset: String) = command("resume_preset_interview") {
        put("preset", preset)
        put("locale", workspace.resources.configuration.locales[0].toLanguageTag())
    }

    internal fun presetCardReturnStatus(preset: String, blockId: String): PresetHomeResult {
        val current = state.value
        if (current.preset != preset || !current.presetEditorOpen ||
            current.blocks.none { it.id == blockId && it.openUiHostAction == PresetHomeAction }) {
            return PresetHomeResult.Unavailable
        }
        if (current.presetSetupPending) return PresetHomeResult.SetupPending
        if (current.presetExitLocked) return PresetHomeResult.Working
        return PresetHomeResult.Available
    }

    fun markPresetHintSeen(inChat: Boolean) {
        val current = state.value
        if (if (inChat) current.presetChatHintSeen else current.presetHomeHintSeen) return
        mutableState.update {
            if (inChat) it.copy(presetChatHintSeen = true) else it.copy(presetHomeHintSeen = true)
        }
        persist()
    }

    fun markCopilotMinimizeHintSeen() {
        if (state.value.copilotMinimizeHintSeen) return
        mutableState.update { it.copy(copilotMinimizeHintSeen = true) }
        persist()
    }

    private fun JSONObject?.presetSetupPending(): Boolean = this?.optString("setup_status") == "draft"

    fun deleteChoice(preset: String, id: String, isPreset: Boolean) {
        command(if (isPreset) "delete_preset" else "delete_chat") {
            put("id", id)
            put("preset", preset)
        }
    }

    fun updateSetting(setting: PluginSetting, value: Any) {
        when {
            setting.binding == "thoughts" -> {
                thoughts(value == true)
                return
            }
            setting.binding == "professional_mode" -> {
                mutableState.update { it.copy(professionalMode = value == true) }
                persist()
                return
            }
            setting.binding == "fetch" -> {
                fetchMode(value.toString())
                return
            }
        }
        viewModelScope.launch {
            try {
                val result =
                    engine
                        .await()
                        .query(
                            JSONObject()
                                .put("op", "plugin_setting")
                                .put("id", setting.plugin)
                                .put("key", setting.key)
                                .put("value", value)
                        )
                receive(result)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                report(failure)
            }
        }
    }

    internal suspend fun inspectPlugin(file: java.io.File) =
        decodePlugin(
            engine
                .await()
                .query(JSONObject().put("op", "plugin_inspect").put("path", file.path).put("locale", appLocale()))
                .getJSONObject("item")
        )

    internal suspend fun pluginPage(id: String, key: String): PluginSetting = withContext(Dispatchers.Default) {
        decodePluginSetting(
            engine
                .await()
                .query(JSONObject().put("op", "plugin_page").put("id", id).put("key", key).put("locale", appLocale()))
                .getJSONObject("item")
        )
    }

    internal suspend fun installPlugin(file: java.io.File) {
        engine.await().query(JSONObject().put("op", "plugin_install").put("path", file.path).put("locale", appLocale()))
        command("plugins_list")
        command("plugin_settings")
    }

    private fun appLocale(): String =
        getApplication<Application>().resources.configuration.locales[0].toLanguageTag()

    internal suspend fun refreshPluginLocale(locale: String) {
        try {
            engine.await().send(JSONObject().put("op", "plugin_locale").put("locale", locale))
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
        }
    }

    internal fun exportArchive(uri: Uri, request: JSONObject) = transferArchive { file ->
        engine.await().query(request.put("op", "archive_export").put("path", file.path), timeoutMillis = null)
        withContext(Dispatchers.IO) {
            val resolver = getApplication<Application>().contentResolver
            checkNotNull(resolver.openOutputStream(uri, "wt")) { "Could not open the export destination." }.use { output ->
                file.inputStream().use { input -> copyArchive(input, output, Long.MAX_VALUE) }
            }
        }
        mutableState.update { it.copy(archiveSaved = true) }
    }

    internal fun importArchive(uri: Uri, type: String) = transferArchive { file ->
        withContext(Dispatchers.IO) {
            val resolver = getApplication<Application>().contentResolver
            checkNotNull(resolver.openInputStream(uri)) { "Could not open the archive." }.use { input ->
                file.outputStream().use { output -> copyArchive(input, output, 9L * 1024 * 1024 * 1024) }
            }
        }
        engine.await().query(JSONObject().put("op", "archive_import").put("type", type).put("path", file.path), timeoutMillis = null)
    }

    private fun transferArchive(operation: suspend (File) -> Unit) {
        if (state.value.archiveBusy) return
        mutableState.update { it.copy(archiveBusy = true) }
        viewModelScope.launch {
            val file = getApplication<Application>().cacheDir.resolve("transfer-${UUID.randomUUID()}")
            try {
                operation(file)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                report(failure)
            } finally {
                file.delete()
                mutableState.update { it.copy(archiveBusy = false) }
            }
        }
    }

    private suspend fun copyArchive(input: InputStream, output: OutputStream, limit: Long) {
        val buffer = ByteArray(65536)
        var size = 0L
        while (true) {
            currentCoroutineContext().ensureActive()
            val count = input.read(buffer)
            if (count < 0) return
            size += count
            check(size <= limit) { "The workspace archive exceeds its size limit." }
            output.write(buffer, 0, count)
        }
    }

    internal fun clearArchiveSaved() = mutableState.update { it.copy(archiveSaved = false) }

    internal fun removePlugin(id: String) =
        changePlugin(JSONObject().put("op", "plugin_uninstall").put("id", id))

    internal fun setPluginEnabled(id: String, enabled: Boolean) =
        changePlugin(JSONObject().put("op", "plugin_enabled").put("id", id).put("enabled", enabled))

    private fun changePlugin(command: JSONObject) = viewModelScope.launch {
        try {
            receive(engine.await().query(command))
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            pluginFailure(failure)
        }
    }

    internal suspend fun setPluginScope(id: String, scope: PluginScope) {
        val result =
            engine
                .await()
                .query(
                    JSONObject()
                        .put("op", "plugin_scope")
                        .put("id", id)
                        .put("scope", scope.encode())
                )
        receive(result)
    }

    internal fun openSettingLink(setting: PluginSetting) =
        command("plugin_action") {
            put("id", setting.plugin)
            put("key", setting.key)
        }

    internal suspend fun settingMarkdown(url: String): String =
        engine.await().readAsset(url, 256 * 1024).decodeToString(throwOnInvalidSequence = true)

    internal suspend fun settingIcon(url: String): ByteArray =
        engine.await().readAsset(url, 256 * 1024)

    internal suspend fun thumbnail(role: AgentRole, preview: AttachmentThumbnail): ByteArray =
        engine.await().readAsset(preview.url, 1024 * 1024, role.id, preview.attachment)

    internal suspend fun savePresetBackground(preset: String, url: String, frame: String, destination: File): String =
        engine.await().savePresetBackground(preset, url, frame, destination)

    internal suspend fun readPresetAvatar(preset: String, participant: String, url: String) =
        engine.await().readPresetAvatar(preset, participant, url)

    internal suspend fun displayAssetInfo(request: JSONObject) = engine.await().displayAssetInfo(request)

    internal suspend fun saveDisplayAsset(request: JSONObject, output: java.io.OutputStream) =
        engine.await().saveDisplayAsset(request, output)

    internal suspend fun openDisplayMedia(request: JSONObject, accepts: (String) -> Boolean) =
        engine.await().openDisplayMedia(request, accepts)

    internal fun runPlugin(id: String) = command("plugin_command") { put("id", id) }

    internal fun pluginFailure(failure: Exception) = report(failure)

    fun branch(id: String, afterReply: Boolean = false, agent: AgentRole = AgentRole.Chat, conversation: String = "") =
        command("branch") {
            put("conversation", conversation)
            put("block", id)
            put("chat", state.value.chatId)
            put("preset", state.value.preset)
            put("agent", agent.id)
            put("mode", if (afterReply) "reply" else "edit")
        }

    fun generateTitle() = command("generate_title")

    fun rename(title: String) = command("rename") { put("name", title.trim()) }

    fun cancel() = command("cancel")

    fun clearError() = mutableState.update { it.copy(error = null) }

    suspend fun memory(
        role: AgentRole,
        tool: String,
        arguments: JSONObject = JSONObject(),
        participant: String = "",
    ): JSONObject =
        engine
            .await()
            .query(
                JSONObject()
                    .put("op", "memory")
                    .put("agent", role.id)
                    .put("participant", participant)
                    .put("tool", tool)
                    .put("arguments", arguments)
            )
            .getJSONObject("result")

    fun refreshModels(config: ProviderConfig) {
        val request = UUID.randomUUID().toString()
        mutableState.update {
            if (config !in it.providers) return@update it
            val existing = it.modelCatalogs[config.id] ?: ModelCatalog()
            it.copy(
                modelCatalogs =
                    it.modelCatalogs +
                        (config.id to
                            existing.copy(loading = true, error = null, request = request))
            )
        }
        if (state.value.modelCatalogs[config.id]?.request != request) return
        viewModelScope.launch {
            try {
                engine.await().send(JSONObject().put("op", "models")
                    .put("request", request).put("provider", encodeProvider(config)))
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                receiveModels(JSONObject().put("kind", "models_error").put("request", request)
                    .put("provider", config.id)
                    .put("message", error.message ?: getApplication<Application>().getString(R.string.model_fetch_failed)))
            }
        }
    }

    internal suspend fun fetchModelEffortLevels(config: ProviderConfig, model: String): List<String>? =
        engine.await().query(
            JSONObject().put("op", "model_effort_levels")
                .put("provider", encodeProvider(config.copy(model = model)))
        ).advertisedEffortLevels()

    fun saveProvider(config: ProviderConfig) {
        mutableState.update { current ->
            val previous = current.providers.find { it.id == config.id }
            val connectionChanged = previous == null ||
                previous.url != config.url || previous.protocol != config.protocol || previous.key != config.key
            current.copy(
                providers = current.providers.filterNot { it.id == config.id } + config,
                modelCatalogs = if (connectionChanged) current.modelCatalogs - config.id else current.modelCatalogs,
            )
        }
        persistConfiguration()
        refreshModels(config)
    }

    internal fun finishOnboarding(tiers: Map<AgentModelTier, SavedModel>, media: Map<AgentRole, SavedModel?>,
        professionalMode: Boolean) {
        val primary = tiers[AgentModelTier.Primary] ?: return
        mutableState.update {
            if (!it.showOnboarding || AgentModelTier.entries.any { tier ->
                    val model = tiers[tier]
                    model == null || model.choice.id.isBlank() || it.providers.none { provider -> provider.id == model.provider }
                }) {
                it
            } else {
                (tiers.values + media.values.filterNotNull()).fold(it) { current, model -> current.withSavedModel(model, enabled = true) }.copy(
                    assignments = it.assignments + (AgentRole.Chat to primary),
                    modelAssignmentMode = AgentModelMode.Tiers,
                    tierAssignments = tiers,
                    tierMediaAssignments = media,
                    professionalMode = professionalMode,
                    showOnboarding = false,
                )
            }
        }
        persistConfiguration()
    }

    fun deleteProvider(id: String) {
        mutableState.update {
            it.copy(
                providers = it.providers.filterNot { p -> p.id == id },
                assignments = it.assignments.filterValues { model -> model.provider != id },
                tierAssignments = it.tierAssignments.filterValues { model -> model.provider != id },
                tierMediaAssignments = it.tierMediaAssignments.mapValues { (_, model) -> model?.takeUnless { it.provider == id } },
                savedModels = it.savedModels.filterNot { model -> model.provider == id },
                modelCatalogs = it.modelCatalogs - id,
            )
        }
        persistConfiguration()
    }

    fun enableModel(model: SavedModel, enabled: Boolean) {
        mutableState.update { it.withSavedModel(model, enabled) }
        persistConfiguration()
        val provider = state.value.providers.find { it.id == model.provider }
        if (enabled && provider?.protocol == "ollama" && model.choice.effortLevels == null) {
            viewModelScope.launch {
                val levels = try {
                    fetchModelEffortLevels(provider, model.choice.id)
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (_: Exception) {
                    return@launch
                }
                if (levels != null && provider in state.value.providers &&
                    state.value.savedModels.any { it.sameModel(model) }) {
                    updateModelSettings(model) { it.copy(choice = it.choice.copy(effortLevels = levels)) }
                }
            }
        }
    }

    private fun ChatState.withSavedModel(model: SavedModel, enabled: Boolean): ChatState {
        val models = savedModels.filterNot { it.sameModel(model) }
        return copy(
            savedModels = if (enabled) models + model else models,
            assignments =
                if (enabled && AgentRole.Chat !in assignments) assignments + (AgentRole.Chat to model)
                else if (enabled) assignments
                else assignments.filterValues { !it.sameModel(model) },
            tierAssignments = if (enabled) tierAssignments else tierAssignments.filterValues { !it.sameModel(model) },
            tierMediaAssignments = if (enabled) tierMediaAssignments else tierMediaAssignments.mapValues { (_, selected) ->
                selected?.takeUnless { it.sameModel(model) }
            },
        )
    }

    fun saveModelSettings(
        model: SavedModel, settings: CompactionSettings, reasoningEffort: String,
        effortLevels: List<String>?, mediaInput: MediaInputSettings = model.mediaInput,
    ) =
        updateModelSettings(model) {
            it.copy(
                choice = effortLevels?.let { levels -> it.choice.copy(effortLevels = levels) } ?: it.choice,
                compaction = settings, reasoningEffort = reasoningEffort, mediaInput = mediaInput,
            )
        }

    private fun updateModelSettings(model: SavedModel, transform: (SavedModel) -> SavedModel) {
        fun update(entry: SavedModel) =
            if (entry.sameModel(model)) transform(entry) else entry
        mutableState.update {
            it.copy(
                savedModels = it.savedModels.map(::update),
                assignments = it.assignments.mapValues { update(it.value) },
                tierAssignments = it.tierAssignments.mapValues { update(it.value) },
                tierMediaAssignments = it.tierMediaAssignments.mapValues { entry -> entry.value?.let(::update) },
            )
        }
        persistConfiguration()
    }

    internal fun openModelHelp() {
        if (modelHelp.value == null) mutableModelHelp.value = ModelHelpState(UUID.randomUUID().toString())
    }

    internal fun sendModelHelp(input: String): Boolean {
        val current = modelHelp.value ?: return false
        val text = input.trim()
        if (current.turn != null || text.length !in 1..64_000 || state.value.assigned(AgentRole.Chat) == null) return false
        val turn = UUID.randomUUID().toString()
        mutableModelHelp.value = current.copy(
            messages = current.messages + ModelHelpMessage("user-$turn", text, fromUser = true),
            turn = turn,
            failed = false,
        )
        command("model_help_send") {
            put("session", current.id)
            put("turn", turn)
            put("text", text)
            put("locale", appLocale())
        }
        return true
    }

    internal fun stopModelHelp() {
        val current = modelHelp.value ?: return
        val turn = current.turn ?: return
        command("model_help_stop") { put("session", current.id).put("turn", turn) }
    }

    internal fun closeModelHelp(sessionId: String) {
        val current = modelHelp.value ?: return
        if (current.id != sessionId) return
        mutableModelHelp.value = null
        command("model_help_close") { put("session", current.id) }
    }

    private fun receiveModelHelp(event: JSONObject) = mutableModelHelp.update { current ->
        val turn = current?.turn ?: return@update current
        if (current.id != event.optString("session") || turn != event.optString("turn")) return@update current
        val text = event.optString("text")
        if (event.optString("kind") == "model_help_delta") current.copy(partial = current.partial + text)
        else {
            val reply = text.ifBlank { current.partial }
            val messages = if (reply.isBlank()) current.messages
                else current.messages + ModelHelpMessage("assistant-$turn", reply)
            current.copy(messages = messages, partial = "", turn = null, failed = event.optString("status") == "failed")
        }
    }

    fun assign(role: AgentRole, model: SavedModel?) {
        mutableState.update {
            when (it.modelAssignmentMode) {
                AgentModelMode.Roles -> it.copy(assignments = if (model == null) it.assignments - role else it.assignments + (role to model))
                AgentModelMode.Tiers -> {
                    if (role.descriptionKind != null) it.copy(tierMediaAssignments = it.tierMediaAssignments + (role to model))
                    else {
                        val tier = role.modelTier
                        it.copy(tierAssignments = if (model == null) it.tierAssignments - tier else it.tierAssignments + (tier to model))
                    }
                }
            }
        }
        persistConfiguration()
        if (model == null) return
        val current = state.value
        val primaryTier = current.modelAssignmentMode == AgentModelMode.Tiers && role.modelTier == AgentModelTier.Primary
        if (role == AgentRole.Chat || primaryTier) greetActiveChat()
        if (current.presetEditorOpen && (role == AgentRole.Preset || role == AgentRole.Chat || primaryTier)) {
            resumePresetInterview(current.preset)
        }
    }

    internal fun inheritTierMedia(role: AgentRole) {
        if (role.descriptionKind == null || state.value.modelAssignmentMode != AgentModelMode.Tiers) return
        mutableState.update { it.copy(tierMediaAssignments = it.tierMediaAssignments - role) }
        persistConfiguration()
    }

    internal fun assignTier(tier: AgentModelTier, model: SavedModel?) {
        val previous = state.value
        mutableState.update {
            it.copy(tierAssignments = if (model == null) it.tierAssignments - tier else it.tierAssignments + (tier to model))
        }
        persistConfiguration()
        notifyAgentModelChanges(previous)
    }

    internal fun setAgentModelMode(mode: AgentModelMode) {
        val previous = state.value
        if (previous.modelAssignmentMode == mode) return
        mutableState.update { it.copy(modelAssignmentMode = mode) }
        persistConfiguration()
        notifyAgentModelChanges(previous)
    }

    private fun notifyAgentModelChanges(previous: ChatState) {
        val current = state.value
        val chat = current.assigned(AgentRole.Chat)
        val preset = current.assigned(AgentRole.Preset)
        if (chat != null && chat != previous.assigned(AgentRole.Chat)) greetActiveChat()
        if (current.presetEditorOpen && preset != null && preset != previous.assigned(AgentRole.Preset)) {
            resumePresetInterview(current.preset)
        }
    }

    fun thoughts(value: Boolean) {
        mutableState.update { it.copy(expandThoughts = value) }
        persist()
    }

    fun fetchMode(mode: String) {
        mutableState.update { it.copy(fetchMode = mode) }
        persistConfiguration()
    }

    fun researchSettings(settings: ResearchSettings) {
        viewModelScope.launch {
            try {
                withContext(Dispatchers.IO) { preferences.saveResearchKeys(settings.encodeKeys()) }
                mutableState.update { it.copy(research = settings) }
                persistConfiguration()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                report(error)
            }
        }
    }

    private fun configure() {
        val current = state.value
        fun configuration(model: SavedModel?): JSONObject? {
            val provider = current.providers.find { it.id == model?.provider } ?: return null
            val choice = model?.choice ?: return null
            return encodeProvider(
                provider.copy(
                    model = choice.id,
                    contextWindow = choice.contextWindow.takeIf { it > 0 } ?: provider.contextWindow,
                    maxOutput = choice.maxOutput.takeIf { it > 0 } ?: provider.maxOutput,
                )
            ).put("input_modalities", choice.inputModalities?.let(::JSONArray))
                .putMediaInput(model.mediaInput)
                .put("reasoning_effort", model.reasoningEffort.ifEmpty { choice.effortLevels.orEmpty().highestEffort() })
                .putCompaction(model.compaction)
        }
        val assignments = JSONObject()
        AgentRole.entries.forEach { role ->
            configuration(current.configuredAssignment(role))?.let { assignments.put(role.id, it) }
        }
        val mainlandChina = usesMainlandChina(workspace.resources.configuration.locales[0], workspace.deviceLocale())
        command("configure") {
            put(
                "provider",
                configuration(current.configuredAssignment(AgentRole.Chat))
                    ?: JSONObject().put("url", "").put("model", ""),
            )
            put("agents", assignments)
            put(
                "settings",
                JSONObject()
                    .put("fetch_backend", current.fetchMode)
                    .put("search_provider", current.research.search.id)
                    .put("fetch_provider", current.research.fetch.id)
                    .put("_research_secret_storage", true)
                    .put("search_region", if (mainlandChina) "CN" else "")
                    .put("android_open_ui", openUiInstructions)
                    .put(
                        "search_key",
                        current.providers.find { it.url.contains("deepseek") }?.key.orEmpty(),
                    ),
            )
        }
    }

    private fun persistConfiguration() {
        configure()
        persist()
    }

    private fun persist() {
        val current = state.value
        val reopenEditor = current.presetEditorOpen || current.preset == presetEditorToRestore
        saveJob?.cancel()
        saveJob =
            viewModelScope.launch(Dispatchers.IO) {
                try {
                    val assignments = JSONObject()
                    current.assignments.forEach { (role, model) ->
                        assignments.put(role.id, encodeModel(model))
                    }
                    val tiers = JSONObject()
                    current.tierAssignments.forEach { (tier, model) -> tiers.put(tier.id, encodeModel(model)) }
                    val tierMedia = JSONObject()
                    current.tierMediaAssignments.forEach { (role, model) ->
                        tierMedia.put(role.id, model?.let(::encodeModel) ?: JSONObject.NULL)
                    }
                    preferences.save(
                        JSONArray(current.providers.map(::encodeProvider)),
                        JSONObject()
                            .put("models", JSONArray(current.savedModels.map(::encodeModel)))
                            .put("assignments", assignments)
                            .put("model_assignment_mode", current.modelAssignmentMode.id)
                            .put("model_tiers", tiers)
                            .put("tier_media_assignments", tierMedia)
                            .put("preset", current.preset)
                            .put("preset_editor_open", reopenEditor)
                            .put("chat", current.chatId)
                            .put("cot", current.expandThoughts)
                            .put("professional_mode", current.professionalMode)
                            .put("reading_speed", current.readingSpeed)
                            .put("onboarding_complete", !current.showOnboarding)
                            .put("preset_home_hint_seen", current.presetHomeHintSeen)
                            .put("preset_chat_hint_seen", current.presetChatHintSeen)
                            .put("copilot_minimize_hint_seen", current.copilotMinimizeHintSeen)
                            .put("search_provider", current.research.search.id)
                            .put("fetch_provider", current.research.fetch.id)
                            .put("fetch", current.fetchMode),
                    )
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    report(error)
                }
            }
    }

    private fun command(op: String, build: JSONObject.() -> Unit = {}) {
        try {
            core?.send(JSONObject().put("op", op).apply(build))
        } catch (error: Exception) {
            report(error)
        }
    }

    private fun report(error: Exception) = mutableState.update {
        it.copy(error = error.message?.takeIf(String::isNotBlank) ?: getApplication<Application>().getString(R.string.error))
    }

    override fun onCleared() {
        presetBackgrounds.close()
        core?.close()
        browser.close()
    }
}

private fun JSONObject?.hasChatGreeting(): Boolean =
    this?.optJSONObject("chat_agent")?.optString("greeting_system_message")?.isNotBlank() == true

internal const val TranscriptWindowSize = 64

private suspend fun JSONArray?.decodeTranscript(includes: (JSONObject) -> Boolean = { true }): List<TraceBlock> {
    if (this == null) return emptyList()
    val context = currentCoroutineContext()
    return buildList {
        for (index in 0 until length()) {
            context.ensureActive()
            val source = getJSONObject(index)
            if (includes(source)) add(decodeBlock(source).deferMarkdown())
        }
    }
}

internal fun TraceBlock.deferMarkdown() =
    if (!user && content.isNotBlank() && markdown == null) copy(deferredMarkdown = true) else this

internal fun TraceBlock.finishMarkdown() =
    if (!user && content.isNotBlank())
        copy(streaming = false, markdown = parseMarkdown(content, flavour = ChatMathFlavour) as? MarkdownState.Success)
    else if (streaming) copy(streaming = false) else this
