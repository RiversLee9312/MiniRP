package com.minirp.app.ui

import android.widget.Toast
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.NavController
import com.minirp.app.R
import androidx.compose.runtime.saveable.SaveableStateHolder

@Composable
internal fun AgentPanelPage(
    role: AgentRole,
    entry: NavBackStackEntry,
    selected: Boolean,
    showTranscript: Boolean,
    state: ChatState,
    model: ChatViewModel,
    navigation: NavController,
    homePreset: HomePresetMotion,
    assetDownloader: AssetDownloader,
    screens: SaveableStateHolder,
    modelPicker: AgentRole?,
    pickModel: (AgentRole) -> Unit,
    archives: ArchivePicker,
    library: @Composable (DrawerState, Boolean) -> Unit,
    snackbars: SnackbarHostState,
    dismissKeyboard: () -> Unit,
    exitAgentPage: (Boolean) -> Boolean,
    openSettings: () -> Unit,
    upgradePrompt: MutableState<Boolean>,
) {
    val context = LocalContext.current
    val homeMotion = homePreset.takeIf { role == AgentRole.Preset && entry.destination.hasRoute<AppRoute.Chat>() }
    val activePage = selected && (homeMotion == null || homeMotion.presented && !homeMotion.closing)
    fun closeEditor(toHome: Boolean = false): Boolean {
        if (navigation.currentBackStackEntry != entry) return false
        if (homeMotion == null) return exitAgentPage(toHome)
        if (model.state.value.presetExitLocked) return false
        dismissKeyboard()
        return homeMotion.requestClose()
    }
    val session = if (role == AgentRole.Preset) state.preset else state.chatId
    val details = rememberDetailsActions(state.professionalMode, role to session) { block, _ ->
        model.conversationDetails(role.id, block)
    }
    val assets = remember(model, assetDownloader, state.preset, state.chatId, role) {
        DisplayAssets(model, assetDownloader, state.preset, if (role == AgentRole.Preset) "" else state.chatId)
    }
    val presetActions = if (role == AgentRole.Preset) remember(model, context, session, entry) {
        OpenUiInteractions(
            reply = { _, _, _ -> false },
            restore = { id -> model.openUiDraft(session, id) },
            save = { id, value -> model.saveOpenUiDraft(session, id, value) },
            hostAction = hostAction@{ id, _ ->
                if (navigation.currentBackStackEntry != entry) return@hostAction false
                val result = model.presetCardReturnStatus(session, id)
                val message = when (result) {
                    PresetHomeResult.SetupPending -> R.string.preset_return_home_setup_pending
                    PresetHomeResult.Working -> R.string.preset_return_home_working
                    else -> null
                }
                if (message != null) Toast.makeText(context, message, Toast.LENGTH_SHORT).show()
                if (result == PresetHomeResult.Available && closeEditor(toHome = true)) {
                    // The toolbar and the card pop the same navigation entry.
                    // Reloading an already visible home would replace the
                    // conversation while the container is still shrinking.
                    if (model.state.value.chatId.isNotBlank()) {
                        model.chooseChat(session)
                    }
                    true
                } else false
            },
        )
    } else null
    val renderConversation: @Composable (Modifier) -> Unit = { modifier ->
        if (homeMotion?.composerMounted == false) Spacer(modifier)
        else screens.SaveableStateProvider("${role.id}:$session") {
            val draft = if (role == AgentRole.Preset) state.presetBranchDraft else state.branchDraft?.takeIf { it.agent == role }
            val editor = rememberAgentEditorDraft(draft)
            if (role == AgentRole.Preset && activePage && state.presetEditorOpen && upgradePrompt.value) {
                LaunchedEffect(session, editor) {
                    // Never replace an existing branch, attachment or hand-written draft.
                    if (state.hasPresetUpgrade && !state.presetUpgradePaused && draft == null &&
                        editor.text.value.isBlank() && editor.files.value.isEmpty() && editor.quotes.value.isEmpty()) {
                        editor.text.value = context.getString(R.string.preset_upgrade_request)
                        editor.upgrade = true
                    }
                    upgradePrompt.value = false
                }
            }
            AgentConversation(
                state,
                role,
                modifier,
                model::cancel,
                { draft ->
                    if (!draft.system && draft.text.trim() == "/close" &&
                        draft.files.isEmpty() && draft.quotes.isEmpty()
                    ) {
                        navigation.currentBackStackEntry == entry && closeEditor()
                    } else {
                        val upgrade = role == AgentRole.Preset && editor.upgrade && state.hasPresetUpgrade &&
                            !draft.system && state.presetBranchDraft == null
                        model.sendFromPanel(role, draft, upgrade).also { if (it) editor.upgrade = false }
                    }
                },
                pickModel,
                loadOlder = model::loadOlderTranscript,
                onBranch = { model.branch(it, agent = role) },
                onSwitchBranch = { id, target -> model.branch(id, target = target, agent = role) },
                onReplay = { model.branch(it, replay = true, agent = role) },
                onBranchReply = { model.branch(it, afterReply = true, agent = role) },
                onReplyDetails = details?.reply,
                loadThumbnail = { model.thumbnail(role, it) },
                displayAssets = assets,
                openUi = presetActions,
                onRetryPresetInterview = model::retryPresetInterview,
                onRetryRun = { model.retryRun(role) },
                onRetryNetwork = (model.roomActions::retryNetwork).takeIf {
                    role == AgentRole.World
                },
                editorDraft = editor,
                modelPicker = modelPicker,
                showTranscript = showTranscript,
            )
        }
    }
    key(role, session) {
        AgentPanel(
            role,
            if (showTranscript) state.blocks else emptyList(),
            assets,
            { if (navigation.currentBackStackEntry == entry) closeEditor() },
            active = activePage,
            locked = role == AgentRole.Preset && state.presetExitLocked,
            canSwitchPreset = role != AgentRole.Preset || !state.presetWorking,
            canExportTranscript = state.canExportTranscript && session.isNotBlank(),
            showExportTranscript = role != AgentRole.World || state.ensembleChats == null,
            onExportTranscript = { name, run ->
                if (role == AgentRole.Preset) {
                    val targetRole = if (run.isEmpty()) AgentRole.Preset else AgentRole.Plugin
                    archives.exportTranscript(name.ifBlank { state.presetName },
                        TranscriptTarget(state.preset, targetRole, run = run))
                } else {
                    archives.exportTranscript(state.chatName,
                        TranscriptTarget(state.preset, AgentRole.World, state.chatId))
                }
            },
            onSettings = openSettings,
            details = details,
            workerDetails = model.workerDetails(state.professionalMode),
            onUpgrade = ({ upgradePrompt.value = true }).takeIf {
                role == AgentRole.Preset && state.canReviewPresetUpgrade && !state.presetUpgradePaused
            },
            library = { library(it, true) },
            snackbarHost = { if (homeMotion?.presented != false) SnackbarHost(snackbars) },
            conversation = renderConversation,
        )
    }
}
