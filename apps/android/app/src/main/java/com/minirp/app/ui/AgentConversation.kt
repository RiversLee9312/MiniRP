package com.minirp.app.ui

import android.content.ClipData
import android.widget.Toast
import androidx.annotation.StringRes
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.AnimationVector1D
import androidx.compose.animation.core.tween
import androidx.compose.ui.layout.layout
import kotlin.math.roundToInt
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.scrollable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.interaction.DragInteraction
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.DisableSelection
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.mapSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.zIndex
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.findRootCoordinates
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.platform.UriHandler
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import com.mikepenz.markdown.compose.MarkdownElement
import com.mikepenz.markdown.m3.Markdown
import com.mikepenz.markdown.model.MarkdownAnimations
import com.mikepenz.markdown.model.State
import com.mikepenz.markdown.model.rememberMarkdownState
import com.mikepenz.markdown.model.rememberStreamingMarkdownState
import com.minirp.app.R
import com.minirp.app.data.AttachmentFile
import com.minirp.app.data.AttachmentStore
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.intellij.markdown.MarkdownTokenTypes
import org.intellij.markdown.ast.ASTNode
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
    onCreatePreset: (() -> Unit)? = null,
    background: PresetBackground? = null,
    displayAssets: DisplayAssets? = null,
    onPresetHintSeen: (() -> Unit)? = null,
    onRetryPresetInterview: (() -> Unit)? = null,
    onRetryRun: (() -> Unit)? = null,
    composerStatus: @Composable (() -> Unit)? = null,
    systemMessageMode: Boolean? = null,
    showComposer: Boolean = true,
    composerReplacement: @Composable (() -> Unit)? = null,
    onCopilotAnswer: (suspend (CopilotQuestion, Int, ComposerSubmission) -> Boolean)? = null,
    sceneKey: String? = null,
    editorDraft: AgentEditorDraft? = null,
    modelPicker: AgentRole? = null,
    showTranscript: Boolean = true,
    environmentQuestion: RoomQuestionPrompt? = null,
    onRetryNetwork: (() -> Unit)? = null,
    onRetryReadiness: (() -> Unit)? = null,
    allowAttachments: Boolean = true,
    allowSteering: Boolean = true,
) {
    val home = state.chatId.isBlank() && agent == AgentRole.Chat
    val presetTranscript = if (agent == AgentRole.Preset) rememberSaveableStateHolder() else null
    if (home && state.preset.isBlank()) {
        if (state.ready) {
            HomeGreeting(
                "",
                modifier.windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom)),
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
    val question = environmentQuestion?.question ?: state.copilot.question.takeIf { copilot }
    val questionPanel = environmentQuestion?.let { CopilotState(question = it.question) } ?: state.copilot
    val draft = if (copilot) null else if (agent == AgentRole.Preset) state.presetBranchDraft else state.branchDraft?.takeIf {
        it.agent == agent && (it.conversation.isBlank() || it.conversation == state.ensembleChatId)
    }
    val draftText = editorDraft?.text ?: rememberSaveable { mutableStateOf(draft?.text.orEmpty()) }
    val answerText = rememberSaveable(question?.id) { mutableStateOf("") }
    val draftFiles = editorDraft?.files ?: rememberDraftFiles(draft)
    val draftQuotes = editorDraft?.quotes ?: rememberDraftQuotes(draft)
    val pendingType = editorDraft?.pendingType ?: rememberSaveable { mutableStateOf("") }
    val attachedType = editorDraft?.attachedType ?: rememberSaveable { mutableStateOf("") }
    val filesState = question?.let { key(it.id) { rememberDraftFiles(null) } } ?: draftFiles
    val quotesState = question?.let { key(it.id) { rememberDraftQuotes(null) } } ?: draftQuotes
    val pendingTypeState = question?.let { rememberSaveable(it.id) { mutableStateOf("") } } ?: pendingType
    val attachedTypeState = question?.let { rememberSaveable(it.id) { mutableStateOf("") } } ?: attachedType
    val pluginTypes = remember(state.installedPlugins, state.preset) {
        state.installedPlugins.filter { it.availableIn(state.preset) }.flatMap { it.attachments }
    }
    val context = LocalContext.current
    val addQuote: (String) -> Unit = { selection ->
        if (selection.length > maxQuoteLength || filesState.value.size + quotesState.value.size >= maxMessageAttachments) {
            Toast.makeText(context, R.string.attachment_too_large, Toast.LENGTH_SHORT).show()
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
    val composerInset = with(LocalDensity.current) { composerHeight.toDp() }
    val reportedFooter = LocalConversationFooter.current
    DisposableEffect(reportedFooter) {
        onDispose { reportedFooter?.intValue = 0 }
    }
    PresetBackdropLayout(background.takeIf { agent == AgentRole.Chat }, modifier, home = home, blur = state.appearance.blurBackground) { contrast ->
        Box(Modifier.fillMaxSize()) {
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
                val transcript: @Composable (List<TraceBlock>) -> Unit = { sceneBlocks ->
                    TraceLog(
                        sceneBlocks,
                        state.expandThoughts,
                        Modifier.fillMaxSize(),
                        onBranch = onBranch.takeUnless { state.ensembleChats == null && (state.busy || state.preparing) },
                        onBranchReply = onBranchReply.takeUnless { state.ensembleChats == null && (state.busy || state.preparing) },
                        status = transcriptStatus,
                        replyError = state.replyError?.takeIf { it.agent == agent }?.message,
                        onRetry = onRetryRun.takeIf { agent in state.recoverableRuns && !state.isGenerating(agent) && !state.busy }
                            ?: onRetryPresetInterview.takeIf {
                                agent == AgentRole.Preset && state.presetSetupPending && !state.presetWorking &&
                                    state.replyError?.presetInterview == true
                            },
                        loadThumbnail = loadThumbnail,
                        openUi = openUi,
                        displayAssets = displayAssets,
                        onQuote = addQuote.takeIf { showComposer && allowAttachments },
                        bottomOverlay = composerInset,
                        connection = state.roomNetwork.takeIf { onRetryNetwork != null && agent != AgentRole.World }
                            ?: RoomNetwork.Connected,
                        openUiScope = listOf(state.preset, if (agent == AgentRole.Preset) "" else state.chatId, agent.id),
                        onRetryNetwork = onRetryNetwork,
                    )
                }
                if (presetTranscript != null) {
                    presetTranscript.SaveableStateProvider("transcript") { transcript(blocks) }
                } else if (sceneKey == null) transcript(blocks)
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
                    } else transcript(sceneBlocks)
                }
            }
            Box(
                Modifier.align(Alignment.BottomCenter).fillMaxWidth()
                    .onSizeChanged {
                        composerHeight = it.height
                        reportedFooter?.intValue = it.height
                    }
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom))
            ) {
                AnimatedContent(
                    targetState = showComposer || environmentQuestion != null,
                    contentAlignment = Alignment.BottomCenter,
                    transitionSpec = { (fadeIn() togetherWith fadeOut()).using(SizeTransform(clip = true)) },
                    label = "Chat footer",
                ) { compose ->
                    if (!compose) composerReplacement?.invoke()
                    else Column {
                        if (agent == AgentRole.World && state.roomNetwork != RoomNetwork.Connected && onRetryNetwork != null) {
                            NetworkRecoveryCard(state.roomNetwork, onRetryNetwork, state.ensembleChats != null)
                        }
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
                        ComposerCard { fieldInteraction ->
                            Composer(
                                state.busy && !copilot && environmentQuestion == null,
                                state.preparing,
                                onCancel,
                                { draft -> environmentQuestion?.answer?.invoke(draft, null) ?: onSend(draft) },
                                allowAttachments = allowAttachments,
                                steering = allowSteering && !copilot && environmentQuestion == null && state.isGenerating(agent),
                                pluginTypes = pluginTypes,
                                draft = draft.takeIf { question == null },
                                textState = if (question == null) draftText else answerText,
                                systemMessageMode = if (copilot || environmentQuestion != null) false else systemMessageMode,
                                filesState = filesState,
                                quotesState = quotesState,
                                cardInputInteraction = fieldInteraction,
                                placeholder = if (question != null) R.string.copilot_answer_hint else R.string.copilot_message_hint.takeIf { copilot },
                                modelActions = if (copilot || environmentQuestion != null || state.professionalMode) { actionsModifier ->
                                    if (copilot || environmentQuestion != null) CopilotActivity(questionPanel, actionsModifier)
                                    else AgentModelPickers(state, agent, onModels, actionsModifier, modelPicker)
                                } else null,
                                pendingTypeState = pendingTypeState,
                                attachedTypeState = attachedTypeState,
                                cardHeader = if (environmentQuestion != null || copilot && onCopilotAnswer != null) { headerModifier ->
                                    CopilotChoices(questionPanel, { question, option ->
                                        val files = filesState.value.toList()
                                        val quotes = quotesState.value.toList()
                                        val type = pluginTypes.firstOrNull { it.key == attachedTypeState.value }
                                        val draft = ComposerSubmission("", files, false, type, quotes)
                                        val accepted = environmentQuestion?.answer?.invoke(draft, option)
                                            ?: checkNotNull(onCopilotAnswer)(question, option, draft)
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
        val roles =
            when {
                agent == AgentRole.Preset -> listOf(agent, AgentRole.Plugin)
                agent == AgentRole.Chat -> listOf(agent, AgentRole.Search)
                else -> listOf(agent)
            }
        roles.forEach { role ->
            val label = stringResource(if (state.modelAssignmentMode == AgentModelMode.Tiers) role.modelTier.label else role.modelLabel)
            val name =
                state.assigned(role)?.choice?.name ?: stringResource(R.string.select_model)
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
private fun ComposerCard(
    content: @Composable (MutableInteractionSource) -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    val field = remember { MutableInteractionSource() }
    val focused by field.collectIsFocusedAsState()
    Surface(
        modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp).testTag("composer-card"),
        shape = MaterialTheme.shapes.extraLarge,
        color = scheme.surfaceContainerLow,
        border = BorderStroke(1.dp, if (focused) scheme.primary else scheme.outline),
        contentColor = scheme.onSurface,
    ) {
        content(field)
    }
}

@Composable
internal fun HomeGreeting(
    presetName: String,
    modifier: Modifier,
    onPresetAction: (() -> Unit)?,
    enabled: Boolean,
    contrast: HomeWallpaperContrast? = null,
    onHintSeen: (() -> Unit)? = null,
) {
    val hasPreset = presetName.isNotBlank()
    val recordLaunch = LocalHomePresetLaunch.current
    var titleCoordinates by remember { mutableStateOf<androidx.compose.ui.layout.LayoutCoordinates?>(null) }
    var showHint by remember(presetName) { mutableStateOf(false) }
    var dismissed by remember(presetName) { mutableStateOf(false) }
    val seen by rememberUpdatedState(onHintSeen)
    LaunchedEffect(presetName, dismissed, onHintSeen != null) {
        if (dismissed || onHintSeen == null) return@LaunchedEffect
        delay(400)
        showHint = true
        try {
            delay(6_000)
            seen?.invoke()
        } finally {
            showHint = false
        }
    }
    Box(modifier.padding(horizontal = 24.dp), contentAlignment = Alignment.Center) {
        Column(Modifier.testTag("preset-home-heading"), horizontalAlignment = Alignment.CenterHorizontally) {
            HomeWallpaperText(
                stringResource(
                    if (hasPreset) R.string.welcome_to_preset else R.string.no_presets_yet
                ),
                contrast = contrast,
                style = MaterialTheme.typography.headlineSmall.copy(textAlign = TextAlign.Center),
            )
            HomePresetHint(showHint && !dismissed) {
                HomeWallpaperText(
                    if (hasPreset) presetName else stringResource(R.string.create_preset),
                    contrast = contrast,
                    name = true,
                    modifier =
                        Modifier.semantics { heading() }
                            .then(
                                if (onPresetAction == null) Modifier
                                else
                                    Modifier.clickable(
                                            enabled = enabled,
                                            onClickLabel =
                                                if (hasPreset) stringResource(R.string.edit_preset)
                                                else null,
                                            role = Role.Button,
                                        ) {
                                            dismissed = true
                                            showHint = false
                                            val coordinates = titleCoordinates?.takeIf { it.isAttached }
                                            if (coordinates != null) {
                                                val bounds = coordinates.boundsInRoot()
                                                val root = coordinates.findRootCoordinates().size
                                                if (hasPreset && !bounds.isEmpty && root.width > 0 && root.height > 0 &&
                                                    recordLaunch(AppRoute.HomePreset(bounds.center.x / root.width, bounds.center.y / root.height,
                                                        bounds.width / root.width, bounds.height / root.height))
                                                ) return@clickable
                                            }
                                            onHintSeen?.invoke()
                                            onPresetAction()
                                        }
                                        .heightIn(min = 48.dp)
                                        .wrapContentHeight(Alignment.CenterVertically)
                                        .onGloballyPositioned { titleCoordinates = it }
                            ),
                    style = MaterialTheme.typography.headlineMedium.copy(
                        textAlign = TextAlign.Center, textDecoration = TextDecoration.Underline,
                    ),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

@Composable
private fun HomePresetHint(visible: Boolean, anchor: @Composable () -> Unit) {
    // Keep the title's hit bounds fixed while drawing the hint below it in this window.
    Layout(content = {
        anchor()
        if (visible) {
            Surface(color = MaterialTheme.colorScheme.inverseSurface, shape = MaterialTheme.shapes.extraSmall) {
                Text(stringResource(R.string.preset_home_hint), Modifier.padding(horizontal = 12.dp, vertical = 6.dp),
                    color = MaterialTheme.colorScheme.inverseOnSurface, style = MaterialTheme.typography.bodySmall)
            }
        }
    }) { children, constraints ->
        val title = children.first().measure(constraints)
        val hint = children.getOrNull(1)?.measure(constraints.copy(minWidth = 0, minHeight = 0))
        layout(title.width, title.height) {
            title.placeRelative(0, 0)
            hint?.placeRelative((title.width - hint.width) / 2, title.height + 4.dp.roundToPx())
        }
    }
}

private sealed interface TimelineItem {
    val id: String
    val type: String

    data class Timestamp(val block: TraceBlock) : TimelineItem {
        override val id get() = "time:${block.id}"
        override val type get() = "timestamp"
    }

    data class Marker(val block: TraceBlock, val label: String) : TimelineItem {
        override val id get() = "marker:${block.id}"
        override val type get() = "marker"
    }

    data class CopilotStatus(val update: CopilotUpdate) : TimelineItem {
        override val id get() = "copilot-status:${update.id}"
        override val type get() = "copilot-status"
    }

    data class Narration(val block: TraceBlock) : TimelineItem {
        override val id get() = "narration:${block.id}"
        override val type get() = "narration"
    }

    data class Message(val block: TraceBlock) : TimelineItem {
        override val id: String
            get() = if (block.user) "message:${block.id}" else "message:${block.id}:0"

        override val type: String
            get() = if (block.user) "user" else "assistant"
    }

    data class ActivityHeader(val header: TraceHeader) : TimelineItem {
        override val id: String
            get() = header.id

        override val type: String
            get() = "activity-header"
    }

    data class ActivityStep(
        val step: TraceBlock,
        val group: TraceHeader,
    ) : TimelineItem {
        override val id: String
            get() = "activity-step:${step.id}"

        override val type: String
            get() = "activity-step"
    }

    data class InteractiveReply(val block: TraceBlock) : TimelineItem {
        override val id: String
            get() = "open-ui:${block.id}"

        override val type: String
            get() = "open-ui"
    }

    data class Speaker(val block: TraceBlock) : TimelineItem {
        override val id: String
            get() = "speaker:${block.id}"

        override val type: String
            get() = "speaker"
    }

    data class ReplyActions(val block: TraceBlock, val text: String) : TimelineItem {
        override val id: String
            get() = "actions:${block.id}"

        override val type: String
            get() = "actions"
    }

    data class Paragraph(
        val block: TraceBlock,
        val document: State.Success,
        val node: ASTNode,
        val first: Boolean,
        val last: Boolean,
    ) : TimelineItem {
        override val id: String
            get() = "message:${block.id}:${if (first) 0 else node.startOffset}"

        override val type: String
            get() = "markdown:${node.type}"
    }
}

private fun timeline(
    blocks: List<TraceBlock>,
    streamed: Map<String, MarkdownParts>,
    defaultExpanded: Boolean,
    expansion: Map<String, Boolean>,
    expandActivity: Boolean,
    closingRows: Set<Any> = emptySet(),
): List<TimelineItem> = buildList {
    val activity = mutableListOf<TraceBlock>()
    var previousStamp: TraceBlock? = null
    val zone = java.time.ZoneId.systemDefault()
    val replyTimes = blocks.filter { it.replyEnd != null && it.sentAtMs > 0 }.associateBy { it.replyEnd!!.firstBlock }
    fun flush() {
        if (activity.isEmpty()) return
        val id = "activity:${activity.first().id}"
        val hasReasoning = activity.any { it.reasoning.isNotBlank() }
        val group =
            TraceHeader(
                id = id,
                running = activity.any { it.running || it.streaming },
                tools = activity.count { it.tool.isNotBlank() },
                expanded = expansion[id] ?: (expandActivity || defaultExpanded && hasReasoning),
                hasReasoning = hasReasoning,
            )
        add(TimelineItem.ActivityHeader(group))
        if (group.expanded || closingRows.isNotEmpty()) {
            activity.forEach {
                val row = TimelineItem.ActivityStep(it, group)
                if (group.expanded || row.id in closingRows) add(row)
            }
        }
        activity.clear()
    }
    blocks.forEach { block ->
        val stamp = block.takeIf { it.sentAtMs > 0 && it.replyEnd == null } ?: replyTimes[block.id]
        if (stamp != null) {
            val previous = previousStamp
            if (previous == null || stamp.sentAtMs - previous.sentAtMs !in 0L until 300_000L ||
                java.time.Instant.ofEpochMilli(stamp.sentAtMs).atZone(zone).toLocalDate() !=
                java.time.Instant.ofEpochMilli(previous.sentAtMs).atZone(zone).toLocalDate()) {
                flush()
                add(TimelineItem.Timestamp(stamp))
            }
            previousStamp = stamp
        }
        block.timelineLabel?.let {
            flush()
            add(TimelineItem.Marker(block, it))
            return@forEach
        }
        block.copilotStatus?.let {
            flush()
            add(TimelineItem.CopilotStatus(it))
            return@forEach
        }
        if (block.system && block.role == AgentRole.Chat && block.speaker.isNotBlank()) {
            flush()
            add(TimelineItem.Narration(block))
            if (block.version.isNotBlank()) add(TimelineItem.ReplyActions(block, block.content))
            return@forEach
        }
        block.replyEnd?.let {
            flush()
            add(TimelineItem.ReplyActions(block, it.text))
            return@forEach
        }
        if (block.compaction || block.tool.isNotBlank() || block.reasoning.isNotBlank()) activity += block
        if (!block.openUi.isNullOrBlank()) {
            flush()
            add(TimelineItem.InteractiveReply(block))
        }
        if (block.user || block.content.isNotBlank()) {
            flush()
            if (!block.user && block.speaker.isNotBlank()) add(TimelineItem.Speaker(block))
            val parts =
                block.markdown?.let { MarkdownParts(it, it.node.children) } ?: streamed[block.id]
            val nodes = parts?.nodes?.filter { it.type != MarkdownTokenTypes.EOL }
            if (block.revealMs > 0) {
                add(TimelineItem.Message(block))
            } else if (parts != null && !nodes.isNullOrEmpty()) {
                nodes.forEachIndexed { index, node ->
                    add(
                        TimelineItem.Paragraph(
                            block,
                            parts.document,
                            node,
                            first = index == 0,
                            last = index == nodes.lastIndex,
                        )
                    )
                }
            } else if (!block.streaming) {
                add(TimelineItem.Message(block))
            }
        }
        if (!block.user && block.version.isNotBlank() && (block.content.isNotBlank() || !block.openUi.isNullOrBlank()))
            add(TimelineItem.ReplyActions(block, block.content))
    }
    flush()
}

private data class PinnedTrace(val item: TimelineItem, val offset: Int, val height: Int)

private const val TranscriptEnd = "latest-edge"
private class TraceBottomAnchor(val nextRow: String, val offset: Int, val atLatest: Boolean) {
    var placedIndex = -1
}

private fun previousTranscriptPage(blocks: List<TraceBlock>, end: Int): Int {
    var start = (end - TranscriptWindowSize).coerceAtLeast(0)
    // An activity heading is keyed by the first step. Keep it stable across prepends.
    fun activity(block: TraceBlock) = block.compaction || block.tool.isNotBlank() || block.reasoning.isNotBlank()
    while (start > 0 && activity(blocks[start])) {
        val prior = blocks[start - 1]
        if (!activity(prior) || prior.user || prior.content.isNotBlank() || !prior.openUi.isNullOrBlank()) break
        start--
    }
    return start
}

@OptIn(androidx.compose.foundation.ExperimentalFoundationApi::class)
@Composable
internal fun rememberTranscriptListState(): LazyListState {
    val window = remember { androidx.compose.foundation.lazy.layout.LazyLayoutCacheWindow(ahead = 240.dp, behind = 120.dp) }
    return rememberLazyListState(cacheWindow = window, initialFirstVisibleItemIndex = Int.MAX_VALUE)
}

@Composable
internal fun TraceLog(
    blocks: List<TraceBlock>,
    expandThoughts: Boolean,
    modifier: Modifier = Modifier,
    onBranch: ((String) -> Unit)? = null,
    @StringRes status: Int? = null,
    replyError: String? = null,
    list: LazyListState = rememberTranscriptListState(),
    loadThumbnail: (suspend (AttachmentThumbnail) -> ByteArray)? = null,
    openUi: OpenUiInteractions? = null,
    displayAssets: DisplayAssets? = null,
    onBranchReply: ((String) -> Unit)? = null,
    expandActivity: Boolean = false,
    onQuote: ((String) -> Unit)? = null,
    onRetry: (() -> Unit)? = null,
    bottomOverlay: Dp = 0.dp,
    historyKey: Any? = blocks.firstOrNull()?.id,
    connection: RoomNetwork = RoomNetwork.Connected,
    onRetryNetwork: (() -> Unit)? = null,
    openUiScope: List<String> = emptyList(),
) {
    // Keep heavy paragraph trees out of the opening frame. Prepend fully prepared
    // history before the reader reaches the edge so stable row keys retain their position.
    val firstId = historyKey
    var start by rememberSaveable(firstId) {
        mutableIntStateOf(if (blocks.size > TranscriptWindowSize * 2) previousTranscriptPage(blocks, blocks.size) else 0)
    }
    val head = start.coerceAtMost(blocks.size)
    val window = remember(blocks, head) { blocks.subList(head, blocks.size) }
    val prepared = remember(firstId) { mutableStateMapOf<String, TraceBlock>() }
    val revealed = remember(firstId) { mutableStateMapOf<String, Boolean>() }
    val visibleBlocks = remember(window, prepared.toMap(), revealed.toMap()) {
        window.map { block ->
            val finished = if (block.revealMs > 0 && (revealed[block.id] == true ||
                    android.os.SystemClock.elapsedRealtime() - block.revealedFrom >= block.revealMs))
                block.copy(revealMs = 0) else block
            prepared[finished.id]?.takeIf { !finished.streaming && finished.markdown == null && it.content == finished.content }
                ?.let { finished.copy(markdown = it.markdown) } ?: finished
        }
    }
    var openingRows by remember(list, firstId) {
        mutableIntStateOf(if (blocks.isNotEmpty() && list.firstVisibleItemIndex == Int.MAX_VALUE) 3 else Int.MAX_VALUE)
    }
    val latestBlocks by rememberUpdatedState(blocks)
    val streamingBlocks = remember(visibleBlocks) { visibleBlocks.filter { it.streaming && it.content.isNotBlank() } }
    val streamed = buildMap {
        streamingBlocks.forEach { block ->
            key(block.id) { rememberStreamingParagraphs(block.content)?.let { put(block.id, it) } }
        }
    }
    val expansion =
        rememberSaveable(
            saver =
                mapSaver(
                    save = { it.toMap() },
                    restore = { values ->
                        mutableStateMapOf(
                            *values.map { (id, value) -> id to (value == true) }.toTypedArray()
                        )
                    },
                )
        ) {
            mutableStateMapOf<String, Boolean>()
        }
    val scope = rememberCoroutineScope()
    val traceMotion = remember(list, firstId) { mutableStateMapOf<String, Animatable<Float, AnimationVector1D>>() }
    val leaving = remember(list) { mutableStateMapOf<String, Set<Any>>() }
    val closingRows = leaving.values.flatten().toSet()
    val expanded = expansion.toMap()
    val timelineEntries =
        remember(visibleBlocks, streamed, expandThoughts, expanded, expandActivity, closingRows) {
            timeline(visibleBlocks, streamed, expandThoughts, expanded, expandActivity, closingRows)
        }
    // Materialize the bottom of a newly opened history first. On a cold rich
    // transcript, measuring every table in the first viewport in a single
    // traversal can monopolize the UI thread. Existing items stay at the bottom.
    val entries = if (openingRows < timelineEntries.size)
        timelineEntries.subList(timelineEntries.size - openingRows, timelineEntries.size) else timelineEntries
    val fullRowCount by rememberUpdatedState(timelineEntries.size + 1)
    LaunchedEffect(list, firstId) {
        while (openingRows < fullRowCount - 1) {
            withFrameNanos { }
            val layout = list.layoutInfo
            if (layout.visibleItemsInfo.isEmpty()) continue
            openingRows = if (list.isScrollInProgress || list.canScrollBackward) Int.MAX_VALUE else openingRows + 2
        }
        openingRows = Int.MAX_VALUE
    }
    suspend fun prepare(rows: List<TraceBlock>) {
        val known = prepared.toMap()
        val parsed = withContext(Dispatchers.Default) {
            buildMap {
                for (block in rows) {
                    ensureActive()
                    if (!block.deferredMarkdown || block.streaming || block.markdown != null ||
                        known[block.id]?.content == block.content) continue
                    put(block.id, block.finishMarkdown())
                }
            }
        }
        prepared.putAll(parsed)
    }
    val latestWindow by rememberUpdatedState(window)
    var followingLatest by rememberSaveable(firstId) { mutableStateOf(list.firstVisibleItemIndex == Int.MAX_VALUE) }
    LaunchedEffect(list, firstId) {
        // Let the opening frame and composer lay out before improving prose rendering.
        withFrameNanos { }
        snapshotFlow { latestWindow }.conflate().collect { rows ->
            val pending = rows.filter { it.deferredMarkdown && prepared[it.id]?.content != it.content }
            for (batch in pending.asReversed().chunked(8)) {
                prepare(batch)
            }
        }
    }
    LaunchedEffect(list, firstId, head) {
        if (head > 0) {
            snapshotFlow {
                val layout = list.layoutInfo
                val first = layout.visibleItemsInfo.firstOrNull()
                openingRows == Int.MAX_VALUE && layout.totalItemsCount == fullRowCount &&
                    first != null && first.index < 16
            }.first { it }
            val history = latestBlocks
            if (head <= history.size) {
                if (list.canScrollForward) followingLatest = false
                val next = previousTranscriptPage(history, head)
                prepare(history.subList(next, head))
                start = next
            }
        }
    }
    var jumping by remember(list, firstId) { mutableStateOf(false) }
    var canReturn by remember(list, firstId) { mutableStateOf(false) }
    var traceAnchor by remember(list, firstId) { mutableStateOf<TraceBottomAnchor?>(null) }
    val latestRows by rememberUpdatedState(entries)
    LaunchedEffect(list) {
        list.interactionSource.interactions.collect { interaction ->
            if (interaction is DragInteraction.Start) traceAnchor = null
        }
    }
    val latestIndex by rememberUpdatedState(entries.size)
    val showJumpDistance = with(LocalDensity.current) { 32.dp.roundToPx() }
    val hideJumpDistance = with(LocalDensity.current) { 8.dp.roundToPx() }
    LaunchedEffect(list, firstId, showJumpDistance, hideJumpDistance) {
        var wasScrolling = false
        var previous: TranscriptTail? = null
        snapshotFlow {
            val index = latestIndex
            val layout = list.layoutInfo
            val end = layout.visibleItemsInfo.lastOrNull()?.takeIf { it.key == TranscriptEnd }
            val distance = when {
                !list.canScrollForward -> 0
                end == null -> Int.MAX_VALUE
                else -> (end.offset + end.size + layout.afterContentPadding - layout.viewportEndOffset).coerceAtLeast(0)
            }
            TranscriptTail(index, layout.totalItemsCount, distance, list.isScrollInProgress, followingLatest, jumping,
                layout.visibleItemsInfo.firstOrNull()?.index ?: Int.MAX_VALUE, layout.viewportSize.height,
                traceMotion.isNotEmpty(), traceAnchor != null)
        }.collect { tail ->
            if (tail.anchoring) {
                previous = tail
                return@collect
            }
            // A seek can complete in one remeasure without a scrolling frame.
            val soughtEarlier = previous?.let {
                !tail.traceChanging && !it.traceChanging && tail.rows == it.rows &&
                    tail.height == it.height && tail.firstRow < it.firstRow &&
                    tail.distance > showJumpDistance && it.distance <= hideJumpDistance
            } == true
            when {
                tail.jumping -> Unit
                soughtEarlier || tail.scrolling && tail.distance > 0 -> followingLatest = false
                wasScrolling && tail.distance == 0 -> followingLatest = true
                tail.following && !tail.scrolling && tail.distance > 0 && tail.rows == tail.index + 1 ->
                    list.requestScrollToItem(tail.index)
            }
            wasScrolling = tail.scrolling && !tail.jumping
            previous = tail
            if (followingLatest || tail.jumping || tail.rows <= 1) canReturn = false
            else if (!tail.traceChanging || tail.scrolling) {
                val threshold = if (canReturn) hideJumpDistance else showJumpDistance
                canReturn = tail.distance > threshold
            }
        }
    }
    val itemsByKey = remember(entries) { entries.associateBy { it.id } }
    val groupEnds = remember(entries) {
        buildMap {
            entries.forEachIndexed { index, entry ->
                when (entry) {
                    is TimelineItem.ActivityHeader -> put(entry.id, index)
                    is TimelineItem.ActivityStep -> put(entry.group.id, index)
                    else -> Unit
                }
            }
        }
    }
    val headingHeight = with(LocalDensity.current) { traceHeadingMinHeight.roundToPx() }
    val headingHeights = remember(headingHeight) { mutableStateMapOf<String, Int>() }
    fun measureHeading(id: String) = Modifier.onSizeChanged { size ->
        if (size.height == headingHeight) headingHeights.remove(id)
        else headingHeights[id] = size.height
    }
    val pinned by
        remember(list, itemsByKey, groupEnds, expanded, headingHeights, headingHeight) {
            derivedStateOf {
                val layout = list.layoutInfo
                val edge = layout.viewportStartOffset
                val visible = layout.visibleItemsInfo
                val top = visible.firstOrNull { it.offset + it.size > edge }
                    ?: return@derivedStateOf emptyList()
                val entry = itemsByKey[top.key]
                val group = when (entry) {
                    is TimelineItem.ActivityStep -> entry.group.takeIf { it.expanded }
                    is TimelineItem.ActivityHeader -> entry.header.takeIf { it.expanded && top.offset < edge }
                    else -> null
                }
                val stackHeight = group?.let { headingHeights[it.id] ?: headingHeight } ?: 0
                val toolRow = visible.firstOrNull { it.offset + it.size > edge + stackHeight }
                val tool = toolRow?.let { row ->
                    (itemsByKey[row.key] as? TimelineItem.ActivityStep)?.takeIf {
                        expanded[it.id] == true && it.group.id == group?.id && row.offset < edge + stackHeight
                    }
                }
                buildList {
                    var anchor = 0
                    var covered = 0
                    fun pin(item: TimelineItem, lastIndex: Int) {
                        val height = headingHeights[item.id] ?: headingHeight
                        val last = visible.firstOrNull { it.index == lastIndex }
                        val offset = if (last == null) anchor else minOf(anchor, last.offset + last.size - edge - height)
                        if (offset + height > covered) {
                            add(PinnedTrace(item, offset, height))
                            covered = offset + height
                        }
                        anchor += height
                    }
                    if (group != null) pin(TimelineItem.ActivityHeader(group), groupEnds.getValue(group.id))
                    if (toolRow != null && tool != null) pin(tool, toolRow.index)
                }
            }
        }
    val pinnedTool = pinned.lastOrNull()?.takeIf { it.item is TimelineItem.ActivityStep }
    fun captureTraceBottom(lastRow: Int): TraceBottomAnchor? {
        if (lastRow !in entries.indices) return null
        val placed = list.layoutInfo.visibleItemsInfo.firstOrNull { it.key == entries[lastRow].id } ?: return null
        return TraceBottomAnchor(entries.getOrNull(lastRow + 1)?.id ?: TranscriptEnd,
            placed.offset + placed.size, atLatest = !list.canScrollForward)
    }
    fun holdTraceBottom(anchor: TraceBottomAnchor, onlyIfIndexChanged: Boolean = false) {
        if (traceAnchor !== anchor) return
        // LazyColumn positions the unchanged row after the trace in the same measure that
        // changes the trace height. This also works when most of a long trace is offscreen.
        val next = if (anchor.atLatest || anchor.nextRow == TranscriptEnd) latestRows.size
            else latestRows.indexOfFirst { it.id == anchor.nextRow }
        if (next >= 0 && (!onlyIfIndexChanged || anchor.placedIndex != next)) {
            anchor.placedIndex = next
            list.requestScrollToItem(next, if (anchor.atLatest) 0 else -anchor.offset)
        }
    }
    SideEffect {
        traceAnchor?.let { holdTraceBottom(it, onlyIfIndexChanged = true) }
    }
    fun animateTrace(id: String, opening: Boolean, anchor: TraceBottomAnchor?) {
        traceAnchor = anchor
        val progress = traceMotion.getOrPut(id) { Animatable(if (opening) 0f else 1f) }
        expansion[id] = opening
        scope.launch {
            progress.animateTo(if (opening) 1f else 0f, tween(200)) {
                anchor?.let { holdTraceBottom(it) }
            }
            if (expansion[id] == opening) {
                leaving.remove(id)
                if (!opening) {
                    // Retained lazy rows may still be measured while their new keys are applied.
                    // Keep their size at zero for that layout instead of briefly drawing them at full size.
                    withFrameNanos { }
                }
                if (expansion[id] == opening) traceMotion.remove(id)
            }
            if (anchor != null && traceAnchor === anchor) {
                withFrameNanos { }
                if (traceAnchor === anchor) {
                    followingLatest = !list.canScrollForward
                    traceAnchor = null
                }
            }
        }
    }
    fun toggleTrace(header: TraceHeader, pinnedHeader: Boolean = false) {
        val opening = !header.expanded
        val anchor = groupEnds[header.id]?.let(::captureTraceBottom)
        if (anchor == null && pinnedHeader && list.canScrollForward) {
            val index = entries.indexOfFirst { it.id == header.id }
            if (index >= 0) list.requestScrollToItem((index - 1).coerceAtLeast(0))
        }
        if (opening) leaving.remove(header.id)
        else leaving[header.id] = list.layoutInfo.visibleItemsInfo.map { it.key }.filter {
            (itemsByKey[it] as? TimelineItem.ActivityStep)?.group?.id == header.id
        }.toSet()
        animateTrace(header.id, opening, anchor)
    }
    fun toggleStep(item: TimelineItem.ActivityStep) {
        val open = expansion[item.id] == true
        val index = entries.indexOfFirst { it.id == item.id }
        val anchor = captureTraceBottom(index)
        if (anchor == null && open && pinnedTool?.item?.id == item.id && index >= 0)
            list.requestScrollToItem(index, -pinned.dropLast(1).sumOf { it.height })
        animateTrace(item.id, !open, anchor)
    }
    val documentScope = openUiScope + displayAssets?.documentScope.orEmpty() + if (openUi == null) "read-only" else "interactive"
    val openUiPages = remember(documentScope) { OpenUiPageCache(documentScope) }
    // Keep just the departing background alive until its exit completes. The real row
    // regains its label, semantics and gestures as soon as it leaves the pinned stack.
    val retained = remember(list) { mutableStateMapOf<String, PinnedTrace>() }
    val departed = retained.values.filter { old -> pinned.none { it.item.id == old.item.id } }
    val departing = departed.mapNotNull { old ->
        val layout = list.layoutInfo
        val row = layout.visibleItemsInfo.firstOrNull { it.key == old.item.id }
        val inlineOffset = row?.let { it.offset - layout.viewportStartOffset }
        val groupId = when (val item = old.item) {
            is TimelineItem.ActivityHeader -> item.id
            is TimelineItem.ActivityStep -> item.group.id
            else -> return@mapNotNull null
        }
        val group = itemsByKey[groupId] as? TimelineItem.ActivityHeader ?: return@mapNotNull null
        val tool = old.item is TimelineItem.ActivityStep
        val collapsed = !group.header.expanded || (tool && expanded[old.item.id] != true)
        val anchor = if (tool && pinned.any { it.item.id == groupId }) headingHeights[groupId] ?: headingHeight else 0
        // An outgoing section pushes the heading above its anchor. Only an inline
        // heading returning below that anchor, or a collapse, gets a fading plate.
        if (!collapsed && (inlineOffset == null || inlineOffset < anchor)) return@mapNotNull null
        old.copy(offset = inlineOffset ?: old.offset)
    }
    SideEffect {
        pinned.forEach { retained[it.item.id] = it }
        departed.filter { old -> departing.none { it.item.id == old.item.id } }
            .forEach { retained.remove(it.item.id) }
    }
    Box(modifier) {
        // Share a selection across prose rows while retaining the lazy timeline and its stable keys.
        val hasMath = remember(visibleBlocks) {
            visibleBlocks.any { !it.user && ('$' in it.content || "\\" in it.content) }
        }
        val formulas = if (hasMath) rememberTranscriptFormulas() else null
        ReplySelection(onQuote) {
            LazyColumn(
                Modifier.fillMaxSize().testTag("transcript"),
                state = list,
                contentPadding = PaddingValues(start = 16.dp, end = 16.dp, top = 12.dp, bottom = 12.dp + bottomOverlay),
                verticalArrangement = Arrangement.Bottom,
            ) {
                items(entries, key = { it.id }, contentType = { it.type }) { item ->
                    val spacing = when (item) {
                        is TimelineItem.ActivityHeader, is TimelineItem.ActivityStep, is TimelineItem.Speaker -> 0.dp
                        is TimelineItem.Paragraph -> if (item.last) 10.dp else 0.dp
                        else -> 10.dp
                    }
                    val textBlock = when (item) {
                        is TimelineItem.Message -> item.block.takeUnless { it.user }
                        is TimelineItem.Paragraph -> item.block
                        else -> null
                    }
                    val progress = (item as? TimelineItem.ActivityStep)?.let { traceMotion[it.group.id] }
                    val rowMotion = if (progress == null) Modifier else Modifier.clipToBounds().layout { measurable, constraints ->
                        val row = measurable.measure(constraints)
                        layout(row.width, (row.height * progress.value).roundToInt().coerceAtLeast(1)) {
                            row.placeRelativeWithLayer(0, 0) { alpha = progress.value }
                        }
                    }
                    val row: @Composable () -> Unit = {
                        Box(rowMotion.fillMaxWidth().padding(bottom = spacing)) {
                            when (item) {
                                is TimelineItem.Timestamp -> {
                                    val context = androidx.compose.ui.platform.LocalContext.current
                                    val locale = context.resources.configuration.locales[0]
                                    val date = java.time.Instant.ofEpochMilli(item.block.sentAtMs).atZone(java.time.ZoneId.systemDefault()).toLocalDate()
                                    val today = java.time.LocalDate.now()
                                    val weekStart = today.with(java.time.temporal.TemporalAdjusters.previousOrSame(
                                        java.time.temporal.WeekFields.of(locale).firstDayOfWeek))
                                    val skeleton = when {
                                        date.year != today.year -> "yMMMd"
                                        date == today -> ""
                                        date.isBefore(weekStart) || date.isAfter(today) -> "MMMd"
                                        else -> "EEEE"
                                    }
                                    val prefix = if (skeleton.isEmpty()) "" else {
                                        val pattern = android.text.format.DateFormat.getBestDateTimePattern(locale, skeleton)
                                        date.format(java.time.format.DateTimeFormatter.ofPattern(pattern, locale)) + " "
                                    }
                                    val time = android.text.format.DateFormat.getTimeFormat(context).format(java.util.Date(item.block.sentAtMs))
                                    Text(prefix + time,
                                        Modifier.fillMaxWidth().testTag("transcript-time").padding(vertical = 6.dp), textAlign = TextAlign.Center,
                                        color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.labelSmall)
                                }
                                is TimelineItem.Marker -> TranscriptMarker(item.label)
                                is TimelineItem.CopilotStatus -> CopilotHistoryStatus(item.update)
                                is TimelineItem.Narration -> NarrationCard(item.block) { revealed[item.block.id] = true }
                                is TimelineItem.ActivityHeader -> TraceHeading(
                                    item.header,
                                    obscured = pinned.any { it.item.id == item.id },
                                    modifier = measureHeading(item.id),
                                ) { toggleTrace(item.header) }
                                is TimelineItem.ActivityStep -> TraceStep(
                                    item.step,
                                    quoteDepth = 1,
                                    details = expanded[item.id] == true,
                                    toggleDetails = { toggleStep(item) },
                                    openUiPages = openUiPages,
                                    obscureHeading = pinnedTool?.item?.id == item.id,
                                    headingModifier = measureHeading(item.id),
                                    detailsProgress = traceMotion[item.id]?.asState(),
                                )
                                is TimelineItem.InteractiveReply -> OpenUiReply(item.block, openUi, openUiPages, displayAssets)
                                is TimelineItem.Speaker -> Text(
                                    item.block.speaker,
                                    style = MaterialTheme.typography.labelMedium,
                                    color = MaterialTheme.colorScheme.primary,
                                    modifier = Modifier.padding(bottom = 4.dp),
                                )
                                is TimelineItem.ReplyActions -> ReplyActions(
                                    item.text,
                                    item.block.id,
                                    item.block.version.isNotBlank(),
                                    if (item.block.system) onBranch else onBranchReply,
                                )
                                is TimelineItem.Message -> if (item.block.user) {
                                    UserMessage(item.block, onBranch, loadThumbnail) { revealed[item.block.id] = true }
                                } else if (item.block.revealMs > 0) {
                                    ReadAtPace(item.block.content, item.block.revealMs, item.block.revealedFrom) {
                                        revealed[item.block.id] = true
                                    }
                                } else {
                                    Text(item.block.content, style = MaterialTheme.typography.bodyMedium)
                                }
                                is TimelineItem.Paragraph -> ReplyParagraph(item, displayAssets, formulas)
                            }
                        }
                    }
                    when {
                        textBlock == null -> DisableSelection(content = row)
                        textBlock.user || textBlock.system -> ReplySelection(null, content = row)
                        else -> row()
                    }
                }
                item(key = TranscriptEnd, contentType = "status") {
                    DisableSelection {
                        Box(Modifier.fillMaxWidth().heightIn(min = 1.dp)) {
                            if (connection != RoomNetwork.Connected && onRetryNetwork != null) {
                                NetworkRecoveryCard(connection, onRetryNetwork, roomPaused = false)
                            } else if (replyError != null || onRetry != null) {
                                Column(Modifier.padding(vertical = 8.dp)) {
                                    if (replyError != null) Text(replyError, color = MaterialTheme.colorScheme.error)
                                    if (onRetry != null) TextButton(onClick = onRetry) { Text(stringResource(R.string.retry)) }
                                }
                            } else if (status != null) ConversationStatus(status)
                        }
                    }
                }
            }
        }
        if (pinned.isNotEmpty() || departing.isNotEmpty()) {
            // Keep the fading plate below the real row so text and taps follow the list.
            (departing + pinned.asReversed()).forEach { header ->
                val active = pinned.any { it.item.id == header.item.id }
                key(header.item.id) {
                    Box(Modifier.matchParentSize().zIndex(if (active) 0f else -1f).clipToBounds()) {
                        PinnedTraceHeader(
                            modifier = Modifier.offset { IntOffset(0, header.offset) }
                                .fillMaxWidth()
                                .then(if (active) Modifier.scrollable(list, Orientation.Vertical, reverseDirection = true)
                                    else Modifier.height(with(LocalDensity.current) { header.height.toDp() })
                                        .testTag("unpinning:${header.item.id}")),
                            pinned = active,
                            onExit = { retained.remove(header.item.id) },
                        ) {
                            if (active) Box(Modifier.padding(horizontal = 16.dp)) {
                                when (val item = header.item) {
                                    is TimelineItem.ActivityHeader -> TraceHeading(item.header, pinned = true) {
                                        toggleTrace(item.header, pinnedHeader = true)
                                    }
                                    is TimelineItem.ActivityStep -> TraceStepHeading(
                                        item.step,
                                        expanded = true,
                                        modifier = Modifier.testTag("pinned:${item.id}")
                                            .traceQuote(1),
                                        toggle = { toggleStep(item) },
                                    )
                                    else -> Unit
                                }
                            }
                        }
                    }
                }
            }
        }
        if (canReturn)
            FilledTonalIconButton(
                onClick = {
                    traceAnchor = null
                    scope.launch {
                        jumping = true
                        try {
                            list.animateScrollToItem(latestIndex)
                            followingLatest = true
                            list.requestScrollToItem(latestIndex)
                        } finally {
                            jumping = false
                        }
                    }
                },
                modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = bottomOverlay + 8.dp),
            ) {
                Symbol("arrow_downward", stringResource(R.string.latest_message))
            }
    }
}

private data class TranscriptTail(
    val index: Int,
    val rows: Int,
    val distance: Int,
    val scrolling: Boolean,
    val following: Boolean,
    val jumping: Boolean,
    val firstRow: Int,
    val height: Int,
    val traceChanging: Boolean,
    val anchoring: Boolean,
)

@Composable
private fun TranscriptMarker(label: String) {
    BoxWithConstraints(Modifier.fillMaxWidth().padding(vertical = 6.dp).testTag("transcript-marker")
        .semantics(mergeDescendants = true) {}) {
        val labelWidth = (maxWidth - 56.dp).coerceAtLeast(0.dp)
        Row(
            Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            HorizontalDivider(Modifier.weight(1f))
            Text(label, Modifier.widthIn(max = labelWidth).testTag("transcript-marker-label"),
                maxLines = 1, softWrap = false, overflow = TextOverflow.Ellipsis,
                color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.labelSmall)
            HorizontalDivider(Modifier.weight(1f))
        }
    }
}

@Composable
private fun ReplyParagraph(item: TimelineItem.Paragraph, displayAssets: DisplayAssets?, formulas: TranscriptFormulas?) {
    val external = LocalUriHandler.current
    val links = remember(external, displayAssets, item.block.id) {
        object : UriHandler {
            override fun openUri(uri: String) {
                if (isDisplayAssetUrl(uri)) displayAssets?.download(item.block.id, uri)
                else external.openUri(uri)
            }
        }
    }
    CompositionLocalProvider(LocalUriHandler provides links) {
        Markdown(
            item.document,
            modifier = Modifier.fillMaxWidth(),
            typography = chatMarkdownTypography(),
            animations = stillMarkdown,
            annotator = chatMathAnnotator,
            inlineContent = chatMathInlineContent(item.document.content, item.node, formulas),
            components = replyMarkdownComponents,
            success = { state, components, _ -> MarkdownElement(item.node, components, state.content) },
        )
    }
}

@Composable
private fun ConversationStatus(@StringRes status: Int, modifier: Modifier = Modifier) {
    Text(
        stringResource(status),
        modifier = modifier.padding(vertical = 8.dp).semantics { liveRegion = LiveRegionMode.Polite },
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

@Composable
private fun ReplyActions(
    text: String,
    id: String,
    canBranch: Boolean,
    onBranch: ((String) -> Unit)?,
) {
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val copy = stringResource(R.string.copy)
    Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
        IconButton(
            enabled = text.isNotBlank(),
            onClick = {
                scope.launch {
                    clipboard.setClipEntry(ClipEntry(ClipData.newPlainText(copy, text)))
                }
            },
        ) {
            Symbol("content_copy", copy, size = 20)
        }
        if (canBranch) {
            IconButton(onClick = { onBranch?.invoke(id) }, enabled = onBranch != null,
                modifier = Modifier.testTag("branch-reply:$id")) {
                Symbol("fork_right", stringResource(R.string.branch_chat), size = 20)
            }
        }
    }
}

private val stillMarkdown =
    object : MarkdownAnimations {
        override val animateTextSize: Modifier.() -> Modifier = { this }
    }

private data class MarkdownParts(val document: State.Success, val nodes: List<ASTNode>)

@Composable
private fun rememberStreamingParagraphs(text: String): MarkdownParts? {
    val stream = rememberStreamingMarkdownState(flavour = ChatMathFlavour)
    val source by rememberUpdatedState(text)
    var parts by remember { mutableStateOf<MarkdownParts?>(null) }
    LaunchedEffect(stream) {
        var consumed = 0
        snapshotFlow { source }
            .conflate()
            .collect { current ->
                if (current.length > consumed) {
                    val snapshot =
                        withContext(Dispatchers.Default) {
                            stream.append(current.substring(consumed))
                        }
                    consumed = current.length
                    val nodes = snapshot.stableAst + snapshot.unstableAstTail
                    val root = nodes.firstOrNull() ?: return@collect
                    parts =
                        MarkdownParts(
                            State.Success(root, current, true, stream.referenceLinkHandler),
                            nodes,
                        )
                }
            }
    }
    return parts
}

@Composable
private fun UserMessage(
    block: TraceBlock,
    branch: ((String) -> Unit)?,
    loadThumbnail: (suspend (AttachmentThumbnail) -> ByteArray)?,
    onRevealed: () -> Unit = {},
) {
    val context = LocalContext.current
    val store = remember(context) { AttachmentStore(context) }
    var preview by remember(block.id) { mutableStateOf<AttachmentFile?>(null) }
    preview?.let { AttachmentPreviewDialog(it) { preview = null } }
    var menu by remember(block.id) { mutableStateOf(false) }
    val canCopy = block.content.isNotBlank()
    val canBranch = branch != null && block.version.isNotBlank()
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val copy = stringResource(R.string.copy)
    val branchLabel = stringResource(R.string.branch_edit_message)
    val menuLabel = when {
        canCopy && canBranch -> stringResource(R.string.more_options)
        canCopy -> copy
        else -> branchLabel
    }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
        Box(Modifier.fillMaxWidth(0.86f), contentAlignment = Alignment.CenterEnd) {
            Surface(
                color = MaterialTheme.colorScheme.surfaceContainerHigh,
                shape = MaterialTheme.shapes.large,
                modifier =
                    if (canCopy || canBranch)
                        Modifier.combinedClickable(
                            onClick = {},
                            onLongClickLabel = menuLabel,
                            onLongClick = { menu = true },
                        )
                    else Modifier,
            ) {
                Column(Modifier.padding(horizontal = 14.dp, vertical = 10.dp)) {
                    val speaker = block.speaker.ifBlank { if (block.system) stringResource(R.string.system_message) else "" }
                    if (speaker.isNotBlank())
                        Text(
                            speaker,
                            modifier = Modifier.align(Alignment.End),
                            style = MaterialTheme.typography.labelMedium,
                            color = MaterialTheme.colorScheme.primary,
                        )
                    block.quotes.forEach { quote ->
                        key(quote.id) { QuoteAttachmentCard(quote) }
                    }
                    block.attachments.forEach { attachment ->
                        key(attachment.id) {
                            val file = remember(store, attachment.id, attachment.name, attachment.mime) {
                                store.saved(attachment.id, attachment.name, attachment.mime)
                            }
                            val thumbnail = rememberAttachmentThumbnail(attachment.thumbnail, loadThumbnail)
                            AttachmentChip(attachment.name, file, { preview = file }, preview = thumbnail,
                                modifier = Modifier.padding(bottom = 5.dp))
                        }
                    }
                    val messageStyle = MaterialTheme.typography.bodyLarge
                    if (block.revealMs > 0)
                        ReadAtPace(block.content, block.revealMs, block.revealedFrom, messageStyle, onFinished = onRevealed)
                    else if (block.content.isNotBlank()) Text(block.content, style = messageStyle)
                }
            }
            DropdownMenu(menu && (canCopy || canBranch), { menu = false }) {
                if (canCopy) DropdownMenuItem(
                    text = { Text(copy) },
                    leadingIcon = { Symbol("content_copy", size = 20) },
                    onClick = {
                        menu = false
                        scope.launch { clipboard.setClipEntry(ClipEntry(ClipData.newPlainText(copy, block.content))) }
                    },
                )
                if (canBranch) DropdownMenuItem(
                    text = { Text(branchLabel) },
                    leadingIcon = { Symbol("edit", size = 20) },
                    onClick = {
                        menu = false
                        branch.invoke(block.id)
                    },
                )
            }
        }
    }
}

@Composable
internal fun MessageMarkdown(text: String, streaming: Boolean = false) {
    if (streaming) {
        val state = rememberStreamingMarkdownState()
        val source by rememberUpdatedState(text)
        LaunchedEffect(state) {
            var consumed = 0
            snapshotFlow { source }
                .conflate()
                .collect { current ->
                    if (current.length > consumed) {
                        withContext(Dispatchers.Default) {
                            state.append(current.substring(consumed))
                        }
                        consumed = current.length
                    }
                }
        }
        Markdown(
            streamingMarkdownState = state,
            modifier = Modifier.fillMaxWidth(),
            components = chatMarkdownComponents,
        )
    } else {
        Markdown(
            rememberMarkdownState(text, retainState = true),
            modifier = Modifier.fillMaxWidth(),
            components = chatMarkdownComponents,
        )
    }
}
