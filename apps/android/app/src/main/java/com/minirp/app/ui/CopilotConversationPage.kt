package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavController
import androidx.navigation.toRoute
import com.minirp.app.R
import androidx.compose.runtime.saveable.SaveableStateHolder

@Composable
internal fun CopilotConversationPage(
    state: ChatState,
    model: ChatViewModel,
    navigation: NavController,
    entry: NavBackStackEntry,
    selected: Boolean,
    settled: Boolean,
    background: PresetBackground?,
    screens: SaveableStateHolder,
    assetDownloader: AssetDownloader,
    avatarImages: CharacterAvatars,
    environmentQuestion: RoomQuestionPrompt?,
    modelPicker: AgentRole?,
    pickModel: (AgentRole) -> Unit,
    back: () -> Unit,
    showLog: (Boolean) -> Unit,
    shareRoom: () -> Unit,
    pauseAction: (@Composable () -> Unit)?,
    snackbars: SnackbarHostState,
    debugCharacter: ((String) -> Unit)?,
    onEntered: () -> Unit,
    markSurface: (String) -> Unit,
    clearSurface: (String) -> Unit,
) {
    DisposableEffect(entry) {
        markSurface(entry.id)
        onDispose { clearSurface(entry.id) }
    }
    val room = entry.toRoute<AppRoute.Copilot>().room
    if (selected && state.chatId == room) SideEffect { onEntered() }
    var previousCamera by remember(entry.id) { mutableStateOf<ChatState?>(null) }
    val liveCamera = state.takeIf { it.chatId == room && it.ensembleCamera }
    if (liveCamera != null) SideEffect { previousCamera = liveCamera }
    val cameraSnapshot = liveCamera ?: previousCamera.takeIf { !selected }
    if (state.chatId == room && state.copilot.enabled) {
        val scene = cameraSnapshot?.ensembleChatId.orEmpty()
        val details = rememberDetailsActions(state.professionalMode, room) { block, selectedScene ->
            if (block.isEmpty()) model.conversationDetails("copilot")
            else model.conversationDetails("ensemble", block, selectedScene)
        }
        val sceneTitle = state.copilot.sceneName.ifBlank { stringResource(R.string.copilot) }
        val activity = remember(state.ensembleActivity, state.participants) {
            orderedThinkingMembers(state.ensembleActivity, state.participants)
        }
        PageScaffold(
            drawBehindNavigation = true,
            toolbarOnBackground = background != null,
            topBar = {
                EnsembleMemberToolbar(sceneTitle, back,
                    details = details,
                    subtitle = stringResource(R.string.copilot).takeIf { state.copilot.sceneName.isNotBlank() },
                    onBackground = background != null, minimize = true,
                    onCopilotHistory = { showLog(false) },
                    onCopilotTrace = { showLog(true) }.takeIf { state.professionalMode },
                    onShareRoom = shareRoom, shareEnabled = !state.archiveBusy && !state.preparing,
                    pauseAction = pauseAction)
            },
            snackbarHost = { SnackbarHost(snackbars) },
        ) {
            AgentSessionOpening(cameraSnapshot != null, background, state.appearance.blurBackground) {
            screens.SaveableStateProvider("copilot:$room") {
                AgentConversation(
                    state.copy(blocks = cameraSnapshot?.ensembleBlocks.orEmpty()),
                    AgentRole.Chat,
                    Modifier.fillMaxSize(),
                    model::cancel,
                    { draft -> navigation.currentBackStackEntry == entry &&
                        model.roomActions.sendCopilot(room, state.copilot.question?.id.orEmpty(), draft) },
                    pickModel,
                    modelPicker = modelPicker,
                    onBranch = { id: String -> model.branch(id, conversation = scene) }.takeIf { scene.isNotBlank() },
                    onSwitchBranch = { id, target -> model.branch(id, target = target, conversation = scene) },
                    onReplay = { id: String -> model.branch(id, replay = true, conversation = scene) }.takeIf { scene.isNotBlank() },
                    onBranchReply = { id: String -> model.branch(id, afterReply = true, conversation = scene) }.takeIf { scene.isNotBlank() },
                    loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                    displayAssets = remember(model, assetDownloader, state.preset, room, scene) {
                        DisplayAssets(model, assetDownloader, state.preset, room, scene)
                    },
                    sceneKey = scene,
                    onReplyDetails = details?.reply,
                    showTranscript = settled,
                    environmentQuestion = environmentQuestion,
                    onRetryReadiness = model.roomActions::retryReadiness,
                    composerStatus = {
                        if (environmentQuestion == null && state.copilot.question == null)
                            EnsembleActivityRoster(activity, state.participants, state.ensembleChats.orEmpty(),
                                state.ensembleActivity, state.appearance.characterAvatars, avatarImages,
                                Modifier.padding(horizontal = 16.dp), activePage = selected,
                                debug = debugCharacter)
                    },
                    onCopilotAnswer = { question, optionId, draft ->
                        navigation.currentBackStackEntry == entry && model.roomActions.sendCopilot(room, question.id, draft, optionId)
                    },
                )
            }
            }
        }
    }
}
