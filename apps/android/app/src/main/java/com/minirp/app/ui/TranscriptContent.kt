package com.minirp.app.ui

import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.withContext

internal data class TranscriptContent(
    val historyKey: Any?,
    val head: Int,
    val visible: List<TraceBlock>,
    val markRevealed: (String) -> Unit,
    val showNewer: ((latest: Boolean) -> Unit)?,
    val prepend: suspend () -> Unit,
)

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

private val TraceBlock.needsMarkdown: Boolean
    get() = !user && !streaming && markdown == null && (deferredMarkdown || revealMs > 0 || revealedFrom > 0)

@Composable
internal fun rememberTranscriptContent(firstId: Any?, blocks: List<TraceBlock>, anchor: BranchAnchor?): TranscriptContent {
    // Keep heavy paragraph trees out of the opening frame. Prepend fully prepared
    // history before the reader reaches the edge so stable row keys retain their position.
    var start by rememberSaveable(firstId) {
        mutableIntStateOf(if (blocks.size > TranscriptWindowSize * 2) previousTranscriptPage(blocks, blocks.size) else 0)
    }
    // A distant retry may have thousands of later messages. Open just the pages
    // around it, then grow the window in either direction as the reader moves.
    var limit by rememberSaveable(firstId) { mutableIntStateOf(Int.MAX_VALUE) }
    val head = if (anchor != null) previousTranscriptPage(blocks, anchor.index + 1) else start.coerceAtMost(blocks.size)
    val end = (anchor?.let { it.index + TranscriptWindowSize } ?: limit).coerceIn(head, blocks.size)
    if (anchor != null || (limit != Int.MAX_VALUE && end == blocks.size)) SideEffect {
        start = head
        limit = if (end == blocks.size) Int.MAX_VALUE else end
    }
    val window = remember(blocks, head, end) { blocks.subList(head, end) }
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
    val latestBlocks by rememberUpdatedState(blocks)
    suspend fun prepare(rows: List<TraceBlock>) {
        val known = prepared.toMap()
        val parsed = withContext(Dispatchers.Default) {
            buildMap {
                for (block in rows) {
                    ensureActive()
                    if (!block.needsMarkdown || known[block.id]?.content == block.content) continue
                    put(block.id, block.finishMarkdown())
                }
            }
        }
        prepared.putAll(parsed)
    }
    val latestWindow by rememberUpdatedState(window)
    LaunchedEffect(firstId) {
        // Let the opening frame and composer lay out before improving prose rendering.
        withFrameNanos { }
        snapshotFlow { latestWindow }.conflate().collect { rows ->
            val pending = rows.filter { it.needsMarkdown && prepared[it.id]?.content != it.content }
            // Publish the visible tail first. Avoid rebuilding the full lazy timeline
            // once for every few offscreen paragraphs while the entrance is running.
            val newest = pending.asReversed()
            if (newest.isNotEmpty()) prepare(newest.take(2))
            if (newest.size > 2) {
                withFrameNanos { }
                prepare(newest.drop(2))
            }
        }
    }
    val showNewer: ((Boolean) -> Unit)? = if (end >= blocks.size) null else { latest ->
        if (latest) {
            start = previousTranscriptPage(blocks, blocks.size)
            limit = Int.MAX_VALUE
        } else limit = end + TranscriptWindowSize
    }
    return TranscriptContent(firstId, head, visibleBlocks, { revealed[it] = true }, showNewer) {
        val history = latestBlocks
        if (head <= history.size) {
            val next = previousTranscriptPage(history, head)
            prepare(history.subList(next, head))
            start = next
        }
    }
}
