package com.minirp.app.ui

import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.AnimationVector1D
import androidx.compose.animation.core.tween
import androidx.compose.runtime.saveable.mapSaver
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

internal const val TranscriptEnd = "latest-edge"

private class TraceBottomAnchor(val nextRow: String, val offset: Int, val atLatest: Boolean) {
    var placedIndex = -1
}

internal data class TranscriptViewport(
    val entries: List<TimelineItem>,
    val expanded: Map<String, Boolean>,
    val motion: Map<String, Animatable<Float, AnimationVector1D>>,
    val pins: TranscriptPins,
    val toggleGroup: (TraceHeader, Boolean) -> Unit,
    val toggleStep: (TimelineItem.ActivityStep) -> Unit,
    val returnToLatest: (() -> Unit)?,
)

@Composable
internal fun rememberTranscriptViewport(
    content: TranscriptContent,
    list: LazyListState,
    expandThoughts: Boolean,
    expandActivity: Boolean,
): TranscriptViewport {
    val firstId = content.historyKey
    val visibleBlocks = content.visible
    var openingRows by remember(list, firstId) {
        mutableIntStateOf(if (visibleBlocks.isNotEmpty() && list.firstVisibleItemIndex == Int.MAX_VALUE) 3 else Int.MAX_VALUE)
    }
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
            transcriptTimeline(visibleBlocks, streamed, expandThoughts, expanded, expandActivity, closingRows)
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
    val followingLatest = rememberSaveable(firstId) { mutableStateOf(list.firstVisibleItemIndex == Int.MAX_VALUE) }
    LaunchedEffect(list, firstId, content.head) {
        if (content.head > 0) {
            snapshotFlow {
                val layout = list.layoutInfo
                val first = layout.visibleItemsInfo.firstOrNull()
                openingRows == Int.MAX_VALUE && layout.totalItemsCount == fullRowCount &&
                    first != null && first.index < 16
            }.first { it }
            if (list.canScrollForward) followingLatest.value = false
            content.prepend()
        }
    }
    var traceAnchor by remember(list, firstId) { mutableStateOf<TraceBottomAnchor?>(null) }
    val latestRows by rememberUpdatedState(entries)
    val returnToLatest = rememberTranscriptFollowing(
        list, firstId, entries.size, followingLatest,
        traceChanging = { traceMotion.isNotEmpty() },
        anchored = { traceAnchor != null },
        releaseAnchor = { traceAnchor = null },
    )
    val pins = rememberTranscriptPins(list, entries, expanded)
    val pinned = pins.headers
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
                    followingLatest.value = !list.canScrollForward
                    traceAnchor = null
                }
            }
        }
    }
    fun toggleTrace(header: TraceHeader, pinnedHeader: Boolean = false) {
        val opening = !header.expanded
        val anchor = pins.groupEnds[header.id]?.let(::captureTraceBottom)
        if (anchor == null && pinnedHeader && list.canScrollForward) {
            val index = entries.indexOfFirst { it.id == header.id }
            if (index >= 0) list.requestScrollToItem((index - 1).coerceAtLeast(0))
        }
        if (opening) leaving.remove(header.id)
        else leaving[header.id] = list.layoutInfo.visibleItemsInfo.map { it.key }.filter {
            (pins.itemsByKey[it] as? TimelineItem.ActivityStep)?.group?.id == header.id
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
    return TranscriptViewport(entries, expanded, traceMotion, pins, ::toggleTrace, ::toggleStep, returnToLatest)
}
