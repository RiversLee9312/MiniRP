package com.minirp.app.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.res.stringResource

@Composable
internal fun WorkspaceConversationOverlays(
    state: ChatState,
    model: ChatViewModel,
    archives: ArchivePicker,
    assetDownloader: AssetDownloader,
    roomShare: Boolean,
    copilotLog: Boolean?,
    showSubagents: Boolean,
    dismissShare: () -> Unit,
    dismissLog: () -> Unit,
    dismissSubagents: () -> Unit,
) {
    if (roomShare && state.chatId.isNotBlank()) {
        val name = displayConversationTitle(state.chatName, state.untitledBranch, state.roomTitleFallback)
        RoomShareDialog(onDismiss = { dismissShare() },
            onExportSave = { archives.export(ArchiveType.Room, name, state.preset, state.chatId) },
            onExportTranscript = { archives.exportTranscript(name, TranscriptTarget(state.preset, AgentRole.Chat, state.chatId)) })
    }
    copilotLog?.let { trace ->
        if (state.copilot.enabled && (!trace || state.professionalMode)) {
            CopilotHistorySheet(
                trace = trace,
                professionalMode = state.professionalMode,
                onDismiss = { dismissLog() },
                load = { before -> model.roomActions.copilotHistory(state.chatId, trace, before) },
                loadDetails = { block, scene ->
                    // Both views interleave scene messages with Copilot's own activity.
                    when {
                        scene.isNotEmpty() -> {
                            val active = state.ensembleChats.orEmpty().any { it.id == scene }
                            model.conversationDetails(if (active) "ensemble" else "archive", block, scene)
                        }
                        block.isEmpty() || trace -> model.conversationDetails("copilot", block)
                        else -> model.conversationDetails("chat", block)
                    }
                },
                displayAssets = DisplayAssets(model, assetDownloader, state.preset, state.chatId),
                loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                onSwitchBranch = { block: String, scene: String, target: String ->
                    dismissLog()
                    model.branch(block, conversation = scene, target = target)
                }.takeIf { state.ensembleChats != null },
                onReplay = { block: String, scene: String ->
                    dismissLog()
                    model.branch(block, conversation = scene, replay = true)
                }.takeIf { state.ensembleChats != null && !state.roomPaused },
                onBranch = { block: String, conversation: String, afterReply: Boolean ->
                    dismissLog()
                    model.branch(block, afterReply = afterReply, conversation = conversation)
                }.takeIf { state.ensembleChats != null },
            )
        }
    }
    state.roomLoading?.let { RoomLoadingScreen(it, model::cancel) }
    if (showSubagents) {
        val scene = state.ensembleChatId.takeUnless { state.ensembleChats == null }.orEmpty()
        val assets = remember(model, assetDownloader, state.preset, state.chatId, scene) {
            DisplayAssets(model, assetDownloader, state.preset, state.chatId, scene)
        }
        AgentPanel(
            AgentRole.Chat, if (scene.isBlank()) state.blocks else state.ensembleBlocks,
            assets, onClose = { dismissSubagents() },
            workerDetails = model.workerDetails(state.professionalMode),
        )
    }
}
