package com.minirp.app

import androidx.test.ext.junit.runners.AndroidJUnit4
import com.minirp.app.core.CoreClient
import com.minirp.app.core.NativeBridge
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.first
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class NativeModelSessionTest : NativeCoreFixture() {
    @Test
    fun modelCatalogQueryWaitsForItsFinalResultAndClosedClientRejectsNewQueries() = runBlocking<Unit> {
        val directory = temporary.newFolder()
        val context = contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            server.enqueue(MockResponse.Builder().body("""{"data":[{"id":"fixture-chat"}]}""").build())
            server.start()
            val core = CoreClient(context, scope)
            try {
                val command = JSONObject().put("op", "models").put("provider", JSONObject()
                    .put("id", "catalog-fixture").put("protocol", "openai").put("url", providerEndpoint(server.url("/v1").toString())))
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
                    .put("url", providerEndpoint("https://opencode.ai/inference/go/$wire/v1")).put("key", "fixture-key")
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
                                val address = event.getJSONObject("url")
                                assertEquals("web", address.getString("type"))
                                assertEquals("https://opencode.ai/inference/go/v1/models", address.getString("href"))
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
    fun longPresetSessionAppliesOneCheckpointAndSendsOnlyTheRetainedContext() = runBlocking {
        val directory = temporary.newFolder()
        val context = contextFor(directory)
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
            replyDelta(CodeModeFixture.delta("activate-library", "activateSkill", JSONObject().put("name", "Library")))
            replyDelta(CodeModeFixture.delta("save-lantern", "exec", JSONObject().put("code", "const u=await api.Storage.getLibraryAssetURL('memory', {});await using d=await api.Library.modify(u);await Transform.insert({content:${JSONObject.quote(note)}},${JSONObject.quote(noteKey)}).apply(d.tables.notes);await d.finish();")))
            reply("已记录。")
            reply("旧回复也已记录。", promptTokens = 16_400)
            reply("接续状态：保留绿色灯笼。\n## Memory DB index\n" +
                JSONObject().put("key", noteKey).put("when", "核实灯笼的准确位置。"))
            replyDelta(CodeModeFixture.delta("read-lantern", "exec", JSONObject().put("code", """
                await using db = await api.Library.read(await api.Storage.getLibraryAssetURL("memory", {}));
                const [note] = await Selector.where(Selector.key().eq(${JSONObject.quote(noteKey)})).select(db.tables.notes).result();
                return note;
            """.trimIndent())))
            reply("继续编辑。")
            reply("完成。")
            val core = CoreClient(context, scope)
            try {
                val preset = core.query(JSONObject().put("op", "create_preset").put("open", true)
                    .put("interview", false).put("name", "长预设回归")).getString("preset")
                core.send(JSONObject().put("op", "configure").put("provider", JSONObject()
                    .put("id", "fixture").put("protocol", "openai").put("url", providerEndpoint(server.url("/v1").toString()))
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
                    .getJSONArray("Library")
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
        val directory = temporary.newFolder()
        val context = contextFor(directory)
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
                    .put("id", "fixture").put("protocol", "openai").put("url", providerEndpoint(server.url("/v1").toString()))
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
    fun nativeCoreStreamsToolsAndPersistsUnicodeMemory() = runBlocking {
        val directory = temporary.newFolder()
        val context =
            contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val server = MockWebServer()
        server.start()
        val tool =
            CodeModeFixture.call("memory-write", "exec", JSONObject().put("code", "const u=await api.Storage.getLibraryAssetURL('memory', {});await using d=await api.Library.modify(u);await Transform.insert({content:'完整正文🙂'},'probe/answer').apply(d.tables.notes);await d.finish();"))
        fun event(delta: JSONObject) =
            "data: " +
                JSONObject()
                    .put("choices", org.json.JSONArray().put(JSONObject().put("delta", delta))) +
                "\n\ndata: [DONE]\n\n"
        server.enqueue(
            MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                .body(event(CodeModeFixture.delta("activate-library", "activateSkill", JSONObject().put("name", "Library"))))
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
                            .put("url", providerEndpoint(server.url("/v1").toString()))
                            .put("model", "fixture")
                            .put("key", "test"),
                    )
                    .put("agents", JSONObject().put("env", JSONObject()))
            )
            val loaded = async(start = CoroutineStart.UNDISPATCHED) {
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            }
            core.send(JSONObject().put("op", "select_chat").put("preset", preset))
            val originalChat = loaded.await().getJSONObject("chat")
            val original = originalChat.getString("id")
            assertEquals("", originalChat.getString("name"))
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
            assertEquals("", edited.getJSONObject("chat").getString("name"))
            assertTrue(edited.getJSONObject("chat").getBoolean("untitled_branch"))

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
            assertEquals("", continued.getJSONObject("chat").getString("name"))
            assertTrue(continued.getJSONObject("chat").getBoolean("untitled_branch"))
            val branchId = continued.getJSONObject("chat").getString("id")
            val blocks = continued.getJSONObject("chat").getJSONArray("blocks")
            assertEquals(
                footer.getString("id"),
                blocks.getJSONObject(blocks.length() - 1).getString("id"),
            )
            withTimeout(10_000) {
                core.events.first { it.optString("kind") == "busy" && !it.optBoolean("value") }
            }
            val branchEntry = withTimeout(10_000) {
                var entry: JSONObject? = null
                while (entry == null) {
                    val entries = core.query(JSONObject().put("op", "library_page").put("preset", preset)
                        .put("limit", 100)).getJSONArray("items")
                    entry = (0 until entries.length()).map(entries::getJSONObject).singleOrNull { it.getString("id") == branchId }
                    if (entry == null) delay(50)
                }
                entry
            }
            assertEquals("", branchEntry.getString("name"))
            assertTrue(branchEntry.getBoolean("untitled_branch"))
            assertEquals(3, server.requestCount)
        } finally {
            core.close()
            scope.cancel()
            server.close()
        }
    }
}
