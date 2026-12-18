package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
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
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class NativeMediaToolsTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun agentProbesAndTranscodesAuthorizedAssets() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val attachments = directory.resolve("workspace/attachments").apply { mkdirs() }
        val id = UUID.randomUUID().toString()
        val input = "minirp://assets/minirp.attachments/$id"
        val wave = ByteBuffer.allocate(44 + 3200).order(ByteOrder.LITTLE_ENDIAN)
            .put("RIFF".toByteArray()).putInt(3236).put("WAVEfmt ".toByteArray()).putInt(16)
            .putShort(1).putShort(1).putInt(16000).putInt(32000).putShort(2).putShort(16)
            .put("data".toByteArray()).putInt(3200).array()
        val file = attachments.resolve(id).apply { writeBytes(wave) }
        val frameId = UUID.randomUUID().toString()
        val frames = "minirp://assets/minirp.attachments/$frameId"
        attachments.resolve(frameId).writeBytes(ByteArray(16 * 16 * 3 / 2 * 4) { 128.toByte() })
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val round = AtomicInteger()
        val failure = AtomicReference<Throwable>()
        var destination = ""
        var video = ""

        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val model = JSONObject(checkNotNull(request.body).utf8())
                    fun tool(name: String, args: JSONObject) = CodeModeFixture.delta("media-${round.get()}", name, args)
                    fun activate(name: String) = tool("activateSkill", JSONObject().put("name", name))
                    fun result(): JSONObject {
                        val messages = model.getJSONArray("messages")
                        val last = (0 until messages.length()).map(messages::getJSONObject).last { it.optString("role") == "tool" }
                        return JSONObject(last.getString("content"))
                    }
                    fun probeArguments(url: String, grant: Boolean) =
                        JSONObject().put("args", JSONArray(listOf("-v", "error", "-show_entries", "stream=sample_rate", "-of", "json", url)))
                            .put("readAssets", if (grant) CodeModeFixture.assetUrls(url) else JSONArray())
                    fun probe(url: String) = tool("FFprobe", probeArguments(url, grant = true))
                    fun sampleRate(): String {
                        val reply = result()
                        assertEquals(reply.toString(), 0, reply.getInt("exitCode"))
                        assertTrue(CodeModeFixture.assetHref(reply.getJSONObject("assetUrl")).startsWith("minirp://assets/"))
                        return JSONObject(reply.getString("output")).getJSONArray("streams").getJSONObject(0).getString("sample_rate")
                    }
                    val delta = if ((model.optJSONArray("tools")?.length() ?: 0) == 0) JSONObject().put("content", "Media fixture")
                    else when (round.getAndIncrement()) {
                        0 -> activate("FFprobe")
                        1 -> {
                            val names = CodeModeFixture.activeSkills(model)
                            assertTrue("FFprobe" in names)
                            assertFalse("FFmpeg" in names)
                            probe(input)
                        }
                        2 -> {
                            assertEquals("16000", sampleRate())
                            activate("Assets")
                        }
                        3 -> tool("exec", JSONObject().put("code", CodeModeFixture.createFile("output.wav", "audio/wav")))
                        4 -> {
                            destination = CodeModeFixture.assetHref(result().getJSONObject("url"))
                            activate("FFmpeg")
                        }
                        5 -> tool("FFmpeg", JSONObject().put("args", JSONArray(listOf("-nostdin", "-v", "error", "-y",
                            "-i", input, "-ar", "8000", "-c:a", "pcm_s16le", "-f", "wav", destination)))
                            .put("readAssets", CodeModeFixture.assetUrls(input)).put("writeAssets", CodeModeFixture.assetUrls(destination)))
                        6 -> {
                            val reply = result()
                            assertEquals(reply.toString(), 0, reply.getInt("exitCode"))
                            assertEquals(destination, CodeModeFixture.assetHref(reply.getJSONArray("writtenAssets").getJSONObject(0)))
                            probe(destination)
                        }
                        7 -> {
                            assertEquals("8000", sampleRate())
                            val arguments = probeArguments(file.absolutePath, grant = false)
                            tool("exec", JSONObject().put("code", """
                                try { return await (await api.Skills.open('FFprobe')).run($arguments); }
                                catch (error) { return error.toolResult; }
                            """.trimIndent()))
                        }
                        8 -> {
                            val diagnostic = result().getJSONObject("diagnostic")
                            assertEquals("run", diagnostic.getString("tool"))
                            assertEquals("command_failed", diagnostic.getString("code"))
                            assertTrue(diagnostic.getJSONObject("details").getInt("exit_code") != 0)
                            tool("exec", JSONObject().put("code", CodeModeFixture.createFile("output.mp4", "video/mp4")))
                        }
                        9 -> {
                            video = CodeModeFixture.assetHref(result().getJSONObject("url"))
                            tool("FFmpeg", JSONObject().put("args", JSONArray(listOf("-nostdin", "-v", "error", "-y",
                                "-f", "rawvideo", "-pixel_format", "yuv420p", "-video_size", "16x16", "-framerate", "4",
                                "-i", frames, "-c:v", "libx264", "-pix_fmt", "yuv420p", "-f", "mp4", video)))
                                .put("readAssets", CodeModeFixture.assetUrls(frames)).put("writeAssets", CodeModeFixture.assetUrls(video)))
                        }
                        10 -> {
                            val reply = result()
                            assertEquals(reply.toString(), 0, reply.getInt("exitCode"))
                            assertEquals(video, CodeModeFixture.assetHref(reply.getJSONArray("writtenAssets").getJSONObject(0)))
                            tool("FFprobe", JSONObject().put("args",
                                JSONArray(listOf("-v", "error", "-show_entries", "stream=codec_name,width,height", "-of", "json", video)))
                                .put("readAssets", CodeModeFixture.assetUrls(video)))
                        }
                        11 -> {
                            val reply = result()
                            assertEquals(reply.toString(), 0, reply.getInt("exitCode"))
                            val stream = JSONObject(reply.getString("output")).getJSONArray("streams").getJSONObject(0)
                            assertEquals("h264", stream.getString("codec_name"))
                            assertEquals(16, stream.getInt("width"))
                            assertEquals(16, stream.getInt("height"))
                            JSONObject().put("content", "Media verified")
                        }
                        else -> error("Unexpected model request.")
                    }
                    val event = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream").body("data: $event\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
            CoreClient(context, scope, seedDefaultPreset = true).use { core ->
                try {
                    core.send(JSONObject().put("op", "configure").put("provider",
                        JSONObject().put("url", providerEndpoint(server.url("/v1").toString())).put("model", "fixture")))
                    core.send(JSONObject().put("op", "message").put("text", "Inspect the audio and encode these video frames.")
                        .put("attachments", JSONArray()
                            .put(JSONObject().put("id", id).put("name", "input.wav").put("mime", "audio/wav"))
                            .put(JSONObject().put("id", frameId).put("name", "frames.yuv").put("mime", "application/octet-stream"))))
                    val answer = withTimeout(60_000) {
                        core.events.first {
                            failure.get()?.let { error -> throw AssertionError("Native media fixture failed", error) }
                            check(it.optString("kind") != "error") { it.toString() }
                            it.optString("kind") == "completed"
                        }
                    }
                    assertEquals("Media verified", answer.getString("text"))
                } finally {
                    scope.cancel()
                }
            }
        }
    }

    @Test
    fun pluginTemporaryAgentRunsBothNativeMediaTools() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val variant = "test.temporary_media"
        val files = mapOf(
            "manifest.library" to fixtureManifest(directory, """
                {
                  "id": "temporary-media-test", "packageName": "$variant", "name": "Temporary media fixture",
                  "apiVersion": 2, "entry": "index.js", "permissions": ["harness.write"],
                  "actions": { "handlers": { "verify": "verify" } },
                  "assets": [{ "id": "result", "type": "dynamic", "mimeType": "text/plain", "accessibility": "public",
                    "handler": { "handler": "verify" } }]
                }
            """.trimIndent()),
            "index.js" to """
                globalThis.handlers = {
                    async verify(_event, api) {
                        const { id } = await api.Sessions.createTemporarySession();
                        try {
                            const { text } = await api.Sessions.runTemporary({ id, text: "Check both media versions." });
                            return Uint8Array.from(text, character => character.charCodeAt(0));
                        } finally {
                            await api.Sessions.closeTemporary({ id });
                        }
                    },
                };
            """.trimIndent().toByteArray(),
        )
        val archive = writeSignedPlugin(directory.resolve("workspace"), UUID.randomUUID().toString(),
            "temporary-media-test", files, directory.resolve("temporary-media-test.plugin"))
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val round = AtomicInteger()
        val failure = AtomicReference<Throwable>()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val model = JSONObject(checkNotNull(request.body).utf8())
                    val names = CodeModeFixture.activeSkills(model)
                    fun call(name: String, args: JSONObject) = CodeModeFixture.delta("temporary-media-${round.get()}", name, args)
                    fun version(name: String) = call(name, JSONObject().put("args", JSONArray(listOf("-version"))))
                    fun result(): JSONObject {
                        val messages = model.getJSONArray("messages")
                        val last = (0 until messages.length()).map(messages::getJSONObject).last { it.optString("role") == "tool" }
                        return JSONObject(last.getString("content")).also { assertEquals(it.toString(), 0, it.getInt("exitCode")) }
                    }
                    val delta = when (round.getAndIncrement()) {
                        0 -> call("activateSkill", JSONObject().put("name", "FFprobe"))
                        1 -> {
                            assertTrue("FFprobe" in names)
                            assertFalse("FFmpeg" in names)
                            version("FFprobe")
                        }
                        2 -> {
                            assertTrue(result().getString("output").contains("--enable-libx264"))
                            call("activateSkill", JSONObject().put("name", "FFmpeg"))
                        }
                        3 -> {
                            assertTrue("FFmpeg" in names)
                            version("FFmpeg")
                        }
                        4 -> {
                            assertTrue(CodeModeFixture.assetHref(result().getJSONObject("assetUrl")).startsWith("minirp://assets/"))
                            JSONObject().put("content", "Temporary media verified")
                        }
                        else -> error("Unexpected model request.")
                    }
                    val event = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream").body("data: $event\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            CoreClient(context, scope, seedDefaultPreset = true).use { core ->
                try {
                    core.send(JSONObject().put("op", "configure").put("provider",
                        JSONObject().put("url", providerEndpoint(server.url("/v1").toString())).put("model", "fixture")))
                    core.query(JSONObject().put("op", "plugin_install").put("path", archive.path))
                    val result = try {
                        withTimeout(60_000) { core.readAsset("minirp://assets/$variant/result", 4096) }
                    } catch (error: Exception) {
                        throw AssertionError("Temporary media fixture failed", failure.get() ?: error)
                    }
                    assertEquals("Temporary media verified", result.toString(Charsets.UTF_8))
                } finally {
                    scope.cancel()
                }
            }
        }
    }
}
