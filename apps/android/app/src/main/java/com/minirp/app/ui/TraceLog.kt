package com.minirp.app.ui

import androidx.annotation.StringRes
import androidx.compose.ui.layout.layout
import kotlin.math.roundToInt
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.selection.DisableSelection
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.minirp.app.R

internal data class PinnedTrace(val item: TimelineItem, val offset: Int, val height: Int, val clipTop: Int) {
    val bottom: Int get() = offset + height
}

private val minimumAnimatedStepHeight = 24.dp
internal val transcriptHorizontalPadding = 16.dp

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
    onSwitchBranch: SwitchBranch? = null,
    onReplay: ((String) -> Unit)? = null,
    expandActivity: Boolean = false,
    onQuote: ((String) -> Unit)? = null,
    onRetry: (() -> Unit)? = null,
    bottomOverlay: Dp = 0.dp,
    bottomBarHeight: Dp = 0.dp,
    historyKey: Any? = blocks.firstOrNull()?.id,
    connection: RoomNetwork = RoomNetwork.Connected,
    onRetryNetwork: (() -> Unit)? = null,
    openUiScope: List<String> = emptyList(),
    replyErrorDetails: String? = null,
    onReplyDetails: ((TraceBlock) -> Unit)? = null,
    branchWorkspace: String? = null,
    olderCursor: String? = null,
    loadOlder: suspend (String) -> Unit = {},
) {
    val anchor = rememberBranchAnchor(branchWorkspace, blocks)?.takeUnless { list.isScrollInProgress }
    val content = rememberTranscriptContent(historyKey, blocks, anchor)
    val viewport = rememberTranscriptViewport(content, list, expandThoughts, expandActivity, anchor, olderCursor, loadOlder)
    LocalWallpaperTraceEdge.current?.let { edge ->
        DisposableEffect(edge, viewport.pins.headers) {
            val traceBottom = { viewport.pins.headers.value.lastOrNull()?.bottom ?: 0 }
            edge.value = traceBottom
            onDispose { if (edge.value === traceBottom) edge.value = null }
        }
    }
    val documentScope = openUiScope + displayAssets?.documentScope.orEmpty() + if (openUi == null) "read-only" else "interactive"
    val openUiPages = remember(documentScope) { OpenUiPageCache(documentScope) }
    Box(modifier) {
        // Share a selection across prose rows while retaining the lazy timeline and its stable keys.
        val hasMath = remember(content.visible) {
            content.visible.any { !it.user && (!it.deferredMarkdown || it.markdown != null || it.streaming || it.revealMs > 0) &&
                ('$' in it.content || "\\" in it.content) }
        }
        val formulas = if (hasMath) rememberTranscriptFormulas() else null
        ReplySelection(onQuote) {
            FadingLazyColumn(
                Modifier.fillMaxSize().testTag("transcript"),
                state = list,
                contentPadding = PaddingValues(start = transcriptHorizontalPadding, end = transcriptHorizontalPadding,
                    top = 12.dp, bottom = 12.dp + bottomOverlay),
                verticalArrangement = Arrangement.Bottom,
                bottomBarHeight = bottomBarHeight,
                bottomBarInset = (bottomOverlay - bottomBarHeight).coerceAtLeast(0.dp),
                topFadeOffset = { viewport.pins.headers.value.lastOrNull()?.bottom ?: 0 },
            ) {
                items(viewport.entries, key = { it.id }, contentType = { it.type }) { item ->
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
                    val progress = (item as? TimelineItem.ActivityStep)?.let { viewport.motion[it.group.id] }
                    val rowMotion = if (progress == null) Modifier else Modifier.clipToBounds().layout { measurable, constraints ->
                        val row = measurable.measure(constraints)
                        // Keep the lazy viewport from measuring a long group of nearly zero-height rows in one frame.
                        val floor = row.height.coerceAtMost(minimumAnimatedStepHeight.roundToPx())
                        val height = floor + ((row.height - floor) * progress.value).roundToInt()
                        layout(row.width, height) {
                            row.placeRelativeWithLayer(0, 0) { alpha = progress.value }
                        }
                    }
                    val row: @Composable () -> Unit = {
                        Box(rowMotion.fillMaxWidth().padding(bottom = spacing)) {
                            TranscriptRow(
                                item, displayAssets, formulas, openUi, openUiPages, loadThumbnail, onBranch, onBranchReply,
                                onReplay = onReplay, onSwitchBranch = onSwitchBranch, onDetails = onReplyDetails, markRevealed = content.markRevealed,
                                activityHeader = { header ->
                                    TraceHeading(header.header, obscured = header.id in viewport.pins.pinnedIds.value,
                                        modifier = viewport.pins.measureHeading(header.id)) { viewport.toggleGroup(header.header, false) }
                                },
                                activityStep = { step ->
                                    TraceStep(step.step, quoteDepth = 1, details = viewport.expanded[step.id] == true,
                                        toggleDetails = { viewport.toggleStep(step) }, openUiPages = openUiPages,
                                        obscureHeading = viewport.pins.pinnedIds.value.lastOrNull() == step.id,
                                        headingModifier = viewport.pins.measureHeading(step.id), detailsProgress = viewport.motion[step.id]?.asState())
                                },
                            )
                        }
                    }
                    when {
                        textBlock == null -> DisableSelection(content = row)
                        textBlock.user || textBlock.system -> ReplySelection(null, content = row)
                        else -> row()
                    }
                }
                item(key = TranscriptEnd, contentType = "status") {
                    if (content.showNewer == null) DisableSelection {
                        Box(Modifier.fillMaxWidth().heightIn(min = 1.dp)) {
                            if (connection != RoomNetwork.Connected && onRetryNetwork != null) {
                                NetworkRecoveryCard(connection, onRetryNetwork, roomPaused = false)
                            } else if (replyError != null || onRetry != null) {
                                Column(Modifier.padding(vertical = 8.dp)) {
                                    if (replyError != null) Text(replyError, color = MaterialTheme.colorScheme.error)
                                    if (replyErrorDetails != null) {
                                        var expanded by remember(replyErrorDetails) { mutableStateOf(false) }
                                        TextButton(onClick = { expanded = !expanded }) {
                                            Text(stringResource(if (expanded) R.string.collapse else R.string.expand))
                                        }
                                        if (expanded) Text(replyErrorDetails, color = MaterialTheme.colorScheme.onSurfaceVariant)
                                    }
                                    if (onRetry != null) TextButton(onClick = onRetry) { Text(stringResource(R.string.continue_generation)) }
                                }
                            } else if (status != null) ConversationStatus(status)
                        }
                    }
                }
            }
        }
        PinnedTranscriptHeaders(
            list, viewport.pins,
            onToggleGroup = { viewport.toggleGroup(it, true) },
            onToggleStep = viewport.toggleStep,
        )
        viewport.returnToLatest?.let { jump ->
            FilledTonalIconButton(
                onClick = jump,
                modifier = Modifier.align(Alignment.BottomCenter).padding(bottom = bottomOverlay + 8.dp),
            ) {
                Symbol("arrow_downward", stringResource(R.string.latest_message))
            }
        }
    }
}
