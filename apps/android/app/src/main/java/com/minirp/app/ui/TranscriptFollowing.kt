package com.minirp.app.ui

import androidx.compose.foundation.interaction.DragInteraction
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.launch

// Expansion can hold a row in place while changing its height. Following waits until
// that anchor is released or the reader explicitly jumps to the latest row.
@Composable
internal fun rememberTranscriptFollowing(
    list: LazyListState,
    historyKey: Any?,
    rowCount: Int,
    followingLatest: MutableState<Boolean>,
    traceChanging: () -> Boolean,
    anchored: () -> Boolean,
    releaseAnchor: () -> Unit,
): (() -> Unit)? {
    val firstId = historyKey
    val scope = rememberCoroutineScope()
    val changesActive by rememberUpdatedState(traceChanging)
    val anchorActive by rememberUpdatedState(anchored)
    val cancelAnchor by rememberUpdatedState(releaseAnchor)
    var jumping by remember(list, firstId) { mutableStateOf(false) }
    var canReturn by remember(list, firstId) { mutableStateOf(false) }
    LaunchedEffect(list) {
        list.interactionSource.interactions.collect { interaction ->
            if (interaction is DragInteraction.Start) cancelAnchor()
        }
    }
    val latestIndex by rememberUpdatedState(rowCount)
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
            TranscriptTail(index, layout.totalItemsCount, distance, list.isScrollInProgress, followingLatest.value, jumping,
                layout.visibleItemsInfo.firstOrNull()?.index ?: Int.MAX_VALUE, layout.viewportSize.height,
                changesActive(), anchorActive())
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
                soughtEarlier || tail.scrolling && tail.distance > 0 -> followingLatest.value = false
                wasScrolling && tail.distance == 0 -> followingLatest.value = true
                tail.following && !tail.scrolling && tail.distance > 0 && tail.rows == tail.index + 1 ->
                    list.requestScrollToItem(tail.index)
            }
            wasScrolling = tail.scrolling && !tail.jumping
            previous = tail
            if (followingLatest.value || tail.jumping || tail.rows <= 1) canReturn = false
            else if (!tail.traceChanging || tail.scrolling) {
                val threshold = if (canReturn) hideJumpDistance else showJumpDistance
                canReturn = tail.distance > threshold
            }
        }
    }
    return if (canReturn) {
        {
            cancelAnchor()
            scope.launch {
                jumping = true
                try {
                    list.animateScrollToItem(latestIndex)
                    followingLatest.value = true
                    list.requestScrollToItem(latestIndex)
                } finally {
                    jumping = false
                }
            }
        }
    } else null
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
