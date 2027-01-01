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
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class PluginProjectResourcesDeviceTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun presetUsesOnlyTheExplicitlySelectedPluginProject() = runBlocking {
        val directory = temporary.newFolder()
        val app = ApplicationProvider.getApplicationContext<Context>()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            val fixture = ProjectModels(server)
            server.dispatcher = fixture
            server.start()
            val core = CoreClient(context, scope, seedDefaultPreset = false)
            try {
                val preset = core.query(obj("op" to "create_preset", "open" to true,
                    "interview" to false, "name" to "Project isolation fixture")).getString("preset")
                core.send(obj(
                    "op" to "configure",
                    "provider" to obj("url" to obj("type" to "web", "href" to server.url("/v1").toString()), "model" to "fixture"),
                ))
                val createdA = core.query(obj("op" to "plugin_project_create", "preset" to preset, "name" to "Primary project"))
                val projectA = createdA.getString("selected")
                val createdB = core.query(obj("op" to "plugin_project_create", "preset" to preset, "name" to "Other project"))
                val projectB = createdB.getString("selected")
                assertTrue(projectA.isNotBlank() && projectB.isNotBlank() && projectA != projectB)
                assertEquals(projectA, core.query(obj("op" to "plugin_project_select", "preset" to preset, "id" to projectA)).getString("selected"))
                fixture.projectA = projectA
                fixture.projectB = projectB

                core.send(obj("op" to "message", "agent" to "preset", "preset" to preset,
                    "text" to "Create a file in the selected plugin project."))
                awaitCompleted(core, fixture, "Selected project verified.")

                assertEquals(projectB, core.query(obj("op" to "plugin_project_select", "preset" to preset, "id" to projectB)).getString("selected"))
                core.send(obj("op" to "message", "agent" to "preset", "preset" to preset,
                    "text" to "Inspect the other plugin project."))
                awaitCompleted(core, fixture, "Project isolation verified.")

                assertEquals(projectA, core.query(obj("op" to "plugin_project_select", "preset" to preset, "id" to projectA)).getString("selected"))
                core.send(obj("op" to "message", "agent" to "preset", "preset" to preset,
                    "text" to "Confirm the selected project files."))
                awaitCompleted(core, fixture, "Selected project restored.")
                assertTrue(fixture.failure.get() == null)
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    @Test
    fun presetSharesAuthorizedAssetsWorkspaceCurlAndSearch() = runBlocking {
        val directory = temporary.newFolder()
        val app = ApplicationProvider.getApplicationContext<Context>()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            val fixture = ResourceModels(server)
            server.dispatcher = fixture
            server.start()
            val core = CoreClient(context, scope, seedDefaultPreset = false)
            try {
                val preset = core.query(obj("op" to "create_preset", "open" to true,
                    "interview" to false, "name" to "Shared resource fixture")).getString("preset")
                core.send(obj(
                    "op" to "configure",
                    "provider" to obj("url" to obj("type" to "web", "href" to server.url("/v1").toString()), "model" to "fixture"),
                    "settings" to obj("search_key" to "test", "search_url" to obj("type" to "web", "href" to server.url("/").toString())),
                ))
                core.send(obj("op" to "message", "agent" to "preset", "preset" to preset,
                    "text" to "Verify workspace and research capabilities."))
                awaitCompleted(core, fixture, "Shared preset resources verified.")
                assertTrue(fixture.failure.get() == null)
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    private suspend fun awaitCompleted(core: CoreClient, fixture: Models, expected: String) {
        withTimeout(120_000) {
            core.events.first {
                fixture.failure.get()?.let { error -> throw AssertionError("Project resource fixture failed", error) }
                check(it.optString("kind") != "error") { it.toString() }
                it.optString("kind") == "completed" && it.optString("text") == expected
            }
        }
    }

    private abstract class Models(protected val server: MockWebServer) : Dispatcher() {
        val failure = AtomicReference<Throwable>()
        @Volatile private var activePrompt = ""
        private var round = 0
        protected val callId = java.util.concurrent.atomic.AtomicInteger()

        override fun dispatch(request: RecordedRequest): MockResponse = try {
            val path = request.url.encodedPath
            if (path in setOf("/v1/chat/completions", "/v1/tools/search", "/v1/tools/fetch")) {
                assertEquals("Mini Agent Harness/${BuildConfig.VERSION_NAME}", request.headers["User-Agent"])
            }
            when (path) {
                "/artifact" -> MockResponse.Builder().body("Curl download fixture").build()
                "/v1/tools/search" -> MockResponse.Builder().setHeader("Content-Type", "application/json")
                    .body(obj("results" to JSONArray().put(obj("url" to server.url("/page").toString(),
                        "title" to "Search fixture", "snippet" to "Shared search result"))).toString()).build()
                "/v1/tools/fetch" -> MockResponse.Builder().setHeader("Content-Type", "application/json")
                    .body(obj("content" to "<html><head><title>Shared fetch page</title></head><body><main>" +
                        "<h1>Shared fetch page</h1><p>Shared fetched paragraph.</p></main></body></html>").toString()).build()
                else -> {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val messages = body.getJSONArray("messages")
                    val history = (0 until messages.length()).map(messages::getJSONObject)
                    val result = history.latestToolResult()
                    val prompt = history.first().getString("content")
                    val names = CodeModeFixture.activeTools(body)
                    assertTrue(names.containsAll(setOf("search", "openUrl")))
                    assertTrue("realSearch" !in names && "realFetch" !in names)
                    val user = history.lastOrNull { it.optString("role") == "user" }?.optString("content").orEmpty()
                    if (user != activePrompt) {
                        activePrompt = user
                        round = 0
                    }
                    val delta = when {
                        result == null -> obj("content" to "Waiting for the tool result.")
                        prompt.startsWith("You are PresetAgent") -> reply(history, user, result)
                        else -> error("Unexpected model prompt")
                    }
                    val event = obj("choices" to JSONArray().put(obj("delta" to delta)))
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: $event\n\ndata: [DONE]\n\n").build()
                }
            }
        } catch (error: Throwable) {
            failure.compareAndSet(null, error)
            MockResponse.Builder().code(500).body("Unexpected project resource operation.").build()
        }

        protected abstract fun reply(history: List<JSONObject>, user: String, result: String): JSONObject

        protected fun nextRound(): Int = round++

        protected fun lang(code: String): JSONObject = tools("exec", "code" to code)

        protected fun tools(name: String, vararg args: Pair<String, Any>) =
            CodeModeFixture.delta("fixture-${callId.incrementAndGet()}", name, obj(*args))
    }

    private class ProjectModels(server: MockWebServer) : Models(server) {
        @Volatile var projectA = ""
        @Volatile var projectB = ""
        private var created = false
        private var inspected = false
        private var restored = false

        override fun reply(history: List<JSONObject>, user: String, result: String): JSONObject {
            val step = nextRound()
            return when (user) {
                "Create a file in the selected plugin project." -> when (step) {
                    0 -> tools("activateSkill", "names" to JSONArray().put("PluginDev").put("Assets").put("Workspace"))
                    1 -> lang("""
                        const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                        const fs = api.ContainerFS;
                        const manifestUrl = await fs.open(await fs.getFile(container, "manifest.library"), ["read"]);
                        let identity;
                        try {
                            await using db = await api.Library.read(manifestUrl);
                            const [manifest] = await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result();
                            identity = { id: manifest.id, packageName: manifest.packageName, name: manifest.name };
                        } finally { await fs.close(manifestUrl); }
                        const file = await fs.getFile(container, "isolated-a.txt", { create: true, mime: "text/plain" });
                        const out = await fs.open(file, ["read", "write"]);
                        try { await api.Assets.write(out, await api.Text.encode("Only project A")); }
                        finally { await fs.close(out); }
                        const entries = await fs.entries(container);
                        return { container, identity, entries: entries.map(item => item.path) };
                    """.trimIndent())
                    2 -> {
                        val outcome = JSONObject(result)
                        assertEquals("minirp://containers/$projectA", outcome.getJSONObject("container").getString("href"))
                        val identity = outcome.getJSONObject("identity")
                        assertEquals("draft-$projectA", identity.getString("id"))
                        assertEquals(expectedPackageName(projectA), identity.getString("packageName"))
                        assertEquals("Primary project", identity.getString("name"))
                        val entries = outcome.getJSONArray("entries")
                        assertTrue((0 until entries.length()).any { entries.getString(it) == "isolated-a.txt" })
                        created = true
                        obj("content" to "Selected project verified.")
                    }
                    else -> error("Unexpected create project round")
                }
                "Inspect the other plugin project." -> when (step) {
                    0 -> tools("activateSkill", "names" to JSONArray().put("PluginDev").put("Assets"))
                    1 -> lang("""
                        const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                        const fs = api.ContainerFS;
                        const manifestUrl = await fs.open(await fs.getFile(container, "manifest.library"), ["read"]);
                        let identity;
                        try {
                            await using db = await api.Library.read(manifestUrl);
                            const [manifest] = await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result();
                            identity = { id: manifest.id, packageName: manifest.packageName, name: manifest.name };
                        } finally { await fs.close(manifestUrl); }
                        const entries = await fs.entries(container);
                        return { container, identity, entries: entries.map(item => item.path) };
                    """.trimIndent())
                    2 -> {
                        assertTrue(created)
                        val outcome = JSONObject(result)
                        assertEquals("minirp://containers/$projectB", outcome.getJSONObject("container").getString("href"))
                        val identity = outcome.getJSONObject("identity")
                        assertEquals("draft-$projectB", identity.getString("id"))
                        assertEquals(expectedPackageName(projectB), identity.getString("packageName"))
                        assertEquals("Other project", identity.getString("name"))
                        val entries = outcome.getJSONArray("entries")
                        assertFalse((0 until entries.length()).any { entries.getString(it) == "isolated-a.txt" })
                        inspected = true
                        obj("content" to "Project isolation verified.")
                    }
                    else -> error("Unexpected inspect project round")
                }
                "Confirm the selected project files." -> when (step) {
                    0 -> tools("activateSkill", "names" to JSONArray().put("PluginDev").put("Assets"))
                    1 -> lang("""
                        const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                        const entries = await api.ContainerFS.entries(container);
                        return { container, entries: entries.map(item => item.path) };
                    """.trimIndent())
                    2 -> {
                        assertTrue(created && inspected)
                        val outcome = JSONObject(result)
                        assertEquals("minirp://containers/$projectA", outcome.getJSONObject("container").getString("href"))
                        val entries = outcome.getJSONArray("entries")
                        assertTrue((0 until entries.length()).any { entries.getString(it) == "isolated-a.txt" })
                        restored = true
                        obj("content" to "Selected project restored.")
                    }
                    else -> error("Unexpected restore project round")
                }
                else -> error("Unexpected project prompt: $user")
            }
        }
    }

    private class ResourceModels(server: MockWebServer) : Models(server) {
        private var curlAsset = ""
        private var pageAsset = ""

        override fun reply(history: List<JSONObject>, user: String, result: String): JSONObject {
            val step = nextRound()
            return when (step) {
                0 -> tools("activateSkill", "names" to JSONArray().put("Assets").put("Workspace").put("Curl").put("Search"))
                1 -> lang("""
                    const root = await api.Storage.getContainerAssetURL("workspace", {});
                    const file = await api.ContainerFS.getFile(root, "parent.txt", {create:true,mime:"text/plain"});
                    const url = await api.ContainerFS.open(file, ["read", "write"]);
                    try { await api.Assets.write(url, new Blob(["Parent Asset bytes"])); }
                    finally { await api.ContainerFS.close(url); }
                    return {path:"parent.txt"};
                """.trimIndent())
                2 -> {
                    assertEquals("parent.txt", JSONObject(result).getString("path"))
                    shellProbe("printf 'Parent guest file' > parent-guest.txt && printf '%09000d' 0 && printf tail")
                }
                3 -> {
                    val output = JSONObject(result)
                    assertEquals(result, 0, output.optInt("exit_code", -1))
                    assertEquals(result, 9004, output.optInt("length", -1))
                    assertTrue(result, output.getBoolean("complete"))
                    assertFalse(result, output.getBoolean("wrapped"))
                    shellProbe("printf '%01048575d' 0 && printf '😀tail'")
                }
                4 -> {
                    val output = JSONObject(result)
                    assertEquals(result, 0, output.optInt("exit_code", -1))
                    assertEquals(result, 1_048_581, output.optInt("length", -1))
                    assertTrue(result, output.getBoolean("complete"))
                    assertFalse(result, output.getBoolean("wrapped"))
                    tools("Curl", "args" to JSONArray().put("-fsS").put(server.url("/artifact").toString()))
                }
                5 -> {
                    val curl = JSONObject(result)
                    assertEquals(result, 0, curl.getInt("exitCode"))
                    curlAsset = curl.getJSONObject("assetUrl").getString("href")
                    tools("search", "query" to "shared search fixture")
                }
                6 -> {
                    val hit = JSONObject(result).getJSONArray("results").getJSONObject(0)
                    assertEquals("Shared search result", hit.getString("snippet"))
                    tools("openUrl", "url" to hit.getJSONObject("url"))
                }
                7 -> {
                    val page = JSONObject(result)
                    assertTrue(result, page.getString("content").contains("Shared fetch page"))
                    pageAsset = page.getJSONObject("assetUrl").getString("href")
                    lang(CodeModeFixture.searchBytes(curlAsset, "Curl download".encodeToByteArray().map { it.toInt() and 255 }).getString("code"))
                }
                8 -> {
                    assertEquals(result, 1, JSONObject(result).getInt("total"))
                    lang(CodeModeFixture.search(pageAsset, "Shared fetched paragraph").getString("code"))
                }
                9 -> {
                    assertTrue(result, JSONObject(result).getInt("total") > 0)
                    tools("shell", "command" to "cat parent-guest.txt parent.txt")
                }
                10 -> {
                    assertEquals("Parent guest fileParent Asset bytes", JSONObject(result).getString("output"))
                    obj("content" to "Shared preset resources verified.")
                }
                else -> error("Unexpected resource round")
            }
        }

        private fun shellProbe(command: String) =
            lang(projectShellResult("const result = await api.Workspace.shell({command: ${JSONObject.quote(command)}});"))

        private fun projectShellResult(load: String) = """
            $load
            return {exit_code: result.exitCode, length: result.output?.length, complete: result.output?.endsWith("tail"),
                wrapped: Object.hasOwn(result, "assetUrl"), fields: Object.keys(result)};
        """.trimIndent()
    }

}

private fun obj(vararg values: Pair<String, Any>) = JSONObject().apply {
    for ((key, value) in values) put(key, value)
}

private fun expectedPackageName(id: String) = "local.minirp.p" + id.replace("-", "")
