package com.minirp.app.ui

import android.icu.text.DateFormat
import androidx.compose.foundation.layout.*
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.temporal.TemporalAdjusters
import java.time.temporal.WeekFields
import java.util.Date
import java.util.Locale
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
    val today = LocalDate.now()
    val is24Hour = android.text.format.DateFormat.is24HourFormat(context)
    val text = remember(sentAtMs, locale, today, is24Hour) { formatTranscriptTimestamp(sentAtMs, locale, today, is24Hour) }
    Text(text,
        Modifier.fillMaxWidth().testTag("transcript-time").padding(vertical = 6.dp), textAlign = TextAlign.Center,
        color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.labelSmall)
}

internal fun formatTranscriptTimestamp(sentAtMs: Long, locale: Locale, today: LocalDate, is24Hour: Boolean): String {
    val date = Instant.ofEpochMilli(sentAtMs).atZone(ZoneId.systemDefault()).toLocalDate()
    val weekStart = today.with(TemporalAdjusters.previousOrSame(WeekFields.of(locale).firstDayOfWeek))
    val dateFields = when {
        date.year != today.year -> "yMMMd"
        date == today -> ""
        date.isBefore(weekStart) || date.isAfter(today) -> "MMMd"
        else -> "EEEE"
    }
    val timeFields = if (is24Hour) "Hm" else "hm"
    return DateFormat.getInstanceForSkeleton(dateFields + timeFields, locale).format(Date(sentAtMs))
}
