package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.util.Log
import androidx.test.core.app.ApplicationProvider
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.CoreClient
import java.io.File
import java.util.UUID
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.first
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test

class NativeRunRecoveryTest {
    @Test
    fun leaveRunInFlightForProcessKill() = runBlocking<Unit> {
        val (context, preset) = fixture()
        File(context.filesDir, "workspace/presets").apply { mkdirs() }.resolve("$preset.json")
            .writeText("""{"name":"Run recovery fixture"}""")
        MockWebServer().use { server ->
            val args = JSONObject().put("code", CodeModeFixture.editPreset("doc.subtitle = ${JSONObject.quote(Subtitle)};"))
            server.enqueue(stream(CodeModeFixture.delta("committed-subtitle", "exec", args)))
            server.enqueue(stream(JSONObject().put("reasoning_content", Thought), keepOpen = true))
            server.start()
            val scope = CoroutineScope(Dispatchers.IO + SupervisorJob())
            CoreClient(context, scope).use { core ->
                configure(core, server)
                core.query(JSONObject().put("op", "open_preset").put("preset", preset))
                val shown = async(start = CoroutineStart.UNDISPATCHED) {
                    withTimeout(20_000) { core.events.first { it.optString("kind") == "delta" && it.optString("text") == Thought } }
                }
                core.send(JSONObject().put("op", "message").put("agent", "preset").put("preset", preset).put("text", Input))
                shown.await()
                assertTrue(context.filesDir.resolve("workspace/preset_sessions/$preset/run-trace.jsonl").isFile)
                Log.i("MiniRPRunRecovery", "TRACE_DURABLE_FORCE_STOP_NOW")
                try { delay(60_000) } finally { scope.cancel() }
                fail("The host must force-stop the isolated test package before the model stream finishes.")
            }
        }
    }

    @Test
    fun reopenAfterProcessKillAndResume() = runBlocking<Unit> {
        val (context, preset) = fixture()
        MockWebServer().use { server ->
            server.enqueue(stream(JSONObject().put("content", "The saved edit has been completed.")))
            server.start()
            val scope = CoroutineScope(Dispatchers.IO + SupervisorJob())
            try {
                CoreClient(context, scope).use { core ->
                    configure(core, server)
                    val recovery = async(start = CoroutineStart.UNDISPATCHED) {
                        withTimeout(20_000) { core.events.first { it.optString("kind") == "run_recovery" && it.optBoolean("available") } }
                    }
                    val open = JSONObject().put("op", "open_preset").put("preset", preset)
                    val before = core.query(open)
                    val oldBlocks = before.getJSONArray("blocks").objects()
                    assertEquals(1, oldBlocks.count { it.optString("content") == Input })
                    assertTrue(oldBlocks.any { it.optString("reasoning") == Thought && it.optBoolean("interrupted") })
                    // exec is journalled as a model call. The visible trace shows the
                    // actual ContainerFS operations performed by the program.
                    val operations = oldBlocks.filter { it.optString("tool").isNotBlank() }
                    assertEquals(listOf("getFile", "open", "close"), operations.map { it.getString("tool") })
                    assertFalse(operations.any { it.optBoolean("running") })
                    assertEquals("preset", recovery.await().getString("agent"))
                    val complete = async(start = CoroutineStart.UNDISPATCHED) {
                        withTimeout(20_000) { core.events.first { it.optString("kind") == "completed" && it.optString("agent") == "preset" } }
                    }
                    core.send(JSONObject().put("op", "resume_run").put("agent", "preset").put("preset", preset))
                    complete.await()
                    val body = checkNotNull(server.takeRequest().body).utf8()
                    val messages = JSONObject(body).getJSONArray("messages").objects()
                    assertEquals(1, messages.count { it.optString("content") == Input })
                    val receipt = messages.single { it.optString("tool_call_id") == "committed-subtitle" }
                    assertTrue(JSONObject(receipt.getString("content")).getBoolean("committed"))
                    val after = core.query(open)
                    assertEquals(Subtitle, after.getJSONObject("config").getString("subtitle"))
                    assertEquals(1, after.getJSONArray("blocks").objects().count { it.optString("content") == Input })
                }
            } finally { scope.cancel() }
        }
    }

    private fun fixture(): Pair<Context, String> {
        val args = InstrumentationRegistry.getArguments()
        val id = args.getString("runRecoveryFixture")
        assumeTrue(BuildConfig.APPLICATION_ID.endsWith(".qa") && !id.isNullOrBlank())
        val preset = UUID.fromString(id).toString()
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = app.filesDir.resolve("run-recovery-$preset").apply { mkdirs() }
        return object : ContextWrapper(app) { override fun getFilesDir() = directory } to preset
    }

    private fun configure(core: CoreClient, server: MockWebServer) {
        core.send(JSONObject().put("op", "configure").put("provider", JSONObject()
            .put("protocol", "openai").put("model", "fixture").put("url", providerEndpoint(server.url("/v1").toString()))))
    }

    private fun stream(delta: JSONObject, keepOpen: Boolean = false): MockResponse {
        val choice = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
        val body = "data: $choice\n\n" + if (keepOpen) "" else "data: [DONE]\n\n"
        val response = MockResponse.Builder().setHeader("Content-Type", "text/event-stream").body(body)
        if (keepOpen) response.setHeader("Content-Length", body.toByteArray().size + 1_000)
        return response.build()
    }

    private fun JSONArray.objects() = (0 until length()).map(::getJSONObject)

    private companion object {
        const val Input = "Set the fixture subtitle."
        const val Thought = "A saved thought from the interrupted stream."
        const val Subtitle = "Recovered preset subtitle"
    }
}
