package com.minirp.app.ui

import com.minirp.app.core.TurnProtection
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject

internal class WorkspaceTurnEvents(
    private val state: MutableStateFlow<ChatState>,
    private val protection: TurnProtection?,
    private val defaultError: () -> String,
) {
    suspend fun trackProtection(event: JSONObject) {
        when (event.optString("kind")) {
            "generating" -> {
                protection?.turnChanged(
                    "conversation:${event.optString("agent")}",
                    running = event.optBoolean("value"),
                    interrupted = event.optBoolean("interrupted"),
                    userInitiated = event.optBoolean("user_initiated"),
                )
            }
            "plugin_agent_status" -> {
                val run = event.optString("plugin_run")
                val status = event.optString("status")
                if (run.isNotBlank()) {
                    protection?.turnChanged(
                        run,
                        running = status == "running",
                        interrupted = status == "failed",
                        userInitiated = false,
                    )
                }
            }
        }
    }

    fun receive(event: JSONObject): Boolean {
        when (event.optString("kind")) {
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
                    it.copy(recoverableRuns = recovery)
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
