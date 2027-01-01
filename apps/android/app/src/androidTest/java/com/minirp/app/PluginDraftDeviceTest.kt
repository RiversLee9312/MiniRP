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
                    fun call(name: String, args: JSONObject) = obj("tool_calls" to JSONArray().put(
                        CodeModeFixture.call("draft-${++callId}", name, args)))
                    fun run(code: String) = call("exec", obj("code" to code))
                    fun activate(vararg names: String) = call("activateSkill", obj("names" to JSONArray(names.toList())))
                    val result = messages.latestToolResult().orEmpty()
                    val delta = when (presetRound++) {
                        0 -> run(CodeModeFixture.editPreset("doc.chat_mode = 'tabletop'; doc.search_enabled = false;"))
                        1 -> {
                            assertTrue("Chat mode edit failed: $result", JSONObject(result).optBoolean("committed"))
                            run(CodeModeFixture.editPreset("doc.date_mode = 'plugin'; doc.sim_date = '2032-02-29';"))
                        }
                        2 -> {
                            assertTrue("Date edit failed: $result", JSONObject(result).optBoolean("committed"))
                            activate("PluginDev", "Assets")
                        }
                        3 -> run("""
                            const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                            const fs = api.ContainerFS;
                            const open = async path => fs.open(await fs.getFile(container,path),["read","write"]);
                            return await Promise.all([open('manifest.library'), open('index.ts')]);
                        """.trimIndent())
                        4 -> {
                            val files = JSONArray(result)
                            assertEquals(2, files.length())
                            assertTrue(result, CodeModeFixture.assetHref(files.getJSONObject(0)).startsWith("minirp://assets/minirp.draft/file-"))
                            assertTrue(result, CodeModeFixture.assetHref(files.getJSONObject(1)).startsWith("minirp://assets/minirp.draft/file-"))
                            run("return await (await api.Skills.open('PluginDev')).pluginPublish();")
                        }
                        5 -> {
                            val rejected = JSONObject(result)
                            assertEquals("draft_files_open", rejected.getString("code"))
                            val files = rejected.getJSONObject("diagnostic").getJSONObject("details").getJSONArray("open_files")
                            assertEquals(setOf("manifest.library", "index.ts"), (0 until files.length()).map {
                                files.getJSONObject(it).getString("path")
                            }.toSet())
                            val encoded = JSONObject.quote(files.toString())
                            run("const files=JSON.parse($encoded); for (const item of files) await api.ContainerFS.close(item.url); return {closed:files};")
                        }
                        6 -> {
                            assertEquals(2, JSONObject(result).getJSONArray("closed").length())
                            run("return await (await api.Skills.open('PluginDev')).pluginPublish();")
                        }
                        7 -> {
                            val deployed = JSONObject(result)
                            assertTrue(result, deployed.getString("id").startsWith("draft-"))
                            assertTrue(result, deployed.getJSONObject("verification").getBoolean("ok"))
                            obj("content" to "Draft verified and published.")
                        }
                        else -> error("Unexpected preset request")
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
                core.send(obj("op" to "configure",
                    "provider" to obj("url" to obj("type" to "web", "href" to server.url("/v1").toString()), "model" to "fixture")))
                val project = core.query(obj("op" to "plugin_project_create", "preset" to preset, "name" to "Draft fixture"))
                    .getString("selected")
                assertTrue(project.isNotBlank())
                core.send(obj("op" to "message", "agent" to "preset", "preset" to preset, "text" to "Develop and publish the starter plugin project."))
                withTimeout(45_000) {
                    core.events.first {
                        failure.get()?.let { error -> throw AssertionError("Draft lifecycle failed", error) }
                        check(it.optString("kind") != "error") { it.toString() }
                        it.optString("kind") == "completed" && it.optString("text") == "Draft verified and published."
                    }
                }
                assertEquals(8, presetRound)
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
