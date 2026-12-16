package com.minirp.app.ui

import org.json.JSONObject

internal fun JSONObject?.transcriptCursors(): Map<AgentRole, String> {
    val history = this ?: return emptyMap()
    return buildMap {
        for (role in listOf(AgentRole.Chat, AgentRole.World, AgentRole.Preset)) {
            val cursor = history.opt(role.id) as? String ?: continue
            if (cursor.isNotBlank()) put(role, cursor)
        }
    }
}

// Each opaque cursor belongs to one Core projection. A late or duplicate response
// must not prepend history into a reopened room or overwrite a live delta.
internal fun ChatState.prependTranscript(
    role: AgentRole, before: String, next: String?, older: List<TraceBlock>,
): ChatState {
    if (olderTranscripts[role] != before) return this
    val cursors = if (next == null) olderTranscripts - role else olderTranscripts + (role to next)
    if (role != AgentRole.Chat) return copy(blocks = older + blocks, olderTranscripts = cursors)

    // Old archives have no explicit reply_end. A single reply can exceed a page.
    // Rebuild only the split reply, keeping the rest (including streaming rows) intact.
    val boundary = blocks.indexOfFirst { it.role == AgentRole.Chat && it.user }
        .let { if (it < 0) blocks.size else it }
    val prefix = blocks.take(boundary).filterNot { it.replyEnd != null && it.id.startsWith("copy:") }
    val merged = (older + prefix).withLegacyReplyActions() + blocks.subList(boundary, blocks.size)
    return copy(blocks = merged, olderTranscripts = cursors)
}
