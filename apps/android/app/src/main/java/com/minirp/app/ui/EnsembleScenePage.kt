package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavController
import androidx.navigation.toRoute
import com.minirp.app.R
import kotlinx.coroutines.launch
import androidx.compose.runtime.saveable.SaveableStateHolder

private class EnsembleChatPreview : ViewModel() {
    var transcript: Pair<String, List<TraceBlock>>? = null
}

@Composable
internal fun EnsembleScenePage(
    state: ChatState,
    model: ChatViewModel,
    navigation: NavController,
    entry: NavBackStackEntry,
    activePage: Boolean,
    screens: SaveableStateHolder,
    sceneFooter: MutableIntState,
    background: PresetBackground?,
    avatarImages: CharacterAvatars,
    assetDownloader: AssetDownloader,
    modelPicker: AgentRole?,
    selectModel: (AgentRole) -> Unit,
    back: () -> Unit,
    open: (AppRoute) -> Unit,
    selectPanel: (String) -> Unit,
    pauseAction: (@Composable () -> Unit)?,
    onPresetHintSeen: (() -> Unit)?,
    debugCharacter: ((String) -> Unit)?,
    environmentQuestion: RoomQuestionPrompt?,
    snackbar: @Composable () -> Unit,
) {
    val onBackground = background != null
    val route = entry.toRoute<AppRoute.EnsembleChat>()
    val room = route.room
    val info = state.ensembleScene(route)
    val conversation = info?.id.orEmpty()
    val privateParticipant = info?.privateParticipant.orEmpty()
    val privateChat = privateParticipant.isNotBlank()
    val sceneId = conversation
    val details = rememberDetailsActions(state.professionalMode && sceneId.isNotBlank(), room to sceneId) { block, _ ->
        model.conversationDetails("ensemble", block, sceneId)
    }
    val editingBranch = state.branchDraft?.conversation?.let { it.isNotBlank() && it == sceneId } == true
    val observing = state.copilot.enabled && !editingBranch
    val selectionLoaded = !state.ensembleCamera && state.chatId == room && state.ensembleChatId == sceneId &&
        sceneId.isNotBlank() && state.ensemblePrivateParticipant == privateParticipant
    val presence = info?.takeIf { !state.copilot.enabled && !privateChat && it.singleThreaded }
    val canParticipate = privateChat || !observing && info?.takeIf(EnsembleChat::singleThreaded)?.playerJoined != false
    var presenceUpdating by remember(room, sceneId) { mutableStateOf(false) }
    var presenceNote by rememberSaveable(room, sceneId) { mutableStateOf(false) }
    val sceneScope = rememberCoroutineScope()
    val setPresence: (Boolean) -> Unit = { join ->
        if (navigation.currentBackStackEntry == entry && !presenceUpdating) {
            presenceUpdating = true
            sceneScope.launch {
                try { model.roomActions.setPresence(room, sceneId, join, "") }
                finally { presenceUpdating = false }
            }
        }
    }
    val activity = remember(state.ensembleActivity, sceneId, state.participants) {
        orderedThinkingMembers(state.ensembleActivity.filter { it.conversation == sceneId || it.isEnvironment }, state.participants)
    }
    val preview = viewModel<EnsembleChatPreview>(viewModelStoreOwner = entry) { EnsembleChatPreview() }
    if (selectionLoaded) SideEffect { preview.transcript = sceneId to state.ensembleBlocks }
    val selectedBlocks = if (selectionLoaded) state.ensembleBlocks else preview.transcript
        ?.takeIf { (scene, _) -> state.chatId == room && sceneId == scene }?.second
    val activityRoster: @Composable () -> Unit = {
        EnsembleActivityRoster(activity, state.participants, state.ensembleChats.orEmpty(),
            state.ensembleActivity, state.appearance.characterAvatars, avatarImages,
            Modifier.padding(horizontal = 16.dp), activePage = activePage,
            debug = debugCharacter)
    }
    val focus = LocalFocusManager.current
    PageScaffold(
        drawBehindNavigation = true,
        sharedFooter = sceneFooter.takeIf { observing || privateChat },
        toolbarOnBackground = onBackground,
        topBar = {
            ChatToolbar(
                state,
                onMenu = {},
                onBack = back,
                conversationTitle = info?.name.orEmpty(),
                chatSettings = info?.let { chatSettingsAction(model, state, it) },
                details = details,
                onTrace = ({ open(AppRoute.EnsembleTrace(room, privateParticipant)) }).takeIf { privateChat },
                pauseAction = pauseAction,
                onLeave = ({
                    focus.clearFocus()
                    setPresence(false)
                }).takeIf { selectionLoaded && presence?.playerJoined == true },
                leaveEnabled = !presenceUpdating,
                onPresenceNote = ({ presenceNote = true }).takeIf { selectionLoaded && presence != null && !presenceUpdating },
                onSettings = {
                    focus.clearFocus()
                    open(AppRoute.Settings)
                },
                onPanel = {
                    if (navigation.currentBackStackEntry == entry) {
                        when (it) {
                            "preset" -> model.openPresetEditor()
                            "env" -> open(AppRoute.AgentChat("env"))
                            else -> selectPanel(it)
                        }
                    }
                },
                onPresetHintSeen = onPresetHintSeen,
                onBackground = onBackground,
            )
        },
        snackbarHost = { snackbar() },
    ) {
        AgentSessionOpening(selectedBlocks != null, background, state.appearance.blurBackground) {
            screens.SaveableStateProvider("ensemble:$room:$sceneId") {
                AgentConversation(
                    state.copy(blocks = selectedBlocks.orEmpty(), copilot = if (privateChat || editingBranch) CopilotState() else state.copilot),
                    AgentRole.Chat,
                    Modifier.fillMaxSize(),
                    model::cancel,
                    { draft -> selectionLoaded && navigation.currentBackStackEntry == entry && model.send(draft, AgentRole.Chat) },
                    selectModel,
                    systemMessageMode = true.takeIf { privateChat },
                    modelPicker = modelPicker,
                    loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                    onBranch = { model.branch(it, conversation = sceneId) },
                    onSwitchBranch = { id, target -> model.branch(id, target = target, conversation = sceneId) },
                    onReplay = { model.branch(it, replay = true, conversation = sceneId) },
                    onBranchReply = { model.branch(it, afterReply = true, conversation = sceneId) },
                    onReplyDetails = details?.reply,
                    displayAssets = remember(model, assetDownloader, state.preset, room, sceneId) {
                        DisplayAssets(model, assetDownloader, state.preset, room, sceneId)
                    },
                    openUi =
                        remember(model, room) {
                            OpenUiInteractions(
                                reply = { id, text, data -> navigation.currentBackStackEntry == entry &&
                                    model.respondToOpenUi(room, id, text, data) },
                                restore = { id -> model.openUiDraft(room, id) },
                                save = { id, value ->
                                    model.saveOpenUiDraft(room, id, value)
                                },
                            )
                        }.takeUnless { !canParticipate || privateChat },
                    composerStatus = {
                        if (!observing && environmentQuestion == null)
                            activityRoster()
                    },
                    showComposer = canParticipate,
                    environmentQuestion = environmentQuestion,
                    composerReplacement = {
                        Column {
                            activityRoster()
                            if (presence != null) Button(
                                onClick = { setPresence(true) },
                                enabled = !presenceUpdating,
                                modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)
                                    .testTag("ensemble-join-chat"),
                            ) { Text(stringResource(R.string.ensemble_join_chat)) }
                        }
                    },
                )
            }
        }
    }
    if (presenceNote && presence != null && activePage) {
        EnsemblePresenceNote(presence, close = { presenceNote = false }) { join, note ->
            model.roomActions.setPresence(room, sceneId, join, note)
        }
    }
}
