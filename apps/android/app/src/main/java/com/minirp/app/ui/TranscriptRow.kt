package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import org.intellij.markdown.MarkdownTokenTypes

@Composable
internal fun TranscriptRow(
    item: TimelineItem,
    displayAssets: DisplayAssets?,
    formulas: TranscriptFormulas?,
    openUi: OpenUiInteractions?,
    openUiPages: OpenUiPageCache,
    loadThumbnail: (suspend (AttachmentThumbnail) -> ByteArray)?,
    onBranch: ((String) -> Unit)?,
    onBranchReply: ((String) -> Unit)?,
    onSwitchBranch: SwitchBranch?,
    onReplay: ((String) -> Unit)?,
    onDetails: ((TraceBlock) -> Unit)?,
    markRevealed: (String) -> Unit,
    activityHeader: @Composable (TimelineItem.ActivityHeader) -> Unit,
    activityStep: @Composable (TimelineItem.ActivityStep) -> Unit,
) {
    when (item) {
        is TimelineItem.Timestamp -> TranscriptTimestamp(item.block.sentAtMs)
        is TimelineItem.Marker -> TranscriptMarker(item.label)
        is TimelineItem.CopilotStatus -> CopilotHistoryStatus(item.update)
        is TimelineItem.Narration -> NarrationCard(item.block) { markRevealed(item.block.id) }
        is TimelineItem.ActivityHeader -> activityHeader(item)
        is TimelineItem.ActivityStep -> activityStep(item)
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
            onReplay = onReplay,
            branches = item.block.retryBranches, onSwitchBranch = onSwitchBranch,
            retryId = item.block.replyEnd?.retryBlock.orEmpty(),
            onDetails = onDetails?.let { show -> { show(item.block) } },
        )
        is TimelineItem.Message -> if (item.block.user) {
            Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                UserMessage(item.block, onBranch, loadThumbnail, onReplay = onReplay) { markRevealed(item.block.id) }
                item.block.retryBranches?.let { branches ->
                    RetryBranchPicker(item.block.id, branches, onSwitchBranch, Modifier.align(Alignment.End))
                }
            }
        } else if (item.block.revealMs > 0 || item.block.revealedFrom > 0) {
            // Keep the paced Markdown renderer until the prepared paragraphs take over.
            val visible = if (item.block.revealMs == 0) item.block.content else
                rememberPacedText(item.block.content, item.block.revealMs, item.block.revealedFrom) {
                    markRevealed(item.block.id)
                }
            val parts = rememberStreamingParagraphs(visible)
            val nodes = parts?.nodes?.filter { it.type != MarkdownTokenTypes.EOL }.orEmpty()
            if (parts != null && nodes.isNotEmpty()) {
                Column {
                    nodes.forEachIndexed { index, node ->
                        key(node.startOffset) {
                            ReplyParagraph(TimelineItem.Paragraph(item.block, parts.document, node,
                                first = index == 0, last = index == nodes.lastIndex), displayAssets, formulas)
                        }
                    }
                }
            }
        } else {
            Text(item.block.content, style = MaterialTheme.typography.bodyLarge)
        }
        is TimelineItem.Paragraph -> ReplyParagraph(item, displayAssets, formulas)
    }
}

@Composable
private fun TranscriptTimestamp(sentAtMs: Long) {
    val context = androidx.compose.ui.platform.LocalContext.current
    val locale = context.resources.configuration.locales[0]
    val date = java.time.Instant.ofEpochMilli(sentAtMs).atZone(java.time.ZoneId.systemDefault()).toLocalDate()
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
    val time = android.text.format.DateFormat.getTimeFormat(context).format(java.util.Date(sentAtMs))
    Text(prefix + time,
        Modifier.fillMaxWidth().testTag("transcript-time").padding(vertical = 6.dp), textAlign = TextAlign.Center,
        color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.labelSmall)
}
