package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.core.CoreClient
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
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class PluginDraftDeviceTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun draftPublishRequiresClosingEveryFileUrlOnTheNativeHost() = runBlocking<Unit> {
        val directory = temporary.newFolder()
        val app = ApplicationProvider.getApplicationContext<Context>()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        var presetRound = 0
        var workerRound = 0
        var callId = 0
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val input = body.getJSONArray("messages")
                    val messages = (0 until input.length()).map(input::getJSONObject)
                    val definitions = body.getJSONArray("tools")
                    val visible = (0 until definitions.length()).map { definitions.getJSONObject(it).getJSONObject("function").getString("name") }
                    assertEquals(listOf("activateSkill", "exec", "reset"), visible)
                    fun call(name: String, args: JSONObject) = obj("tool_calls" to JSONArray().put(obj(
                        "index" to 0, "id" to "draft-${++callId}", "type" to "function",
                        "function" to obj("name" to name, "arguments" to args.toString()),
                    )))
                    fun run(code: String) = call("exec", obj("code" to code))
                    fun activate(vararg names: String) = call("activateSkill", obj("names" to JSONArray(names.toList())))
                    val result = messages.latestToolResult()
                    val worker = messages.first().getString("content").startsWith("You are PluginAgent")
                    val delta = when {
                        result == null -> obj("content" to "Waiting for background work.")
                        worker -> when (workerRound++) {
                            0 -> activate("plugin-dev", "assets")
                            1 -> run("""
                                const container = await api.Storage.getContainer("pluginDraft");
                                const fs = api.ContainerFS;
                                const open = async path => fs.open(await fs.getFile(container,path),["read","write"]);
                                return await Promise.all([open('manifest.library'), open('index.ts')]);
                            """.trimIndent())
                            2 -> {
                                val files = JSONArray(result)
                                assertEquals(2, files.length())
                                assertTrue(files.getString(0).startsWith("minirp://assets/minirp.draft/file-"))
                                run("return await (await api.Skills.open('plugin-dev')).pluginPublish();")
                            }
                            3 -> {
                                val rejected = JSONObject(result)
                                assertEquals("draft_files_open", rejected.getString("code"))
                                val files = rejected.getJSONObject("diagnostic").getJSONObject("details").getJSONArray("open_files")
                                assertEquals(setOf("manifest.library", "index.ts"), (0 until files.length()).map {
                                    files.getJSONObject(it).getString("path")
                                }.toSet())
                                run("const files=$files; for(const item of files) await api.ContainerFS.close(item.url); return {closed:files};")
                            }
                            4 -> {
                                assertEquals(2, JSONObject(result).getJSONArray("closed").length())
                                run("return await (await api.Skills.open('plugin-dev')).pluginPublish();")
                            }
                            5 -> {
                                val deployed = JSONObject(result)
                                assertTrue(result, deployed.getString("id").startsWith("draft-"))
                                assertTrue(result, deployed.getJSONObject("verification").getBoolean("ok"))
                                obj("content" to "Draft verified and published.")
                            }
                            else -> error("Unexpected worker request")
                        }
                        else -> when (presetRound++) {
                            0 -> run(CodeModeFixture.editPreset("doc.chat_mode = 'tabletop'; doc.agentic_search = false;"))
                            1 -> {
                                assertTrue("Chat mode edit failed: $result", JSONObject(result).optBoolean("committed"))
                                run(CodeModeFixture.editPreset("doc.date_mode = 'plugin'; doc.sim_date = '2032-02-29';"))
                            }
                            2 -> {
                                assertTrue("Date edit failed: $result", JSONObject(result).optBoolean("committed"))
                                activate("subagents")
                            }
                            3 -> run("""return await (await api.Skills.open('subagents')).subagentSpawn({
                                template:'minirp://assets/minirp.base/agent-plugin', name:'Draft fixture', message:'Publish the starter draft.'});""")
                            4 -> obj("content" to "Waiting for draft verification.")
                            5 -> {
                                assertTrue(messages.any { it.optString("content").contains("Draft verified and published.") })
                                obj("content" to "Draft lifecycle verified.")
                            }
                            else -> error("Unexpected preset request")
                        }
                    }
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: ${obj("choices" to JSONArray().put(obj("delta" to delta)))}\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Draft lifecycle fixture failed.").build()
                }
            }
            server.start()
            val core = CoreClient(context, scope, seedDefaultPreset = false)
            try {
                val preset = core.query(obj("op" to "create_preset", "name" to "Draft fixture", "open" to true,
                    "interview" to false)).getString("preset")
                core.send(obj("op" to "configure", "provider" to obj("url" to server.url("/v1").toString(), "model" to "fixture")))
                core.send(obj("op" to "message", "agent" to "preset", "preset" to preset, "text" to "Delegate the publication."))
                withTimeout(45_000) {
                    core.events.first {
                        failure.get()?.let { error -> throw AssertionError("Draft lifecycle failed", error) }
                        check(it.optString("kind") != "error") { it.toString() }
                        it.optString("kind") == "completed" && it.optString("text") == "Draft lifecycle verified."
                    }
                }
                assertEquals(6, workerRound)
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    private companion object {
        fun obj(vararg values: Pair<String, Any>) = JSONObject().apply {
            for ((key, value) in values) put(key, value)
        }
    }
}
