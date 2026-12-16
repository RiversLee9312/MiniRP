package com.minirp.app.ui

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject

internal class WorkspaceTurnEvents(
    private val state: MutableStateFlow<ChatState>,
    private val defaultError: () -> String,
) {
    fun receive(event: JSONObject): Boolean {
        val kind = event.optString("kind")
        if (kind == "error" || kind == "cancelled") {
            val request = event.optString("request")
            state.update { current ->
                if (current.openingChat?.request == request)
                    current.copy(openingChat = null)
                else current
            }
        }
        when (kind) {
            "generating" -> {
                val role = AgentRole.entries.find { it.id == event.optString("agent") } ?: return true
                state.update {
                    val active = if (event.optBoolean("value")) it.activeTurns + role else it.activeTurns - role
                    it.copy(generating = it.generating?.takeIf(active::contains) ?: active.firstOrNull(), activeTurns = active)
                }
            }
            "run_recovery" -> {
                val role = AgentRole.entries.find { it.id == event.optString("agent") } ?: return true
                state.update {
                    if (it.preset != event.optString("preset") ||
                        (role != AgentRole.Preset && it.chatId != event.optString("chat"))) return@update it
                    val recovery = if (event.optBoolean("available")) it.recoverableRuns + role else it.recoverableRuns - role
                    val failure = event.optJSONObject("failure")
                    val restored = failure?.let { saved ->
                        ReplyError(role, saved.optString("message"), details = saved.optString("android_error_detail").takeIf(String::isNotBlank))
                    }
                    it.copy(
                        recoverableRuns = recovery,
                        presetUpgradePaused = if (role == AgentRole.Preset)
                            role in recovery && event.optBoolean("preset_upgrade") else it.presetUpgradePaused,
                        replyError = restored ?: it.replyError,
                    )
                }
            }
            "busy" ->
                state.update {
                    val busy = event.optBoolean("value")
                    it.copy(
                        busy = busy,
                        blocks =
                            if (busy) it.blocks
                            else
                                it.blocks.map { block ->
                                    if (block.streaming) block.copy(streaming = false) else block
                                },
                    )
                }
            "error" ->
                state.update {
                    val conversation = event.optString("conversation")
                    if (conversation.isNotEmpty() &&
                        (it.chatId != event.optString("chat") || it.ensembleChatId != conversation)
                    ) return@update it
                    val message = event.optString("message").ifBlank { defaultError() }
                    val agent =
                        AgentRole.entries.find { role ->
                                role.id == event.optString("agent")
                            } ?: it.generating
                    if (agent != null && (it.isGenerating(agent) || event.optBoolean("model_turn")))
                        it.copy(replyError = ReplyError(agent, message, event.optBoolean("preset_interview"),
                            event.optString("android_error_detail").takeIf(String::isNotBlank)))
                    else it.copy(error = message)
                }
            else -> return false
        }
        return true
    }
}
