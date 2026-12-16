package com.minirp.app.core

import android.content.Context
import androidx.annotation.StringRes
import com.minirp.app.R
import java.util.IllegalFormatException
import org.json.JSONObject

internal fun localizeCoreEvent(event: JSONObject, context: Context): JSONObject {
    val key = event.optString("message_key")
    val resource = messageResource(key) ?: return event
    val fields = listOf("message", "error", "notice").filter { event.has(it) && !event.isNull(it) }
    if (fields.isEmpty()) return event
    val args = event.optJSONArray("message_args")
    val localized = try {
        val strings = context.localizedAppContext()
        if (args == null || args.length() == 0) strings.getString(resource)
        else strings.getString(resource, *Array<Any?>(args.length()) { index -> args.opt(index) })
    } catch (_: IllegalFormatException) {
        return event
    }
    fields.forEach { field ->
        val detail = event.optString(field)
        val separateDetail = (key == "core_error_operation" || key == "preset_upgrade_detail") &&
            detail.isNotBlank() && detail != localized
        if (separateDetail && field == "message" && event.optBoolean("model_turn")) {
            event.put("android_error_detail", detail)
            event.put(field, localized)
        } else event.put(field, if (separateDetail) "$localized\n$detail" else localized)
    }
    return event
}

@StringRes
private fun messageResource(key: String): Int? = when (key) {
    "core_error_conversation_changed" -> R.string.core_error_conversation_changed
    "core_error_choose_chat" -> R.string.core_error_choose_chat
    "core_error_preset_changed" -> R.string.core_error_preset_changed
    "core_error_choose_preset" -> R.string.core_error_choose_preset
    "core_error_no_run" -> R.string.core_error_no_run
    "core_error_empty_reply" -> R.string.core_error_empty_reply
    "core_error_prompt" -> R.string.core_error_prompt
    "core_error_empty_message" -> R.string.core_error_empty_message
    "core_error_copilot_unavailable" -> R.string.core_error_copilot_unavailable
    "core_error_room_paused" -> R.string.core_error_room_paused
    "core_error_interaction_unavailable" -> R.string.core_error_interaction_unavailable
    "core_error_interaction_size" -> R.string.core_error_interaction_size
    "core_error_preset_setup" -> R.string.core_error_preset_setup
    "preset_upgrade_detail" -> R.string.preset_upgrade_detail
    "core_error_attachment_limit" -> R.string.core_error_attachment_limit
    "core_error_request_expired" -> R.string.core_error_request_expired
    "core_error_language" -> R.string.core_error_language
    "core_error_title_model" -> R.string.core_error_title_model
    "core_error_world_title_model" -> R.string.core_error_world_title_model
    "provider_authorization_failed" -> R.string.provider_authorization_failed
    "core_error_operation" -> R.string.core_error_operation
    else -> null
}
