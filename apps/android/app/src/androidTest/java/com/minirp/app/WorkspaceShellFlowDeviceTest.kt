package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.util.Log
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.minirp.app.core.CoreClient
import java.net.InetAddress
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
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
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

/**
 * Real Android host coverage for the Outbox-owned Workspace.startShell ValueTask,
 * Code Mode console output delivery, and the soft-timeout background exec receipt.
 */
@RunWith(AndroidJUnit4::class)
class WorkspaceShellFlowDeviceTest {
    @get:Rule val temporary = TemporaryFolder()

    private fun JSONObject.history(): List<JSONObject> {
        val messages = getJSONArray("messages")
        return (0 until messages.length()).map { messages.getJSONObject(it) }
    }

    private fun List<JSONObject>.lastToolContent(): String =
        last { it.optString("role") == "tool" }.getString("content")

    private fun stream(delta: JSONObject): MockResponse = MockResponse.Builder()
        .setHeader("Content-Type", "text/event-stream")
        .body("data: ${JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))}\n\ndata: [DONE]\n\n")
        .build()

    private suspend fun CoreClient.startFixture(server: MockWebServer, name: String): String {
        val preset = query(JSONObject().put("op", "create_preset").put("open", true)
            .put("interview", false).put("name", name)).getString("preset")
        send(JSONObject().put("op", "configure").put("provider", JSONObject()
            .put("url", providerEndpoint(server.url("/v1").toString())).put("model", "fixture")))
        send(JSONObject().put("op", "select_chat").put("preset", preset))
        withTimeout(20_000) { events.first { it.optString("kind") == "loaded" } }
        return preset
    }

    private fun assertEqualsBytes(expected: Int, actual: Int, message: String) =
        assertEquals(message, expected, actual)

