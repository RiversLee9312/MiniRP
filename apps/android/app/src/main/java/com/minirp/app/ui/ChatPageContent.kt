package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import androidx.compose.runtime.saveable.SaveableStateHolder

@Composable
internal fun ChatPageContent(
    state: ChatState,
    model: ChatViewModel,
    screens: SaveableStateHolder,
    background: PresetBackground?,
    assetDownloader: AssetDownloader,
    avatarImages: CharacterAvatars,
    environmentQuestion: RoomQuestionPrompt?,
    homeHint: (() -> Unit)?,
    modelPicker: AgentRole?,
    pickModel: (AgentRole) -> Unit,
    openScene: (String) -> Unit,
    openDebug: ((String) -> Unit)?,
    onActivityHeight: (Int) -> Unit,
    onReplyDetails: ((TraceBlock) -> Unit)?,
) {
    if (state.ensembleChats != null) {
        Box(Modifier.fillMaxSize()) {
            EnsembleRoom(
                state.chatId,
                state.ensembleChats.orEmpty(),
                state.participants,
                state.ensembleActivity,
                background = background,
                blurBackground = state.appearance.blurBackground,
                openChat = { openScene(it) },
                openDebug = openDebug,
                groups = state.ensembleGroups,
                showActivity = environmentQuestion == null,
                avatars = state.appearance.characterAvatars,
                avatarImages = avatarImages,
                chatAvatar = { ChatAvatar(model, state.preset, state.chatId, it.id, it.avatar, it.name, 40.dp) },
                onActivityHeight = onActivityHeight,
            )
            AgentConversation(state.copy(copilot = CopilotState()), AgentRole.Chat, Modifier.fillMaxSize(),
                model::cancel, { false }, {}, showComposer = false, showTranscript = false,
                environmentQuestion = environmentQuestion)
        }
    } else if (state.chatId.isBlank() && state.presetSetupPending) {
        HomeGreeting(
            state.presetName,
            Modifier.fillMaxSize().windowInsetsPadding(
                appSafeInsets.only(WindowInsetsSides.Bottom),
            ),
            { model.openPresetEditor() },
            enabled = state.ready && !state.busy && !state.preparing,
        )
    } else if (
        state.chatId.isBlank() &&
            (state.chatMode == "ensemble" || state.chatGreeting || state.copilotPreset)
    ) {
        val ensemble = state.chatMode == "ensemble"
        PresetBackdropLayout(background, Modifier.fillMaxSize(), home = true) { contrast ->
            Column(
                Modifier.fillMaxSize()
                    .windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Bottom))
                    .padding(
                        horizontal = if (contrast == null) 24.dp else 0.dp,
                        vertical = 24.dp,
                    ),
                verticalArrangement =
                    Arrangement.spacedBy(16.dp, Alignment.CenterVertically),
                horizontalAlignment = Alignment.CenterHorizontally,
            ) {
                HomeGreeting(
                    state.presetName,
                    Modifier.fillMaxWidth(),
                    { model.openPresetEditor() },
                    enabled = state.ready && !state.busy && !state.preparing,
                    contrast = contrast,
                    onHintSeen = homeHint,
                )
                Button(
                    onClick = {
                        if (ensemble) model.createEnsembleRoom()
                        else model.createChat()
                    },
                    enabled = state.ready && !state.busy && !state.preparing,
                ) {
                    Text(
                        stringResource(
                            if (ensemble) R.string.new_room
                            else R.string.new_chat
                        )
                    )
                }
            }
        }
    } else
        screens.SaveableStateProvider("chat:${state.conversationViewKey}") {
            AgentConversation(
                state,
                AgentRole.Chat,
                Modifier.fillMaxSize(),
                model::cancel,
                { draft ->
                    if (state.copilot.enabled) model.roomActions.sendCopilot(state.chatId, state.copilot.question?.id.orEmpty(), draft)
                    else model.send(draft, AgentRole.Chat)
                },
                pickModel,
                loadOlder = model::loadOlderTranscript,
                modelPicker = modelPicker,
                onBranch = { model.branch(it) },
                onSwitchBranch = { id, target -> model.branch(id, target = target) },
                onReplay = { model.branch(it, replay = true) },
                onBranchReply = { model.branch(it, afterReply = true) },
                onReplyDetails = onReplyDetails,
                loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                onOpenPreset = { model.openPresetEditor() },
                onPresetHintSeen = homeHint,
                onCreatePreset = { model.openPresetEditor(create = true) },
                background = background,
                onCopilotAnswer = { question, optionId, draft ->
                    model.roomActions.sendCopilot(state.chatId, question.id, draft, optionId)
                },
                onRetryNetwork = model.roomActions::retryNetwork,
                onRetryRun = { model.retryRun(AgentRole.Chat) },
                onRetryReadiness = model.roomActions::retryReadiness,
                displayAssets = remember(model, assetDownloader, state.preset, state.chatId) {
                    DisplayAssets(model, assetDownloader, state.preset, state.chatId)
                },
                openUi =
                    remember(model, state.chatId) {
                        val chatId = state.chatId
                        OpenUiInteractions(
                            reply = { id, text, data ->
                                model.respondToOpenUi(
                                    chatId,
                                    id,
                                    text,
                                    data,
                                )
                            },
                            restore = { id ->
                                model.openUiDraft(chatId, id)
                            },
                            save = { id, value ->
                                model.saveOpenUiDraft(chatId, id, value)
                            },
                        )
                    }.takeUnless { state.copilot.enabled },
            )
        }
}
