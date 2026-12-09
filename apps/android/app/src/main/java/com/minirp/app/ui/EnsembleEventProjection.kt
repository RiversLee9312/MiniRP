package com.minirp.app.ui

import android.os.SystemClock
import org.json.JSONObject

internal fun JSONObject.roomQuestion(previous: CopilotQuestion?) = optJSONObject("question")?.let { question ->
    val id = question.getString("id")
    val now = SystemClock.elapsedRealtime()
    previous?.takeIf { it.id == id } ?: CopilotQuestion(id, question.getString("question"),
        question.getJSONArray("options").objects().map { option ->
            CopilotChoice(option.getString("label"), option.optString("description"),
                option.optInt("label_reveal_ms"), option.optInt("description_reveal_ms"))
        }, question.optInt("reveal_ms"),
        now - question.optLong("reveal_elapsed_ms").coerceIn(0, (now - 1).coerceAtLeast(0)))
}

internal fun projectCopilotState(current: ChatState, event: JSONObject): ChatState {
    if (current.chatId != event.optString("chat") || current.preset != event.optString("preset")) return current
    val question = event.roomQuestion(current.copilot.question)
    val notice = event.optString("notice").ifBlank { null }
    val now = SystemClock.elapsedRealtime()
    val status = event.optString("status")
    val id = event.optString("status_id")
    val update = if (status.isBlank()) null else current.copilot.update?.takeIf { prior -> prior.id == id && prior.text == status }
        ?: CopilotUpdate(id, status, event.optString("status_style") == "full", event.optInt("status_reveal_ms"),
            now - event.optLong("status_elapsed_ms").coerceIn(0, (now - 1).coerceAtLeast(0)))
    val preview = event.optString("preview")
    val previewId = event.optString("preview_id")
    val previewUpdate = current.copilot.previewUpdate?.takeIf { prior -> prior.id == previewId && prior.text == preview }
        ?: event.optInt("preview_reveal_ms").takeIf { duration -> duration > 0 }?.let { duration ->
            CopilotUpdate(previewId, preview, false, duration,
                now - event.optLong("preview_elapsed_ms").coerceIn(0, (now - 1).coerceAtLeast(0)))
        }
    return current.copy(copilot = CopilotState(
        event.optBoolean("enabled"), question, event.optString("scene_name"),
        preview, event.optBoolean("working"), status,
        event.optBoolean("awaiting_status"), update, event.optBoolean("response_acknowledged"),
        waitingForCharacters = event.optBoolean("waiting_for_characters"),
        responseQueued = event.optBoolean("response_queued"),
        responseStarted = event.optBoolean("response_started", true),
        previewUpdate = previewUpdate,
    ), readinessStalled = event.optBoolean("readiness_stalled"), error = notice ?: current.error)
}

internal fun projectEnsembleChat(current: ChatState, event: JSONObject, loadedBlocks: List<TraceBlock>?): ChatState {
    if (current.chatId != event.optString("chat") || current.preset != event.optString("preset")) return current
    val conversation = event.optString("conversation")
    val selectedActivity = event.optJSONArray("activity")?.objects()?.mapNotNull(::decodeEnsembleActivity)
    return current.copy(
        ensembleChatId = conversation,
        ensembleCamera = event.optBoolean("copilot_camera"),
        ensembleBlocks = loadedBlocks.orEmpty(),
        ensemblePrivateParticipant = event.optString("private_participant")
            .takeUnless { event.isNull("private_participant") }.orEmpty(),
        ensembleActivity = if (conversation.isBlank() || selectedActivity == null) current.ensembleActivity
            else current.ensembleActivity.filterNot { active -> active.conversation == conversation } + selectedActivity,
    )
}

internal fun projectEnsembleActivity(current: ChatState, event: JSONObject): ChatState {
    if (current.chatId != event.optString("chat") || current.preset != event.optString("preset")) return current
    val activity = decodeEnsembleActivity(event) ?: return current
    val others = current.ensembleActivity.filterNot { existing ->
        existing.conversation == activity.conversation && existing.participant == activity.participant
    }
    return current.copy(ensembleActivity = if (event.optBoolean("running")) others + activity else others)
}

internal fun projectEnsembleChats(current: ChatState, event: JSONObject): ChatState {
    val preset = event.optString("preset")
    if (current.chatId != event.optString("chat") || (preset.isNotEmpty() && preset != current.preset)) return current
    return current.copy(
        ensembleChats =
            event.getJSONArray("items").objects().map(::decodeEnsembleChat),
        ensembleGroups = event.optJSONArray("groups")?.objects()?.map(::decodeEnsembleGroup) ?: current.ensembleGroups,
        ensembleActivity = current.ensembleActivity.filterNot { active ->
            active.conversation == event.optString("removed")
        },
    )
}
