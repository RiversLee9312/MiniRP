package com.minirp.app.ui

import android.app.Application
import com.minirp.app.R
import com.minirp.app.core.CoreClient
import com.minirp.app.core.localizedAppContext
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal fun JSONObject?.presetSetupPending(): Boolean = this?.optString("setup_status") == "draft"

internal class PresetWorkspaceEditor(
    private val application: Application,
    private val mutableState: MutableStateFlow<ChatState>,
    private val scope: CoroutineScope,
    private val client: suspend () -> CoreClient,
    private val selectLibraryPreset: (String) -> Unit,
    private val command: (String, JSONObject.() -> Unit) -> Unit,
    private val persist: () -> Unit,
    private val report: (Exception) -> Unit,
) {
    private var presetEditorToRestore: String? = null
    private data class Opening(
        val request: String, val fromHome: Boolean, val previous: PresetEditorPhase, val onFailure: () -> Unit,
    )
    private var opening: Opening? = null

    fun restoreOnHome(preset: String) {
        presetEditorToRestore = preset
    }

    fun shouldReopen(current: ChatState) = current.presetEditorOpen || current.preset == presetEditorToRestore

    suspend fun receiveOpened(event: JSONObject) {
        if (event.optBoolean("selected")) {
            presetEditorToRestore = null
            val blocks = withContext(Dispatchers.Default) { event.getJSONArray("blocks").decodeTranscript() }
            showHome(event, blocks, editPreset = true)
        } else {
            val pending = opening?.takeIf { it.request == event.optString("request") } ?: return
            try {
                applyPresetEditorSnapshot(event, pending)
            } catch (cancelled: CancellationException) {
                failOpening(pending)
                throw cancelled
            } catch (error: Exception) {
                if (failOpening(pending)) report(error)
            }
        }
    }

    fun restorePresetEditor(preset: String) {
        if (presetEditorToRestore == null) return
        val reopen = preset == presetEditorToRestore
        presetEditorToRestore = null
        if (reopen) openPresetEditor()
    }

    fun showHome(
        event: JSONObject,
        blocks: List<TraceBlock> = emptyList(),
        editPreset: Boolean = false,
    ) {
        val preset = event.getString("preset")
        val config = event.getJSONObject("config")
        invalidateOpening()
        selectLibraryPreset(preset)
        val changedPreset = preset != mutableState.value.preset
        mutableState.update {
            val keepDraft =
                changedPreset && it.chatId.isBlank() && preset.isNotBlank() && !editPreset
            it.copy(
                chatId = "",
                olderTranscripts = if (editPreset) event.optJSONObject("history").transcriptCursors() else emptyMap(),
                copilot = CopilotState(),
                roomQuestion = null,
                roomQuestionSpeaker = "",
                roomPaused = false,
                ensembleCamera = false,
                conversationViewKey =
                    if (keepDraft) it.conversationViewKey else "home:${UUID.randomUUID()}",
                chatName = "",
                untitledBranch = false,
                roomEnsemble = null,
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
                presetBranchDraft = event.optJSONObject("draft")?.branchDraft(),
                replyError = null,
                recoverableRuns = if (changedPreset) emptySet() else it.recoverableRuns.intersect(setOf(AgentRole.Preset)),
                presetUpgradePaused = !changedPreset && it.presetUpgradePaused,
                pluginProjects = if (changedPreset) PluginProjectsState() else it.pluginProjects,
                preset = preset,
                presetUpgradeRequired = event.optBoolean("upgrade_required"),
                presetSetupPending = config.presetSetupPending(),
                presetName = config.optString("name", preset),
                appearance = config.presetAppearance(),
                presetEditor = if (editPreset) PresetEditorPhase.Open else PresetEditorPhase.Closed,
            )
        }
        if (changedPreset) command("plugin_settings") {}
        persist()
    }

    fun openPresetEditor(create: Boolean = false, fromHome: Boolean = false, onFailure: () -> Unit = {}) {
        val current = mutableState.value
        val allowed = if (create) current.ready && !current.busy && !current.preparing else current.canEnterPresetEditor
        if (!allowed || opening != null) return onFailure()
        val request = UUID.randomUUID().toString()
        val pending = Opening(request, fromHome, current.presetEditor, onFailure)
        opening = pending
        presetTrace("Preset editor set opening") {
            mutableState.update { it.copy(presetEditor = PresetEditorPhase.Opening) }
        }
        scope.launch {
            try {
                val context = application.localizedAppContext()
                val command =
                    if (create)
                        JSONObject()
                            .put("op", "create_preset")
                            .put("open", true)
                            .put(
                                "name",
                                context.getString(R.string.create_preset),
                            )
                    else
                        JSONObject()
                            .put("op", "open_preset")
                            .put("preset", current.preset)
                            .put("chat", current.chatId)
                val locale = context.resources.configuration.locales[0]
                val result = client().query(command.put("locale", locale.toLanguageTag()), requestId = request)
                if (result.optString("kind") != "preset_opened" && failOpening(pending)) {
                    result.optString("message").takeIf(String::isNotBlank)?.let { report(IllegalStateException(it)) }
                }
            } catch (cancelled: CancellationException) {
                failOpening(pending)
                throw cancelled
            } catch (error: Exception) {
                if (failOpening(pending)) report(error)
            }
        }
    }

    fun invalidateOpening() {
        opening?.let(::failOpening)
    }

    private fun failOpening(pending: Opening): Boolean {
        if (opening !== pending) return false
        opening = null
        mutableState.update {
            if (it.presetEditor == PresetEditorPhase.Opening) it.copy(presetEditor = pending.previous) else it
        }
        pending.onFailure()
        return true
    }

    private suspend fun applyPresetEditorSnapshot(event: JSONObject, pending: Opening) {
        val preset = event.getString("preset")
        val config = event.getJSONObject("config")
        val draft = event.optJSONObject("draft")?.branchDraft()
        val fromHome = pending.fromHome
        val blocks = withContext(Dispatchers.Default) {
            presetTrace("Preset editor decode transcript") { event.getJSONArray("blocks").decodeTranscript() }
        }
        if (opening !== pending) return
        if (!event.optBoolean("created") && mutableState.value.preset != preset) {
            failOpening(pending)
            return
        }
        opening = null
        if (event.optBoolean("created")) {
            showHome(event, blocks, editPreset = mutableState.value.presetEditor == PresetEditorPhase.Opening)
        } else {
            presetTrace("Preset editor publish snapshot") {
                mutableState.update {
                    if (it.preset != preset || it.presetEditor != PresetEditorPhase.Opening) return@update it
                    it.copy(
                        olderTranscripts = it.olderTranscripts - AgentRole.Preset + event.optJSONObject("history").transcriptCursors(),
                        blocks = it.blocks.filterNot { block ->
                            block.role == AgentRole.Preset || block.pluginRun.isNotEmpty() ||
                                block.pluginAgentId.isNotEmpty() || block.pluginStatus.isNotEmpty()
                        } + blocks,
                        replyError = it.replyError?.takeUnless { error -> error.agent == AgentRole.Preset },
                        presetName = config.optString("name", preset),
                        presetUpgradeRequired = event.optBoolean("upgrade_required"),
                        presetSetupPending = config.presetSetupPending(),
                        appearance = config.presetAppearance(),
                        presetEditor = PresetEditorPhase.Open,
                        presetHomeHintSeen = fromHome || it.presetHomeHintSeen,
                        pluginProjects = it.pluginProjects.takeIf { projects -> projects.preset == preset } ?: PluginProjectsState(),
                        presetBranchDraft = draft,
                    )
                }
            }
            if (mutableState.value.presetEditorOpen) persist()
        }
    }

    fun closePresetEditor(): Boolean {
        if (mutableState.value.presetExitLocked) return false
        opening = null
        if (mutableState.value.presetEditor == PresetEditorPhase.Closed) return true
        mutableState.update { it.copy(presetEditor = PresetEditorPhase.Closed) }
        persist()
        return true
    }
}
