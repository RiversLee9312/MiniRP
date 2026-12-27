package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.CoreClient
import java.io.File
import java.net.InetAddress
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import java.util.zip.ZipFile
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
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ContainerPortabilityTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun roomAndPresetAgentsCanUseTheirContainersWhileBothAreOpen() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val callId = AtomicInteger()
        // All host canaries belong to this disposable test. Include a real
        // external process, but never inspect an unrelated app or real data.
        val hostFixture = directory.resolve("host-canaries").apply { mkdir() }
        val canaries = listOf("sibling-workspace", "sibling-root", "sibling-home", "sibling-tmp", "credential", "provider")
            .map { name -> hostFixture.resolve(name).apply { writeText("host-only-$name") }.canonicalPath }
        val external = ProcessBuilder("/system/bin/sh", "-c", "printf '%s\\n' \"\$\$\"; exec /system/bin/sleep 180")
            .directory(hostFixture).redirectErrorStream(true).start()
        try {
            val pid = external.inputStream.bufferedReader().readLine().toInt()
            fun quote(value: String) = "'" + value.replace("'", "'\"'\"'") + "'"
            val denied = canaries + canaries.map { path -> "/proc/$pid/root$path" } +
                canaries.map { path -> "/proc/self/root$path" } + "/proc/$pid/cwd/credential"
            val isolation = "set -e; " + denied.joinToString("; ") { path ->
                "test ! -r ${quote(path)}; if cat ${quote(path)} >/dev/null 2>&1; then exit 90; fi"
            } + "; ln -s ${quote(canaries.first())} absolute-link; ln -s ../../host-canaries/credential relative-link; " +
                "test -L absolute-link; test -L relative-link; readlink absolute-link >/dev/null; readlink relative-link >/dev/null; " +
                "test ! -r absolute-link; if cat absolute-link >/dev/null 2>&1; then exit 91; fi; " +
                "test ! -r relative-link; if cat relative-link >/dev/null 2>&1; then exit 91; fi; " +
                "rm absolute-link relative-link; printf isolated"
            MockWebServer().use { server ->
                server.dispatcher = object : Dispatcher() {
                    override fun dispatch(request: RecordedRequest): MockResponse {
                        val body = JSONObject(checkNotNull(request.body).utf8())
                        val messages = body.getJSONArray("messages")
                        val history = (0 until messages.length()).map(messages::getJSONObject)
                        val commands = mapOf(
                            "room-write" to "printf room > marker; cat marker",
                            "runtime-check" to "set -e; test \"\$(id -u)\" = 1000; test \"\$(id -g)\" = 1000; " +
                                "test ! -s /proc/cmdline; printf %s \"\$(uname -m)\"",
                            // Exercise both cached startup dependencies and an uncached module (csv).
                            "python-imports" to "python3 -c 'import asyncio, sqlite3, ssl, zipfile, pip, csv' && printf ok",
                            "scope-check" to isolation,
                            "preset-write" to "test ! -e marker && printf preset > marker && cat marker",
                            "room-read" to "cat marker",
                            "preset-read" to "cat marker",
                        )
                        val userIndex = history.indexOfLast { it.optString("role") == "user" && it.optString("content") in commands }
                        val prompt = history.getOrNull(userIndex)?.getString("content")
                        val command = commands[prompt]
                        val delta = JSONObject()
                        if (command == null || body.optJSONArray("tools") == null) {
                            delta.put("content", "Container fixture")
                        } else {
                            val latest = history.drop(userIndex + 1).lastOrNull { it.optString("role") == "tool" }
                            val result = latest?.let { JSONObject(it.getString("content")) }
                            if (result != null && result.optString("status") in setOf("pending", "running")) {
                                Thread.sleep(250)
                                val args = JSONObject().put("id", result.getString("id"))
                                delta.put("tool_calls", JSONArray().put(CodeModeFixture.call("container-${callId.incrementAndGet()}", "outbox_status", args)))
                            } else if (result != null && !result.has("skills")) {
                                // Polling can wrap the completed shell call in a second outbox result.
                                var answer: JSONObject = result
                                while (answer.optString("status") == "completed" && answer.has("result")) {
                                    answer = JSONObject(answer.getString("result"))
                                }
                                delta.put("content", if (answer.optInt("exitCode", -1) == 0) answer.getString("output") else answer.toString())
                            } else {
                                val shell = "shell" in CodeModeFixture.activeTools(body)
                                val seconds = if (prompt == "python-imports") 60 else 10
                                val arguments = if (shell) JSONObject().put("command", command).put("seconds", seconds)
                                    else JSONObject().put("name", "Workspace")
                                val name = if (shell) "shell" else "activateSkill"
                                delta.put("tool_calls", JSONArray().put(CodeModeFixture.call("container-${callId.incrementAndGet()}", name, arguments)))
                            }
                        }
                        val event = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
                        return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                            .body("data: $event\n\ndata: [DONE]\n\n").build()
                    }
                }
                server.start()
                val core = CoreClient(object : ContextWrapper(app) { override fun getFilesDir() = directory }, scope)
                try {
                    val preset = core.query(JSONObject().put("op", "create_preset").put("open", true)
                        .put("interview", false).put("name", "Container fixture")).getString("preset")
                    core.send(JSONObject().put("op", "configure").put("provider", JSONObject()
                        .put("url", providerEndpoint(server.url("/v1").toString())).put("model", "fixture")))
                    core.send(JSONObject().put("op", "select_chat").put("preset", preset))
                    withTimeout(20_000) { core.events.first { it.optString("kind") == "loaded" } }

                    suspend fun turn(agent: String, prompt: String, expected: String) {
                        core.send(JSONObject().put("op", "message").put("agent", agent).put("preset", preset).put("text", prompt))
                        val result = withTimeout(100_000) {
                            core.events.first {
                                check(it.optString("kind") != "error") { it.optString("message") }
                                it.optString("kind") == "completed" && it.optString("agent") == agent
                            }
                        }
                        assertEquals(prompt, expected, result.getString("text"))
                    }
                    turn("chat", "room-write", "room")
                    turn("chat", "runtime-check", "aarch64")
                    turn("chat", "python-imports", "ok")
                    turn("chat", "scope-check", "isolated")
                    turn("preset", "preset-write", "preset")
                    turn("chat", "room-read", "room")
                    turn("preset", "preset-read", "preset")
                } finally {
                    core.closeAndWait()
                    scope.cancel()
                }
            }
        } finally {
            external.destroyForcibly()
            external.waitFor()
        }
    }

    @Test
    fun importsOriginalSignedLegacyPluginAndContainerWithoutRunningOldCode() = runBlocking {
        val argument = InstrumentationRegistry.getArguments().getString("legacyContainerArchive")
        assumeTrue("Pass the original signed legacy Windows save.", !argument.isNullOrBlank())
        val archive = File(checkNotNull(argument))
        val directory = temporary.newFolder()
        val app = ApplicationProvider.getApplicationContext<Context>()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(object : ContextWrapper(app) { override fun getFilesDir() = directory }, scope)
        suspend fun query(stage: String, command: JSONObject): JSONObject = try {
            core.query(command)
        } catch (error: IllegalStateException) {
            throw AssertionError("Legacy archive fixture: $stage", error)
        }
        try {
            ZipFile(archive).use { zip ->
                val header = zip.getInputStream(zip.getEntry("archive.json")).bufferedReader().use { JSONObject(it.readText()) }
                val preset = header.getString("preset")
                val chat = zip.entries().asSequence().single {
                    it.name.matches(Regex("conversations/$preset/[0-9a-f-]+\\.json"))
                }.name.substringAfterLast('/').removeSuffix(".json")
                query("import original signed archive", JSONObject().put("op", "archive_import").put("type", "save").put("path", archive.path))
                val preserved = zip.entries().asSequence().filter {
                    it.name.startsWith("containers/") || it.name.startsWith("plugins/")
                }.toList()
                assertTrue(preserved.any { it.name.endsWith(".plugin") })
                assertTrue(preserved.any { it.name.startsWith("containers/") })
                for (entry in preserved) {
                    val actual = directory.resolve("workspace").resolve(entry.name)
                    assertTrue(actual.isFile)
                    assertArrayEquals(zip.getInputStream(entry).use { it.readBytes() }, actual.readBytes())
                }
                val plugins = query("list disabled plugins", JSONObject().put("op", "plugins_list"))
                assertTrue(plugins.getBoolean("upgrade_required"))
                assertEquals(1, plugins.getJSONArray("items").length())
                core.send(JSONObject().put("op", "select_chat").put("preset", preset).put("id", chat))
                val home = withTimeout(20_000) {
                    core.events.first { event -> event.optString("kind") in setOf("home", "loaded") && event.optString("preset") == preset }
                }
                assertEquals("home", home.getString("kind"))
                assertTrue(home.getBoolean("upgrade_required"))
                val other = query("create independent preset", JSONObject().put("op", "create_preset").put("open", true)
                    .put("interview", false).put("name", "Independent fixture")).getString("preset")
                core.send(JSONObject().put("op", "select_chat").put("preset", other))
                val loaded = withTimeout(20_000) {
                    core.events.first { event -> event.optString("kind") == "loaded" && event.optString("preset") == other }
                }
                assertFalse(loaded.optBoolean("upgrade_required"))
            }
        } finally {
            core.closeAndWait()
            scope.cancel()
        }
    }

    @Test
    fun restoresWindowsGuestFilesAndBranchesIndependently() = runBlocking {
        val argument = InstrumentationRegistry.getArguments().getString("containerArchive")
        assumeTrue("Pass a Windows container archive to test cross-device restore.", !argument.isNullOrBlank())
        val archive = File(checkNotNull(argument))
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val round = AtomicInteger()
        val activation = AtomicInteger()
        val prompts = setOf("Write a new file after the snapshot.",
            "Read the earlier snapshot and write in the branch.", "Check the original branch.",
            "Verify background work and keep timeout output.")
        val failure = AtomicReference<Throwable>()
        val activePrompt = AtomicReference<String>()
        var jobUrl = ""
        val checkedOutput = AtomicBoolean()
        val (preset, chat) = ZipFile(archive).use { zip ->
            val header = zip.getInputStream(zip.getEntry("archive.json")).bufferedReader().use { JSONObject(it.readText()) }
            val preset = header.getString("preset")
            preset to zip.entries().asSequence().single {
                it.name.matches(Regex("conversations/$preset/[0-9a-f-]+\\.json"))
            }.name.substringAfterLast('/').removeSuffix(".json")
        }
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.url.encodedPath == "/container-check")
                        return MockResponse.Builder().body("network-ok").build()
                    return dispatchModel(request)
                }

                private fun dispatchModel(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val tools = body.optJSONArray("tools")
                    val messages = body.getJSONArray("messages")
                    val history = (0 until messages.length()).map(messages::getJSONObject)
                    val prompt = activePrompt.get()
                    val userIndex = history.indexOfLast { it.optString("role") == "user" && it.optString("content") == prompt }
                    val latestUser = history.lastOrNull { it.optString("role") == "user" }?.optString("content")
                    // Shell tasks are observed through their Outbox ValueTask.
                    val fixtureTurn = prompt != null && prompt in prompts && userIndex >= 0 && latestUser == prompt
                    fun call(name: String, args: JSONObject = JSONObject()) = CodeModeFixture.delta("vm-${round.get()}", name, args)
                    fun result(): JSONObject {
                        val tool = history.drop(userIndex + 1).last { it.optString("role") == "tool" }
                        return JSONObject(tool.getString("content"))
                    }
                    val delta = if (!fixtureTurn) {
                        JSONObject().put("content", "Container")
                    } else if (tools == null || tools.length() == 0) {
                        throw AssertionError("Fixture turn $prompt has no offered tools at round ${round.get()}.")
                    } else if (round.get() <= 9 && "shell" !in CodeModeFixture.activeTools(body)) {
                        CodeModeFixture.delta("vm-workspace-${activation.incrementAndGet()}", "activateSkill",
                            JSONObject().put("name", "Workspace"))
                    } else when (val step = round.getAndIncrement()) {
                        0, 2, 4 -> {
                            assertTrue("shell" in CodeModeFixture.activeTools(body))
                            val command = when (step) {
                                0 -> "set -e; apk --version | grep -q 'apk-tools'; apk info --exists apk-tools >/dev/null; " +
                                    "test \"\$(printf '%s' '{\"answer\":42}' | jq -er .answer)\" = 42; " +
                                    "printf '%s\\n' agent-42 | rg -qx 'agent-[0-9]+'; " +
                                    "test \"\$(sqlite3 :memory: 'select 6*7')\" = 42; " +
                                    "pip --version >/dev/null; npm --version >/dev/null; git --version >/dev/null; " +
                                    "pdftotext -v >/dev/null 2>&1; unzip -v >/dev/null; zstd --version >/dev/null; diff --version >/dev/null; " +
                                    "uname -m; cat checkpoint; echo; " +
                                    "curl -fsS --max-time 15 http://127.0.0.1:${server.port}/container-check; printf changed > fork-file; " +
                                    "ln fork-file fork-hardlink; ln -s fork-file fork-symlink; " +
                                    "test fork-file -ef fork-hardlink; test \"\$(readlink fork-symlink)\" = fork-file"
                                2 -> "set -e; cat checkpoint; test ! -e fork-file; test ! -e fork-hardlink; test ! -L fork-symlink; printf child > fork-file"
                                else -> "set -e; test fork-file -ef fork-hardlink; test \"\$(readlink fork-symlink)\" = fork-file; " +
                                    "printf changed > fork-hardlink; test \"\$(cat fork-symlink)\" = changed; cat fork-file"
                            }
                            CodeModeFixture.delta("vm-$step", "shell",
                                JSONObject().put("command", command).put("seconds", if (step == 0) 120 else 60))
                        }
                        1, 3, 5 -> {
                            val reply = result()
                            assertEquals(reply.toString(), 0, reply.optInt("exitCode", -1))
                            assertEquals(listOf("aarch64\noriginal-branch\nnetwork-ok", "original-branch", "changed")[(step - 1) / 2],
                                reply.getString("output"))
                            JSONObject().put("content", "VM $step")
                        }
                        6 -> call("shell", JSONObject().put("command", "(sleep 1; printf resident > background; printf late) & printf started"))
                        7 -> {
                            assertEquals("started", result().getString("output"))
                            val command = "for n in \$(seq 1 20); do test -f background && break; sleep 0.1; done; " +
                                "test \"\$(cat background)\" = resident || exit 8; python3 -c 'print(\"x\"*8192); print(\"timeout marker\", flush=True)'; sleep 20"
                            val code = """
                                return await (async () => {
                                const flow = await api.Workspace.startShell({command: ${JSONObject.quote(command)}, seconds: 3});
                                for await (const state of await flow.watch()) { if (state.status !== "running") break; }
                                const states = (await flow.readHistory()).items;
                                const first = states[0], last = states[states.length - 1], count = states.length;
                                const sameAsset = states.every(state => state.assetUrl?.href === first?.assetUrl?.href);
                                if (!last) throw new Error("Shell Flow emitted no state");
                                return {count, sameAsset, first: {status: first.status, id: first.id, assetHref: first.assetUrl?.href ?? ""}, last: {
                                    status: last.status, id: last.id, timedOut: last.timedOut ?? null,
                                    exitCode: last.exitCode ?? null, error: last.error ?? null,
                                    assetHref: last.assetUrl?.href ?? "", outputLength: last.output?.length ?? -1,
                                    hasMarker: last.output?.includes("timeout marker") ?? false
                                }};
                                })();
                            """.trimIndent()
                            call("exec", JSONObject().put("code", code).put("timeoutSeconds", 20))
                        }
                        8 -> {
                            val flowResult = result()
                            assertEquals(flowResult.toString(), 2, flowResult.getInt("count"))
                            assertTrue(flowResult.getBoolean("sameAsset"))
                            val first = flowResult.getJSONObject("first")
                            val last = flowResult.getJSONObject("last")
                            assertEquals("running", first.getString("status"))
                            assertTrue(first.getString("id").isNotEmpty())
                            assertEquals(first.getString("id"), last.getString("id"))
                            assertEquals("failed", last.getString("status"))
                            assertTrue(last.getBoolean("timedOut"))
                            assertTrue(last.optString("error").contains("timed out"))
                            assertTrue(last.getBoolean("hasMarker"))
                            assertTrue(last.getInt("outputLength") >= 8192 + 1 + "timeout marker".length + 1)
                            assertEquals(first.getString("assetHref"), last.getString("assetHref"))
                            jobUrl = last.getString("assetHref")
                            call("activateSkill", JSONObject().put("name", "Assets"))
                        }
                        else -> {
                            val latest = result()
                            when {
                                latest.has("matches") -> {
                                    assertEquals("timeout marker", latest.getJSONArray("matches").getJSONObject(0).getString("match"))
                                    checkedOutput.set(true)
                                    JSONObject().put("content", "Output recovered")
                                }
                                latest.has("skills") -> call("exec", CodeModeFixture.search(jobUrl, "timeout marker"))
                                else -> throw AssertionError("Unexpected container flow fixture result: $latest")
                            }
                        }
                    }
                    val event = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: $event\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Unexpected model request").build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val core = CoreClient(object : ContextWrapper(app) { override fun getFilesDir() = directory }, scope)
            suspend fun load(command: JSONObject) : JSONObject {
                core.send(command)
                return withTimeout(20_000) {
                    core.events.first {
                        check(it.optString("kind") != "error") { it.toString() }
                        it.optString("kind") == "loaded"
                    }
                }
            }
            suspend fun select(id: String) = load(JSONObject().put("op", "select_chat").put("preset", preset).put("id", id))
            suspend fun turn(input: String, result: String) {
                activePrompt.set(input)
                core.send(JSONObject().put("op", "message").put("text", input))
                val event = withTimeout(180_000) {
                    core.events.first {
                        failure.get()?.let { throw AssertionError("Container fixture failed", it) }
                        check(it.optString("kind") != "error") { it.toString() }
                        it.optString("kind") == "completed" && it.optString("agent") == "chat"
                    }
                }
                assertEquals("Fixture round ${round.get()}, checked output ${checkedOutput.get()}", result, event.getString("text"))
                activePrompt.set(null)
            }
            try {
                core.query(JSONObject().put("op", "archive_import").put("type", "save").put("path", archive.path))
                core.send(JSONObject().put("op", "configure").put("provider",
                    JSONObject().put("url", providerEndpoint(server.url("/v1").toString())).put("model", "fixture")))
                val original = select(chat).getJSONObject("chat")
                val blocks = original.getJSONArray("blocks")
                val checkpoint = (0 until blocks.length()).map(blocks::getJSONObject).last {
                    it.optString("kind") == "reply_end"
                }.getString("id")
                turn("Write a new file after the snapshot.", "VM 1")
                load(JSONObject().put("op", "branch").put("chat", chat).put("mode", "reply").put("block", checkpoint))
                turn("Read the earlier snapshot and write in the branch.", "VM 3")
                select(chat)
                turn("Check the original branch.", "VM 5")
                turn("Verify background work and keep timeout output.", "Output recovered")
                assertTrue(checkedOutput.get())
                assertNull(failure.get())
            } finally {
                core.closeAndWait()
                scope.cancel()
            }
        }
    }
}