    @Test
    fun startShellFlowDeliversCompleteOutputTerminalStateAndDoesNotBypassInbox() = runBlocking<Unit> {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        val executions = AtomicInteger()
        val callId = AtomicInteger()
        val script = """
            return await (async () => {
            const workspace = api.Workspace;
            const flow = await workspace.startShell({
                command: "python3 -c \"print('u'*26000); print('v'*1100000); print('TAIL_SENTINEL')\"",
                seconds: 30, memoryMiB: 1024
            });
            if (typeof flow.watch !== "function" || typeof flow.readHistory !== "function" ||
                typeof flow.controller.cancel !== "function")
                throw new Error("startShell did not return a ValueTask");
            const active = (await api.Skills.listActive()).find(item => item.name === "Workspace");
            if (!active) throw new Error("Workspace Skill is not active");
            const info = await api.Skills.inspect(active.url);
            if (info.actions.startShell?.kind !== "promise" ||
                info.actions.startShell?.resultType?.format !== "action-task" ||
                info.actions.startShell?.resultType?.valueTask !== true ||
                info.actions.waitShell || info.actions.watchShell || info.actions.cancelShell ||
                "waitShell" in workspace || "watchShell" in workspace || "cancelShell" in workspace)
                throw new Error("Workspace Shell Flow Action reflection mismatch");
            const outbox = await api.Skills.open("Outbox");
            if (!(await outbox.listTasks()).some(item => item.id === flow.id && item.kind === "shell"))
                throw new Error("Shell task missing from Outbox");
            for await (const state of await flow.watch()) if (state.status !== "running") break;
            const states = (await flow.readHistory()).items;
            const first = states[0], last = states[states.length - 1], count = states.length;
            const sameAsset = states.every(state => state.assetUrl?.href === first?.assetUrl?.href);
            const expected = 26000 + 1 + 1100000 + 1 + 13 + 1;
            if (count !== 2) throw new Error("Expected running and terminal states, got " + count);
            if (first.status !== "running" || last.status !== "success" || last.exitCode !== 0 || last.timedOut)
                throw new Error("Unexpected Shell Flow states: " + JSON.stringify([first.status, last.status, last.exitCode, last.timedOut, last.error]));
            if (first.id !== last.id || !last.id) throw new Error("Shell id changed across Flow states");
            if (!sameAsset) throw new Error("Shell output asset changed across Flow states");
            if (last.output.length !== expected) throw new Error("Incomplete output: " + last.output.length + " vs " + expected);
            if (!last.output.startsWith("u".repeat(26000) + "\n") || !last.output.endsWith("\nTAIL_SENTINEL\n"))
                throw new Error("Unexpected output boundaries");
            const hits = await api.Ripgrep.search({asset: last.assetUrl, pattern: "TAIL_SENTINEL", regex: false, limit: 1});
            if (hits.total !== 1) throw new Error("Shell output asset was not readable");
            const quick = await workspace.startShell({command: "sleep 2; printf ITERATOR_DONE"});
            const reader = (await quick.watch())[Symbol.asyncIterator]();
            await reader.return();
            let terminal = null;
            for await (const state of await quick.watch()) if (state.status !== "running") { terminal = state; break; }
            if (!terminal) {
                const page = await quick.readHistory();
                terminal = page.items[page.items.length - 1];
            }
            if (!terminal || terminal.status !== "success" || terminal.output !== "ITERATOR_DONE")
                throw new Error("Closing a reader cancelled or lost the command: " + JSON.stringify(terminal));
            return {statuses: [first.status, last.status], count, length: last.output.length, sameAsset,
                    sameId: first.id === last.id, assetHref: last.assetUrl.href, assetReads: hits.total,
                    iterator: terminal.output};
            })();
        """.trimIndent()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val tools = body.optJSONArray("tools")?.let { CodeModeFixture.activeTools(body) } ?: emptySet()
                    val delta = if ("startShell" !in tools) {
                        CodeModeFixture.delta("flow-activate-${callId.incrementAndGet()}", "activateSkill",
                            JSONObject().put("name", "Workspace"))
                    } else if (executions.getAndIncrement() == 0) {
                        CodeModeFixture.delta("flow-exec", "exec",
                            JSONObject().put("code", script).put("timeoutSeconds", 60))
                    } else {
                        val result = JSONObject(body.history().lastToolContent())
                        if (result.has("diagnostic")) throw AssertionError(result.toString())
                        assertEquals(2, result.getInt("count"))
                        val statuses = result.getJSONArray("statuses")
                        assertEquals(2, statuses.length())
                        assertEquals("running", statuses.getString(0))
                        assertEquals("success", statuses.getString(1))
                        assertEqualsBytes(1_126_016, result.getInt("length"), "Shell Flow output was not complete")
                        assertTrue(result.getBoolean("sameAsset"))
                        assertTrue(result.getBoolean("sameId"))
                        val assetHref = result.getString("assetHref")
                        assertTrue(assetHref.startsWith("minirp://assets/"))
                        assertEquals(1, result.getInt("assetReads"))
                        assertEquals("ITERATOR_DONE", result.getString("iterator"))
                        JSONObject().put("content", "Shell flow verified.")
                    }
                    stream(delta)
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(400).body("Unexpected model request").build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val core = CoreClient(object : ContextWrapper(app) { override fun getFilesDir() = directory }, scope, seedDefaultPreset = false)
            try {
                core.startFixture(server, "Shell flow fixture")
                core.send(JSONObject().put("op", "message").put("text", "Run shell flow fixture"))
                val completed = withTimeout(240_000) {
                    core.events.first { event ->
                        failure.get()?.let { throw AssertionError("Shell flow fixture failed", it) }
                        check(event.optString("kind") != "error") { event.toString() }
                        event.optString("kind") == "completed" && event.optString("agent") == "chat"
                    }
                }
                assertEquals("Shell flow verified.", completed.getString("text"))
                assertNull(failure.get())
            } finally {
                core.closeAndWait()
                scope.cancel()
            }
        }
    }

    @Test
    fun cancellingShellThroughOutboxStopsItsRunningCommand() = runBlocking<Unit> {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        val started = CountDownLatch(1)
        val sleeping = CountDownLatch(1)
        val taskId = AtomicReference<String>()
        val callId = AtomicInteger()
        val requests = AtomicInteger()
        val launches = AtomicInteger()
        val launchReplies = AtomicInteger()
        val cancellations = AtomicInteger()
        val cancellationReplies = AtomicInteger()
        val startPrompt = "Cancel fixture."
        val verifyPrompt = "Verify cleanup."
        fun toolResult(content: String): JSONObject {
            val blocks = content.lineSequence().filter { it.isNotBlank() }.map(::JSONObject).toList()
            val result = blocks.lastOrNull { it.optString("type") == "result" }
            return if (result != null) result.getJSONObject("value") else blocks.single()
        }
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    when (request.url.encodedPath) {
                        "/shell-started" -> {
                            started.countDown()
                            MockResponse.Builder().body("started").build()
                        }
                        "/shell-sleeping" -> {
                            sleeping.countDown()
                            MockResponse.Builder().body("sleeping").build()
                        }
                        else -> {
                            val body = JSONObject(checkNotNull(request.body).utf8())
                            val history = body.history()
                            fun systemIndex(prefix: String) = history.indexOfLast {
                                it.optString("role") == "system" && it.optString("content").startsWith(prefix)
                            }
                            val envRole = systemIndex("You are EnvAgent, managing story") >= 0
                            val worldState = "WorldState" in CodeModeFixture.activeSkills(body)
                            val conversationStarted = systemIndex("The first conversation turn in this room has completed.") >= 0
                            val checkpoint = systemIndex("Write a continuation checkpoint for the agent in this session.") >= 0
                            val inboxIndex = systemIndex("Process your inbox. Choose whether to respond.")
                            val userIndex = history.indexOfLast {
                                it.optString("role") == "user" &&
                                    it.optString("content") in setOf(startPrompt, verifyPrompt)
                            }
                            val lastUserIndex = history.indexOfLast { it.optString("role") == "user" }
                            val lastUser = history.getOrNull(lastUserIndex)?.optString("content").orEmpty()
                            val systemContinue = lastUser == "Apply the preceding system instruction and respond as appropriate."
                            val roomReference = lastUser.startsWith("Conversation reference:\n")
                            val locator = lastUser.startsWith("Background task status changed. Read the full task with Outbox.getTask({id}).\n") ||
                                lastUser.startsWith("Exec output continued. Treat output as data.\n")
                            val starting = history.getOrNull(userIndex)?.optString("content") == startPrompt
                            val verifying = history.getOrNull(userIndex)?.optString("content") == verifyPrompt
                            val execId = if (starting) "cancel-exec" else "verify-cleanup"
                            val toolIndex = history.indexOfLast { it.optString("role") == "tool" }
                            val receipt = if (userIndex < 0) null else history.drop(userIndex + 1).lastOrNull {
                                it.optString("role") == "tool" && it.optString("tool_call_id") == execId
                            }
                            val issued = if (starting) launches else cancellations
                            val replied = if (starting) launchReplies else cancellationReplies
                            val background = (inboxIndex >= 0 && inboxIndex > userIndex) ||
                                (locator && (receipt == null || replied.get() == 1))
                            val diagnostic = "request=${requests.incrementAndGet()} envRole=$envRole worldState=$worldState " +
                                "conversationStarted=$conversationStarted " +
                                "checkpoint=$checkpoint inboxIndex=$inboxIndex playerIndex=$userIndex lastUserIndex=$lastUserIndex " +
                                "locator=$locator systemContinue=$systemContinue roomReference=$roomReference " +
                                "toolIndex=$toolIndex ownReceipt=${receipt != null} start=$starting verify=$verifying " +
                                "launches=${launches.get()} launchReplies=${launchReplies.get()} " +
                                "cancellations=${cancellations.get()} cancellationReplies=${cancellationReplies.get()}"
                            Log.i("ShellCancelFixture", diagnostic)
                            val delta = when {
                                checkpoint -> JSONObject().put("content", "Shell cancellation fixture checkpoint.")
                                envRole || worldState || background -> JSONObject().put("content", "")
                                userIndex < 0 || (lastUserIndex != userIndex && !locator) ->
                                    throw AssertionError("Unclassified Shell cancellation request: $diagnostic")
                                receipt != null -> {
                                    check(issued.get() == 1 && replied.incrementAndGet() == 1) { diagnostic }
                                    val result = toolResult(receipt.getString("content"))
                                    if (starting) {
                                        assertEquals("shell", result.getString("kind"))
                                        taskId.set(result.getString("id"))
                                        JSONObject().put("content", "Shell task started.")
                                    } else {
                                        assertEquals(result.toString(), 0, result.getInt("exitCode"))
                                        assertEquals("CLEAN", result.getString("output"))
                                        assertTrue(result.isNull("error"))
                                        JSONObject().put("content", "Cancellation cleanup verified.")
                                    }
                                }
                                "shell" !in CodeModeFixture.activeTools(body) -> {
                                    check(issued.get() == 0) { diagnostic }
                                    CodeModeFixture.delta("cancel-activate-${callId.incrementAndGet()}", "activateSkill",
                                        JSONObject().put("name", "Workspace"))
                                }
                                starting -> {
                                    check(issued.incrementAndGet() == 1) { diagnostic }
                                    val code = """
                                        const flow = await api.Workspace.startShell({
                                            command: "set -e; curl -fsS http://127.0.0.1:${server.port}/shell-started >/dev/null; " +
                                                "printf started > cancel-started; " +
                                                "curl -fsS http://127.0.0.1:${server.port}/shell-sleeping >/dev/null; " +
                                                "sleep 15; printf late > after-cancel; printf SURVIVED",
                                            seconds: 30
                                        });
                                        return {id: flow.id, kind: flow.kind};
                                    """.trimIndent()
                                    CodeModeFixture.delta(execId, "exec",
                                        JSONObject().put("code", code).put("timeoutSeconds", 60))
                                }
                                else -> {
                                    check(launchReplies.get() == 1 && issued.incrementAndGet() == 1) { diagnostic }
                                    val code = """
                                        const task = await api.Outbox.getTask({id: ${JSONObject.quote(taskId.get())}});
                                        const watch = await task.watch();
                                        const cancelled = await task.controller.cancel();
                                        if (!cancelled.requested) throw new Error("Cancellation was not accepted");
                                        let terminal = null;
                                        for await (const state of watch) if (state.status !== "running") terminal = state;
                                        const page = await task.readHistory();
                                        terminal ??= page.items[page.items.length - 1];
                                        if (terminal?.status !== "cancelled") throw new Error("Unexpected terminal state: " + JSON.stringify(terminal));
                                        if ((await task.controller.cancel()).requested) throw new Error("Cancellation repeated");
                                        const result = await api.Workspace.shell({
                                            command: "set -e; sleep 16; test -f cancel-started; test ! -e after-cancel; printf CLEAN",
                                            seconds: 30
                                        });
                                        return {exitCode: result.exitCode ?? -1, output: result.output ?? "", error: result.error ?? null};
                                    """.trimIndent()
                                    CodeModeFixture.delta(execId, "exec",
                                        JSONObject().put("code", code).put("timeoutSeconds", 60))
                                }
                            }
                            stream(delta)
                        }
                    }
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Unexpected model request").build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val core = CoreClient(object : ContextWrapper(app) { override fun getFilesDir() = directory }, scope, seedDefaultPreset = false)
            try {
                core.startFixture(server, "Cancellation fixture")
                core.send(JSONObject().put("op", "message").put("text", startPrompt))
                withTimeout(120_000) {
                    core.events.first { event ->
                        failure.get()?.let { throw AssertionError("Cancellation fixture failed", it) }
                        check(event.optString("kind") != "error") { event.toString() }
                        event.optString("kind") == "completed" && event.optString("agent") == "chat" &&
                            event.optString("text") == "Shell task started."
                    }
                }
                assertTrue("The guest command never started.", started.await(120, TimeUnit.SECONDS))
                assertTrue("The guest command never reached its sleep gate.", sleeping.await(120, TimeUnit.SECONDS))
                core.send(JSONObject().put("op", "message").put("text", verifyPrompt))
                val completed = withTimeout(120_000) {
                    core.events.first { event ->
                        failure.get()?.let { throw AssertionError("Cancellation fixture failed", it) }
                        check(event.optString("kind") != "error") { event.toString() }
                        event.optString("kind") == "completed" && event.optString("agent") == "chat" &&
                            event.optString("text") == "Cancellation cleanup verified."
                    }
                }
                assertEquals("Cancellation cleanup verified.", completed.getString("text"))
                assertEquals(1, launches.get())
                assertEquals(1, launchReplies.get())
                assertEquals(1, cancellations.get())
                assertEquals(1, cancellationReplies.get())
                assertNull(failure.get())
            } finally {
                core.closeAndWait()
                scope.cancel()
            }
        }
    }

    @Test
    fun consoleCallbackAndSoftTimeoutKeepBackgroundExecInOutboxAndInbox() = runBlocking<Unit> {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        val callId = AtomicInteger()
        val sawOutputNotice = AtomicBoolean()
        var stage = "start"
        var execId = ""
        var outputUrl = ""
        var rangeUrl = ""
        var noticePolls = 0
        var backgroundResult: JSONObject? = null
        val softScript = """
            return await (async () => {
            console.log("console-before");
            console.warn("console-warn-marker");
            console.debug("console-debug-marker");
            console.error("console-error-marker");
            const flow = await api.Workspace.startShell({
                command: "sleep 5; printf SHELL_BACKGROUND_DONE",
                seconds: 30
            });
            let terminal = null;
            for await (const state of await flow.watch()) terminal = state;
            if (!terminal) {
                const page = await flow.readHistory();
                terminal = page.items[page.items.length - 1];
            }
            if (!terminal) throw new Error("Shell Flow ended without a terminal state");
            console.log("console-after " + (terminal.output ?? ""));
            return {status: terminal.status, exitCode: terminal.exitCode ?? null,
                    output: terminal.output ?? "", assetHref: terminal.assetUrl?.href ?? ""};
            })();
        """.trimIndent()
        fun controlCall(code: String): JSONObject = CodeModeFixture.delta("soft-control-${callId.incrementAndGet()}", "exec",
            JSONObject().put("code", code).put("mode", "control"))
        fun outboxCode() = """
            const task = await api.Outbox.getTask({id:${JSONObject.quote(execId)}});
            const page = await task.readHistory();
            return {kind: task.kind, status: task.status, items: page.items};
        """.trimIndent()
        fun verifyReceipt(receipt: JSONObject) {
            assertEquals("running", receipt.getString("status"))
            assertTrue(receipt.getBoolean("timed_out"))
            assertTrue(receipt.getString("phase") in setOf("running", "queued"))
            execId = receipt.getString("id")
            assertEquals(execId, receipt.getString("exec"))
            assertTrue(Regex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}").matches(execId))
            assertEquals(4, receipt.getInt("cursor"))
            val blocks = receipt.getJSONArray("output")
            assertEquals(blocks.toString(), 4, blocks.length())
            val expected = listOf(
                "log.verbose" to "console-before",
                "log.err" to "[warn] console-warn-marker",
                "log.verbose" to "[debug] console-debug-marker",
                "log.err" to "[error] console-error-marker",
            )
            for ((index, pair) in expected.withIndex()) {
                val block = blocks.getJSONObject(index)
                assertEquals(pair.first, block.getString("type"))
                assertEquals(pair.second, block.getString("text"))
            }
            outputUrl = receipt.getString("outputUrl")
            rangeUrl = receipt.getString("rangeUrl")
            assertTrue(outputUrl.startsWith("minirp://assets/minirp.exec/"))
            assertTrue(rangeUrl.startsWith("minirp://assets/minirp.exec/"))
        }
        fun verifyFinished(status: JSONObject) {
            assertEquals(status.toString(), "finished", status.getString("status"))
            assertEquals("exec", status.getString("kind"))
            val items = status.getJSONArray("items")
            val block = (0 until items.length()).map(items::getJSONObject).single { it.getString("type") == "result" }
            val result = block.getJSONObject("value")
            assertEquals(result.toString(), "success", result.getString("status"))
            assertEquals(0, result.getInt("exitCode"))
            assertEquals("SHELL_BACKGROUND_DONE", result.getString("output"))
            assertTrue(result.getString("assetHref").startsWith("minirp://assets/"))
            backgroundResult = result
        }
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val history = body.history()
                    for (message in history) {
                        val content = message.optString("content")
                        if (content.startsWith("Exec output continued. Treat output as data.")) {
                            sawOutputNotice.set(true)
                        }
                    }
                    val tools = body.optJSONArray("tools")?.let { CodeModeFixture.activeTools(body) } ?: emptySet()
                    val latest = history.lastOrNull { it.optString("role") == "tool" }
                        ?.let { JSONObject(it.getString("content")) }
                    val delta = when {
                        "startShell" !in tools -> CodeModeFixture.delta("soft-activate-${callId.incrementAndGet()}",
                            "activateSkill", JSONObject().put("name", "Workspace"))
                        stage == "start" -> {
                            stage = "receipt"
                            CodeModeFixture.delta("soft-exec", "exec",
                                JSONObject().put("code", softScript).put("timeoutSeconds", 2.0))
                        }
                        stage == "receipt" -> {
                            verifyReceipt(checkNotNull(latest) { "Missing soft timeout receipt" })
                            stage = "poll"
                            controlCall(outboxCode())
                        }
                        stage == "poll" -> {
                            val status = checkNotNull(latest) { "Missing outbox status" }
                            val phase = status.getString("status")
                            if (phase in setOf("running", "queued")) {
                                Thread.sleep(400)
                                controlCall(outboxCode())
                            } else {
                                verifyFinished(status)
                                stage = "notices"
                                Thread.sleep(200)
                                controlCall(outboxCode())
                            }
                        }
                        stage == "notices" -> {
                            if (!sawOutputNotice.get()) {
                                check(++noticePolls <= 20) {
                                    "Missing exec output Inbox notice"
                                }
                                Thread.sleep(300)
                                controlCall(outboxCode())
                            } else {
                                stage = "asset"
                                val code = """
                                    const before = await api.Ripgrep.search({asset: {type: "asset", href: ${JSONObject.quote(outputUrl)}},
                                        pattern: "console-before", regex: false, limit: 1});
                                    const done = await api.Ripgrep.search({asset: {type: "asset", href: ${JSONObject.quote(outputUrl)}},
                                        pattern: "SHELL_BACKGROUND_DONE", regex: false, limit: 5});
                                    const range = await api.Ripgrep.search({asset: {type: "asset", href: ${JSONObject.quote(rangeUrl)}},
                                        pattern: "console-before", regex: false, limit: 1});
                                    return {before: before.total, done: done.total, rangeBefore: range.total};
                                """.trimIndent()
                                CodeModeFixture.delta("soft-asset", "exec", JSONObject().put("code", code))
                            }
                        }
                        stage == "asset" -> {
                            val checked = checkNotNull(latest) { "Missing exec output asset verification" }
                            assertEquals(1, checked.getInt("before"))
                            assertTrue(checked.getInt("done") >= 1)
                            assertEquals(1, checked.getInt("rangeBefore"))
                            assertNotNull(backgroundResult)
                            stage = "done"
                            JSONObject().put("content", "Soft timeout console verified.")
                        }
                        else -> throw AssertionError("Unexpected stage $stage or offered tools $tools")
                    }
                    stream(delta)
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Unexpected model request").build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val core = CoreClient(object : ContextWrapper(app) { override fun getFilesDir() = directory }, scope, seedDefaultPreset = false)
            try {
                core.startFixture(server, "Soft timeout fixture")
                core.send(JSONObject().put("op", "message").put("text", "Run soft timeout fixture"))
                val completed = withTimeout(180_000) {
                    core.events.first { event ->
                        failure.get()?.let { throw AssertionError("Soft timeout fixture failed", it) }
                        check(event.optString("kind") != "error") { event.toString() }
                        event.optString("kind") == "completed" && event.optString("agent") == "chat"
                    }
                }
                assertEquals("Soft timeout console verified.", completed.getString("text"))
                assertEquals("done", stage)
                assertTrue("The exec output segment never reached Inbox", sawOutputNotice.get())
                assertNotNull(backgroundResult)
                assertNull(failure.get())
            } finally {
                core.closeAndWait()
                scope.cancel()
            }
        }
    }
}
