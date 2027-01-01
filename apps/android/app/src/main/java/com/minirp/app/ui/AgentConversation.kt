package com.minirp.app.ui

import android.widget.Toast
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.layout.layout
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.constrainHeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.offset
import com.minirp.app.R
import kotlinx.coroutines.flow.first
import java.util.UUID

@Composable
internal fun AgentConversation(
    state: ChatState,
    agent: AgentRole,
    modifier: Modifier = Modifier,
    onCancel: () -> Unit,
    onSend: suspend (ComposerSubmission) -> Boolean,
    onModels: (AgentRole) -> Unit,
    onBranch: ((String) -> Unit)? = null,
    loadThumbnail: (suspend (AttachmentThumbnail) -> ByteArray)? = null,
    openUi: OpenUiInteractions? = null,
    onOpenPreset: (() -> Unit)? = null,
    onBranchReply: ((String) -> Unit)? = null,
    onSwitchBranch: SwitchBranch? = null,
    onReplay: ((String) -> Unit)? = null,
    onCreatePreset: (() -> Unit)? = null,
    displayAssets: DisplayAssets? = null,
    onPresetHintSeen: (() -> Unit)? = null,
    onRetryPresetInterview: (() -> Unit)? = null,
    onRetryRun: (() -> Unit)? = null,
    composerStatus: @Composable (() -> Unit)? = null,
    systemMessageMode: Boolean? = null,
    showComposer: Boolean = true,
    composerReplacement: @Composable (() -> Unit)? = null,
    onCopilotAnswer: (suspend (CopilotQuestion, String, ComposerSubmission) -> Boolean)? = null,
    sceneKey: String? = null,
    editorDraft: AgentEditorDraft? = null,
    modelPicker: AgentRole? = null,
    showTranscript: Boolean = true,
    environmentQuestion: RoomQuestionPrompt? = null,
    onRetryNetwork: (() -> Unit)? = null,
    onRetryReadiness: (() -> Unit)? = null,
    allowAttachments: Boolean = true,
    allowSteering: Boolean = true,
    onReplyDetails: ((TraceBlock) -> Unit)? = null,
    loadOlder: (suspend (AgentRole, String) -> Unit)? = null,
) {
    val home = state.chatId.isBlank() && agent == AgentRole.Chat
    val presetTranscript = if (agent == AgentRole.Preset) rememberSaveableStateHolder() else null
    if (home && state.preset.isBlank()) {
        if (state.ready) {
            HomeGreeting(
                "",
                modifier.windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Bottom)),
                onCreatePreset,
                enabled = !state.busy && !state.preparing,
            )
        } else {
            Spacer(modifier)
        }
        return
    }
    val blocks =
        remember(state.blocks, agent, showTranscript) {
            if (!showTranscript) emptyList() else state.blocks.filter {
                it.role == agent && it.subagentRole == null
            }
        }
    val copilot = agent == AgentRole.Chat && state.copilot.enabled
    val roomPaused = agent == AgentRole.Chat && state.roomPaused
    val question = environmentQuestion?.question ?: state.copilot.question.takeIf { copilot }
    val questionPanel = environmentQuestion?.let { CopilotState(question = it.question) } ?: state.copilot
    val draft = if (copilot) null else if (agent == AgentRole.Preset) state.presetBranchDraft else state.branchDraft?.takeIf {
        it.agent == agent && (it.conversation.isBlank() || it.conversation == state.ensembleChatId)
    }
    val draftText = editorDraft?.text ?: rememberSaveable { mutableStateOf(draft?.text.orEmpty()) }
    // A question changes where Copilot sends the draft, never which editor owns it.
    // Outside Copilot, a room question still needs its own draft over the regular chat.
    val separateAnswer = question?.takeUnless { copilot }
    val textState = separateAnswer?.let { rememberSaveable(it.id) { mutableStateOf("") } } ?: draftText
    val draftFiles = editorDraft?.files ?: rememberDraftFiles(draft)
    val draftQuotes = editorDraft?.quotes ?: rememberDraftQuotes(draft)
    val pendingType = editorDraft?.pendingType ?: rememberSaveable { mutableStateOf("") }
    val attachedType = editorDraft?.attachedType ?: rememberSaveable { mutableStateOf("") }
    val filesState = separateAnswer?.let { key(it.id) { rememberDraftFiles(null) } } ?: draftFiles
    val quotesState = separateAnswer?.let { key(it.id) { rememberDraftQuotes(null) } } ?: draftQuotes
    val pendingTypeState = separateAnswer?.let { rememberSaveable(it.id) { mutableStateOf("") } } ?: pendingType
    val attachedTypeState = separateAnswer?.let { rememberSaveable(it.id) { mutableStateOf("") } } ?: attachedType
    // A choice must not send attachments that were part of an unfinished message.
    val priorFiles = if (copilot && question != null) rememberSaveable(question.id) { ArrayList(filesState.value) } else emptyList()
    val priorQuotes = if (copilot && question != null) rememberSaveable(question.id) {
        quotesState.value.mapTo(arrayListOf()) { it.id }
    } else emptyList()
    val pluginTypes = remember(state.installedPlugins, state.preset) {
        state.installedPlugins.filter { it.availableIn(state.preset) }.flatMap { it.attachments }
    }
    val context = LocalContext.current
    val addQuote: (String) -> Unit = { selection ->
        if (selection.length > maxQuoteLength || filesState.value.size + quotesState.value.size >= maxMessageAttachments) {
            val message = if (selection.length > maxQuoteLength) R.string.attachment_quote_too_long else R.string.core_error_attachment_limit
            Toast.makeText(context, message, Toast.LENGTH_SHORT).show()
        } else {
            quotesState.value = quotesState.value + QuoteAttachment(UUID.randomUUID().toString(), selection)
        }
    }
    val sending = state.submitting == agent
    val transcriptStatus = when {
        state.roomNetwork != RoomNetwork.Connected && onRetryNetwork != null -> null
        sending -> R.string.sending
        state.isGenerating(agent) && blocks.lastOrNull()?.user != false &&
            blocks.none { it.running || it.streaming } -> R.string.running
        else -> null
    }
    var composerHeight by remember { mutableIntStateOf(0) }
    var composerBarHeight by remember { mutableIntStateOf(0) }
    val composerInset = with(LocalDensity.current) { composerHeight.toDp() }
    val composerBar = with(LocalDensity.current) { composerBarHeight.toDp() }
    val reportedFooter = LocalConversationFooter.current
    DisposableEffect(reportedFooter) {
        onDispose { reportedFooter?.intValue = 0 }
    }
    val contrast = if (home) LocalHomeWallpaperContrast.current else null
    Box(modifier.fillMaxSize()) {
        if (home) {
            HomeGreeting(
                state.presetName,
                Modifier.fillMaxSize().padding(bottom = composerInset),
                onOpenPreset,
                enabled = state.ready && !state.busy && !state.preparing,
                contrast = contrast,
                onHintSeen = onPresetHintSeen,
            )
        } else if (showTranscript) {
            val transcript: @Composable (List<TraceBlock>, String?) -> Unit = { sceneBlocks, scene ->
                TraceLog(
                    sceneBlocks,
                    state.expandThoughts,
                    Modifier.fillMaxSize().branchEntrance(if (agent == AgentRole.Preset) state.preset else state.chatId),
                    branchWorkspace = if (agent == AgentRole.Preset) state.preset else state.chatId,
                    onBranch = onBranch.takeUnless { state.ensembleChats == null && (state.busy || state.preparing) },
                    onSwitchBranch = onSwitchBranch.takeUnless { state.preparing || (state.ensembleChats == null && state.busy) || (scene != null && scene != sceneKey) },
                    onReplay = onReplay.takeUnless { state.roomPaused || state.busy || state.preparing },
                    onBranchReply = onBranchReply.takeUnless { state.ensembleChats == null && (state.busy || state.preparing) },
                    // Copilot can move the camera while an earlier scene is still visible.
                    onReplyDetails = if (scene == null) onReplyDetails else onReplyDetails?.let { show ->
                        { block -> show(block.copy(branchConversation = scene)) }
                    },
                    // A new Copilot chat opens before its first post. Keep the same
                    // scroll state when the empty transcript gains its first row.
                     historyKey = when {
                         agent == AgentRole.Preset -> state.preset
                         agent == AgentRole.Chat && state.ensembleChats == null -> state.chatId
                        agent == AgentRole.World && state.ensembleChats == null -> "env:" + state.chatId
                        else -> sceneBlocks.firstOrNull()?.id
                    },
                    olderCursor = state.olderTranscripts[agent].takeIf { loadOlder != null && scene == null },
                    loadOlder = { cursor -> loadOlder?.invoke(agent, cursor) },
                    status = transcriptStatus,
                    replyError = state.replyError?.takeIf { it.agent == agent }?.message,
                    replyErrorDetails = state.replyError?.takeIf { it.agent == agent }?.details,
                    onRetry = onRetryRun.takeIf { agent in state.recoverableRuns && !state.isGenerating(agent) && !state.busy }
                        ?: onRetryPresetInterview.takeIf {
                            agent == AgentRole.Preset && state.presetSetupPending && !state.presetUpgradeRequired &&
                                !state.presetWorking &&
                                (state.replyError?.presetInterview == true || state.blocks.isNotEmpty() && state.blocks.none { it.replyEnd != null })
                        },
                    loadThumbnail = loadThumbnail,
                    openUi = openUi.takeUnless { roomPaused },
                    displayAssets = displayAssets,
                    onQuote = addQuote.takeIf { showComposer && allowAttachments && !roomPaused },
                    bottomOverlay = composerInset,
                    bottomBarHeight = composerBar,
                    connection = state.roomNetwork.takeIf { onRetryNetwork != null && agent != AgentRole.World }
                        ?: RoomNetwork.Connected,
                    openUiScope = listOf(state.preset, if (agent == AgentRole.Preset) "" else state.chatId, agent.id),
                    onRetryNetwork = onRetryNetwork,
                )
            }
            if (presetTranscript != null) {
                presetTranscript.SaveableStateProvider("transcript") { transcript(blocks, null) }
            } else if (sceneKey == null) transcript(blocks, null)
            else AnimatedContent(
                targetState = sceneKey to blocks,
                modifier = Modifier.fillMaxSize(),
                contentKey = { it.first },
                transitionSpec = { fadeIn() togetherWith fadeOut() },
                label = "Copilot scene",
            ) { (scene, sceneBlocks) ->
                if (scene.isBlank()) {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        Text(stringResource(R.string.copilot_selecting_chat), modifier = Modifier.semantics {
                            liveRegion = LiveRegionMode.Polite
                        })
                    }
                } else transcript(sceneBlocks, scene)
            }
        }
        Box(
            Modifier.align(Alignment.BottomCenter).fillMaxWidth()
                .onSizeChanged {
                    composerHeight = it.height
                    reportedFooter?.intValue = it.height
                }
                .windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Bottom))
                .onSizeChanged { composerBarHeight = it.height }
        ) {
            AnimatedContent(
                targetState = showComposer || environmentQuestion != null,
                contentAlignment = Alignment.BottomCenter,
                transitionSpec = { (fadeIn() togetherWith fadeOut()).using(SizeTransform(clip = true)) },
                label = "Chat footer",
            ) { compose ->
                if (!compose) composerReplacement?.invoke()
                else ComposerFooter(status = {
                    if (agent == AgentRole.World && state.roomNetwork != RoomNetwork.Connected && onRetryNetwork != null) {
                        NetworkRecoveryCard(state.roomNetwork, onRetryNetwork, state.ensembleChats != null)
                    }
                    if (!roomPaused) {
                        if (state.readinessStalled && onRetryReadiness != null) {
                            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.Center) {
                                TextButton(onClick = onRetryReadiness, modifier = Modifier.testTag("retry-copilot-readiness")) {
                                    Text(stringResource(R.string.copilot_retry_readiness))
                                }
                            }
                        }
                        if (home && sending)
                            ConversationStatus(R.string.sending, Modifier.padding(horizontal = 16.dp))
                        composerStatus?.invoke()
                    }
                }) {
                    ComposerCard {
                        Composer(
                            state.busy && !copilot && environmentQuestion == null,
                            state.submitting != null,
                            onCancel,
                            { draft -> environmentQuestion?.answer?.invoke(draft, null) ?: onSend(draft) },
                            allowAttachments = allowAttachments,
                            steering = allowSteering && !copilot && environmentQuestion == null && state.isGenerating(agent),
                            pluginTypes = pluginTypes,
                            draft = draft.takeIf { question == null },
                            textState = textState,
                            systemMessageMode = if (copilot || environmentQuestion != null) false else systemMessageMode,
                            filesState = filesState,
                            quotesState = quotesState,
                            inCard = true,
                            placeholder = if (question != null) R.string.copilot_answer_hint else R.string.copilot_message_hint.takeIf { copilot },
                            modelActions = if (copilot || environmentQuestion != null || state.professionalMode) { actionsModifier ->
                                if (copilot || environmentQuestion != null) CopilotActivity(questionPanel, actionsModifier)
                                else AgentModelPickers(state, agent, onModels, actionsModifier, modelPicker)
                            } else null,
                            pendingTypeState = pendingTypeState,
                            attachedTypeState = attachedTypeState,
                            locked = roomPaused || state.presetEditor == PresetEditorPhase.Opening,
                            contentReplacement = if (roomPaused) {
                                {
                                    CopilotActivity(questionPanel,
                                        Modifier.heightIn(min = 64.dp).padding(horizontal = 16.dp, vertical = 8.dp),
                                        paused = true,
                                    )
                                }
                            } else null,
                            cardHeader = if (environmentQuestion != null || copilot && onCopilotAnswer != null) { headerModifier ->
                                CopilotChoices(questionPanel, { question, optionId ->
                                    val files = filesState.value.filterNot { it in priorFiles }
                                    val quotes = quotesState.value.filterNot { it.id in priorQuotes }
                                    val type = pluginTypes.firstOrNull { it.key == attachedTypeState.value }
                                    val draft = ComposerSubmission("", files, false, type, quotes)
                                    val accepted = environmentQuestion?.answer?.invoke(draft, optionId)
                                        ?: checkNotNull(onCopilotAnswer)(question, optionId, draft)
                                    if (accepted) {
                                        filesState.value = ArrayList(filesState.value - files.toSet())
                                        quotesState.value = quotesState.value - quotes.toSet()
                                        if (filesState.value.isEmpty()) attachedTypeState.value = ""
                                    }
                                    accepted
                                }, headerModifier, speaker = environmentQuestion?.speaker.orEmpty())
                            } else null,
                            centerActions = copilot || environmentQuestion != null,
                        )
                    }
                }
            }
        }
    }
}

