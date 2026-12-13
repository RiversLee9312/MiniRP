package com.minirp.app.ui

import android.app.Application
import android.content.Context
import android.net.Uri
import android.widget.FrameLayout
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.minirp.app.MiniRPApplication
import com.minirp.app.R
import com.minirp.app.core.BrowserHost
import com.minirp.app.core.CoreClient
import com.minirp.app.core.TurnProtection
import com.minirp.app.core.appLocale
import com.minirp.app.core.localizedAppContext
import com.minirp.app.data.AttachmentStore
import com.minirp.app.data.Preferences
import java.util.UUID
import java.io.File
import java.lang.ref.WeakReference
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.*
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
    private val modelHelpSession = ModelHelpSession({ state.value.assigned(AgentRole.Chat) != null }, ::appLocale, ::command)
    internal val modelHelp = modelHelpSession.state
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
    internal val actions get() = events.actions
    internal val copilotFocus get() = events.copilotFocus
    internal val roomBranches get() = events.roomBranches
    internal val playerMessages get() = events.playerMessages
    private val engine = CompletableDeferred<CoreClient>()
    internal val roomActions = WorkspaceRoomActions(state, attachments, { engine.await() }, ::appLocale, ::command, ::report)
    internal val plugins = WorkspacePlugins(viewModelScope, { engine.await() }, ::appLocale, ::command, { receive(it) }, ::report)
    private val archiveFiles = WorkspaceArchiveFiles(application) { engine.await() }
    private val submission = ConversationSubmission(
        mutableState, attachments, { engine.await() }, ::appLocale, ::localizedString, ::report,
    )
    private val modelSettings = WorkspaceModelSettings(
        mutableState, viewModelScope, { engine.await() }, ::persistConfiguration,
        { greetActiveChat() }, ::resumePresetInterview, { localizedString(R.string.model_fetch_failed) },
    )
    @Volatile private var core: CoreClient? = null
    private var agentForeground = false
    private var agentRunProtected = false

    internal fun setAgentForeground(visible: Boolean, protectedRun: Boolean) {
        agentForeground = visible
        agentRunProtected = protectedRun
        core?.send(JSONObject().put("op", "agent_foreground").put("visible", visible).put("protected_run", protectedRun))
    }
    private var saveJob: Job? = null

    private val library = WorkspaceLibrary(viewModelScope) { engine.await() }
    val presets = library.presets
    internal val chatLibrary = library.chatLibrary
    private val presetEditor = PresetWorkspaceEditor(
        application, mutableState, viewModelScope, { engine.await() }, library::selectPreset, ::command, ::persist, ::report,
    )

    private val events = WorkspaceEvents(
        mutableState, library, presetEditor, modelHelpSession, modelSettings,
        { localizedString(R.string.error) }, ::command, ::persist, ::report,
    )

    init {
        viewModelScope.launch {
            try {
                turnProtection?.initialize()
                val (profiles, options) = withContext(Dispatchers.IO) { preferences.load() }
                mutableState.update { restoreWorkspaceSettings(it, profiles, options) }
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
                        CoreClient(workspace, viewModelScope, preferences = preferences,
                            turnProtection = turnProtection, preferredPreset = options.optString("preset"))
                    }
                client.browser = browser::execute
                client.picker = picker::request
                client.previewWindow = { previewWindow?.get() }
                core = client
                setAgentForeground(agentForeground, agentRunProtected)
                engine.complete(client)
                configure()
                command("room_reading_speed") { put("characters_per_second", state.value.readingSpeed) }
                client.events.collect { events.receiveFromCore(it, options) }
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                engine.completeExceptionally(error)
                report(error)
            }
        }
    }

    private suspend fun receive(event: JSONObject) = events.receive(event)

    suspend fun send(
        text: String,
        documents: List<String>,
        role: AgentRole,
        system: Boolean = false,
        pluginAttachment: PluginAttachmentType? = null,
        openUiAction: JSONObject? = null,
        quotes: List<QuoteAttachment> = emptyList(),
    ): Boolean = submission.send(text, documents, role, system, pluginAttachment, openUiAction, quotes)

    internal suspend fun sendFromPanel(role: AgentRole, draft: ComposerSubmission): Boolean =
        viewModelScope.async { send(draft, role) }.await()

    internal suspend fun send(draft: ComposerSubmission, role: AgentRole): Boolean =
        send(draft.text, draft.files, role, draft.system, draft.pluginAttachment, quotes = draft.quotes)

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
        }

    fun createEnsembleRoom(preset: String = state.value.preset) =
        command("select_chat") {
            put("preset", preset)
        }

    fun createChat(preset: String = state.value.preset) =
        command("start_chat") {
            put("preset", preset)
        }

    private fun greetActiveChat(current: ChatState = state.value) {
        if (!current.chatGreeting || current.chatId.isBlank() || current.ensembleChats != null) return
        command("greet_chat") {
            put("chat", current.chatId)
        }
    }

    internal fun changeReadingSpeed(speed: Int) {
        if (speed == state.value.readingSpeed) return
        mutableState.update { it.copy(readingSpeed = speed) }
        command("room_reading_speed") { put("characters_per_second", speed) }
        persist()
    }

    fun selectPreset(preset: String) {
        val current = state.value
        if (current.chatId.isNotBlank() || current.preset != preset || current.presetSetupPending) chooseChat(preset)
    }

    fun openPresetEditor(create: Boolean = false, fromHome: Boolean = false, onFailure: () -> Unit = {}) =
        presetEditor.openPresetEditor(create, fromHome, onFailure)

    fun closePresetEditor(): Boolean = presetEditor.closePresetEditor()

    internal fun retryRun(role: AgentRole) {
        val current = state.value
        if (role !in current.recoverableRuns || current.busy || current.isGenerating(role)) return
        mutableState.update { it.copy(replyError = it.replyError?.takeUnless { error -> error.agent == role }) }
        command("resume_run") {
            put("agent", role.id)
            put("preset", current.preset)
            if (role != AgentRole.Preset) put("chat", current.chatId)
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
        plugins.updateValue(setting, value)
    }

    private fun appLocale(): String = workspace.appLocale().toLanguageTag()

    private fun localizedString(id: Int): String = workspace.localizedAppContext().getString(id)

    internal fun exportArchive(uri: Uri, request: JSONObject) = transferArchive {
        archiveFiles.export(uri, request)
        mutableState.update { it.copy(archiveSaved = true) }
    }

    internal fun importArchive(uri: Uri, type: String) = transferArchive { archiveFiles.import(uri, type) }

    private fun transferArchive(operation: suspend () -> Unit) {
        if (state.value.archiveBusy) return
        mutableState.update { it.copy(archiveBusy = true) }
        viewModelScope.launch {
            try {
                operation()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                report(failure)
            } finally {
                mutableState.update { it.copy(archiveBusy = false) }
            }
        }
    }

    internal fun clearArchiveSaved() = mutableState.update { it.copy(archiveSaved = false) }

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

    fun refreshModels(config: ProviderConfig) = modelSettings.refreshModels(config)

    internal suspend fun fetchModelEffortLevels(config: ProviderConfig, model: String): List<String>? =
        modelSettings.fetchModelEffortLevels(config, model)

    fun saveProvider(config: ProviderConfig) = modelSettings.saveProvider(config)

    internal fun finishOnboarding(
        tiers: Map<AgentModelTier, SavedModel>, media: Map<AgentRole, SavedModel?>, professionalMode: Boolean,
    ) = modelSettings.finishOnboarding(tiers, media, professionalMode)

    fun deleteProvider(id: String) = modelSettings.deleteProvider(id)

    fun enableModel(model: SavedModel, enabled: Boolean) = modelSettings.enableModel(model, enabled)

    fun saveModelSettings(
        model: SavedModel, settings: CompactionSettings, reasoningEffort: String,
        effortLevels: List<String>?, mediaInput: MediaInputSettings = model.mediaInput,
        contextWindowOverride: Int? = model.contextWindowOverride,
    ) = modelSettings.saveModelSettings(model, settings, reasoningEffort, effortLevels, mediaInput, contextWindowOverride)

    fun assign(role: AgentRole, model: SavedModel?) = modelSettings.assign(role, model)

    internal fun inheritTierMedia(role: AgentRole) = modelSettings.inheritTierMedia(role)

    internal fun assignTier(tier: AgentModelTier, model: SavedModel?) = modelSettings.assignTier(tier, model)

    internal fun setAgentModelMode(mode: AgentModelMode) = modelSettings.setAgentModelMode(mode)

    internal fun openModelHelp() = modelHelpSession.open()

    internal fun sendModelHelp(input: String): Boolean = modelHelpSession.send(input)

    internal fun stopModelHelp() = modelHelpSession.stop()

    internal fun closeModelHelp(sessionId: String) = modelHelpSession.close(sessionId)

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
        val mainlandChina = usesMainlandChina(workspace.appLocale(), workspace.deviceLocale())
        val configuration = runtimeConfiguration(state.value, mainlandChina, openUiInstructions)
        command("configure") {
            configuration.keys().forEach { key -> put(key, configuration.get(key)) }
        }
    }

    private fun persistConfiguration() {
        configure()
        persist()
    }

    private fun persist() {
        val current = state.value
        val reopenEditor = presetEditor.shouldReopen(current)
        saveJob?.cancel()
        saveJob =
            viewModelScope.launch(Dispatchers.IO) {
                try {
                    val (profiles, options) = workspaceSettings(current, reopenEditor)
                    preferences.save(profiles, options)
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (error: Exception) {
                    report(error)
                }
            }
    }

    private fun command(op: String, build: JSONObject.() -> Unit = {}) {
        try {
            core?.send(JSONObject().put("op", op).put("locale", appLocale()).apply(build))
        } catch (error: Exception) {
            report(error)
        }
    }

    private fun report(error: Exception) = mutableState.update {
        it.copy(error = error.message?.takeIf(String::isNotBlank) ?: localizedString(R.string.error))
    }

    override fun onCleared() {
        presetBackgrounds.close()
        core?.close()
        browser.close()
    }
}

internal fun JSONObject?.hasChatGreeting(): Boolean =
    this?.optJSONObject("chat_agent")?.optString("greeting_system_message")?.isNotBlank() == true
