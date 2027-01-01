package com.minirp.app

import android.database.sqlite.SQLiteDatabase
import android.graphics.BitmapFactory
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.CoreClient
import com.minirp.app.ui.PluginSettingUrl
import java.util.UUID
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.first
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class NativePluginPackageTest : NativeCoreFixture() {
    @Test
    fun signedExternalTypeIsResolvedAndValidatedOnTheNativeCore() = runBlocking {
        val fixture = InstrumentationRegistry.getArguments().getString("signedTypeFixture")
        assumeTrue("Pass the signed type proof consumer with -e signedTypeFixture", fixture != null)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(contextFor(temporary.newFolder()), scope, seedDefaultPreset = true)
        val skill = "minirp://skills/android.proof.consumer/ProofConsumer"
        val typeId = "android.proof.provider.Reports.Report"
        val done = "Verified native type proof."
        fun call(id: String, name: String, args: JSONObject) =
            responsesFixture(id, "fixture", listOf(CodeModeFixture.responseCall(id, name, args)))
        try {
            MockWebServer().use { server ->
                server.start()
                server.enqueue(call("activate-proof", "activateSkill", JSONObject().put("name", skill)))
                server.enqueue(call("echo-proof", "exec", JSONObject().put("code", """
                    const url = parseURL("$skill", "skill");
                    const client = await api.Skills.open(url);
                    const result = await client.echo({report:{amount:3}});
                    let rejected = false;
                    try { await client.echo({report:{amount:"invalid"}}); }
                    catch { rejected = true; }
                    const info = await api.Skills.inspect(url);
                    await using db = await api.Library.read(info.documentation);
                    const [pin] = await Selector.where(Selector.key().eq("$typeId")).select(db.tables.importedTypes).result();
                    return {amount:result.amount, rejected, pin};
                """.trimIndent())))
                server.enqueue(responsesFixture("proof-verified", "fixture", text = done))
                val preset = seededPreset(core)
                val installed = core.query(JSONObject().put("op", "plugin_install").put("path", fixture)).getJSONObject("item")
                assertEquals("android.proof.consumer", installed.getString("packageName"))
                val plugins = core.query(JSONObject().put("op", "plugins_list")).getJSONArray("items")
                assertFalse((0 until plugins.length()).any { plugins.getJSONObject(it).optString("packageName") == "android.proof.provider" })
                core.send(JSONObject().put("op", "configure")
                    .put("provider", JSONObject().put("protocol", "responses").put("model", "fixture")
                        .put("url", providerEndpoint(server.url("/v1").toString())).put("key", "fixture"))
                    .put("agents", JSONObject().put("env", JSONObject())))
                core.send(JSONObject().put("op", "select_chat").put("preset", preset))
                core.send(JSONObject().put("op", "message").put("text", "Verify the signed type proof."))
                withTimeout(30_000) {
                    core.events.first { event ->
                        check(event.optString("kind") != "error") { event.toString() }
                        event.optString("kind") == "completed" && event.optString("text") == done
                    }
                }
                repeat(2) { assertNotNull(server.takeRequest(2, TimeUnit.SECONDS)) }
                val request = JSONObject(checkNotNull(checkNotNull(server.takeRequest(2, TimeUnit.SECONDS)).body).utf8())
                val history = request.getJSONArray("input")
                val output = (0 until history.length()).map(history::getJSONObject)
                    .last { it.optString("type") == "function_call_output" }.getString("output")
                val outputRecord = JSONObject(output)
                assertEquals(3, outputRecord.getInt("amount"))
                assertTrue(outputRecord.getBoolean("rejected"))
                val pin = outputRecord.getJSONObject("pin")
                assertEquals(typeId, pin.getString("id"))
                assertTrue(pin.getInt("version") > 0)
                assertEquals(64, pin.getString("signer").length)
                assertEquals(64, pin.getString("digest").length)
            }
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun signedPluginSettingIconLoadsThroughTheNativeAssetStream() = runBlocking {
        val fixture = InstrumentationRegistry.getArguments().getString("settingIconFixture")
        assumeTrue("Pass the signed room-status example with -e settingIconFixture", fixture != null)
        val directory = temporary.newFolder()
        val context = contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope)
        try {
            withTimeout(25_000) {
                core.query(JSONObject().put("op", "plugin_install").put("path", fixture))
                val settings = core.query(JSONObject().put("op", "plugin_settings")).getJSONArray("items")
                val setting = (0 until settings.length()).map(settings::getJSONObject)
                    .single { it.getString("key") == "about-status" }
                val url = CodeModeFixture.assetHref(setting.getJSONObject("icon"))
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
        val directory = temporary.newFolder()
        val context = contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope, seedDefaultPreset = true)
        val line = "Gate closed."
        val tool = "report"
        val statusSkill = "minirp://skills/example.minichat.roomstatus/Status"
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
                    "return await (await api.Skills.open(parseURL('$statusSkill', 'skill'))).report({line:${JSONObject.quote(line)}});")))
                server.enqueue(stream(JSONObject().put("content", "Report saved.")))
                val preset = seededPreset(core)
                core.query(JSONObject().put("op", "plugin_install").put("path", fixture))
                core.query(JSONObject().put("op", "plugin_locale").put("locale", "zh-Hans"))
                core.send(JSONObject().put("op", "configure")
                    .put("provider", JSONObject().put("protocol", "openai")
                        .put("url", providerEndpoint(server.url("/v1").toString())).put("model", "fixture").put("key", "fixture"))
                    .put("agents", JSONObject().put("env", JSONObject())))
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
        val directory = temporary.newFolder()
        val context = contextFor(directory)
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
        val directory = temporary.newFolder()
        val root =
            contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(root, scope, seedDefaultPreset = true)
        try {
            val initialPreset = seededPreset(core)
            val builtIns = core.query(JSONObject().put("op", "plugins_list")).getJSONArray("items")
            assertEquals(1, builtIns.length())
            assertEquals("base", builtIns.getJSONObject(0).getString("name"))
            withTimeout(10_000) {
                val navigation = async(start = CoroutineStart.UNDISPATCHED) {
                    core.events.first { event ->
                        check(event.optString("kind") != "error") { event.optString("message") }
                        event.optString("kind") == "plugin_action"
                    }
                }
                core.send(JSONObject().put("op", "plugin_action").put("id", "base").put("key", "providers"))
                val address = PluginSettingUrl.read(navigation.await().getJSONObject("url"), "hook")
                assertEquals("minirp://hooks/minirp.app/providers", address?.href)
            }
            val licensePage =
                core
                    .query(
                        JSONObject()
                            .put("op", "plugin_page")
                            .put("id", "base")
                            .put("key", "license-minirp")
                    )
                    .getJSONObject("item")
            val licenseUrl = CodeModeFixture.assetHref(licensePage.getJSONArray("items").getJSONObject(0).getJSONObject("assetUrl"))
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
            val legacy = runCatching {
                core.readAsset("minichat://assets/example.minichat.stream/about", 64 * 1024)
            }
            assertTrue("Only canonical Asset URLs are valid for new reads", legacy.exceptionOrNull() is IllegalArgumentException)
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
                    .query(JSONObject().put("op", "asset_open")
                        .put("url", JSONObject().put("type", "asset").put("href", docsUrl)))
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
}
