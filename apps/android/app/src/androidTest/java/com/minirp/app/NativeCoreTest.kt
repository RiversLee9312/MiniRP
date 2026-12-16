package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.graphics.BitmapFactory
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.BrowserHost
import com.minirp.app.core.CoreClient
import com.minirp.app.core.NativeBridge
import java.io.File
import java.io.ByteArrayOutputStream
import java.util.UUID
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import java.util.zip.ZipFile
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.first
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class NativeCoreTest {
    @get:Rule
    val temporary = TemporaryFolder(ApplicationProvider.getApplicationContext<Context>().cacheDir)

    @Test
    fun presetKnowledgeWritesAndReadsOnTheNativeCore() = runBlocking<Unit> {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        val step = AtomicInteger()
        val marker = "Ring the bell at dawn."
        val longEntry = "A log entry from the harbor.\n".repeat(160) + marker
        val knowledgeUrl = Regex("minirp://assets/minirp\\.knowledge/[a-f0-9-]{36}\\.[a-f0-9-]{36}")
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val payload = checkNotNull(request.body).utf8()
                    val turn = step.getAndIncrement()
                    val body = JSONObject(payload)
                    val offers = body.getJSONArray("tools")
                    fun latestOutput(): String {
                        val input = body.getJSONArray("input")
                        return (0 until input.length()).map { input.getJSONObject(it) }
                            .last { it.optString("type") == "function_call_output" }.getString("output")
                    }
                    fun tool(name: String, args: JSONObject): MockResponse {
                        return responsesFixture("knowledge-$turn", "fixture", listOf(MockFunctionCall("knowledge-call-$turn", name, args.toString())))
                    }
                    fun code(body: String) = tool("exec", JSONObject().put("code", body))
                    val names = (0 until offers.length()).map { offers.getJSONObject(it).getString("name") }.toSet()
                    assertTrue(names.all { it in setOf("activateSkill", "exec", "reset") })
                    when (turn - 1) {
                        -1 -> tool("activateSkill", JSONObject().put("names", JSONArray(listOf("library"))))
                        0 -> {
                            check("Proactively organize worldbuilding" in payload)
                            assertEquals(setOf("activateSkill", "exec", "reset"), names)
                            check("Code Mode is active by default." in payload)
                            code("""
                                const u = await api.Storage.getLibrary("memory");
                                const db = await api.Library.openDB(u);
                                let rejected = false;
                                try { const tx = db.transaction("notes", "readwrite"); await tx.store.put({value:"x"}, "fixture-note"); await tx.done; }
                                catch { rejected = true; }
                                if (!rejected) throw new Error("Missing content was not rejected");
                                const tx = db.transaction("notes", "readwrite");
                                await tx.store.put({content:"Verified note"}, "fixture-note"); await tx.done;
                                const read = db.transaction("notes"); const note = await read.store.get("fixture-note");
                                const ids = [];
                                for await (const row of read.store.iterate({lower:"fixture-", upper:"fixture-z"}, "prev")) ids.push(row.primaryKey);
                                if (ids.length !== 1 || ids[0] !== "fixture-note") throw new Error("Native cursor missed the note");
                                await read.done; await db.close();
                                if (note.content !== "Verified note") throw new Error("Retry did not save the note");
                                return (await api.Skills.inspect("codemode")).tools[0].name;
                            """.trimIndent())
                        }
                        1 -> {
                            assertEquals("exec", latestOutput())
                            tool("activateSkill", JSONObject().put("names", JSONArray(listOf("library", "assets"))))
                        }
                        2 -> {
                            check("exec" in names)
                            val active = JSONObject(latestOutput()).getJSONArray("skills")
                            assertEquals(listOf("library", "assets"), (0 until active.length()).map {
                                active.getJSONObject(it).getString("name")
                            })
                            check("knowledge" in active.getJSONObject(0).getString("description"))
                            code("""
                                const url = await api.Storage.getLibrary("knowledge");
                                const knowledge = await api.Library.openDB(url);
                                const write = knowledge.transaction("entries", "readwrite");
                                const key = "7d63ff44-cd10-466e-903b-4f6ac6e58b44";
                                await write.store.put({category:"Rules", title:"Harbor rules", body: ${JSONObject.quote(longEntry)}}, key);
                                await write.done; await knowledge.close();
                                const result = {asset_url: url + "." + key};
                                const docs = await api.Skills.inspect("assets");
                                const db = await api.Library.openDB(docs.documentation);
                                const tx = db.transaction("methods"); const method = await tx.store.get("viewUrlMetadata");
                                await tx.done; await db.close();
                                if (docs.methods || method.name !== "viewUrlMetadata") throw new Error("Missing skill documentation");
                                return result;
                            """.trimIndent())
                        }
                        3 -> code(CodeModeFixture.search(
                            checkNotNull(knowledgeUrl.find(payload)).value.substringBeforeLast('.'), marker).getString("code"))
                        4 -> {
                            check(marker in latestOutput())
                            code("return 'read complete';")
                        }
                        5 -> {
                            check("read complete" in latestOutput())
                            code("return 'done';")
                        }
                        else -> {
                            assertEquals("done", latestOutput())
                            responsesFixture("knowledge-done", "fixture", text = "I added the harbor rules.")
                        }
                    }
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(400).body("Knowledge fixture failed").build()
                }
            }
            server.start()
            val core = CoreClient(context, scope)
            try {
                val preset = core.query(JSONObject().put("op", "create_preset").put("name", "Knowledge fixture")
                    .put("open", true).put("interview", false)).getString("preset")
                core.send(JSONObject().put("op", "configure").put("provider", JSONObject().put("id", "fixture")
                    .put("protocol", "responses").put("model", "fixture").put("url", server.url("/v1").toString())))
                val completed = async(start = CoroutineStart.UNDISPATCHED) {
                    withTimeout(15_000) {
                        core.events.first {
                            failure.get()?.let { error -> throw AssertionError("Knowledge fixture failed", error) }
                            check(it.optString("kind") != "error") { it.optString("message") }
                            it.optString("kind") == "completed" && it.optString("agent") == "preset"
                        }
                    }
                }
                core.send(JSONObject().put("op", "message").put("agent", "preset").put("preset", preset)
                    .put("text", "Store the harbor rules in the knowledge base."))
                assertEquals("I added the harbor rules.", completed.await().getString("text"))
                assertEquals(8, step.get())
                failure.get()?.let { throw AssertionError("Knowledge fixture failed", it) }
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    @Test
    fun worldAgentUpdatesRoomTitleThroughThePackagedCore() = runBlocking<Unit> {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            val requests = AtomicInteger()
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse =
                    if (requests.getAndIncrement() == 0) {
                        val activate = CodeModeFixture.function("activateSkill", JSONObject().put("name", "library"))
                        responsesFixture("activate-library", "fixture", listOf(
                            MockFunctionCall("activate-library", activate.getString("name"), activate.getString("arguments"))
                        ))
                    } else if (requests.get() == 2) {
                        val title = CodeModeFixture.function("set_room_title", JSONObject().put("title", "Harbor watch"))
                        responsesFixture("room-title", "fixture", listOf(
                            MockFunctionCall("set-title", title.getString("name"), title.getString("arguments"))
                        ))
                    } else {
                        val input = JSONObject(checkNotNull(request.body).utf8()).optJSONArray("input")
                        val output = input?.let { it.optJSONObject(it.length() - 1)?.optString("output") }
                        val result = runCatching { JSONObject(output.orEmpty()) }.getOrNull()
                        if (result?.has("error") == true) {
                            responsesFixture("title-error", "fixture", text = result.optString("error"))
                        } else responsesFixture("title-done", "fixture", text = "The title was saved.")
                    }
            }
            server.start()
            val core = CoreClient(context, scope)
            try {
                val preset = core.query(JSONObject().put("op", "create_preset").put("name", "Title fixture")
                    .put("open", true).put("interview", false)).getString("preset")
                core.send(JSONObject().put("op", "configure").put("provider", JSONObject().put("model", "fixture")
                    .put("protocol", "responses").put("url", server.url("/v1").toString())))
                val loaded = async(start = CoroutineStart.UNDISPATCHED) {
                    withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
                }
                core.send(JSONObject().put("op", "select_chat").put("preset", preset))
                val room = loaded.await().getJSONObject("chat").getString("id")
                val observed = async(start = CoroutineStart.UNDISPATCHED) {
                    var title: String? = null
                    var answer: String? = null
                    val kinds = mutableSetOf<String>()
                    val received = withTimeoutOrNull(20_000) {
                        core.events.first { item ->
                            val kind = item.optString("kind")
                            kinds.add(kind)
                            when (kind) {
                                "error" -> error(item.optString("message"))
                                "title" -> if (item.optString("id") == room) title = item.getString("name")
                                "completed" -> if (item.optString("agent") == "env") {
                                    answer = item.getString("text")
                                    assertEquals("The title was saved.", answer)
                                }
                            }
                            title != null && answer != null
                        }
                    }
                    check(received != null) { "Missing title or answer, events=$kinds requests=${requests.get()}" }
                    assertEquals("Harbor watch", title)
                    assertEquals("The title was saved.", answer)
                }
                core.send(JSONObject().put("op", "message").put("agent", "env").put("preset", preset)
                    .put("chat", room).put("text", "Name this room Harbor watch."))
                observed.await()
                assertEquals(3, requests.get())
                val saved = directory.resolve("workspace/conversations/$preset/$room.library")
                    .readRoomHead().getJSONObject("room")
                assertEquals("Harbor watch", saved.getString("name"))
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    @Test
    fun modelCatalogQueryWaitsForItsFinalResultAndClosedClientRejectsNewQueries() = runBlocking<Unit> {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            server.enqueue(MockResponse.Builder().body("""{"data":[{"id":"fixture-chat"}]}""").build())
            server.start()
            val core = CoreClient(context, scope)
            try {
                val command = JSONObject().put("op", "models").put("provider", JSONObject()
                    .put("id", "catalog-fixture").put("protocol", "openai").put("url", server.url("/v1").toString()))
                val result = core.query(command)
                assertEquals("models", result.getString("kind"))
                assertEquals("fixture-chat", result.getJSONArray("items").getJSONObject(0).getString("id"))
                core.close()
                val closed = runCatching { withTimeout(1_000) { core.query(JSONObject().put("op", "list_presets"), timeoutMillis = null) } }
                assertTrue(closed.exceptionOrNull() is CancellationException)
                assertFalse(closed.exceptionOrNull() is TimeoutCancellationException)
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    @Test
    fun readyStartsOnSavedPresetWithoutShowingAnotherPresetFirst() = runBlocking {
        val root = temporary.newFolder()
        val presets = root.resolve("presets").apply { mkdirs() }
        val ids = List(2) { UUID.randomUUID().toString() }
        ids.forEach { id -> presets.resolve("$id.json").writeText(JSONObject().put("name", "Title $id").toString()) }
        suspend fun ready(preferred: String): JSONObject {
            val handle = NativeBridge.create(root.path.toByteArray(), false, preferred.toByteArray())
            assertNotEquals(0L, handle)
            try {
                return withTimeout(10_000) {
                    var result: JSONObject? = null
                    while (result == null) {
                        val batch = JSONArray(NativeBridge.poll(handle).decodeToString())
                        for (i in 0 until batch.length()) {
                            val event = batch.getJSONObject(i)
                            if (event.optString("kind") == "ready") result = event
                        }
                        if (result == null) delay(10)
                    }
                    checkNotNull(result)
                }
            } finally { NativeBridge.destroy(handle) }
        }
        val first = ready("").getString("preset")
        val target = ids.single { it != first }
        val restored = ready(target)
        assertEquals(target, restored.getString("preset"))
        assertEquals("Title $target", restored.getString("preset_name"))
        assertTrue(ready(UUID.randomUUID().toString()).getString("preset") in ids)
    }

    @Test
    fun openCodeGoCatalogIncludesChatModelsAcrossNativeProtocols() = runBlocking {
        val handle = NativeBridge.create(temporary.newFolder().path.toByteArray(), false)
        assertNotEquals(0L, handle)
        fun dispatch(command: JSONObject) {
            val reply = JSONObject(NativeBridge.dispatch(handle, command.toString().toByteArray()).decodeToString())
            assertFalse(reply.optString("error"), reply.has("error"))
        }
        try {
            val protocols = listOf("openai", "responses", "anthropic")
            for (protocol in protocols) {
                val wire = if (protocol == "anthropic") "anthropic" else "openai"
                val provider = JSONObject().put("id", protocol).put("protocol", protocol)
                    .put("url", "https://opencode.ai/inference/go/$wire/v1").put("key", "fixture-key")
                dispatch(JSONObject().put("op", "models").put("request", protocol).put("provider", provider))
            }
            val seen = mutableSetOf<String>()
            var requests = 0
            withTimeout(15_000) {
                while (seen.size < protocols.size) {
                    val batch = JSONArray(NativeBridge.poll(handle).decodeToString())
                    for (index in 0 until batch.length()) {
                        val event = batch.getJSONObject(index)
                        when (event.getString("kind")) {
                            "http_request" -> {
                                assertEquals("GET", event.getString("method"))
                                assertEquals("https://opencode.ai/inference/go/v1/models", event.getString("url"))
                                assertEquals("Bearer fixture-key", event.getJSONObject("headers").getString("Authorization"))
                                requests++
                                dispatch(JSONObject().put("op", "io_reply").put("id", event.getString("id"))
                                    .put("status", 200).put("done", true).put("data", """
                                        {"data":[{"id":"completions","type":"chat","api":{"chat-completions":{}}},
                                        {"id":"messages","type":"chat","api":{"messages":{}}},
                                        {"id":"responses","type":"chat","api":{"responses":{}}},
                                        {"id":"vectors","type":"embedding","api":{"embeddings":{}}}]}
                                    """.trimIndent()))
                            }
                            "models" -> {
                                val choices = event.getJSONArray("items")
                                assertEquals(listOf("completions", "messages", "responses"),
                                    (0 until choices.length()).map { choices.getJSONObject(it).getString("id") })
                                assertTrue(seen.add(event.getString("request")))
                            }
                            "models_error" -> fail(event.getString("message"))
                        }
                    }
                    if (seen.size < protocols.size) delay(10)
                }
            }
            assertEquals(protocols.toSet(), seen)
            assertEquals(protocols.size, requests)
        } finally {
            NativeBridge.destroy(handle)
        }
    }

    @Test
    fun chatHistoryReadsSavedMessagesThroughNativeCore() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val preset = UUID.randomUUID().toString()
        val room = UUID.randomUUID().toString()
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json")
            .writeText("""{"name":"History fixture","chat_mode":"single","agentic_search":false}""")
        directory.resolve("workspace/conversations/$preset").apply { mkdirs() }.resolve("$room.json")
            .writeText("""{"id":"$room","name":"Pier","messages":[
                {"role":"user","content":"The pier is clear."},
                {"role":"user","agent":"env","content":"Private pier instruction."}
            ],"blocks":[]}""")
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            val round = AtomicInteger()
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val messages = body.getJSONArray("messages")
                    val latest = messages.getJSONObject(messages.length() - 1)
                    val delta = when (round.getAndIncrement()) {
                        0 -> CodeModeFixture.delta("activate", "activateSkill", JSONObject().put("name", "library"))
                        1 -> CodeModeFixture.delta("history", "exec", JSONObject().put("code", """
                            const db = await api.Library.openDB(await api.Storage.getLibrary("chats", {history:true,query:"PIER"}));
                            try { const tx = db.transaction("chats"); const root = await tx.store.get("root"); await tx.done; return root.history; }
                            finally { await db.close(); }
                        """.trimIndent()))
                        else -> {
                            val result = JSONObject(latest.getString("content"))
                            val history = result.getJSONArray("messages")
                            val correct = result.optString("chat") == room && history.length() == 1 &&
                                history.getJSONObject(0).optString("content") == "The pier is clear."
                            JSONObject().put("content", if (correct) "History read." else "Unexpected history.")
                        }
                    }
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: {\"choices\":[{\"delta\":$delta}]}\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start()
            try {
                CoreClient(context, scope, seedDefaultPreset = false).use { core ->
                    core.send(JSONObject().put("op", "configure")
                        .put("provider", JSONObject().put("url", server.url("/v1").toString()).put("model", "fixture")))
                    val loaded = async(start = CoroutineStart.UNDISPATCHED) {
                        withTimeout(15_000) { core.events.first { it.optString("kind") == "loaded" } }
                    }
                    core.send(JSONObject().put("op", "select_chat").put("preset", preset).put("id", room))
                    assertEquals(room, loaded.await().getJSONObject("chat").getString("id"))
                    val completed = async(start = CoroutineStart.UNDISPATCHED) {
                        withTimeout(15_000) { core.events.first { it.optString("kind") in listOf("completed", "error") } }
                    }
                    core.send(JSONObject().put("op", "message").put("chat", room).put("text", "Check the transcript."))
                    assertEquals("History read.", completed.await().getString("text"))
                }
            } finally {
                scope.cancel()
            }
        }
    }

    @Test
    fun chatOpenUrlDeliversMarkdownToTheModel() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val url = "https://fixture.invalid/docs/article"
        val round = AtomicInteger()
        val failure = AtomicReference<Throwable>()
        val researchAsset = AtomicReference<String>()
        val pageRef = AtomicReference<String>()
        fun tool(name: String, args: JSONObject) = CodeModeFixture.delta("tool-${round.get()}", name, args)
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    assertEquals("Mini Agent Harness/${BuildConfig.VERSION_NAME}", request.headers["User-Agent"])
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    if (request.url.encodedPath == "/v1/tools/fetch") {
                        assertEquals(url, body.getString("url"))
                        MockResponse.Builder().setHeader("Content-Type", "application/json").body(JSONObject()
                            .put("content", "<html><head><title>Source</title></head><body><nav>Junk</nav>" +
                                "<main><h1>Article</h1><a href='next'>Next</a></main></body></html>").toString()).build()
                    } else {
                        val messages = body.getJSONArray("messages")
                        val latest = messages.getJSONObject(messages.length() - 1)
                        val delta = when (round.incrementAndGet()) {
                            1 -> {
                                assertTrue("openUrl" in CodeModeFixture.activeTools(body))
                                tool("openUrl", JSONObject().put("url", url))
                            }
                            2 -> tool("realFetch", JSONObject().put("url", url))
                            3 -> {
                                val result = JSONObject(latest.getString("content"))
                                researchAsset.set(result.getString("assetUrl"))
                                pageRef.set(result.getString("ref"))
                                assertTrue(researchAsset.get().startsWith("minirp://assets/minirp.base/research-"))
                                tool("activateSkill", JSONObject().put("name", "library"))
                            }
                            4 -> tool("exec", JSONObject().put("code", """
                                const cache = await api.Library.openDB(await api.Storage.getLibrary("research"));
                                await cache.put("pages", {ref:${JSONObject.quote(pageRef.get())}}, ${JSONObject.quote(url)});
                                await cache.close();
                                return {cached:true};
                            """.trimIndent()))
                            5 -> {
                                assertTrue(JSONObject(latest.getString("content")).getBoolean("cached"))
                                tool("exec", JSONObject().put("code", """
                                    const db = await api.Library.openDB(await api.Storage.getLibrary("research"));
                                    const page = await db.get("pages", ${JSONObject.quote(url)});
                                    await db.close();
                                    return page;
                                """.trimIndent()))
                            }
                            6 -> {
                                val entry = JSONObject(latest.getString("content"))
                                assertEquals(researchAsset.get(), entry.getString("asset_url"))
                                pageRef.set(entry.getString("ref"))
                                val replacement = "# Updated article\n\n[Next](https://fixture.invalid/docs/next)"
                                tool("exec", JSONObject().put("code", """
                                    return await api.Ripgrep.replace({asset:${JSONObject.quote(researchAsset.get())},
                                        edits:[{find:${JSONObject.quote(entry.getString("content"))},replace:${JSONObject.quote(replacement)}}]});
                                """.trimIndent()))
                            }
                            7 -> {
                                assertEquals(1, JSONObject(latest.getString("content")).getInt("changes"))
                                tool("submitPage", JSONObject().put("ref", pageRef.get()))
                            }
                            8 -> {
                                val page = JSONObject(latest.getString("content"))
                                assertEquals("Source", page.getString("title"))
                                assertEquals(url, page.getString("url"))
                                assertEquals(researchAsset.get(), page.getString("assetUrl"))
                                assertEquals("# Updated article\n\n[Next](https://fixture.invalid/docs/next)", page.getString("content"))
                                JSONObject().put("content", "Page read. [Save page](${researchAsset.get()})")
                            }
                            else -> JSONObject().put("content", "Article")
                        }
                        val event = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
                        MockResponse.Builder().setHeader("Content-Type", "text/event-stream").body("data: $event\n\ndata: [DONE]\n\n").build()
                    }
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Unexpected request").build()
                }
            }
            server.start()
            val core = CoreClient(object : ContextWrapper(app) { override fun getFilesDir() = directory }, scope, seedDefaultPreset = true)
            try {
                val preset = seededPreset(core)
                core.send(JSONObject().put("op", "configure")
                    .put("provider", JSONObject().put("url", server.url("/v1")).put("model", "fixture"))
                    .put("settings", JSONObject().put("search_key", "test").put("search_url", server.url("/").toString())
                        .put("fetch_backend", "api")))
                core.send(JSONObject().put("op", "message").put("text", "Open the source."))
                var block = ""
                var room = ""
                val completed = withTimeout(20_000) {
                    core.events.first { event ->
                        failure.get()?.let { throw AssertionError("openUrl fixture failed", it) }
                        check(event.optString("kind") != "error") { event.toString() }
                        if (event.optString("kind") == "loaded") room = event.getJSONObject("chat").getString("id")
                        if (event.optString("kind") == "turn_end" &&
                            event.optJSONObject("asset_links")?.has(researchAsset.get()) == true) block = event.getString("block")
                        event.optString("kind") == "completed"
                    }
                }
                assertEquals("Page read. [Save page](${researchAsset.get()})", completed.getString("text"))
                val download = JSONObject().put("op", "display_asset_open").put("url", researchAsset.get())
                    .put("preset", preset).put("room", room).put("block", block)
                assertEquals("Source.md", core.displayAssetInfo(download).getString("name"))
                val bytes = ByteArrayOutputStream().also { core.saveDisplayAsset(download, it) }
                assertEquals("# Updated article\n\n[Next](https://fixture.invalid/docs/next)", bytes.toString(Charsets.UTF_8))
            } finally {
                core.close()
                scope.cancel()
                directory.deleteRecursively()
            }
        }
    }

    @Test
    fun longPresetSessionAppliesOneCheckpointAndSendsOnlyTheRetainedContext() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) {
            override fun getFilesDir() = directory
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            server.start()
            fun replyDelta(delta: JSONObject, promptTokens: Int = 0) {
                val event = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
                if (promptTokens > 0) event.put("usage", JSONObject().put("prompt_tokens", promptTokens))
                server.enqueue(MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                    .body("data: $event\n\ndata: [DONE]\n\n").build())
            }
            fun reply(text: String, promptTokens: Int = 0) = replyDelta(JSONObject().put("content", text), promptTokens)
            val noteKey = "notes/lantern"
            val note = "灯笼的位置是东门内侧。"
            replyDelta(CodeModeFixture.delta("activate-library", "activateSkill", JSONObject().put("name", "library")))
            replyDelta(CodeModeFixture.delta("save-lantern", "exec", JSONObject().put("code", "const u=await api.Storage.getLibrary('memory');const d=await api.Library.openDB(u);const t=d.transaction('notes','readwrite');await t.store.put({content:${JSONObject.quote(note)}},${JSONObject.quote(noteKey)});await t.done;await d.close();")))
            reply("已记录。")
            reply("旧回复也已记录。", promptTokens = 16_400)
            reply("接续状态：保留绿色灯笼。\n## Memory DB index\n" +
                JSONObject().put("key", noteKey).put("when", "核实灯笼的准确位置。"))
            replyDelta(CodeModeFixture.delta("read-lantern", "exec", JSONObject().put("code", "const u=await api.Storage.getLibrary('memory');const d=await api.Library.openDB(u);const t=d.transaction('notes');const x=await t.store.get(${JSONObject.quote(noteKey)});await t.done;await d.close();return x;")))
            reply("继续编辑。")
            reply("完成。")
            val core = CoreClient(context, scope)
            try {
                val preset = core.query(JSONObject().put("op", "create_preset").put("open", true)
                    .put("interview", false).put("name", "长预设回归")).getString("preset")
                core.send(JSONObject().put("op", "configure").put("provider", JSONObject()
                    .put("id", "fixture").put("protocol", "openai").put("url", server.url("/v1").toString())
                    .put("model", "fixture").put("context_window", 20_000).put("max_output", 2_000)
                    .put("compact_at_percent", 80).put("background_compaction", false)))
                val original = "绿色灯笼原始记录 " + "长".repeat(5_000)
                val oldTail = "触发压缩前的最近一条消息"
                suspend fun turn(text: String, answer: String) {
                    val completed = async(start = CoroutineStart.UNDISPATCHED) {
                        withTimeout(15_000) { core.events.first { event ->
                            check(event.optString("kind") != "error") { event.toString() }
                            event.optString("kind") == "completed" && event.optString("agent") == "preset"
                        } }
                    }
                    core.send(JSONObject().put("op", "message").put("agent", "preset")
                        .put("preset", preset).put("text", text))
                    assertEquals(answer, completed.await().getString("text"))
                }
                turn(original, "已记录。")
                turn(oldTail, "旧回复也已记录。")
                turn("继续编辑预设", "继续编辑。")
                turn("再改一处", "完成。")
                assertEquals(8, server.requestCount)
                val requests = List(8) {
                    JSONObject(checkNotNull(server.takeRequest(2, java.util.concurrent.TimeUnit.SECONDS))
                        .body!!.utf8())
                }
                val initial = requests[0].getJSONArray("messages")
                assertEquals(original, initial.getJSONObject(initial.length() - 1).getString("content"))
                val retainedRequests = requests.drop(1)
                val messages = retainedRequests.map { it.getJSONArray("messages") }
                val checkpoint = messages[3]
                assertTrue(checkpoint.getJSONObject(0).getString("content").contains("PresetAgent"))
                assertTrue((1 until checkpoint.length()).any {
                    checkpoint.getJSONObject(it).getString("content").startsWith("Write a continuation checkpoint")
                })
                assertTrue((0 until checkpoint.length()).any { checkpoint.getJSONObject(it).getString("content") == oldTail })
                assertTrue((0 until checkpoint.length()).any {
                    val item = checkpoint.getJSONObject(it)
                    item.getString("role") == "user" && item.getString("content") ==
                        "Readable Memory DB keys for this checkpoint (data):\n[\"$noteKey\"]"
                })
                val tools = retainedRequests[3].getJSONArray("tools")
                assertEquals(setOf("exec", "reset"), (0 until tools.length()).map {
                    tools.getJSONObject(it).getJSONObject("function").getString("name")
                }.toSet())
                val tool = (0 until tools.length()).map { tools.getJSONObject(it).getJSONObject("function") }
                    .single { it.getString("name") == "exec" }
                assertEquals("exec", tool.getString("name"))
                val memory = JSONObject(tool.getString("description").substringAfter("Active functions by skill: "))
                    .getJSONArray("library")
                assertEquals(emptySet<String>(),
                    (0 until memory.length()).map(memory::getString).toSet())
                assertEquals(4, messages[4].length())
                assertEquals("继续编辑预设", messages[4].getJSONObject(3).getString("content"))
                assertFalse(messages[4].toString().contains(note))
                assertTrue((0 until messages[5].length()).any {
                    val item = messages[5].getJSONObject(it)
                    item.getString("role") == "tool" && item.getString("content").contains(note)
                })
                for (retained in messages.drop(4)) {
                    assertEquals(1, (0 until retained.length()).count {
                        val item = retained.getJSONObject(it)
                        item.getString("role") == "system" && item.getString("content").startsWith("Earlier conversation was compacted.")
                    })
                    val summary = retained.getJSONObject(2)
                    assertEquals("user", summary.getString("role"))
                    assertTrue(summary.getString("content").contains("保留绿色灯笼"))
                    assertTrue(summary.getString("content").contains(noteKey))
                    assertFalse(retained.toString().contains(original))
                    assertFalse(retained.toString().contains(oldTail))
                    assertFalse(retained.toString().contains("旧回复也已记录。"))
                }
                assertEquals("再改一处", messages.last().getJSONObject(messages.last().length() - 1).getString("content"))
            } finally {
                core.close()
                scope.cancel()
                directory.deleteRecursively()
            }
        }
    }

    @Test
    fun aPresetTurnRetriesAServiceUnavailableResponseOnAndroid() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            server.start()
            server.enqueue(MockResponse.Builder().code(503).body("Fixture provider unavailable").build())
            server.enqueue(MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                .body("data: {\"choices\":[{\"delta\":{\"content\":\"Preset reply after retry.\"}}]}\n\ndata: [DONE]\n\n").build())
            val core = CoreClient(context, scope)
            try {
                val preset = core.query(JSONObject().put("op", "create_preset").put("open", true)
                    .put("interview", false).put("name", "Retry fixture")).getString("preset")
                core.send(JSONObject().put("op", "configure").put("provider", JSONObject()
                    .put("id", "fixture").put("protocol", "openai").put("url", server.url("/v1").toString())
                    .put("model", "fixture")))
                val text = "Edit the existing preset."
                core.send(JSONObject().put("op", "message").put("agent", "preset").put("preset", preset).put("text", text))
                val completed = withTimeout(15_000) {
                    core.events.first { event ->
                        check(event.optString("kind") != "error") { event.optString("message") }
                        event.optString("kind") == "completed" && event.optString("agent") == "preset"
                    }
                }
                assertEquals("Preset reply after retry.", completed.getString("text"))
                assertEquals(2, server.requestCount)
                val messages = List(2) {
                    JSONObject(checkNotNull(server.takeRequest(2, java.util.concurrent.TimeUnit.SECONDS))
                        .body!!.utf8()).getJSONArray("messages")
                }
                assertEquals(messages[0].toString(), messages[1].toString())
                assertEquals(text, messages[1].getJSONObject(messages[1].length() - 1).getString("content"))
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    @Test
    fun nativeCoreRestoresPresetAndRoomFromPortableFiles() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        fun client(name: String) = CoreClient(
            object : ContextWrapper(app) {
                override fun getFilesDir() = directory.resolve(name).apply { mkdirs() }
            },
            scope,
        )
        fun command(op: String) = JSONObject().put("op", op)
        val source = client("source")
        val target = client("target")
        try {
            val preset = source.query(command("create_preset").put("name", "Portable fixture")
                .put("open", true).put("interview", false)).getString("preset")
            source.send(command("select_chat").put("preset", preset))
            val loaded = withTimeout(10_000) { source.events.first { it.optString("kind") == "loaded" } }
            val room = loaded.getJSONObject("chat").getString("id")
            source.send(command("system_message").put("chat", room).put("preset", preset).put("text", "Persistent Room note"))
            withTimeout(10_000) { source.events.first { it.optString("kind") == "system" } }

            suspend fun export(type: String): File {
                val file = directory.resolve("portable.minirp-$type")
                val result = source.query(
                    command("archive_export").put("type", type).put("preset", preset)
                        .put("room", room).put("path", file.path),
                )
                assertEquals("archive_exported", result.getString("kind"))
                return file
            }
            val roomFile = export("room")
            val db = "conversations/$preset/$room/agents/chat.sqlite"
            ZipFile(roomFile).use {
                assertNotNull(it.getEntry("conversations/$preset/$room.json"))
                assertNotNull(it.getEntry(db))
            }
            suspend fun restore(type: String) {
                val file = export(type)
                val result = target.query(command("archive_import").put("type", type).put("path", file.path))
                assertEquals("archive_imported", result.getString("kind"))
                assertEquals(preset, result.getString("preset"))
            }
            restore("preset")
            assertFalse(directory.resolve("target/workspace/$db").exists())
            restore("save")
            assertTrue(directory.resolve("target/workspace/$db").isFile)
            // Pre-block archives held a full world document per revision. Exercise the first
            // export on device before opening this ordinary (non-ensemble) conversation.
            val root = directory.resolve("target/workspace")
            val restoredLibrary = root.resolve("conversations/$preset/$room.library")
            assertEquals(room, restoredLibrary.readRoomHead().getJSONObject("room").getString("id"))
            // Seed a different, not-yet-migrated room from the portable export.
            // Never patch a live Library or copy an open SQLite database.
            val historyRoom = UUID.randomUUID().toString()
            val record = root.resolve("conversations/$preset/$historyRoom.json")
            val document = ZipFile(roomFile).use { zip ->
                val path = "conversations/$preset/$room.json"
                zip.getInputStream(checkNotNull(zip.getEntry(path))).bufferedReader().use {
                    JSONObject(it.readText()).put("id", historyRoom)
                }
            }
            assertEquals("Persistent Room note", document.getJSONArray("blocks").getJSONObject(0).getString("content"))
            val random = ByteArray(768 * 1024).also { java.util.Random(1500).nextBytes(it) }
            val shared = android.util.Base64.encodeToString(random, android.util.Base64.NO_WRAP)
            // Many revisions reference one incompressible file. Count it once and check every byte.
            val attachmentId = UUID.randomUUID().toString()
            val attachment = root.resolve("attachments/$attachmentId")
            attachment.parentFile!!.mkdirs()
            val large = InstrumentationRegistry.getArguments().getString("largeRoomAttachment") == "true"
            attachment.outputStream().buffered().use { output ->
                val rng = java.util.Random(1501)
                val chunk = ByteArray(64 * 1024)
                repeat(if (large) 256 else 8) {
                    rng.nextBytes(chunk)
                    output.write(chunk)
                }
            }
            val revisions = 32
            val agentDirectory = root.resolve("conversations/$preset/$historyRoom/agents").apply { mkdirs() }
            val sessions = ZipFile(roomFile).use { zip ->
                listOf("chat", "env", "search", "fetch", "title").mapNotNull { role ->
                    val entry = zip.getEntry("conversations/$preset/$room/agents/$role.sqlite") ?: return@mapNotNull null
                    agentDirectory.resolve("$role.sqlite").also { file ->
                        zip.getInputStream(entry).use { input -> file.outputStream().use { output -> input.copyTo(output) } }
                    }
                }
            }
            assertTrue(sessions.any { it.name == "chat.sqlite" })
            repeat(revisions) { index ->
                val revision = index.toString(16).padStart(12, '0')
                val world = root.resolve("versions/$revision/world.json")
                world.parentFile!!.mkdirs()
                sessions.forEach { it.copyTo(world.resolveSibling(it.name)) }
                world.writeText("""{"payload":"$shared","revision":$index}""")
                document.getJSONArray("blocks").put(JSONObject().put("kind", "user")
                    .put("id", "fixture-$index").put("content", "History $index").put("version", revision)
                    .put("attachments", JSONArray().put(JSONObject().put("id", attachmentId)
                        .put("name", "sample.bin").put("mime", "application/octet-stream").put("size", attachment.length()))))
            }
            record.writeText(document.toString())
            val archive = directory.resolve("history.minirp-room")
            val started = android.os.SystemClock.elapsedRealtime()
            val exported = target.query(command("archive_export").put("type", "room").put("preset", preset)
                .put("room", historyRoom).put("path", archive.path), timeoutMillis = 90_000)
            assertEquals("archive_exported", exported.getString("kind"))
            val elapsed = android.os.SystemClock.elapsedRealtime() - started
            androidx.test.platform.app.InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("stream", "Ordinary room history: $elapsed ms, " + archive.length() + " bytes")
            })
            assertTrue(archive.length() < attachment.length() + shared.length.toLong() * revisions / 4)
            ZipFile(archive).use { zip ->
                val entries = zip.entries().asSequence().map { it.name }.toList()
                val portablePath = "conversations/$preset/$historyRoom.json"
                assertNull(zip.getEntry("conversations/$preset/$historyRoom.library"))
                zip.getInputStream(checkNotNull(zip.getEntry(portablePath))).bufferedReader().use {
                    assertEquals(revisions + 1, JSONObject(it.readText()).getJSONArray("blocks").length())
                }
                assertEquals(1, entries.count { it == "attachments/$attachmentId" })
                assertEquals(revisions, entries.count { it.startsWith("versions/") && it.endsWith("/world.json") })
                assertEquals(revisions, entries.count { it.startsWith("versions/") && it.endsWith("/chat.sqlite") })
                assertTrue(entries.count { it.startsWith("version-blocks/") } in 1..(70 + sessions.sumOf { (it.length() + 32767) / 32768 }.toInt()))
            }
            val imported = client("history")
            try {
                val importStarted = android.os.SystemClock.elapsedRealtime()
                val result = imported.query(command("archive_import").put("type", "room").put("path", archive.path),
                    timeoutMillis = 90_000)
                assertEquals("archive_imported", result.getString("kind"))
                val importElapsed = android.os.SystemClock.elapsedRealtime() - importStarted
                androidx.test.platform.app.InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                    putString("stream", "Imported $revisions revisions in $importElapsed ms")
                })
                val restoredRoot = directory.resolve("history/workspace")
                val restoredFile = restoredRoot.resolve("attachments/$attachmentId")
                assertEquals(attachment.length(), restoredFile.length())
                attachment.inputStream().use { input ->
                    restoredFile.inputStream().use { output ->
                        val chunk = ByteArray(64 * 1024)
                        val copy = ByteArray(chunk.size)
                        val reader = java.io.DataInputStream(output)
                        while (true) {
                            val count = input.read(chunk)
                            if (count < 0) break
                            reader.readFully(copy, 0, count)
                            assertTrue(chunk.contentEquals(copy))
                        }
                    }
                }
                val restoredRoom = restoredRoot.resolve("conversations/$preset/$historyRoom.library").readRoomHead()
                assertEquals(revisions + 1, restoredRoom.getInt("blocks"))
                repeat(revisions) { index ->
                    val revision = index.toString(16).padStart(12, '0')
                    assertTrue(restoredRoot.resolve("versions/$revision/world.json.blocks").isFile)
                    assertFalse(restoredRoot.resolve("versions/$revision/world.json").exists())
                }
                suspend fun loadedAfter(request: JSONObject? = null): JSONObject {
                    if (request != null) imported.send(request)
                    val event = withTimeout(15_000) {
                        imported.events.first { it.optString("kind") in setOf("loaded", "error") }
                    }
                    assertEquals(event.optString("message"), "loaded", event.getString("kind"))
                    return event
                }
                // Import already selected the room before completing archive_import.
                val points = listOf(16, 0, revisions - 1)
                for (index in points) {
                    val original = if (index == points.first()) loadedAfter()
                        else loadedAfter(command("select_chat").put("preset", preset).put("id", historyRoom))
                    assertEquals(historyRoom, original.getJSONObject("chat").getString("id"))
                    val fork = loadedAfter(command("branch").put("preset", preset).put("chat", historyRoom)
                        .put("mode", "edit").put("block", "fixture-$index"))
                    assertEquals("History $index", fork.getJSONObject("draft").getString("text"))
                    val forkId = fork.getJSONObject("chat").getString("id")
                    assertNotEquals(historyRoom, forkId)
                    val stored = restoredRoot.resolve("conversations/$preset/$forkId.library")
                        .readRoomHead().getJSONObject("room")
                    assertEquals(index, stored.getJSONObject("world").getInt("revision"))
                    assertEquals(shared, stored.getJSONObject("world").getString("payload"))
                    assertTrue(restoredRoot.resolve("conversations/$preset/$forkId/agents/chat.sqlite").isFile)
                }
            } finally { imported.close() }
            target.send(command("select_chat").put("preset", preset).put("id", room))
            val restored = withTimeout(10_000) { target.events.first { it.optString("kind") == "loaded" } }
            assertEquals("Persistent Room note",
                restored.getJSONObject("chat").getJSONArray("blocks").getJSONObject(0).getString("content"))
        } finally {
            source.close()
            target.close()
            scope.cancel()
            directory.deleteRecursively()
        }
    }

    @Test
    fun renamedAppKeepsItsLauncherComponent() {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val launcher = app.packageManager.getLaunchIntentForPackage(app.packageName)
        assertEquals("MiniRP", app.getString(R.string.app_name))
        assertEquals("com.minichat.app.MainActivity", launcher?.component?.className)
    }

    @Test
    fun presetEditorUsesItsOwnSessionWithoutCreatingAChat() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val root =
            object : ContextWrapper(app) {
                override fun getFilesDir(): File = directory
            }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(root, scope)
        try {
            val initial =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "ready" } }
            assertEquals("", initial.getString("preset"))
            val created =
                core.query(
                    JSONObject()
                        .put("op", "create_preset")
                        .put("open", true)
                        .put("name", "Preset fixture")
                )
            assertEquals("preset_opened", created.getString("kind"))
            assertTrue(created.getBoolean("created"))
            val preset = created.getString("preset")
            assertEquals(preset, UUID.fromString(preset).toString())
            core.send(
                JSONObject()
                    .put("op", "system_message")
                    .put("agent", "preset")
                    .put("preset", preset)
                    .put("text", "Preset-only note")
            )
            withTimeout(10_000) { core.events.first { it.optString("kind") == "system" } }
            val reopened = core.query(JSONObject().put("op", "open_preset").put("preset", preset))
            assertEquals(
                "Preset-only note",
                reopened.getJSONArray("blocks").getJSONObject(0).getString("content"),
            )
            assertFalse(directory.resolve("workspace/conversations").exists())
            core.query(
                JSONObject().put("op", "delete_preset").put("id", preset).put("preset", preset)
            )
            val home = withTimeout(10_000) { core.events.first { it.optString("kind") == "home" } }
            assertEquals("", home.getString("preset"))
            val page = core.query(JSONObject().put("op", "library_page"))
            assertEquals(0, page.getJSONArray("items").length())
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun signedPluginSettingIconLoadsThroughTheNativeAssetStream() = runBlocking {
        val fixture = InstrumentationRegistry.getArguments().getString("settingIconFixture")
        assumeTrue("Pass the signed room-status example with -e settingIconFixture", fixture != null)
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope)
        try {
            withTimeout(25_000) {
                core.query(JSONObject().put("op", "plugin_install").put("path", fixture))
                val settings = core.query(JSONObject().put("op", "plugin_settings")).getJSONArray("items")
                val setting = (0 until settings.length()).map(settings::getJSONObject)
                    .single { it.getString("key") == "about-status" }
                val url = setting.getString("icon")
                assertEquals("minirp://assets/example.minichat.roomstatus/settings-icon", url)
                val png = core.readAsset(url, 256 * 1024)
                val image = requireNotNull(BitmapFactory.decodeByteArray(png, 0, png.size))
                assertEquals(48, image.width)
                assertEquals(48, image.height)
            }
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun signedPluginToolEmitsBothPresentationsThroughTheNativeCore() = runBlocking {
        val fixture = InstrumentationRegistry.getArguments().getString("settingIconFixture")
        assumeTrue("Pass the signed room-status example with -e settingIconFixture", fixture != null)
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope, seedDefaultPreset = true)
        val line = "Gate closed."
        val tool = "report"
        val statusSkill = "minirp://skills/example.minichat.roomstatus/status"
        fun stream(delta: JSONObject) = MockResponse.Builder()
            .setHeader("Content-Type", "text/event-stream")
            .body("data: " + JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta))) + "\n\ndata: [DONE]\n\n")
            .build()
        fun call(id: String, name: String, arguments: JSONObject) = stream(CodeModeFixture.delta(id, name, arguments))
        try {
            MockWebServer().use { server ->
                server.start()
                server.enqueue(call("activate", "activateSkill", JSONObject().put("name", statusSkill)))
                server.enqueue(call("report", "exec", JSONObject().put("code",
                    "return await (await api.Skills.open('$statusSkill')).report({line:${JSONObject.quote(line)}});")))
                server.enqueue(stream(JSONObject().put("content", "Report saved.")))
                val preset = seededPreset(core)
                core.query(JSONObject().put("op", "plugin_install").put("path", fixture))
                core.query(JSONObject().put("op", "plugin_locale").put("locale", "zh-Hans"))
                core.send(JSONObject().put("op", "configure")
                    .put("provider", JSONObject().put("protocol", "openai")
                        .put("url", server.url("/v1").toString()).put("model", "fixture").put("key", "fixture"))
                    .put("agents", JSONObject().put("title", JSONObject())))
                core.send(JSONObject().put("op", "select_chat").put("preset", preset))
                core.send(JSONObject().put("op", "message").put("text", "Verify the station.").put("locale", "zh-Hans"))
                var arguments: JSONObject? = null
                val result = withTimeout(30_000) {
                    core.events.first { event ->
                        check(event.optString("kind") != "error") { event.toString() }
                        if (event.optString("name") != tool) return@first false
                        if (event.optString("kind") == "tool_start") arguments = event.getJSONObject("tool_arguments_ui")
                        event.optString("kind") == "tool_end"
                    }.getJSONObject("tool_result_ui")
                }
                val input = requireNotNull(arguments)
                assertEquals("上报的状态", input.getString("title"))
                assertEquals("已保存的状态", result.getString("title"))
                assertEquals(line, input.getJSONObject("state").getJSONObject("data").getString("line"))
                assertEquals(line, result.getJSONObject("state").getJSONObject("data").getJSONObject("value").getString("line"))
                assertNotEquals(input.getString("program"), result.getString("program"))
            }
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun installedModuleSuppliesAnAssetThroughTheNativeCore() = runBlocking {
        val fixture = InstrumentationRegistry.getArguments().getString("pluginFixture")
        assumeTrue("Pass the signed stream-assets example with -e pluginFixture", fixture != null)
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope)
        try {
            withTimeout(25_000) {
                val installed = core.query(JSONObject().put("op", "plugin_install").put("path", fixture))
                assertEquals("stream-example", installed.getJSONObject("item").getString("id"))
                val bytes = core.readAsset("minirp://assets/example.minichat.stream/sample", 2 * 1024 * 1024)
                assertEquals(1_000_003, bytes.size)
                assertTrue(bytes.all { it == 42.toByte() })
            }
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun nativePackageVerifiesSignerAndStreamsAssets() = runBlocking {
        val fixture = InstrumentationRegistry.getArguments().getString("pluginFixture")
        assumeTrue("Pass a signed stream-assets example with -e pluginFixture", fixture != null)
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val root =
            object : ContextWrapper(app) {
                override fun getFilesDir(): File = directory
            }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(root, scope, seedDefaultPreset = true)
        try {
            val initialPreset = seededPreset(core)
            val builtIns = core.query(JSONObject().put("op", "plugins_list")).getJSONArray("items")
            assertEquals(1, builtIns.length())
            assertEquals("base", builtIns.getJSONObject(0).getString("name"))
            val licensePage =
                core
                    .query(
                        JSONObject()
                            .put("op", "plugin_page")
                            .put("id", "base")
                            .put("key", "license-minirp")
                    )
                    .getJSONObject("item")
            val licenseUrl =
                licensePage.getJSONArray("items").getJSONObject(0).getString("assetUrl")
            assertEquals("minirp://assets/minirp.base/project-license", licenseUrl)
            assertTrue(
                core.readAsset(licenseUrl, 64 * 1024).decodeToString().contains("MIT License")
            )

            val packageInfo =
                core
                    .query(JSONObject().put("op", "plugin_install").put("path", fixture))
                    .getJSONObject("item")
            assertEquals("example.minichat.stream", packageInfo.getString("packageName"))
            val signer = packageInfo.getString("signer")
            assertEquals(64, signer.length)
            val docsUrl = "minirp://assets/example.minichat.stream/about"
            val second =
                core
                    .query(JSONObject().put("op", "create_preset").put("open", true).put("interview", false))
                    .getString("preset")
            fun selectScope(
                mode: String,
                ids: List<String> = emptyList(),
                id: String = "stream-example",
            ) =
                JSONObject()
                    .put("op", "plugin_scope")
                    .put("id", id)
                    .put("scope", JSONObject().put("mode", mode).put("presets", JSONArray(ids)))
            suspend fun home(id: String) {
                core.send(JSONObject().put("op", "home").put("preset", id))
                withTimeout(10_000) {
                    core.events.first { event ->
                        check(event.optString("kind") != "error") { event.optString("message") }
                        event.optString("kind") == "home" && event.optString("preset") == id
                    }
                }
            }
            assertTrue(
                runCatching { core.query(selectScope("include", listOf("default"))) }.isFailure
            )
            core.query(selectScope("include", listOf(initialPreset)))
            assertTrue(runCatching { core.readAsset(docsUrl, 64 * 1024) }.isFailure)
            home(initialPreset)
            val docs = core.readAsset(docsUrl, 64 * 1024)
            assertTrue(docs.decodeToString().contains("Stream assets example"))
            assertArrayEquals(
                docs,
                core.readAsset("minichat://assets/example.minichat.stream/about", 64 * 1024),
            )
            core.query(selectScope("exclude", listOf(initialPreset)))
            assertTrue(runCatching { core.readAsset(docsUrl, 64 * 1024) }.isFailure)
            home(second)
            assertArrayEquals(docs, core.readAsset(docsUrl, 64 * 1024))
            assertTrue(
                runCatching { core.query(selectScope("exclude", listOf(second), "base")) }.isFailure
            )
            core.query(selectScope("global"))
            home(initialPreset)
            val chunks =
                core.readAsset("minirp://assets/example.minichat.stream/sample", 2 * 1024 * 1024)
            assertEquals(1_000_003, chunks.size)
            assertTrue(chunks.all { it == 42.toByte() })

            val open =
                core
                    .query(JSONObject().put("op", "asset_open").put("url", docsUrl))
                    .getJSONObject("result")
                    .getString("handle")
            val pull = { JSONObject().put("op", "asset_pull").put("handle", open) }
            val firstPart = core.query(pull()).getJSONObject("result").getString("transfer")
            assertArrayEquals(docs, core.takeBinary(firstPart))
            core.query(JSONObject().put("op", "plugin_install").put("path", fixture))
            assertTrue(runCatching { core.query(pull()) }.isFailure)
            assertArrayEquals(docs, core.readAsset(docsUrl, 64 * 1024))

            core.send(JSONObject().put("op", "system_message").put("text", "Fixture context"))
            val loaded =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            val chat = loaded.getJSONObject("chat").getString("id")
            core.send(JSONObject().put("op", "plugin_command").put("id", "stream-example"))
            // The signed example stores sizes in a ContainerFS Library. Only inspect
            // checkpointed copies from this test's isolated workspace.
            val files = directory.resolve("workspace/plugins/storage/files")
            val snapshot = directory.resolve("plugin-db-check.sqlite")
            val observed = mutableSetOf<String>()
            val stored = withTimeoutOrNull(20_000) {
                var bytes: String? = null
                while (bytes == null) {
                    delay(80)
                    for (file in files.listFiles().orEmpty()) {
                        if (!file.isFile || runCatching { UUID.fromString(file.name) }.isFailure) continue
                        val wal = file.resolveSibling(file.name + "-wal")
                        if (wal.length() > 0) continue
                        bytes = try {
                            file.copyTo(snapshot, overwrite = true)
                            android.database.sqlite.SQLiteDatabase.openDatabase(
                                snapshot.absolutePath, null, android.database.sqlite.SQLiteDatabase.OPEN_READONLY
                            ).use { db ->
                                db.rawQuery(
                                    "SELECT original,value FROM records WHERE store = ?",
                                    arrayOf("sizes"),
                                ).use { rows ->
                                    var found: String? = null
                                    while (rows.moveToNext()) {
                                        // Android and System.Text.Json can escape slashes differently.
                                        val key = JSONArray("[${rows.getString(0)}]").getString(0)
                                        observed.add(key.substringAfterLast('/'))
                                        if (key == "$chat/last-size") found = rows.getString(1)
                                    }
                                    found
                                }
                            }
                        } catch (_: android.database.sqlite.SQLiteException) {
                            null
                        } catch (_: java.io.IOException) {
                            null
                        }
                        if (bytes != null) break
                    }
                }
                bytes
            }
            assertEquals("Observed size records: $observed, files: ${files.listFiles()?.size}", "1000003", stored)
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun nativeCoreLoadsLegacyChatAndRunsBuiltInV8Plugin() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        File(directory, "workspace/presets")
            .apply { mkdirs() }
            .resolve("default.json")
            .writeText("""{"name":"Default"}""")
        val parent = File(directory, "workspace/conversations/default").apply { mkdirs() }
        File(parent, "legacy.json")
            .writeText(
                """{"name":"Old","chat":{"history":[{"role":"user","content":"旧记录🙂"}]},"trace":[false,null],"blocks":{}}"""
            )
        val context =
            object : ContextWrapper(app) {
                override fun getFilesDir(): File = directory
            }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope, seedDefaultPreset = true)
        try {
            val preset = seededPreset(core)
            val migrated =
                core
                    .query(JSONObject().put("op", "library_page").put("preset", preset))
                    .getJSONArray("items")
                    .getJSONObject(0)
                    .getString("id")
            assertEquals(migrated, UUID.fromString(migrated).toString())
            core.send(
                JSONObject().put("op", "select_chat").put("preset", preset).put("id", migrated)
            )
            val loaded =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            assertEquals(
                "旧记录🙂",
                loaded
                    .getJSONObject("chat")
                    .getJSONArray("blocks")
                    .getJSONObject(0)
                    .getString("content"),
            )
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun nativeCoreStreamsToolsAndPersistsUnicodeMemory() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context =
            object : ContextWrapper(app) {
                override fun getFilesDir(): File = directory
            }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val server = MockWebServer()
        server.start()
        val tool =
            CodeModeFixture.call("memory-write", "exec", JSONObject().put("code", "const u=await api.Storage.getLibrary('memory');const d=await api.Library.openDB(u);const t=d.transaction('notes','readwrite');await t.store.put({content:'完整正文🙂'},'probe/answer');await t.done;await d.close();"))
        fun event(delta: JSONObject) =
            "data: " +
                JSONObject()
                    .put("choices", org.json.JSONArray().put(JSONObject().put("delta", delta))) +
                "\n\ndata: [DONE]\n\n"
        server.enqueue(
            MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                .body(event(CodeModeFixture.delta("activate-library", "activateSkill", JSONObject().put("name", "library"))))
                .build()
        )
        server.enqueue(
            MockResponse.Builder()
                .setHeader("Content-Type", "text/event-stream")
                .body(
                    event(
                        JSONObject()
                            .put("reasoning_content", "记住任务")
                            .put("tool_calls", org.json.JSONArray().put(tool))
                    )
                )
                .build()
        )
        server.enqueue(
            MockResponse.Builder()
                .setHeader("Content-Type", "text/event-stream")
                .body(event(JSONObject().put("content", "已保存🙂")))
                .build()
        )
        val core = CoreClient(context, scope, seedDefaultPreset = true)
        try {
            val preset = seededPreset(core)
            core.send(
                JSONObject()
                    .put("op", "configure")
                    .put(
                        "provider",
                        JSONObject()
                            .put("protocol", "openai")
                            .put("url", server.url("/v1").toString())
                            .put("model", "fixture")
                            .put("key", "test"),
                    )
            )
            val loaded = async(start = CoroutineStart.UNDISPATCHED) {
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            }
            core.send(JSONObject().put("op", "select_chat").put("preset", preset))
            val original = loaded.await().getJSONObject("chat").getString("id")
            core.send(JSONObject().put("op", "rename").put("name", "Branch fixture"))
            val attachment =
                directory.resolve("workspace/attachments/notes").apply {
                    parentFile!!.mkdirs()
                    writeText("%PDF-1.7")
                }
            var toolFinished = false
            var thoughts = false
            var source = ""
            var completion: JSONObject? = null
            var replyFooter: JSONObject? = null
            val observed = async(start = CoroutineStart.UNDISPATCHED) {
                withTimeout(30_000) { core.events.first { event ->
                    if (event.optString("type") == "reasoning") thoughts = true
                    when (event.optString("kind")) {
                        "error" -> error(event.toString())
                        "tool_end" -> toolFinished = true
                        "user" -> source = event.getString("block")
                        "completed" -> completion = event
                        "reply_end" -> replyFooter = event
                    }
                    completion != null && replyFooter != null
                } }
            }
            core.send(
                JSONObject()
                    .put("op", "message")
                    .put("text", "记住任务")
                    .put(
                        "attachments",
                        org.json
                            .JSONArray()
                            .put(
                                JSONObject()
                                    .put("id", attachment.name)
                                    .put("name", "notes.pdf")
                                    .put("mime", "application/pdf")
                            ),
                    )
            )
            observed.await()
            assertEquals("已保存🙂", checkNotNull(completion).getString("text"))
            assertTrue(toolFinished)
            assertTrue(thoughts)
            val footer = checkNotNull(replyFooter)
            assertEquals("已保存🙂", footer.getString("reply"))
            core.send(
                JSONObject()
                    .put("op", "memory")
                    .put("tool", "db_read")
                    .put("arguments", JSONObject().put("key", "probe/answer"))
            )
            val memory =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "memory" } }
            assertEquals("完整正文🙂", memory.getJSONObject("result").getString("content"))

            core.send(
                JSONObject()
                    .put("op", "branch")
                    .put("chat", original)
                    .put("block", source)
                    .put("mode", "edit")
            )
            val edited =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            val draft = edited.getJSONObject("draft")
            assertEquals("记住任务", draft.getString("text"))
            assertEquals(
                "notes.pdf",
                draft.getJSONArray("attachments").getJSONObject(0).getString("name"),
            )
            assertEquals(0, edited.getJSONObject("chat").getJSONArray("blocks").length())

            core.send(
                JSONObject().put("op", "select_chat").put("preset", preset).put("id", original)
            )
            withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            core.send(
                JSONObject()
                    .put("op", "branch")
                    .put("chat", original)
                    .put("block", footer.getString("id"))
                    .put("mode", "reply")
            )
            val continued =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            assertTrue(continued.isNull("draft"))
            val blocks = continued.getJSONObject("chat").getJSONArray("blocks")
            assertEquals(
                footer.getString("id"),
                blocks.getJSONObject(blocks.length() - 1).getString("id"),
            )
            withTimeout(10_000) {
                core.events.first { it.optString("kind") == "busy" && !it.optBoolean("value") }
            }
            assertEquals(3, server.requestCount)
        } finally {
            core.close()
            scope.cancel()
            server.close()
        }
    }

    @Test
    fun webViewCapturesCompleteMarkdown() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val server = MockWebServer()
        server.start()
        val html =
            "<html><head><title>Local capture</title></head><body><h1>Article</h1><p>" +
                "完整正文 retained text. ".repeat(10_000) +
                "</p><a href='/end'>FINALMARKER</a></body></html>"
        repeat(3) {
            server.enqueue(
                MockResponse.Builder()
                    .setHeader("Content-Type", "text/html; charset=utf-8")
                    .body(html)
                    .build()
            )
        }
        val browser = BrowserHost(app)
        fun request(tool: String, arguments: JSONObject = JSONObject()) =
            JSONObject().put("job", "probe").put("tool", tool).put("arguments", arguments)
        try {
            browser.execute(
                request("browser_navigate", JSONObject().put("url", server.url("/").toString()))
            )
            val snapshot = browser.execute(request("browser_snapshot")).getString("snapshot")
            assertTrue(snapshot.contains("FINALMARKER — " + server.url("/end")))
            val page = browser.execute(request("capture_page"))
            assertTrue(page.getString("content").length > 150_000)
            assertTrue(page.getString("content").contains("FINALMARKER"))
            assertTrue(page.getString("content").contains(server.url("/end").toString()))
        } finally {
            withContext(Dispatchers.Main) { browser.close() }
            server.close()
        }
    }

    private suspend fun seededPreset(core: CoreClient): String =
        withTimeout(10_000) { core.events.first { it.optString("kind") == "ready" } }
            .getString("preset")
            .also { assertEquals(it, UUID.fromString(it).toString()) }
}
