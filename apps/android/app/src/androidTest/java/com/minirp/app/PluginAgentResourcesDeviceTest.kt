package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.core.BrowserHost
import com.minirp.app.core.CoreClient
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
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

class PluginAgentResourcesDeviceTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun presetAndPluginShareAssetsContainerAndResearch() = runBlocking {
        val directory = temporary.newFolder()
        val app = ApplicationProvider.getApplicationContext<Context>()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            val fixture = Models(server)
            server.dispatcher = fixture
            server.start()
            val core = CoreClient(context, scope, seedDefaultPreset = false)
            val browser = BrowserHost(app)
            core.browser = browser::execute
            try {
                val preset = core.query(obj("op" to "create_preset", "open" to true,
                    "interview" to false, "name" to "Shared resource fixture")).getString("preset")
                core.send(obj(
                    "op" to "configure",
                    "provider" to obj("url" to server.url("/v1").toString(), "model" to "fixture"),
                    "settings" to obj("search_key" to "test", "search_url" to server.url("/").toString()),
                ))
                core.send(obj("op" to "message", "agent" to "preset", "preset" to preset,
                    "text" to "Delegate a task using the shared preset resources."))
                val completed = withTimeout(150_000) {
                    core.events.first {
                        fixture.failure.get()?.let { error -> throw AssertionError("Shared resource fixture failed", error) }
                        check(it.optString("kind") != "error") { it.toString() }
                        it.optString("kind") == "completed" && it.optString("text") == "Shared preset resources verified."
                    }
                }
                assertEquals("Shared preset resources verified.", completed.getString("text"))
            } finally {
                core.close()
                withContext(Dispatchers.Main) { browser.close() }
                scope.cancel()
            }
        }
    }

    private class Models(private val server: MockWebServer) : Dispatcher() {
        val failure = AtomicReference<Throwable>()
        private val parentRound = AtomicInteger()
        private val workerRound = AtomicInteger()
        private val browserRound = AtomicInteger()
        private val callId = AtomicInteger()
        @Volatile private var parentAsset = ""
        @Volatile private var curlAsset = ""
        @Volatile private var pageAsset = ""

        override fun dispatch(request: RecordedRequest): MockResponse = try {
            if (request.url.encodedPath in setOf("/v1/chat/completions", "/v1/tools/search")) {
                assertEquals("Mini Agent Harness/${BuildConfig.VERSION_NAME}", request.headers["User-Agent"])
            }
            when (request.url.encodedPath) {
                "/artifact" -> MockResponse.Builder().body("Curl download fixture").build()
                "/page" -> {
                    assertTrue(request.headers["User-Agent"].orEmpty().startsWith("Mozilla/"))
                    MockResponse.Builder().setHeader("Content-Type", "text/html; charset=utf-8")
                        .body("<html><head><title>Shared browser page</title></head><body><main>" +
                            "<h1>Shared browser page</h1><p>" + "Browser fixture paragraph. ".repeat(20) +
                            "</p></main></body></html>").build()
                }
                "/favicon.ico" -> MockResponse.Builder().code(404).build()
                "/v1/tools/search" -> MockResponse.Builder().setHeader("Content-Type", "application/json")
                    .body(obj("results" to JSONArray().put(obj("url" to server.url("/page").toString(),
                        "title" to "Search fixture", "snippet" to "Shared search result"))).toString()).build()
                else -> {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val messages = body.getJSONArray("messages")
                    val history = (0 until messages.length()).map(messages::getJSONObject)
                    val result = history.latestToolResult()
                    val prompt = history.first().getString("content")
                    val names = CodeModeFixture.activeTools(body)
                    val publicSearch = setOf("search", "openUrl")
                    val fullSearch = setOf("realSearch", "realFetch")
                    assertTrue(names.containsAll(publicSearch))
                    if (prompt.startsWith("You are BrowserAgent")) {
                        assertTrue(names.containsAll(fullSearch + setOf("capturePage", "finishFetch", "failRequest")))
                        assertTrue("finishSearch" !in names)
                    } else {
                        assertTrue(names.intersect(fullSearch).isEmpty())
                    }
                    val delta = when {
                        result == null -> obj("content" to "Waiting for the tool result.")
                        prompt.startsWith("You are PluginAgent") -> worker(result, history)
                        prompt.startsWith("You are PresetAgent") -> parent(result, history)
                        prompt.startsWith("You are BrowserAgent") -> browser(result)
                        else -> error("Unexpected model prompt")
                    }
                    val event = obj("choices" to JSONArray().put(obj("delta" to delta)))
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: $event\n\ndata: [DONE]\n\n").build()
                }
            }
        } catch (error: Throwable) {
            failure.compareAndSet(null, error)
            MockResponse.Builder().code(500).body("Unexpected shared resource operation.").build()
        }

        private fun parent(result: String, history: List<JSONObject>): JSONObject {
            val round = parentRound.get()
            if (round == 4 || round == 5) {
                val output = JSONObject(result)
                if (output.optString("status") == "pending") return pollShell(output.getString("id"))
            }
            return when (parentRound.getAndIncrement()) {
                0 -> tools("activateSkill", "names" to JSONArray().put("assets").put("Workspace"))
                1 -> tools("exec", "code" to """
                    const root = await api.Storage.getContainer("workspace");
                    const file = await api.ContainerFS.getFile(root, "parent.txt", {create:true,mime:"text/plain"});
                    const url = await api.ContainerFS.open(file, ["read", "write"]);
                    try { await api.Assets.write(url, new Blob(["Parent Asset bytes"])); }
                    finally { await api.ContainerFS.close(url); }
                    return {path:"parent.txt"};
                """.trimIndent())
                2 -> {
                    parentAsset = JSONObject(result).getString("path")
                    tools("activateSkill", "names" to JSONArray().put("assets").put("Workspace"))
                }
                3 -> shellProbe("printf 'Parent guest file' > parent-guest.txt && printf '%09000d' 0 && printf tail")
                4 -> {
                    val output = JSONObject(result)
                    assertEquals(result, 0, output.optInt("exit_code", -1))
                    assertEquals(result, 9004, output.optInt("length", -1))
                    assertTrue(result, output.getBoolean("complete"))
                    assertFalse(result, output.getBoolean("wrapped"))
                    shellProbe("printf '%01048575d' 0 && printf '😀tail'")
                }
                5 -> {
                    val output = JSONObject(result)
                    assertEquals(result, 0, output.optInt("exit_code", -1))
                    assertEquals(result, 1_048_575, output.optInt("length", -1))
                    assertEquals(result, 1_048_583, output.getInt("bytes"))
                    assertTrue(result, output.getBoolean("truncated"))
                    assertFalse(result, output.getBoolean("wrapped"))
                    tools("activateSkill", "name" to "subagents")
                }
                6 -> tools("subagentSpawn", "template" to "minirp://assets/minirp.base/agent-plugin", "name" to "Resource worker", "message" to "Read $parentAsset and the guest file.")
                7 -> obj("content" to "Waiting for the worker report.")
                8 -> {
                    val report = history.last { it.optString("content").startsWith("Agent run completed.") }
                    val worker = JSONObject(report.getString("content").substringAfter('\n'))
                    assertEquals(result, "finished", worker.getString("status"))
                    assertTrue(result, worker.getString("result").contains("$curlAsset $pageAsset"))
                    tools("activateSkill", "name" to "assets")
                }
                9 -> tools("exec", "code" to CodeModeFixture.searchBytes(curlAsset, "Curl download".encodeToByteArray().map { it.toInt() and 255 }).getString("code"))
                10 -> {
                    assertEquals(result, 1, JSONObject(result).getInt("total"))
                    tools("exec", "code" to CodeModeFixture.search(pageAsset, "Shared browser page").getString("code"))
                }
                11 -> {
                    assertTrue(result, JSONObject(result).getInt("total") > 0)
                    tools("shell", "command" to "cat worker-guest.txt")
                }
                12 -> {
                    assertEquals("Worker guest file", JSONObject(result).getString("output"))
                    obj("content" to "Shared preset resources verified.")
                }
                else -> error("Unexpected parent request")
            }
        }

        private fun shellProbe(command: String) =
            projectShellResult("const result = await api.Workspace.shell({command: ${JSONObject.quote(command)}});")

        private fun pollShell(id: String): JSONObject {
            Thread.sleep(250)
            return projectShellResult("""
                const job = await api.Communications.outboxStatus({id: ${JSONObject.quote(id)}});
                if (job.status === "running") return {status: "pending", id: job.id};
                if (job.status !== "completed") throw Error(job.result);
                const result = JSON.parse(job.result);
            """.trimIndent())
        }

        private fun projectShellResult(load: String) = tools("exec", "code" to """
            $load
            if (result.status === "pending") return {status: "pending", id: result.id};
            return {exit_code: result.exitCode, length: result.output?.length, complete: result.output?.endsWith("tail"),
                wrapped: Object.hasOwn(result, "assetUrl"), truncated: result.outputTruncated, bytes: result.outputBytes,
                fields: Object.keys(result)};
        """.trimIndent())

        private fun worker(result: String, history: List<JSONObject>): JSONObject = when (workerRound.getAndIncrement()) {
            0 -> {
                assertTrue(history.any { it.optString("content").contains(parentAsset) })
                tools("activateSkill", "names" to JSONArray().put("assets").put("Workspace"))
            }
            1 -> tools("exec", "code" to """
                const root = await api.Storage.getContainer("workspace");
                const source = await api.ContainerFS.open(await api.ContainerFS.getFile(root, ${JSONObject.quote(parentAsset)}), ["read"]);
                const target = await api.ContainerFS.open(await api.ContainerFS.getFile(root, "parent-asset.txt", {create:true}), ["write"]);
                try {
                    const input = await api.Assets.open(source);
                    try { await api.Assets.write(target, input.body); } finally { await input.close(); }
                } finally { await api.ContainerFS.close(target); await api.ContainerFS.close(source); }
                return {copied:true};
            """.trimIndent())
            2 -> tools("shell", "command" to "cat parent-guest.txt parent-asset.txt && printf 'Worker guest file' > worker-guest.txt")
            3 -> {
                assertEquals("Parent guest fileParent Asset bytes", JSONObject(result).getString("output"))
                tools("activateSkill", "name" to "Curl")
            }
            4 -> tools("Curl", "args" to JSONArray().put("-fsS").put(server.url("/artifact").toString()))
            5 -> {
                val curl = JSONObject(result)
                assertEquals(result, 0, curl.getInt("exitCode"))
                curlAsset = curl.getString("assetUrl")
                tools("search", "query" to "shared search fixture")
            }
            6 -> {
                val hit = JSONObject(result).getJSONArray("results").getJSONObject(0)
                assertEquals("Shared search result", hit.getString("snippet"))
                tools("openUrl", "url" to hit.getString("url"), "backend" to "local")
            }
            7 -> {
                val page = JSONObject(result)
                assertTrue(result, page.getString("content").contains("Shared browser page"))
                pageAsset = page.getString("assetUrl")
                obj("content" to "Results: $curlAsset $pageAsset")
            }
            else -> error("Unexpected worker request")
        }

        private fun browser(result: String) = when (browserRound.getAndIncrement()) {
            0 -> tools("realFetch", "url" to server.url("/page").toString(), "backend" to "local")
            1 -> {
                assertTrue(result, result.contains("Use the browser skill"))
                tools("browserNavigate", "url" to server.url("/page").toString())
            }
            2 -> {
                assertTrue(result, JSONObject(result).optString("snapshot").contains("Shared browser page"))
                tools("capturePage")
            }
            3 -> {
                assertTrue(result, JSONObject(result).getString("preview").contains("Browser fixture paragraph"))
                tools("finishFetch", "complete" to true)
            }
            else -> error("Unexpected browser request after $result")
        }

        private fun tools(name: String, vararg args: Pair<String, Any>) =
            CodeModeFixture.delta("fixture-${callId.incrementAndGet()}", name, obj(*args))
    }

    private companion object {
        fun obj(vararg values: Pair<String, Any>) = JSONObject().apply {
            for ((key, value) in values) put(key, value)
        }
    }
}
