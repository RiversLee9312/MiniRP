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
    private var openingHomePreset: String? = null

    fun restoreOnHome(preset: String) {
        presetEditorToRestore = preset
    }

    fun shouldReopen(current: ChatState) = current.presetEditorOpen || current.preset == presetEditorToRestore

    suspend fun receiveOpened(event: JSONObject) {
        if (event.optBoolean("selected")) {
            presetEditorToRestore = null
            val blocks = withContext(Dispatchers.Default) { event.getJSONArray("blocks").decodeTranscript() }
            showHome(event.getString("preset"), event.getJSONObject("config"), blocks, editPreset = true,
                presetDraft = event.optJSONObject("draft")?.branchDraft())
        } else if (mutableState.value.presetEditor == PresetEditorPhase.Opening ||
            openingHomePreset == event.optString("request")
        ) {
            applyPresetEditorSnapshot(event)
        }
    }

    fun restorePresetEditor(preset: String) {
        if (presetEditorToRestore == null) return
        val reopen = preset == presetEditorToRestore
        presetEditorToRestore = null
        if (reopen) openPresetEditor()
    }

    fun showHome(
        preset: String,
        config: JSONObject,
        blocks: List<TraceBlock> = emptyList(),
        editPreset: Boolean = false,
        presetDraft: BranchDraft? = null,
    ) {
        selectLibraryPreset(preset)
        val changedPreset = preset != mutableState.value.preset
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
        if (changedPreset) command("plugin_settings") {}
        persist()
    }

    fun openPresetEditor(create: Boolean = false, fromHome: Boolean = false, onFailure: () -> Unit = {}) {
        val current = mutableState.value
        if (!current.ready || current.busy || current.preparing || openingHomePreset != null ||
            (!create && current.presetEditorOpen)
        ) return onFailure()
        if (!create && current.preset.isBlank()) return onFailure()
        val request = UUID.randomUUID().toString()
        if (fromHome) openingHomePreset = request
        else presetTrace("Preset editor set opening") {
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

    fun restorePresetEditorPhase(previous: PresetEditorPhase) {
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
            showHome(preset, config, blocks, editPreset = mutableState.value.presetEditor == PresetEditorPhase.Opening, presetDraft = draft)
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
            if (mutableState.value.presetEditorOpen) persist()
        }
    }

    fun closePresetEditor(): Boolean {
        if (mutableState.value.presetExitLocked) return false
        openingHomePreset = null
        if (mutableState.value.presetEditor == PresetEditorPhase.Closed) return true
        mutableState.update { it.copy(presetEditor = PresetEditorPhase.Closed) }
        persist()
        return true
    }
}
