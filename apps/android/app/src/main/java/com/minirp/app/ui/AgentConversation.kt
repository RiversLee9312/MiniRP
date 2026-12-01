package com.minirp.app.ui

import android.content.ClipData
import android.widget.Toast
import androidx.annotation.StringRes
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
import androidx.compose.runtime.saveable.mapSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.zIndex
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.Color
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
    composerStatus: @Composable (() -> Unit)? = null,
    systemMessageMode: Boolean? = null,
) {
    val home = state.chatId.isBlank() && agent == AgentRole.Chat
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
        remember(state.blocks, agent) {
            state.blocks.filter {
                it.role == agent && it.subagentRole == null
            }
        }
    val draft = if (agent == AgentRole.Preset) state.presetBranchDraft else state.branchDraft?.takeIf { it.agent == agent }
    val draftText = rememberSaveable { mutableStateOf(draft?.text.orEmpty()) }
    val draftFiles = rememberDraftFiles(draft)
    val draftQuotes = rememberDraftQuotes(draft)
    val context = LocalContext.current
    val addQuote: ((String) -> Unit)? = if (systemMessageMode == true) null else { selection ->
        if (selection.length > maxQuoteLength || draftFiles.value.size + draftQuotes.value.size >= maxMessageAttachments) {
            Toast.makeText(context, R.string.attachment_too_large, Toast.LENGTH_SHORT).show()
        } else {
            draftQuotes.value = draftQuotes.value + QuoteAttachment(UUID.randomUUID().toString(), selection)
        }
    }
    val sending = state.submitting == agent
    val transcriptStatus = when {
        sending -> R.string.sending
        state.generating == agent && blocks.lastOrNull()?.user != false &&
            blocks.none { it.running || it.streaming } -> R.string.running
        else -> null
    }
    var composerHeight by remember { mutableIntStateOf(0) }
    val composerInset = with(LocalDensity.current) { composerHeight.toDp() }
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
            } else {
                TraceLog(
                    blocks,
                    state.expandThoughts,
                    Modifier.fillMaxSize(),
                    onBranch = onBranch.takeUnless { state.busy || state.preparing },
                    onBranchReply = onBranchReply.takeUnless { state.busy || state.preparing },
                    status = transcriptStatus,
                    replyError = state.replyError?.takeIf { it.agent == agent }?.message,
                    onRetry = onRetryPresetInterview.takeIf {
                        agent == AgentRole.Preset && state.presetSetupPending && !state.presetWorking &&
                            state.replyError?.presetInterview == true
                    },
                    loadThumbnail = loadThumbnail,
                    openUi = openUi,
                    displayAssets = displayAssets,
                    onQuote = addQuote,
                    bottomOverlay = composerInset,
                )
            }
            Column(
                Modifier.align(Alignment.BottomCenter).fillMaxWidth()
                    .onSizeChanged { composerHeight = it.height }
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom))
            ) {
                if (home && sending)
                    ConversationStatus(R.string.sending, Modifier.padding(horizontal = 16.dp))
                composerStatus?.invoke()
                ComposerCard { fieldInteraction ->
                    Column {
                        Composer(
                            state.busy,
                            state.preparing,
                            onCancel,
                            onSend,
                            steering = state.generating == agent,
                            allowAttachments = systemMessageMode != true,
                            pluginTypes =
                                state.installedPlugins
                                    .filter { it.availableIn(state.preset) }
                                    .flatMap { it.attachments },
                            draft = draft,
                            textState = draftText,
                            systemMessageMode = systemMessageMode,
                            filesState = draftFiles,
                            quotesState = draftQuotes,
                            cardInputInteraction = fieldInteraction,
                            wallpaperActions = { actionsModifier ->
                                AgentModelPickers(state, agent, onModels, actionsModifier)
                            },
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
) {
    val scheme = MaterialTheme.colorScheme
    val scroll = rememberScrollState()
    Row(
        modifier.testTag("agent-models")
            .graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }
            .drawWithContent {
                drawContent()
                if (scroll.maxValue == Int.MAX_VALUE || scroll.maxValue == 0 || size.width <= 0f) return@drawWithContent
                val reach = minOf(16.dp.toPx(), size.width / 2)
                val before = minOf(reach, scroll.value.toFloat()) / size.width
                val after = minOf(reach, (scroll.maxValue - scroll.value).coerceAtLeast(0).toFloat()) / size.width
                val left = if (layoutDirection == LayoutDirection.Ltr) before else after
                val right = if (layoutDirection == LayoutDirection.Ltr) after else before
                drawRect(Brush.horizontalGradient(
                    0f to (if (left > 0f) Color.Transparent else Color.Black), left to Color.Black,
                    (1f - right) to Color.Black, 1f to (if (right > 0f) Color.Transparent else Color.Black),
                ), blendMode = BlendMode.DstIn)
            }.horizontalScroll(scroll),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        val roles =
            when {
                agent == AgentRole.Preset -> listOf(agent, AgentRole.Plugin)
                agent == AgentRole.Chat -> listOf(agent, AgentRole.Search)
                else -> listOf(agent)
            }
        roles.forEach { role ->
            val label = stringResource(role.modelLabel)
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
                trailingIcon = { Symbol("expand_more", size = 16) },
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
    Box(modifier.padding(horizontal = 24.dp), contentAlignment = Alignment.Center) {
        Column(Modifier.testTag("preset-home-heading"), horizontalAlignment = Alignment.CenterHorizontally) {
            HomeWallpaperText(
                stringResource(
                    if (hasPreset) R.string.welcome_to_preset else R.string.no_presets_yet
                ),
                contrast = contrast,
                style = MaterialTheme.typography.headlineSmall.copy(textAlign = TextAlign.Center),
            )
            PresetEntryHint(stringResource(R.string.preset_home_hint), onHintSeen) {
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
                                            onHintSeen?.invoke()
                                            titleCoordinates?.takeIf { it.isAttached }?.let { coordinates ->
                                                val bounds = coordinates.boundsInRoot()
                                                val root = coordinates.findRootCoordinates().size
                                                if (!bounds.isEmpty && root.width > 0 && root.height > 0)
                                                    recordLaunch(AppRoute.HomePreset(bounds.center.x / root.width, bounds.center.y / root.height,
                                                        bounds.width / root.width, bounds.height / root.height))
                                            }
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

private sealed interface TimelineItem {
    val id: String
    val type: String

    data class Timestamp(val block: TraceBlock) : TimelineItem {
        override val id get() = "time:${block.id}"
        override val type get() = "timestamp"
    }

    data class Message(val block: TraceBlock) : TimelineItem {
        override val id: String
            get() = "message:${block.id}"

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
        val last: Boolean,
    ) : TimelineItem {
        override val id: String
            get() = "message:${block.id}:${node.startOffset}"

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
            if (block.speaker.isNotBlank()) add(TimelineItem.Speaker(block))
            val parts =
                block.markdown?.let { MarkdownParts(it, it.node.children) } ?: streamed[block.id]
            val nodes = parts?.nodes?.filter { it.type != MarkdownTokenTypes.EOL }
            if (parts != null && !nodes.isNullOrEmpty()) {
                nodes.forEachIndexed { index, node ->
                    add(
                        TimelineItem.Paragraph(
                            block,
                            parts.document,
                            node,
                            last = index == nodes.lastIndex,
                        )
                    )
                }
            } else if (!block.streaming) {
                add(TimelineItem.Message(block))
            }
            if (!block.user && block.speaker.isNotBlank() && block.version.isNotBlank())
                add(TimelineItem.ReplyActions(block, block.content))
        }
    }
    flush()
}

private data class PinnedTrace(val item: TimelineItem, val offset: Int, val height: Int)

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
private fun rememberTranscriptListState(): LazyListState {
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
) {
    // Keep heavy paragraph trees out of the opening frame. Prepend fully prepared
    // history before the reader reaches the edge so stable row keys retain their position.
    val firstId = blocks.firstOrNull()?.id
    var start by rememberSaveable(firstId) {
        mutableIntStateOf(if (blocks.size > TranscriptWindowSize * 2) previousTranscriptPage(blocks, blocks.size) else 0)
    }
    val head = start.coerceAtMost(blocks.size)
    val window = remember(blocks, head) { blocks.subList(head, blocks.size) }
    val prepared = remember(firstId) { mutableStateMapOf<String, TraceBlock>() }
    val visibleBlocks = remember(window, prepared.toMap()) {
        window.map { block ->
            prepared[block.id]?.takeIf { !block.streaming && block.markdown == null && it.content == block.content }
                ?.let { block.copy(markdown = it.markdown) } ?: block
        }
    }
    var openingRows by remember(list, firstId) {
        mutableIntStateOf(if (head > 0 && list.firstVisibleItemIndex == Int.MAX_VALUE) 3 else Int.MAX_VALUE)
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
    val groupMotion = remember(list) { mutableStateMapOf<String, Animatable<Float, AnimationVector1D>>() }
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
    LaunchedEffect(list, firstId) {
        while (openingRows < timelineEntries.size) {
            withFrameNanos { }
            val layout = list.layoutInfo
            if (layout.visibleItemsInfo.isEmpty()) continue
            openingRows = if (list.isScrollInProgress || list.canScrollBackward) Int.MAX_VALUE else openingRows + 2
        }
        openingRows = Int.MAX_VALUE
    }
    val fullRowCount by rememberUpdatedState(timelineEntries.size + 1)
    var restoredWindow by remember(list, firstId) { mutableStateOf(false) }
    LaunchedEffect(list, firstId, head) {
        suspend fun prepare(rows: List<TraceBlock>) {
            val known = prepared.toMap()
            val parsed = withContext(Dispatchers.Default) {
                buildMap {
                    for (block in rows) {
                        ensureActive()
                        if (!block.deferredMarkdown || block.streaming || block.markdown != null ||
                            known[block.id]?.content == block.content) continue
                        val ready = block.finishMarkdown()
                        if (ready.markdown != null) put(block.id, ready)
                    }
                }
            }
            prepared.putAll(parsed)
        }
        // Restore older pages and panes whose tail differs from the decoder's.
        if (!restoredWindow) {
            prepare(window)
            restoredWindow = true
        }
        if (head > 0) {
            snapshotFlow {
                val layout = list.layoutInfo
                openingRows == Int.MAX_VALUE && layout.totalItemsCount == fullRowCount &&
                    layout.visibleItemsInfo.isNotEmpty() && list.firstVisibleItemIndex < 16
            }.first { it }
            val history = latestBlocks
            if (head <= history.size) {
                val next = previousTranscriptPage(history, head)
                prepare(history.subList(next, head))
                start = next
            }
        }
    }
    // Keep the visible row anchored at its top as it grows. Pin to the end only
    // when the reader was already there before the content changed.
    val content = Triple(entries, status, replyError)
    var previousContent by remember(list) { mutableStateOf(content) }
    var followingLatest by rememberSaveable { mutableStateOf(list.firstVisibleItemIndex == Int.MAX_VALUE) }
    val latestIndex by rememberUpdatedState(entries.size)
    LaunchedEffect(list) {
        var previousAnchor: Any? = null
        snapshotFlow {
            val anchor = list.layoutInfo.visibleItemsInfo.firstOrNull { it.index == list.firstVisibleItemIndex }?.key
            Triple(list.isScrollInProgress, list.canScrollForward, anchor)
        }.collect { (scrolling, away, anchor) ->
            when {
                scrolling -> followingLatest = false
                !away -> followingLatest = true
                anchor != previousAnchor -> followingLatest = false
                followingLatest -> list.requestScrollToItem(latestIndex)
            }
            previousAnchor = anchor
        }
    }
    SideEffect {
        if (previousContent != content) {
            if (followingLatest && !list.isScrollInProgress) {
                list.requestScrollToItem(entries.size)
            }
            previousContent = content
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
    fun toggleTrace(header: TraceHeader, pinnedHeader: Boolean = false) {
        if (pinnedHeader && list.canScrollForward) {
            val remaining =
                timeline(visibleBlocks, streamed, expandThoughts, expanded + (header.id to false), expandActivity)
            val index = remaining.indexOfFirst { it.id == header.id }
            if (index >= 0) list.requestScrollToItem((index - 1).coerceAtLeast(0))
        }
        val opening = !header.expanded
        val progress = groupMotion.getOrPut(header.id) { Animatable(if (opening) 0f else 1f) }
        if (opening) leaving.remove(header.id)
        else leaving[header.id] = list.layoutInfo.visibleItemsInfo.map { it.key }.filter {
            (itemsByKey[it] as? TimelineItem.ActivityStep)?.group?.id == header.id
        }.toSet()
        expansion[header.id] = opening
        scope.launch {
            progress.animateTo(if (opening) 1f else 0f, tween(200))
            if (expansion[header.id] == opening) {
                leaving.remove(header.id)
                groupMotion.remove(header.id)
            }
        }
    }
    fun toggleStep(item: TimelineItem.ActivityStep) {
        val open = expansion[item.id] == true
        if (open && pinnedTool?.item?.id == item.id) {
            val index = entries.indexOfFirst { it.id == item.id }
            if (index >= 0) list.requestScrollToItem(index, -pinned.dropLast(1).sumOf { it.height })
        }
        expansion[item.id] = !open
    }
    val canReturn by remember {
        derivedStateOf { list.canScrollForward && list.layoutInfo.totalItemsCount > 1 }
    }
    val openUiPages = remember(openUi) { OpenUiPageCache() }
    DisposableEffect(openUiPages) { onDispose(openUiPages::close) }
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
                    val progress = (item as? TimelineItem.ActivityStep)?.let { groupMotion[it.group.id] }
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
                                    onBranchReply,
                                )
                                is TimelineItem.Message -> if (item.block.user) {
                                    UserMessage(item.block, onBranch, loadThumbnail)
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
                item(key = "latest-edge", contentType = "status") {
                    DisableSelection {
                        Box(Modifier.fillMaxWidth().heightIn(min = 1.dp)) {
                            if (replyError != null) {
                                Column(Modifier.padding(vertical = 8.dp)) {
                                    Text(replyError, color = MaterialTheme.colorScheme.error)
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
                    scope.launch {
                        list.animateScrollToItem(entries.size)
                        followingLatest = true
                        list.requestScrollToItem(latestIndex)
                    }
                },
                modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = bottomOverlay + 8.dp),
            ) {
                Symbol("arrow_downward", stringResource(R.string.latest_message))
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
            IconButton(onClick = { onBranch?.invoke(id) }, enabled = onBranch != null) {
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
) {
    val context = LocalContext.current
    val store = remember(context) { AttachmentStore(context) }
    var preview by remember(block.id) { mutableStateOf<AttachmentFile?>(null) }
    preview?.let { AttachmentPreviewDialog(it) { preview = null } }
    var menu by remember { mutableStateOf(false) }
    val branchLabel = stringResource(R.string.branch_edit_message)
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
        Box(Modifier.fillMaxWidth(0.86f), contentAlignment = Alignment.CenterEnd) {
            Surface(
                color = MaterialTheme.colorScheme.surfaceContainerHigh,
                shape = MaterialTheme.shapes.large,
                modifier =
                    if (branch != null && block.version.isNotBlank())
                        Modifier.combinedClickable(
                            onClick = {},
                            onLongClickLabel = branchLabel,
                            onLongClick = { menu = true },
                        )
                    else Modifier,
            ) {
                Column(Modifier.padding(horizontal = 14.dp, vertical = 10.dp)) {
                    if (block.system)
                        Text(
                            stringResource(R.string.system_message),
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
                    if (block.content.isNotBlank()) Text(block.content)
                }
            }
            DropdownMenu(menu, { menu = false }) {
                DropdownMenuItem(
                    text = { Text(branchLabel) },
                    leadingIcon = { Symbol("edit", size = 20) },
                    onClick = {
                        menu = false
                        branch?.invoke(block.id)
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
