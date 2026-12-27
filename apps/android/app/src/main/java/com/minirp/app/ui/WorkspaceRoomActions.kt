package com.minirp.app.ui

import com.minirp.app.core.CoreClient
import com.minirp.app.data.AttachmentStore
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal class WorkspaceRoomActions(
    private val state: StateFlow<ChatState>,
    private val attachments: AttachmentStore,
    private val client: suspend () -> CoreClient,
    private val appLocale: () -> String,
    private val command: (String, JSONObject.() -> Unit) -> Unit,
    private val report: (Exception) -> Unit,
) {
    suspend fun setPaused(room: String, paused: Boolean) {
        val current = state.value
        if (current.chatId != room || current.ensembleChats == null) return
        try {
            client().query(JSONObject().put("op", "set_room_paused").put("preset", current.preset)
                .put("chat", room).put("paused", paused))
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
        }
    }

    fun retryNetwork() = retryRoomOperation("retry_room_network")

    fun retryReadiness() = retryRoomOperation("retry_copilot_readiness")

    private fun retryRoomOperation(operation: String) {
        val current = state.value
        if (current.chatId.isEmpty()) return
        command(operation) {
            put("preset", current.preset)
            put("chat", current.chatId)
        }
    }

    fun display(room: String, conversation: String = "", followCopilot: Boolean = false) {
        val current = state.value
        val scenes = current.ensembleChats ?: return
        if (current.chatId != room || followCopilot && !current.copilot.enabled ||
            conversation.isNotBlank() && scenes.none { it.id == conversation }
        ) return
        command(if (followCopilot) "show_copilot" else "select_ensemble_chat") {
            put("preset", current.preset)
            put("chat", room)
            if (!followCopilot) put("conversation", conversation)
        }
    }

    suspend fun quickReply(preset: String, room: String, scene: String, text: String): Boolean {
        val current = state.value
        if (text.isBlank() || current.preset != preset || current.chatId != room || !current.canQuickReply(scene)) return false
        return submit(JSONObject().put("op", "message").put("agent", "chat").put("role", "user")
            .put("quick_reply", true).put("chat", room).put("preset", preset).put("conversation", scene)
            .put("text", text).put("locale", appLocale()), null, setOf("message_accepted"))
    }

    suspend fun sendCopilot(
        room: String, question: String = "", draft: ComposerSubmission? = null, optionId: String? = null,
    ): Boolean {
        val current = state.value
        if (!current.copilot.enabled || current.chatId != room || current.roomPaused ||
            (draft?.text.isNullOrBlank() && draft?.files.isNullOrEmpty() && draft?.quotes.isNullOrEmpty() && optionId == null)) return false
        if (question.isNotBlank()) {
            val input = JSONObject().put("op", "answer_room_question").put("chat", room).put("preset", current.preset)
                .put("question", question).put("locale", appLocale())
            if (optionId != null) input.put("optionId", optionId) else input.put("text", draft?.text.orEmpty())
            return submit(input, draft, setOf("copilot_input_accepted", "room_question_answered"))
        }
        val input = JSONObject().put("op", "copilot_input").put("chat", room).put("preset", current.preset)
            .put("question", "").put("text", draft?.text.orEmpty()).put("locale", appLocale())
        return submit(input, draft, setOf("copilot_input_accepted"))
    }

    suspend fun answerQuestion(question: CopilotQuestion, draft: ComposerSubmission, optionId: String?): Boolean {
        val current = state.value
        if (current.roomPaused || current.roomQuestion?.id != question.id ||
            draft.text.isBlank() && draft.files.isEmpty() && draft.quotes.isEmpty() && optionId == null) return false
        val input = JSONObject().put("op", "answer_room_question").put("chat", current.chatId)
            .put("preset", current.preset).put("question", question.id).put("locale", appLocale())
        if (optionId != null) input.put("optionId", optionId) else input.put("text", draft.text)
        return submit(input, draft, setOf("room_question_answered", "copilot_input_accepted"))
    }

    private suspend fun submit(input: JSONObject, draft: ComposerSubmission?, receipts: Set<String>): Boolean {
        return try {
            if (draft != null) {
                val files = attachments.import(draft.files, draft.pluginAttachment, emptyMap())
                draft.quotes.forEach { files.put(it.toJson()) }
                input.put("attachments", files)
            }
            client().query(input, timeoutMillis = null).optString("kind") in receipts
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
            false
        }
    }

    suspend fun setPresence(room: String, conversation: String, join: Boolean, note: String): Boolean {
        val current = state.value
        if (current.chatId != room || current.copilot.enabled) return false
        return try {
            client().query(JSONObject().put("op", "set_ensemble_presence").put("preset", current.preset)
                .put("chat", room).put("conversation", conversation).put("join", join).put("note", note))
            true
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            report(error)
            false
        }
    }

    suspend fun archivedChats(preset: String, room: String): List<EnsembleChat> =
        queryArchive(preset, room).getJSONArray("items").objects().map(::decodeEnsembleChat)

    suspend fun archivedHistory(preset: String, room: String, chat: String, before: String? = null): ArchivedHistoryPage {
        val response = queryArchive(preset, room, chat, before)
        return withContext(Dispatchers.Default) {
            ArchivedHistoryPage(response.getJSONArray("blocks").decodeTranscript(),
                response.optString("before").takeUnless { response.isNull("before") })
        }
    }

    private suspend fun queryArchive(preset: String, room: String, chat: String = "", before: String? = null): JSONObject =
        client().query(JSONObject().put("op", "ensemble_archive").put("preset", preset)
            .put("room", room).put("conversation", chat).put("before", before).put("locale", appLocale()))

    suspend fun copilotHistory(room: String, trace: Boolean, before: Int?): JSONObject {
        val current = state.value
        check(current.chatId == room)
        return client().query(JSONObject().put("op", "copilot_history").put("preset", current.preset)
            .put("chat", room).put("trace", trace).put("before", before).put("locale", appLocale()))
    }

    suspend fun memberTrace(room: String, participant: String): List<TraceBlock> {
        val current = state.value
        check(current.chatId == room)
        val response = client().query(
            JSONObject().put("op", "ensemble_member_trace")
                .put("preset", current.preset).put("chat", room).put("participant", participant)
        )
        return withContext(Dispatchers.Default) {
            response.optJSONArray("blocks")?.objects().orEmpty()
                .map { decodeBlock(it).copy(running = it.optBoolean("running")).deferMarkdown() }
        }
    }
}
