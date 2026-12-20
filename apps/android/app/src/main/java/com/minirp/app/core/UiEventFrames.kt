package com.minirp.app.core

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONArray
import org.json.JSONObject

private fun JSONObject.isStreamingDelta() = when (optString("kind")) {
    "delta", "open_ui_delta", "model_help_delta" -> true
    else -> false
}

private fun JSONObject.matchesDelta(next: JSONObject): Boolean {
    val kind = optString("kind")
    val blockKey = if (kind == "model_help_delta") "turn" else "block"
    return kind == next.optString("kind") && optString(blockKey) == next.optString(blockKey) &&
        optString("type") == next.optString("type")
}

/** Coalesce adjacent deltas in the existing native batch. */
internal fun JSONArray.coalescedDeltas(): List<JSONObject> = buildList {
    var index = 0
    while (index < length()) {
        val event = getJSONObject(index++)
        if (event.isStreamingDelta()) {
            val text = StringBuilder(event.optString("text"))
            while (index < length()) {
                val next = getJSONObject(index)
                if (!event.matchesDelta(next)) break
                text.append(next.optString("text"))
                index++
            }
            event.put("text", text.toString())
        }
        add(event)
    }
}

/** Keep one pending adjacent delta across native wakes. Boundaries are sent in order. */
internal class UiEventFrames(private val scope: CoroutineScope, private val output: Channel<JSONObject>) {
    private val gate = Mutex()
    private var event: JSONObject? = null
    private var text = StringBuilder()
    private var count = 0
    private var timer: Job? = null

    suspend fun publish(next: JSONObject) = gate.withLock {
        val pending = event
        if (pending != null && next.isStreamingDelta() && pending.matchesDelta(next) && count < 100) {
            text.append(next.optString("text"))
            count++
            return@withLock
        }
        flushLocked()
        if (!next.isStreamingDelta()) {
            output.send(next)
            return@withLock
        }
        event = next
        text = StringBuilder(next.optString("text"))
        count = 1
        timer = scope.launch(Dispatchers.IO) {
            delay(16)
            gate.withLock {
                timer = null
                flushLocked()
            }
        }
    }

    suspend fun flush() = gate.withLock { flushLocked() }

    private fun flushLocked() {
        timer?.cancel()
        timer = null
        val pending = event ?: return
        pending.put("text", text.toString())
        // CoreClient owns the existing unbounded channel and closes it only
        // after its owner has joined. Frame publication never waits for UI.
        output.trySend(pending).getOrThrow()
        event = null
        text = StringBuilder()
        count = 0
    }
}
