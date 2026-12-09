package com.minirp.app.ui

import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject

internal class WorkspaceRoomEvents(private val state: MutableStateFlow<ChatState>) {
    fun receive(event: JSONObject, loadedBlocks: List<TraceBlock>?): Boolean {
        when (event.optString("kind")) {
            "room_loading" -> receiveRoomLoading(event)
            "copilot_state" -> receiveCopilotState(event)
            "room_question" -> state.update {
                if (it.chatId == event.optString("chat") && it.preset == event.optString("preset"))
                    it.copy(roomQuestion = event.roomQuestion(it.roomQuestion), roomQuestionSpeaker = event.optString("speaker"))
                else it
            }
            "room_pause" -> state.update {
                if (it.chatId == event.optString("chat") && it.preset == event.optString("preset"))
                    it.copy(roomPaused = event.optBoolean("paused")) else it
            }
            "room_network" -> state.update {
                if (it.chatId != event.optString("chat") || it.preset != event.optString("preset")) return@update it
                it.copy(roomNetwork = when (event.optString("state")) {
                    "failed" -> RoomNetwork.Disconnected
                    "retrying" -> RoomNetwork.Reconnecting
                    else -> RoomNetwork.Connected
                })
            }
            "ensemble_chat_loaded" -> receiveEnsembleChat(event, loadedBlocks)
            "ensemble_activity" -> receiveEnsembleActivity(event)
            "ensemble_chats" -> receiveEnsembleChats(event)
            else -> return false
        }
        return true
    }

    private fun receiveRoomLoading(event: JSONObject) {
        val messages = event.optJSONArray("messages")?.let { List(it.length(), it::getString) }.orEmpty()
        val loading = if (event.optBoolean("value")) RoomLoading(
            event.getString("room"),
            event.getInt("ready"),
            event.getInt("total"),
            event.getDouble("progress").toFloat(),
            messages,
            declaredProgress = event.optBoolean("declared_progress"),
            creating = event.optBoolean("creating"),
        ) else null
        state.update { it.copy(roomLoading = loading) }
    }

    private fun receiveCopilotState(event: JSONObject) = state.update { projectCopilotState(it, event) }

    private fun receiveEnsembleChat(event: JSONObject, loadedBlocks: List<TraceBlock>?) = state.update { projectEnsembleChat(it, event, loadedBlocks) }

    private fun receiveEnsembleActivity(event: JSONObject) = state.update { projectEnsembleActivity(it, event) }

    private fun receiveEnsembleChats(event: JSONObject) = state.update { projectEnsembleChats(it, event) }

}
