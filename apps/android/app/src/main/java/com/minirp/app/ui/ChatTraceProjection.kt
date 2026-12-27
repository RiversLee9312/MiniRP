package com.minirp.app.ui

import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import org.json.JSONArray
import com.mikepenz.markdown.model.State as MarkdownState
import com.mikepenz.markdown.model.parseMarkdown
import org.json.JSONObject

internal fun List<TraceBlock>.withMessage(block: TraceBlock): List<TraceBlock> {
    val index = indexOfLast { it.id == block.id }
    return if (index < 0) this + block else toMutableList().apply { set(index, block) }
}

internal fun projectTrace(current: ChatState, event: JSONObject): ChatState {
    val kind = event.optString("kind")
    val refresh = kind == "tool_trace_update"
    if (event.has("plugin_agent") && event.optString("preset") != current.preset)
        return current
    if (refresh) {
        val preset = event.optString("preset").takeUnless { event.isNull("preset") }.orEmpty()
        val room = event.optString("chat").takeUnless { event.isNull("chat") }.orEmpty()
        if (preset.isNotBlank() && preset != current.preset || room.isNotBlank() && room != current.chatId)
            return current
    }
    val id = event.getString("block")
    val inRoom =
        !event.isNull("conversation") && event.optString("conversation").isNotBlank()
    if (
        inRoom &&
            (event.optString("conversation") != current.ensembleChatId ||
                event.optString("chat") != current.chatId ||
                kind != "open_ui_card_update")
    )
        return current
    val blocks = if (inRoom) current.ensembleBlocks else current.blocks
    val index = blocks.indexOfLast { it.id == id }
    if (
        index < 0 &&
            kind in setOf("turn_end", "open_ui_end", "open_ui_card_update", "tool_trace_update")
    )
        return current
    val old =
        blocks.getOrNull(index)
            ?: TraceBlock(
                id,
                event.optString("agent"),
                speaker = event.optString("speaker"),
                pluginAgentId = event.optString("plugin_agent"),
                pluginRun = event.optString("plugin_run", event.optString("plugin_agent")),
                pluginAgentName = event.optString("plugin_agent_name"),
                parentAgent = event.optString("parent_agent"),
            )
    val sequence = event.optInt("plugin_sequence")
    // Refresh events can repeat the sequence of the recorded tool call.
    if (!refresh && sequence > 0 && sequence <= old.pluginSequence) return current
    val changed = updateTraceBlock(old, event, kind).let { block ->
        if (!refresh && sequence > 0) block.copy(pluginSequence = sequence) else block
    }
    if (changed === old) return current
    val updated =
        if (index < 0) blocks + changed
        else blocks.toMutableList().apply { set(index, changed) }
    val settled = if (changed.pluginStatus.isNotBlank() && changed.pluginStatus != "running") {
        updated.map { block ->
            if (block.pluginRun == changed.pluginRun && (block.running || block.streaming))
                block.copy(running = false, streaming = false)
            else block
        }
    } else updated
    return if (inRoom) current.copy(ensembleBlocks = settled) else current.copy(blocks = settled)
}

private fun updateTraceBlock(old: TraceBlock, event: JSONObject, kind: String): TraceBlock =
    when (kind) {
        "turn_end" -> old.copy(streaming = false).deferMarkdown()
        "open_ui_delta" ->
            old.copy(
                openUiCollapsed = event.optBoolean("open_ui_collapsed", old.openUiCollapsed),
                openUi = old.openUi.orEmpty() + event.optString("text"),
                streaming = true,
            )
        "open_ui_end" -> old.copy(streaming = false)
        "plugin_agent_status" -> old.copy(
            pluginStatus = event.optString("status"),
            running = event.optString("status") == "running",
            content = event.optString("text"),
        )
        "open_ui_card",
        "open_ui_card_update" ->
            old.copy(
                openUi =
                    event.optString("open_ui").takeUnless {
                        event.isNull("open_ui") || it.isBlank()
                    },
                openUiTitle = event.optString("open_ui_title"),
                openUiState = event.optJSONObject("open_ui_state")?.toString(),
                openUiRevision = event.optInt("open_ui_revision"),
                openUiHostAction = event.optString("open_ui_host_action", old.openUiHostAction),
            )
        "context_trace" ->
            old.copy(
                compaction = true,
                compactionFailed = event.optBoolean("compaction_failed"),
                result = event.optString("text"),
                running = event.optBoolean("running"),
            )
        "tool_start" ->
            old.copy(
                tool = event.optString("name"),
                arguments = event.optString("arguments"),
                running = old.tool.isBlank() || old.running,
            ).withToolTraceMetadata(event)
        "tool_end" ->
            old.copy(
                tool = event.optString("name"),
                result = event.optString("text"),
                running = false,
            ).withToolTraceMetadata(event)
        "tool_trace_update" -> old.withToolTraceMetadata(event)
        else ->
            if (event.optString("type") == "reasoning")
                old.copy(
                    reasoning = old.reasoning + event.optString("text"),
                    streaming = true,
                )
            else
                old.copy(
                    content = old.content + event.optString("text"),
                    streaming = true,
                )
    }

internal const val TranscriptWindowSize = 64

internal suspend fun JSONArray?.decodeTranscript(includes: (JSONObject) -> Boolean = { true }): List<TraceBlock> {
    if (this == null) return emptyList()
    val context = currentCoroutineContext()
    return buildList {
        for (index in 0 until length()) {
            context.ensureActive()
            val source = getJSONObject(index)
            if (includes(source)) add(decodeBlock(source).deferMarkdown())
        }
    }
}

internal fun TraceBlock.deferMarkdown() =
    if (!user && content.isNotBlank() && markdown == null) copy(deferredMarkdown = true) else this

internal fun TraceBlock.finishMarkdown() =
    if (!user && content.isNotBlank())
        copy(streaming = false, markdown = parseMarkdown(content, flavour = ChatMathFlavour) as? MarkdownState.Success)
    else if (streaming) copy(streaming = false) else this
