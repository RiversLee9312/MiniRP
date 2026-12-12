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
internal fun rememberTranscriptContent(firstId: Any?, blocks: List<TraceBlock>): TranscriptContent {
    // Keep heavy paragraph trees out of the opening frame. Prepend fully prepared
    // history before the reader reaches the edge so stable row keys retain their position.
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
            for (batch in pending.asReversed().chunked(8)) {
                prepare(batch)
            }
        }
    }
    return TranscriptContent(firstId, head, visibleBlocks, { revealed[it] = true }) {
        val history = latestBlocks
        if (head <= history.size) {
            val next = previousTranscriptPage(history, head)
            prepare(history.subList(next, head))
            start = next
        }
    }
}
