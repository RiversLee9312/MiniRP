package com.minirp.app.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.res.stringResource
import com.minirp.app.R

@Composable
internal fun WorkspaceConversationOverlays(
    state: ChatState,
    model: ChatViewModel,
    archives: ArchivePicker,
    assetDownloader: AssetDownloader,
    roomShare: Boolean,
    copilotLog: Boolean?,
    editTitle: Boolean,
    showSubagents: Boolean,
    dismissShare: () -> Unit,
    dismissLog: () -> Unit,
    dismissTitle: () -> Unit,
    dismissSubagents: () -> Unit,
) {
    if (roomShare && state.ensembleChats != null && state.chatId.isNotBlank()) {
        val name = state.chatName.ifBlank { stringResource(R.string.new_room) }
        RoomShareDialog(onDismiss = { dismissShare() },
            onExportSave = { archives.export(ArchiveType.Room, name, state.preset, state.chatId) },
            onExportTranscript = { archives.exportTranscript(name, TranscriptTarget(state.preset, AgentRole.Chat, state.chatId)) })
    }
    copilotLog?.let { trace ->
        if (state.copilot.enabled && (!trace || state.professionalMode)) {
            CopilotHistorySheet(
                trace = trace,
                onDismiss = { dismissLog() },
                load = { before -> model.roomActions.copilotHistory(state.chatId, trace, before) },
                displayAssets = DisplayAssets(model, assetDownloader, state.preset, state.chatId),
                loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                onBranch = { block: String, conversation: String, afterReply: Boolean ->
                    dismissLog()
                    model.branch(block, afterReply = afterReply, conversation = conversation)
                }.takeIf { state.ensembleChats != null },
            )
        }
    }
    if (editTitle) {
        TitleDialog(
            state,
            onDismiss = { dismissTitle() },
            onSave = {
                model.rename(it)
                dismissTitle()
            },
            onGenerate = {
                model.generateTitle()
                dismissTitle()
            },
        )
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
        )
    }
}
