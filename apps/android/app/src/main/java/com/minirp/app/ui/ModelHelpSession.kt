package com.minirp.app.ui

import java.util.UUID
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject

internal class ModelHelpSession(
    private val canSend: () -> Boolean,
    private val appLocale: () -> String,
    private val command: (String, JSONObject.() -> Unit) -> Unit,
) {
    private val mutableState = MutableStateFlow<ModelHelpState?>(null)
    val state = mutableState.asStateFlow()

    fun open() {
        if (state.value == null) mutableState.value = ModelHelpState(UUID.randomUUID().toString())
    }

    fun send(input: String): Boolean {
        val current = state.value ?: return false
        val text = input.trim()
        if (current.turn != null || text.length !in 1..64_000 || !canSend()) return false
        val turn = UUID.randomUUID().toString()
        mutableState.value = current.copy(
            messages = current.messages + ModelHelpMessage("user-$turn", text, fromUser = true),
            turn = turn,
            failed = false,
        )
        command("model_help_send") {
            put("session", current.id)
            put("turn", turn)
            put("text", text)
            put("locale", appLocale())
        }
        return true
    }

    fun stop() {
        val current = state.value ?: return
        val turn = current.turn ?: return
        command("model_help_stop") { put("session", current.id).put("turn", turn) }
    }

    fun close(sessionId: String) {
        val current = state.value ?: return
        if (current.id != sessionId) return
        mutableState.value = null
        command("model_help_close") { put("session", current.id) }
    }

    fun receive(event: JSONObject) = mutableState.update { current ->
        val turn = current?.turn ?: return@update current
        if (current.id != event.optString("session") || turn != event.optString("turn")) return@update current
        val text = event.optString("text")
        if (event.optString("kind") == "model_help_delta") current.copy(partial = current.partial + text)
        else {
            val reply = text.ifBlank { current.partial }
            val messages = if (reply.isBlank()) current.messages
                else current.messages + ModelHelpMessage("assistant-$turn", reply)
            current.copy(messages = messages, partial = "", turn = null, failed = event.optString("status") == "failed")
        }
    }
}
