package com.minirp.app.core

import com.minirp.app.data.AssetUrl

import java.io.ByteArrayOutputStream
import java.io.File
import java.io.OutputStream
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal class CoreAssetTransfers(
    private val query: suspend (JSONObject) -> JSONObject,
    private val send: (JSONObject) -> Unit,
    private val takeBinary: (String) -> ByteArray,
) {
    suspend fun readAsset(
        url: String,
        limit: Int,
        agent: String = "",
        attachment: JSONObject? = null,
    ): ByteArray =
        withContext(Dispatchers.IO) {
            val request = JSONObject().put("op", "asset_open").put("url", requireNotNull(AssetUrl.parse(url)).toJson())
                .put("agent", agent).put("attachment", attachment)
            val output = ByteArrayOutputStream()
            copyAsset(request, limit.toLong(), output)
            output.toByteArray()
        }

    internal suspend fun savePresetBackground(preset: String, url: String, frame: String, destination: File): String =
        withContext(Dispatchers.IO) {
            val request = JSONObject().put("op", "preset_background_open").put("preset", preset)
                .put("url", requireNotNull(AssetUrl.parse(url)).toJson())
                .put("frame", frame)
            destination.outputStream().buffered().use { copyAsset(request, 128L * 1024 * 1024, it) }
        }

    internal suspend fun readPresetAvatar(preset: String, participant: String, url: String): ByteArray =
        withContext(Dispatchers.IO) {
            val request = JSONObject().put("op", "preset_avatar_open").put("preset", preset)
                .put("participant", participant).put("url", requireNotNull(AssetUrl.parse(url)).toJson())
            readAvatar(request)
        }

    internal suspend fun readChatAvatar(preset: String, room: String, scene: String, url: String): ByteArray =
        withContext(Dispatchers.IO) {
            readAvatar(JSONObject().put("op", "chat_avatar_open").put("preset", preset).put("chat", room)
                .put("conversation", scene.takeIf(String::isNotEmpty)).put("url", requireNotNull(AssetUrl.parse(url)).toJson()))
        }

    private suspend fun readAvatar(request: JSONObject): ByteArray {
        val output = ByteArrayOutputStream()
        copyAsset(request, 4L * 1024 * 1024, output)
        return output.toByteArray()
    }

    private suspend fun copyAsset(request: JSONObject, limit: Long, output: OutputStream): String {
        return copyOpenedAsset(query(request).getJSONObject("result"), limit, output)
    }

    internal suspend fun displayAssetInfo(request: JSONObject): JSONObject =
        query(request).getJSONObject("result").also { closeAsset(it.getString("handle")) }

    internal suspend fun saveDisplayAsset(request: JSONObject, output: OutputStream) {
        copyAsset(request, Long.MAX_VALUE, output)
    }

    internal suspend fun openDisplayMedia(request: JSONObject, accepts: (String) -> Boolean): Pair<String, java.io.InputStream>? {
        val info = query(request).getJSONObject("result")
        val handle = info.getString("handle")
        val mime = info.getString("mimeType").substringBefore(';').trim().lowercase(java.util.Locale.ROOT)
        if (!accepts(mime)) {
            closeAsset(handle)
            return null
        }
        return mime to object : java.io.InputStream() {
            private var chunk = ByteArray(0)
            private var position = 0
            @Volatile private var ended = false

            override fun read(): Int {
                val one = ByteArray(1)
                return if (read(one, 0, 1) < 0) -1 else one[0].toInt() and 255
            }

            override fun read(buffer: ByteArray, offset: Int, length: Int): Int {
                if (length == 0) return 0
                if (ended) return -1
                try {
                    if (position == chunk.size) {
                        chunk = kotlinx.coroutines.runBlocking { pullAsset(handle) } ?: run {
                            close()
                            return -1
                        }
                        position = 0
                    }
                    val count = minOf(length, chunk.size - position)
                    chunk.copyInto(buffer, offset, position, position + count)
                    position += count
                    return count
                } catch (error: Exception) {
                    close()
                    throw java.io.IOException("Could not read the Asset.", error)
                }
            }

            override fun close() {
                if (ended) return
                ended = true
                closeAsset(handle)
            }
        }
    }

    private suspend fun pullAsset(handle: String): ByteArray? {
        val part = query(JSONObject().put("op", "asset_pull").put("handle", handle)).getJSONObject("result")
        return if (part.optBoolean("done")) null else takeBinary(part.getString("transfer"))
    }

    fun closeAsset(handle: String) = send(JSONObject().put("op", "asset_close").put("handle", handle))

    private suspend fun copyOpenedAsset(info: JSONObject, limit: Long, output: OutputStream): String {
        val stream = info.getString("handle")
        try {
            var total = 0L
            while (true) {
                val bytes = pullAsset(stream) ?: break
                total += bytes.size
                check(total <= limit) { "Asset exceeds the permitted size." }
                output.write(bytes)
            }
            return info.getString("mimeType")
        } finally {
            closeAsset(stream)
        }
    }
}
