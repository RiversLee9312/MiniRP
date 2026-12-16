package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import com.mikepenz.markdown.model.State
import kotlinx.coroutines.flow.first
import org.intellij.markdown.MarkdownTokenTypes
import org.intellij.markdown.ast.ASTNode

internal sealed interface TimelineItem {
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

internal fun transcriptTimeline(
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
    val replyTimes = mutableMapOf<String, TraceBlock>()
    val retryFooters = mutableSetOf<String>()
    for (block in blocks) {
        val end = block.replyEnd ?: continue
        if (block.sentAtMs > 0) replyTimes[end.firstBlock] = block
        if (block.retryBranches != null && end.retryBlock.isNotEmpty()) retryFooters += end.retryBlock
    }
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
    blocks.forEach { source ->
        // Keep navigation on the input only while no matching footer is available.
        val block = if (source.user && source.retryBranches != null && source.id in retryFooters)
            source.copy(retryBranches = null) else source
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