@Composable
private fun AgentModelPickers(
    state: ChatState,
    agent: AgentRole,
    onModels: (AgentRole) -> Unit,
    modifier: Modifier,
    modelPicker: AgentRole?,
) {
    val scheme = MaterialTheme.colorScheme
    val scroll = rememberScrollState()
    Row(
        modifier.testTag("agent-models")
            .fadingScrollEdges(scroll, Orientation.Horizontal)
            .horizontalScroll(scroll),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        val roles = if (agent == AgentRole.Preset) listOf(agent, AgentRole.Plugin) else listOf(agent)
        roles.forEach { role ->
            val label = stringResource(if (state.modelAssignmentMode == AgentModelMode.Tiers) role.modelTier.label else role.modelLabel)
            val name = state.assigned(role)?.choice?.name ?: stringResource(R.string.select_model)
            AssistChip(
                onClick = { onModels(role) },
                enabled = !state.preparing,
                border = AssistChipDefaults.assistChipBorder(
                    enabled = !state.preparing,
                    borderColor = scheme.outline,
                ),
                label = {
                    Column(Modifier.padding(vertical = 4.dp)) {
                        Text(label, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Text(
                            name,
                            style = MaterialTheme.typography.labelSmall,
                            color = scheme.onSurfaceVariant,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                },
                trailingIcon = { DisclosureChevron(modelPicker == role, size = 16, closedDirection = ChevronDirection.Up) },
                modifier = Modifier.widthIn(max = 164.dp).testTag("agent-model:${role.id}"),
            )
        }
    }
}

@Composable
private fun ComposerFooter(status: @Composable () -> Unit, card: @Composable () -> Unit) {
    Layout(content = {
        Column { status() }
        card()
    }) { (status, card), constraints ->
        val available = constraints.copy(minHeight = 0)
        val body = card.measure(available)
        val controls = status.measure(available.offset(vertical = -body.height))
        val height = constraints.constrainHeight(controls.height + body.height)
        layout(body.width, height) {
            controls.placeRelative(0, height - body.height - controls.height)
            body.placeRelative(0, height - body.height)
        }
    }
}

@Composable
private fun ComposerCard(
    content: @Composable () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    Surface(
        modifier = Modifier.fillMaxWidth()
            .padding(horizontal = 16.dp)
            .layout { measurable, constraints ->
                val top = ComposerControlGap.roundToPx()
                val bottom = 16.dp.roundToPx()
                // A docked keyboard can leave just enough room for the landscape input row.
                val marginBudget = if (constraints.maxWidth >= InlineComposerMinWidth.roundToPx())
                    (constraints.maxHeight - ComposerFieldMinHeight.roundToPx()).coerceAtLeast(0)
                else top + bottom
                val bottomMargin = minOf(bottom, marginBudget)
                val topMargin = minOf(top, marginBudget - bottomMargin)
                val card = measurable.measure(constraints.offset(vertical = -topMargin - bottomMargin))
                layout(card.width, card.height + topMargin + bottomMargin) {
                    card.placeRelative(0, topMargin)
                }
            }
            .testTag("composer-card"),
        shape = RoundedCornerShape(32.dp),
        color = scheme.surfaceContainerLow,
        contentColor = scheme.onSurface,
        content = content,
    )
}
