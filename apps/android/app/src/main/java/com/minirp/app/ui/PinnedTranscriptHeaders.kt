package com.minirp.app.ui

import androidx.compose.ui.layout.layout
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.scrollable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.zIndex
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp

internal class TranscriptPins(
    val headers: List<PinnedTrace>,
    val itemsByKey: Map<String, TimelineItem>,
    val groupEnds: Map<String, Int>,
    val headingHeights: Map<String, Int>,
    val headingHeight: Int,
    val measureHeading: (String) -> Modifier,
)

@Composable
internal fun rememberTranscriptPins(
    list: LazyListState, entries: List<TimelineItem>, expanded: Map<String, Boolean>,
): TranscriptPins {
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
    return TranscriptPins(pinned, itemsByKey, groupEnds, headingHeights, headingHeight, ::measureHeading)
}

@Composable
internal fun BoxScope.PinnedTranscriptHeaders(
    list: LazyListState,
    pins: TranscriptPins,
    expanded: Map<String, Boolean>,
    onToggleGroup: (TraceHeader) -> Unit,
    onToggleStep: (TimelineItem.ActivityStep) -> Unit,
) {
    val pinned = pins.headers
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
        val group = pins.itemsByKey[groupId] as? TimelineItem.ActivityHeader ?: return@mapNotNull null
        val tool = old.item is TimelineItem.ActivityStep
        val collapsed = !group.header.expanded || (tool && expanded[old.item.id] != true)
        val anchor = if (tool && pinned.any { it.item.id == groupId }) pins.headingHeights[groupId] ?: pins.headingHeight else 0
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
                                    onToggleGroup(item.header)
                                }
                                is TimelineItem.ActivityStep -> TraceStepHeading(
                                    item.step,
                                    expanded = true,
                                    modifier = Modifier.testTag("pinned:${item.id}")
                                        .traceQuote(1),
                                    toggle = { onToggleStep(item) },
                                )
                                else -> Unit
                            }
                        }
                    }
                }
            }
        }
    }
}
