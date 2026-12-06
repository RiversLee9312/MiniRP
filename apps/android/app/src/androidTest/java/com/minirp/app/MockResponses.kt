package com.minirp.app

import mockwebserver3.MockResponse
import org.json.JSONArray
import org.json.JSONObject

internal data class MockFunctionCall(val id: String, val name: String, val arguments: String)

internal fun responsesFixture(id: String, model: String, calls: List<MockFunctionCall> = emptyList(), text: String? = null): MockResponse {
    var sequence = 0
    val events = StringBuilder()
    fun emit(type: String, data: JSONObject) {
        data.put("type", type).put("sequence_number", sequence++)
        events.append("event: $type\ndata: $data\n\n")
    }
    fun response(status: String, output: JSONArray) = json("id" to "resp_$id", "object" to "response",
        "status" to status, "model" to model, "created_at" to 1, "output" to output)
    emit("response.created", json("response" to response("in_progress", JSONArray())))
    emit("response.in_progress", json("response" to response("in_progress", JSONArray())))
    val output = JSONArray()
    for ((index, entry) in calls.withIndex()) {
        val (callId, name, args) = entry
        val itemId = "fc_${id}_$index"
        fun function(status: String, arguments: String) = json("id" to itemId, "type" to "function_call",
            "call_id" to callId, "name" to name, "status" to status, "arguments" to arguments)
        emit("response.output_item.added", json("output_index" to index, "item" to function("in_progress", "")))
        emit("response.function_call_arguments.delta", json("output_index" to index, "item_id" to itemId, "delta" to args))
        emit("response.function_call_arguments.done", json("output_index" to index, "item_id" to itemId, "arguments" to args))
        val item = function("completed", args)
        emit("response.output_item.done", json("output_index" to index, "item" to item))
        output.put(item)
    }
    if (text != null) {
        val itemId = "msg_$id"
        fun message(status: String, content: JSONArray) = json("id" to itemId, "type" to "message",
            "role" to "assistant", "status" to status, "content" to content)
        val part = json("type" to "output_text", "text" to text, "annotations" to JSONArray(), "logprobs" to JSONArray())
        emit("response.output_item.added", json("output_index" to 0, "item" to message("in_progress", JSONArray())))
        emit("response.content_part.added", json("output_index" to 0, "content_index" to 0, "item_id" to itemId,
            "part" to json("type" to "output_text", "text" to "", "annotations" to JSONArray(), "logprobs" to JSONArray())))
        emit("response.output_text.delta", json("output_index" to 0, "content_index" to 0, "item_id" to itemId, "delta" to text))
        emit("response.output_text.done", json("output_index" to 0, "content_index" to 0, "item_id" to itemId, "text" to text))
        emit("response.content_part.done", json("output_index" to 0, "content_index" to 0, "item_id" to itemId, "part" to part))
        val item = message("completed", JSONArray().put(part))
        emit("response.output_item.done", json("output_index" to 0, "item" to item))
        output.put(item)
    }
    emit("response.completed", json("response" to response("completed", output)))
    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream").body(events.toString()).build()
}

private fun json(vararg fields: Pair<String, Any>) = JSONObject(mapOf(*fields))
