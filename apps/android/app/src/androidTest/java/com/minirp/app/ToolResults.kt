package com.minirp.app

import org.json.JSONObject

/** A fixture model may receive an immediate tool response or its completion notification in a later request. */
internal fun List<JSONObject>.latestToolResult(): String? {
    val raw = lastOrNull { it.optString("role") == "tool" }?.optString("content").orEmpty()
    val receipt = runCatching { JSONObject(raw) }.getOrNull() ?: return raw
    if (receipt.optString("status") != "pending" || !receipt.has("hook")) return raw
    val hook = receipt.getString("hook")
    for (message in asReversed()) {
        val text = message.optString("content")
        if (!text.startsWith("Background tool completed.")) continue
        val result = JSONObject(text.substringAfter('\n'))
        if (result.optString("hook") == hook) return result.optString("result")
    }
    return null
}
