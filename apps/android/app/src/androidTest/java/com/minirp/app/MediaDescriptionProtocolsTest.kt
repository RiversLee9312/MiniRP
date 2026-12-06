package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.graphics.Bitmap
import android.util.Base64
import androidx.test.core.app.ApplicationProvider
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.CoreClient
import java.net.InetAddress
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.UUID
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class MediaDescriptionProtocolsTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun defaultDescriptionsCrossEveryChatAndImageProtocolWithBothAudioProtocols() = runBlocking<Unit> {
        requireQa()
        for (chat in Wire.entries)
            for (image in Wire.entries)
                for (audio in listOf(Wire.OpenAi, Wire.Gemini))
                    scenario(chat, image, audio)
    }

    @Test
    fun defaultsAndOverridesHandleKnownCapabilitiesAndUnavailableRoutes() = runBlocking<Unit> {
        requireQa()
        scenario(Wire.OpenAi, Wire.Responses, Wire.Gemini, listOf("text"))
        scenario(Wire.OpenAi, Wire.Responses, Wire.Gemini, listOf("text", "image", "audio"), imageRuns = false, audioRuns = false)
        scenario(Wire.OpenAi, Wire.Responses, Wire.Gemini, listOf("text", "image", "audio"), override = true)
        scenario(Wire.Responses, Wire.Ollama, Wire.OpenAi, listOf("text"), override = false, imageRuns = false, audioRuns = false)
        scenario(Wire.Gemini, Wire.OpenAi, Wire.OpenAi, configureDescriptions = false, imageRuns = false, audioRuns = false)
        scenario(Wire.Anthropic, Wire.OpenAi, Wire.Responses, audioRuns = false, audioUnavailable = true)
        scenario(Wire.Ollama, Wire.Anthropic, Wire.Gemini, failAudio = true, audioUnavailable = true)
        scenario(Wire.Responses, Wire.OpenAi, Wire.OpenAi, convertRecording = true)
    }

    private fun requireQa() {
        assumeTrue(ApplicationProvider.getApplicationContext<Context>().packageName.endsWith(".qa"))
    }

    private suspend fun scenario(
        chat: Wire,
        image: Wire,
        audio: Wire,
        capabilities: List<String>? = null,
        override: Boolean? = null,
        configureDescriptions: Boolean = true,
        imageRuns: Boolean = true,
        audioRuns: Boolean = true,
        failAudio: Boolean = false,
        audioUnavailable: Boolean = false,
        convertRecording: Boolean = false
    ) {
        val case = "$chat / $image / $audio / $capabilities / override=$override"
        val directory = temporary.newFolder()
        val attachments = directory.resolve("workspace/attachments").apply { mkdirs() }
        val imageId = UUID.randomUUID().toString()
        val audioId = UUID.randomUUID().toString()
        val bitmap = Bitmap.createBitmap(3, 2, Bitmap.Config.ARGB_8888)
        val imageFile = attachments.resolve(imageId)
        try {
            imageFile.outputStream().use { check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)) }
        } finally {
            bitmap.recycle()
        }
        val wave = ByteBuffer.allocate(3244).order(ByteOrder.LITTLE_ENDIAN)
            .put("RIFF".toByteArray()).putInt(3236).put("WAVEfmt ".toByteArray()).putInt(16)
            .putShort(1).putShort(1).putInt(16000).putInt(32000).putShort(2).putShort(16)
            .put("data".toByteArray()).putInt(3200).array()
        val audioFile = attachments.resolve(audioId)
        if (convertRecording) {
            val assets = InstrumentationRegistry.getInstrumentation().context.assets
            assets.open("asset-responses/recording.m4a").use { source ->
                audioFile.outputStream().use { source.copyTo(it) }
            }
        } else audioFile.writeBytes(wave)
        val imageData = Base64.encodeToString(imageFile.readBytes(), Base64.NO_WRAP)
        val audioData = Base64.encodeToString(wave, Base64.NO_WRAP)
        val failure = AtomicReference<Throwable>()
        val imageRequests = AtomicInteger()
        val audioRequests = AtomicInteger()
        val chatRequests = AtomicInteger()

        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val role = request.url.pathSegments.first()
                    val wire = when (role) {
                        "chat" -> chat
                        "vision" -> image
                        "audio" -> audio
                        else -> error("Unexpected request role.")
                    }
                    assertEquals("POST", request.method)
                    assertEquals("/$role/${wire.path(role)}", request.url.encodedPath)
                    if (wire == Wire.Gemini) assertEquals("sse", request.url.queryParameter("alt"))
                    else {
                        assertEquals(role, body.getString("model"))
                        assertTrue(body.getBoolean("stream"))
                    }
                    val user = wire.users(body)
                    if (role != "chat") {
                        assertTrue(user.any { wire.text(it).contains("Describe the attachment.") })
                        assertFalse(body.toString().contains(MainInput))
                        assertFalse(body.has("tools"))
                        val isImage = role == "vision"
                        val media = wire.media(user.last(), isImage)
                        if (!isImage && convertRecording) {
                            val bytes = Base64.decode(media, Base64.NO_WRAP)
                            assertTrue("Converted recording contains no audio", bytes.size > 44)
                            assertEquals("RIFF", String(bytes, 0, 4, Charsets.US_ASCII))
                            assertEquals("WAVE", String(bytes, 8, 4, Charsets.US_ASCII))
                        } else assertEquals(if (isImage) imageData else audioData, media)
                        val requestNumber = if (isImage) imageRequests.incrementAndGet() else audioRequests.incrementAndGet()
                        if (!isImage && failAudio) MockResponse.Builder().code(422)
                            .setHeader("Content-Type", "application/json").body("""{"error":{"message":"Synthetic provider failure"}}""").build()
                        else wire.reply(role, requestNumber, if (isImage) ImageDescription else AudioDescription)
                    } else {
                        val text = user.map(wire::text).single { MainInput in it }
                        assertEquals(case, imageRuns, ImageDescription in text)
                        assertEquals(case, audioRuns && !failAudio, AudioDescription in text)
                        assertEquals(case, audioUnavailable, "\"status\":\"unavailable\"" in text)
                        assertEquals(case, convertRecording, "Opening audio excerpt (up to 30 seconds)" in text)
                        assertFalse("Synthetic provider failure" in text)
                        for (id in listOf(imageId, audioId)) assertTrue("minirp://assets/minirp.attachments/$id" in text)
                        assertFalse(body.toString().contains(imageData))
                        assertFalse(body.toString().contains(audioData))
                        wire.reply(role, chatRequests.incrementAndGet(), "Descriptions verified")
                    }
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Fixture assertion failed").build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            fun provider(role: String, wire: Wire, modalities: List<String>?) = json(
                "url" to server.url("/$role").toString(), "model" to role, "protocol" to wire.protocol,
                "background_compaction" to false
            ).also { if (modalities != null) it.put("input_modalities", JSONArray(modalities)) }
            val main = provider("chat", chat, capabilities)
            if (override != null) main.put("describe_images", override).put("describe_audio", override)
            val agents = json("title" to JSONObject())
            if (configureDescriptions) agents.put("image_description", provider("vision", image, listOf("image")))
                .put("audio_description", provider("audio", audio, listOf("audio")))
            val app = ApplicationProvider.getApplicationContext<Context>()
            val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
            try {
                CoreClient(context, scope, seedDefaultPreset = true).use { core ->
                    core.send(json("op" to "configure", "provider" to main, "agents" to agents))
                    suspend fun turn(input: String, files: JSONArray = JSONArray()) {
                        core.send(json("op" to "message", "text" to input, "attachments" to files))
                        val answer = withTimeout(20_000) {
                            core.events.first {
                                failure.get()?.let { cause -> throw AssertionError(case, cause) }
                                check(it.optString("kind") != "error") { it.optString("message") }
                                it.optString("kind") == "completed" && it.optString("agent") == "chat"
                            }
                        }
                        assertEquals(case, "Descriptions verified", answer.getString("text"))
                    }
                    val recording = if (convertRecording) json("id" to audioId, "name" to "recording.m4a", "mime" to "audio/mp4")
                        else json("id" to audioId, "name" to "silence.wav", "mime" to "audio/wav")
                    turn(MainInput, JSONArray().put(json("id" to imageId, "name" to "square.png", "mime" to "image/png")).put(recording))
                    turn("Continue using the previous descriptions.")
                }
                assertEquals(case, if (imageRuns) 1 else 0, imageRequests.get())
                assertEquals(case, if (audioRuns) 1 else 0, audioRequests.get())
                assertEquals(case, 2, chatRequests.get())
            } finally {
                scope.cancel()
            }
        }
    }

    private enum class Wire(val protocol: String) {
        OpenAi("openai"), Responses("responses"), Anthropic("anthropic"), Gemini("gemini"), Ollama("ollama");

        fun path(model: String) = when (this) {
            OpenAi -> "chat/completions"
            Responses -> "responses"
            Anthropic -> "messages"
            Gemini -> "models/$model:streamGenerateContent"
            Ollama -> "api/chat"
        }

        fun users(body: JSONObject): List<JSONObject> = body.getJSONArray(when (this) {
            Responses -> "input"
            Gemini -> "contents"
            else -> "messages"
        }).objects().filter { it.optString("role") == "user" }

        fun text(user: JSONObject): String = when (this) {
            Gemini -> user.getJSONArray("parts").objects().joinToString("\n") { it.optString("text") }
            else -> user.optJSONArray("content")?.objects()?.joinToString("\n") { it.optString("text") } ?: user.getString("content")
        }

        fun media(user: JSONObject, image: Boolean): String {
            val mime = if (image) "image/png" else "audio/wav"
            return when (this) {
                OpenAi -> user.getJSONArray("content").getJSONObject(1).let { part ->
                    if (image) {
                        assertEquals("image_url", part.getString("type"))
                        part.getJSONObject("image_url").getString("url").requireData(mime)
                    } else {
                        assertEquals("input_audio", part.getString("type"))
                        part.getJSONObject("input_audio").also { assertEquals("wav", it.getString("format")) }.getString("data")
                    }
                }
                Responses -> user.getJSONArray("content").getJSONObject(1).also {
                    assertTrue(image)
                    assertEquals("input_image", it.getString("type"))
                }.getString("image_url").requireData(mime)
                Anthropic -> user.getJSONArray("content").getJSONObject(1).also {
                    assertTrue(image)
                    assertEquals("image", it.getString("type"))
                }.getJSONObject("source").also {
                    assertEquals("base64", it.getString("type"))
                    assertEquals(mime, it.getString("media_type"))
                }.getString("data")
                Gemini -> user.getJSONArray("parts").getJSONObject(1).getJSONObject("inlineData").also {
                    assertEquals(mime, it.getString("mimeType"))
                }.getString("data")
                Ollama -> user.getJSONArray("images").getString(0).also { assertTrue(image) }
            }
        }

        fun reply(model: String, ordinal: Int, text: String): MockResponse {
            val id = "${model}_$ordinal"
            val message = json("role" to "assistant", "content" to text)
            return when (this) {
                Responses -> responsesFixture(id, model, text = text)
                OpenAi -> sse(json("id" to "chatcmpl_$id", "object" to "chat.completion.chunk", "model" to model,
                    "choices" to JSONArray().put(json("index" to 0, "delta" to message))),
                    json("id" to "chatcmpl_$id", "object" to "chat.completion.chunk", "model" to model,
                        "choices" to JSONArray().put(json("index" to 0, "delta" to JSONObject(), "finish_reason" to "stop"))), done = true)
                Anthropic -> sse(
                    json("type" to "message_start", "message" to json("id" to "msg_$id", "type" to "message",
                        "role" to "assistant", "model" to model, "content" to JSONArray(), "usage" to json("input_tokens" to 20))),
                    json("type" to "content_block_start", "index" to 0, "content_block" to json("type" to "text", "text" to "")),
                    json("type" to "content_block_delta", "index" to 0, "delta" to json("type" to "text_delta", "text" to text)),
                    json("type" to "content_block_stop", "index" to 0),
                    json("type" to "message_delta", "delta" to json("stop_reason" to "end_turn"), "usage" to json("output_tokens" to 6)),
                    json("type" to "message_stop")
                )
                Gemini -> sse(json("candidates" to JSONArray().put(json("index" to 0, "finishReason" to "STOP",
                    "content" to json("role" to "model", "parts" to JSONArray().put(json("text" to text)))))))
                Ollama -> MockResponse.Builder().setHeader("Content-Type", "application/x-ndjson")
                    .body(json("model" to model, "message" to message, "done" to false).toString() + "\n" +
                        json("model" to model, "message" to json("role" to "assistant", "content" to ""),
                            "done" to true, "done_reason" to "stop") + "\n").build()
            }
        }
    }

    companion object {
        private const val MainInput = "Private conversation request"
        private const val ImageDescription = "A small square."
        private const val AudioDescription = "A short silent recording."

        private fun JSONArray.objects() = (0 until length()).map(::getJSONObject)
        private fun json(vararg fields: Pair<String, Any>) = JSONObject(mapOf(*fields))
        private fun String.requireData(mime: String): String {
            val prefix = "data:$mime;base64,"
            assertTrue(startsWith(prefix))
            return removePrefix(prefix)
        }
        private fun sse(vararg events: JSONObject, done: Boolean = false): MockResponse =
            MockResponse.Builder().setHeader("Content-Type", "text/event-stream").body(buildString {
                for (event in events) {
                    if (event.has("type")) append("event: ").append(event.getString("type")).append('\n')
                    append("data: ").append(event).append("\n\n")
                }
                if (done) append("data: [DONE]\n\n")
            }).build()
    }
}
