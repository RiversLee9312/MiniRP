package com.minirp.app

import android.graphics.BitmapFactory
import android.graphics.Color
import com.minirp.app.PlatformToolScenario.AssetReply
import com.minirp.app.PlatformToolScenario.AssetRequest
import com.minirp.app.PlatformToolScenario.DiceReply
import com.minirp.app.PlatformToolScenario.DiceRequest
import com.minirp.app.PlatformToolScenario.EnvLockReply
import com.minirp.app.PlatformToolScenario.EnvLockRequest
import com.minirp.app.PlatformToolScenario.FinishedPresetName
import com.minirp.app.PlatformToolScenario.Interview
import com.minirp.app.PlatformToolScenario.PluginSettingsTitle
import com.minirp.app.PlatformToolScenario.PluginSettingsToggle
import com.minirp.app.PlatformToolScenario.PresetLockReply
import com.minirp.app.PlatformToolScenario.PresetLockRequest
import com.minirp.app.PlatformToolScenario.ProjectName
import com.minirp.app.PlatformToolScenario.SetupReply
import com.minirp.app.PlatformToolScenario.SetupRequest
import com.minirp.app.PlatformToolScenario.json
import java.io.File
import java.security.MessageDigest
import java.util.Base64
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*

internal class PlatformToolModel(private val workspace: File) : Dispatcher() {
    val failure = AtomicReference<Throwable>()
    val presetLockStarted = CountDownLatch(1)
    val releasePresetLock = CountDownLatch(1)
    val envStarted = CountDownLatch(1)
    val releaseEnv = CountDownLatch(1)

    private enum class PresetStep {
        Activate, EditMode, EditDate, StartPlugin,
    }
    private enum class PluginStep {
        Activate, CreateProject, OpenFiles, ReadManifest, WriteSources,
        PrepareDraft, CheckLocks, Debug, ReadCatalog, PreviewInvalid,
        RepairCard, PreviewInteractions, PreviewCrop, Publish, CompleteSetup,
        Finish,
    }
    private enum class AssetStep {
        Activate, ReadMetadata, CopyPdf, RenderPage, ReadImageMetadata,
        Crop, SearchSignature, Finish,
    }
    private enum class DiceStep {
        Activate, RejectLegacyName, Roll, CheckSession, OpenNotes,
        ActivateAssets, FindToken, ReplaceToken, FindBytes, PatchBytes,
        VerifyToken, Finish,
    }

    private val preset = ModelReplySequence(PresetStep.entries)
    private val plugin = ModelReplySequence(PluginStep.entries)
    private val asset = ModelReplySequence(AssetStep.entries)
    private val dice = ModelReplySequence(DiceStep.entries)
    fun progress() = "preset $preset, plugin $plugin, asset $asset, dice $dice"

    private var pageSample = ""
    private val callId = AtomicInteger()
    private lateinit var draft: File
    private lateinit var manifest: JSONObject
    private lateinit var manifestUrl: String
    private lateinit var indexUrl: String
    private lateinit var signer: String
    private lateinit var fixtureHandler: String

    override fun dispatch(request: RecordedRequest): MockResponse = try {
        val body = JSONObject(request.body?.utf8().orEmpty())
        val messages = body.getJSONArray("messages")
        val system = messages.getJSONObject(0).getString("content")
        val history = (0 until messages.length()).map(messages::getJSONObject)
        val result = history.latestToolResult()
        val userText = history.lastOrNull { it.optString("role") == "user" }?.optString("content")
        val delta = when {
            result == null -> json("content" to "Waiting for the tool result.")
            system.startsWith("You are EnvAgent") && userText == EnvLockRequest -> {
                envStarted.countDown()
                assertTrue("The environment request was never released", releaseEnv.await(30, TimeUnit.SECONDS))
                json("content" to EnvLockReply)
            }
            system.startsWith("You are PresetAgent") && history.any { it.optString("content") == PresetLockRequest } -> {
                presetLockStarted.countDown()
                assertTrue("The preset lock probe was never released", releasePresetLock.await(30, TimeUnit.SECONDS))
                json("content" to PresetLockReply)
            }
            !body.has("tools") -> json("content" to "Tabletop test")
            history.any { it.optString("content").startsWith(AssetRequest) } -> assetReply(result, history)
            history.any { it.optString("content") == DiceRequest } -> {
                val offered = CodeModeFixture.activeTools(body)
                assertFalse("The built-in tabletop Skill was offered", system.contains("- tabletop:"))
                assertFalse("The built-in roll_dice was offered", "roll_dice" in offered)
                diceReply(result, offered)
            }
            history.any { it.optString("content") == SetupRequest } -> {
                assertEquals("fixture", body.getString("model"))
                if (preset.complete) pluginReply(result, history) else presetReply(result, history)
            }
            else -> json("content" to Interview)
        }
        val data = json("choices" to JSONArray().put(json("delta" to delta)))
        MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
            .body("data: $data\n\ndata: [DONE]\n\n").build()
    } catch (problem: Throwable) {
        failure.compareAndSet(null, problem)
        MockResponse.Builder().code(500).body("Unexpected tool flow").build()
    }

    private fun presetReply(result: String, history: List<JSONObject>): JSONObject = when (preset.next()) {
        PresetStep.Activate -> tools(tool("activateSkill", "name" to "Library"))
        PresetStep.EditMode -> tools(tool("exec", "code" to CodeModeFixture.editPreset("doc.chat_mode = 'tabletop'; doc.search_enabled = false;")))
        PresetStep.EditDate -> {
            assertTrue("Chat mode edit failed: $result", JSONObject(result).optBoolean("committed"))
            tools(tool("exec", "code" to CodeModeFixture.editPreset("doc.date_mode = 'plugin'; doc.sim_date = '2032-02-29';")))
        }
        PresetStep.StartPlugin -> {
            assertTrue("Date edit failed: $result", JSONObject(result).optBoolean("committed"))
            pluginReply(result, history)
        }
    }

    private fun pluginReply(result: String, history: List<JSONObject>): JSONObject = when (plugin.next()) {
        PluginStep.Activate -> tools(tool("activateSkill", "names" to JSONArray(listOf("PluginDev", "Assets", "Library"))))
        PluginStep.CreateProject -> tools(tool("exec", "code" to """
            const dev = await api.Skills.open("PluginDev");
            const project = await dev.projectCreate({name: ${JSONObject.quote(ProjectName)}});
            return await api.ContainerFS.entries(project.container);
        """.trimIndent()))
        PluginStep.OpenFiles -> {
            val listed = JSONArray(result)
            val files = (0 until listed.length()).map(listed::getJSONObject).associateBy { it.getString("path") }
            for (path in listOf("manifest.library", "index.ts")) {
                assertEquals("file", files.getValue(path).getString("kind"))
            }
            tools(tool("exec", "code" to """
                const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                const fs = api.ContainerFS;
                const open = async path => fs.open(await fs.getFile(container,path),["read","write"]);
                return await Promise.all([open("manifest.library"), open("index.ts")]);
            """.trimIndent()))
        }
        PluginStep.ReadManifest -> {
            val opened = JSONArray(result)
            manifestUrl = CodeModeFixture.assetHref(opened.getJSONObject(0))
            indexUrl = CodeModeFixture.assetHref(opened.getJSONObject(1))
            assertTrue(manifestUrl.startsWith("minirp://assets/minirp.draft/file-"))
            assertTrue(indexUrl.startsWith("minirp://assets/minirp.draft/file-") && indexUrl != manifestUrl)
            tools(tool("exec", "code" to CodeModeFixture.libraryTransaction(manifestUrl, "manifest",
                JSONArray().put(json("op" to "get", "key" to "root"))).getString("code")))
        }
        PluginStep.WriteSources -> {
            manifest = JSONObject(result).getJSONArray("results").getJSONObject(0)
            fixtureHandler = "minirp://hooks/${manifest.getString("packageName")}/probe"
            val owner = manifest.getString("packageName")
            manifest.put("actions", json("handlers" to json("probe" to "probe")))
                .put("entry", "index.mts")
                .put("permissions", (manifest.optJSONArray("permissions") ?: JSONArray()).put("harness.read").put("workspace.execute"))
                .put("assets", JSONArray().put(json(
                    "id" to "notes", "type" to "file", "path" to "notes.txt", "mimeType" to "application/octet-stream", "writable" to true,
                )).put(json("id" to "guide", "type" to "file", "path" to "guide.library",
                    "mimeType" to "application/vnd.sqlite3", "accessibility" to "public"))
                    .put(json("id" to "knowledge", "type" to "file", "path" to "knowledge.library",
                    "mimeType" to "application/vnd.sqlite3", "accessibility" to "public")))
                .put("skills", JSONArray().put(assetUrl("minirp://assets/$owner/guide")))
                .put("stateEntries", JSONArray().put(json(
                    "key" to "gate", "scope" to "room", "description" to "Gate display",
                    "initial" to json("line" to "Gate open.", "steps" to 1),
                )))
                .put("settings", JSONArray().put(json(
                    "key" to "fixture-settings", "type" to "page", "title" to PluginSettingsTitle,
                    "items" to JSONArray().put(json(
                        "key" to "fixture-diagnostics", "type" to "boolean",
                        "title" to PluginSettingsToggle, "default" to false,
                    )),
                )))
            tools(
                tool("exec", "code" to CodeModeFixture.libraryTransaction(manifestUrl, "manifest",
                    JSONArray().put(json("op" to "put", "key" to "root", "value" to manifest)), write = true).getString("code")),
                tool("exec", "code" to CodeModeFixture.replace(indexUrl, "globalThis.handlers = {};",
                    PlatformPluginFixture.source(owner)).getString("code")),
                tool("exec", "code" to CodeModeFixture.createFile("notes.txt", "text/plain", "Intro\n中文 TOKEN-42\nClosing\n")),
            )
        }
        PluginStep.PrepareDraft -> {
            val notes = CodeModeFixture.assetHref(JSONObject(result).getJSONObject("url"))
            val owner = manifest.getString("packageName")
            tools(tool("exec", "code" to PlatformPluginFixture.prepareDraft(owner, indexUrl, notes)))
        }
        PluginStep.CheckLocks -> {
            val entries = JSONArray(result)
            assertTrue((0 until entries.length()).any { entries.getJSONObject(it).getString("path") == "notes.txt" })
            draft = workspace.resolve("preset_sessions").listFiles()!!.single()
                .resolve("plugin_projects").listFiles()!!.single { it.resolve("project.json").isFile }
            assertTrue(draft.resolve("project.json").isFile)
            assertFalse(draft.resolve("signer.json").exists())
            assertFalse(draft.resolve("deployment.json").exists())
            val handler = json("type" to "hook", "href" to fixtureHandler).toString()
            tools(tool("exec", "code" to """
                const draft = (await api.Skills.open('PluginDev'));
                let blocked;
                try { await draft.pluginDebug({handler: $handler, event: {message: "debug fixture"}}); }
                catch (error) { blocked = error.toolResult; }
                const files=blocked.diagnostic.details.open_files; for(const item of files) await api.ContainerFS.close(item.url);
                return {blocked, closed: files};
            """.trimIndent()))
        }
        PluginStep.Debug -> {
            val closure = JSONObject(result)
            val diagnostic = closure.getJSONObject("blocked").getJSONObject("diagnostic")
            assertEquals("draft_files_open", diagnostic.getString("code"))
            val files = diagnostic.getJSONObject("details").getJSONArray("open_files")
            assertEquals(2, files.length())
            val closed = closure.getJSONArray("closed")
            val urls = (0 until closed.length()).map { CodeModeFixture.assetHref(closed.getJSONObject(it).getJSONObject("url")) }.toSet()
            assertEquals((0 until files.length()).map { CodeModeFixture.assetHref(files.getJSONObject(it).getJSONObject("url")) }.toSet(), urls)
            tools(tool("pluginDebug", "handler" to json("type" to "hook", "href" to fixtureHandler), "event" to json("message" to "debug fixture")))
        }
        PluginStep.ReadCatalog -> {
            val debug = JSONObject(result)
            assertTrue(result, debug.getBoolean("ok"))
            assertEquals("debug fixture", debug.getJSONObject("result").getString("echoed"))
            val certificate = JSONObject(draft.resolve("signer.json").readText()).getString("certificate")
            signer = MessageDigest.getInstance("SHA-256").digest(Base64.getDecoder().decode(certificate))
                .joinToString("") { "%02X".format(it) }
            tools(tool("exec", "code" to """
                const info = await api.Skills.inspect("OpenUI");
                await using db = await api.Library.read(info.catalog);
                const [catalog] = await Selector.where(Selector.key().eq("root")).select(db.tables.catalog).result();
                const match = catalog.text.indexOf("Button(label:");
                return {available:catalog.available, text:match < 0 ? "" : catalog.text.slice(match, match + 800)};
            """.trimIndent()))
        }
        PluginStep.PreviewInvalid -> {
            val catalog = JSONObject(result)
            assertTrue(catalog.getBoolean("available"))
            assertTrue(result, catalog.getString("text").contains("Button(label:"))
            tools(preview("id" to "gate"))
        }
        PluginStep.RepairCard -> {
            val invalid = JSONObject(result)
            assertTrue(result, invalid.getBoolean("available"))
            assertFalse(result, invalid.getBoolean("ok"))
            val errors = invalid.getJSONArray("diagnostics")
            assertTrue(result, (0 until errors.length()).map(errors::getJSONObject).any {
                it.getString("code") == "unknown-component" && it.getString("component") == "WrongTitle"
            })
            assertFalse(workspace.resolve("plugins/${manifest.getString("id")}.plugin").exists())
            tools(tool("exec", "code" to """
                const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
                const file = await api.ContainerFS.getFile(container,"guide.library");
                const url = await api.ContainerFS.open(file,["read","write"]);
                await using guide = await api.Library.modify(url);
                const cards = guide.tables.cards;
                const gate = Selector.where(Selector.key().eq("gate")).select(cards);
                const [card] = await gate.result();
                await Transform.set(Selector.field("program"),card.program.replace("WrongTitle(", "Title(")).apply(gate);
                await guide.finish();
                await api.ContainerFS.close(url);
                return card.id;
            """.trimIndent()))
        }
        PluginStep.PreviewInteractions -> {
            assertEquals("gate", result)
            tools(preview(
                "id" to "gate", "handler" to json("type" to "hook", "href" to fixtureHandler), "ensemble" to true, "screenshot" to true,
                "event" to json("message" to "room fixture", "line" to "Gate closed."), "width" to 320,
                "steps" to JSONArray().put(json("control" to "Step count", "value" to "5"))
                    .put(json("control" to "Add step")).put(json("control" to "Inspect gate"))
                    .put(json("control" to "Manual"))))
        }
        PluginStep.PreviewCrop -> {
            val preview = JSONObject(result)
            assertTrue(result, preview.optBoolean("ok"))
            assertEquals("room fixture", preview.getJSONObject("handlerResult").getString("echoed"))
            assertTrue(result, preview.getJSONObject("initial").getString("text").contains("Gate closed."))
            val view = preview.getJSONObject("view")
            assertTrue(result, view.getString("text").contains("Steps 6"))
            assertEquals(320, view.getInt("width"))
            val actions = preview.getJSONArray("actions")
            assertEquals(2, actions.length())
            val action = actions.getJSONObject(0)
            assertEquals("reply", action.getString("type"))
            assertEquals("Check the gate", action.getString("text"))
            assertEquals(6, action.getJSONObject("context").getInt("steps"))
            val link = actions.getJSONObject(1)
            assertEquals("link", link.getString("type"))
            assertEquals("https://example.invalid/manual", link.getJSONObject("url").getString("href"))
            assertEquals("web", link.getJSONObject("url").getString("type"))
            val screenshot = preview.getJSONObject("screenshot")
            assertTrue(result, screenshot.getBoolean("captured"))
            val media = history.last().getJSONArray("content")
            val imageUrl = (0 until media.length()).map(media::getJSONObject)
                .single { it.getString("type") == "image_url" }.getJSONObject("image_url").getString("url")
            assertTrue(imageUrl.startsWith("data:image/png;base64,"))
            val png = Base64.getDecoder().decode(imageUrl.substringAfter(','))
            val image = assertNotNullImage(png)
            try {
                assertEquals(screenshot.getInt("width"), image.width)
                assertEquals(screenshot.getInt("height"), image.height)
                val colors = mutableSetOf<Int>()
                for (y in 0 until image.height step 4) {
                    for (x in 0 until image.width step 4) colors.add(image.getPixel(x, y))
                }
                assertTrue("The renderer returned a blank screenshot.", colors.size > 10)
            } finally { image.recycle() }
            tools(preview("id" to "gate", "ensemble" to true,
                "viewport" to json("x" to 0, "y" to 0, "width" to 128, "height" to 80)))
        }
        PluginStep.Publish -> {
            val clean = JSONObject(result)
            assertTrue(result, clean.getBoolean("ok"))
            val text = clean.getJSONObject("view").getString("text")
            assertTrue(result, text.contains("Gate open.") && text.contains("Steps 1"))
            assertEquals(0, clean.getJSONArray("actions").length())
            val screenshot = clean.getJSONObject("screenshot")
            assertTrue(result, screenshot.getBoolean("captured") && screenshot.getBoolean("cropped"))
            assertEquals(128, screenshot.getInt("width"))
            assertEquals(80, screenshot.getInt("height"))
            assertTrue(draft.listFiles()!!.none { it.name.startsWith(".build-") })
            tools(tool("pluginPublish"))
        }
        PluginStep.CompleteSetup -> {
            val published = JSONObject(result)
            assertTrue(result, published.getJSONObject("verification").getBoolean("ok"))
            assertEquals(result, manifest.getString("id"), published.getString("id"))
            assertEquals(signer, published.getString("signer"))
            assertEquals("include", published.getJSONObject("scope").getString("mode"))
            assertEquals(manifest.getString("presetId"), published.getString("presetId"))
            assertEquals(manifest.getString("presetId"),
                published.getJSONObject("scope").getJSONArray("presets").getString(0))
            assertEquals(signer, JSONObject(draft.resolve("deployment.json").readText()).getString("signer"))
            assertTrue(workspace.resolve("plugins/${manifest.getString("id")}.plugin").isFile)
            tools(tool("exec", "code" to CodeModeFixture.editPreset(
                "doc.name = ${JSONObject.quote(FinishedPresetName)}; doc.setup_status = 'complete';")))
        }
        PluginStep.Finish -> {
            assertTrue("Setup completion failed: $result", JSONObject(result).getBoolean("committed"))
            json("content" to SetupReply)
        }
    }

    private fun assertNotNullImage(bytes: ByteArray) =
        checkNotNull(BitmapFactory.decodeByteArray(bytes, 0, bytes.size)) { "The model received an invalid image." }

    private fun assetReply(result: String, history: List<JSONObject>): JSONObject {
        val input = history.single { it.optString("content").startsWith(AssetRequest) }.getString("content")
        val url = checkNotNull(Regex("minirp://assets/minirp.attachments/[a-f0-9-]+").find(input)).value
        return when (asset.next()) {
            AssetStep.Activate -> tools(tool("activateSkill", "name" to "Assets"))
            AssetStep.ReadMetadata -> {
                val info = JSONObject(result).getJSONArray("skills").getJSONObject(0)
                assertFalse(info.has("methods") || info.has("tools"))
                assertTrue(CodeModeFixture.assetHref(info.getJSONObject("documentation")).startsWith("minirp://assets/"))
                tools(tool("viewUrlMetadata", "url" to assetUrl(url)))
            }
            AssetStep.CopyPdf -> {
                val metadata = JSONObject(result)
                assertEquals("application/pdf", metadata.getString("mime"))
                assertEquals("asset-probe.pdf", metadata.getString("name"))
                tools(tool("exec", "code" to """
                    const source = parseURL(${JSONObject.quote(url)}, "asset");
                    const root = await api.Storage.getContainerAssetURL("session", {});
                    const create = async (name,mime,bytes) => {
                        const file=await api.ContainerFS.getFile(root,name,{create:true,mime});
                        const url=await api.ContainerFS.open(file,["read","write"]);
                        await api.Assets.write(url,bytes);
                        return {url};
                    };
                    const copy = await create("copy.bin","application/octet-stream",(await api.Assets.open(source)).body);
                    const pdf = await (await api.Skills.open('Assets')).viewPdfMetadata({url:copy.url, mime:"application/pdf"});
                    const original = await (await api.Skills.open('Assets')).viewUrlMetadata({url:copy.url});
                    if (original.mime !== "application/octet-stream") throw new Error("MIME override leaked");
                    const text = "欢迎来到图书馆。这里有很多有趣的故事和小说，大家可以慢慢阅读。";
                    const file = await create("legacy.bin","image/png",await api.Text.encode(text,{encoding:"gb18030"}));
                    const search = await api.Ripgrep.search({asset:file.url, pattern:"图书馆"});
                    if (search.matches[0].match !== "图书馆") throw new Error("Legacy encoding not detected");
                    await api.Ripgrep.replace({asset:file.url, encoding:"gb18030", edits:[{find:"图书馆", replace:"书店"}]});
                    const check = await api.Ripgrep.search({asset:file.url, encoding:"gb18030", pattern:"书店"});
                    if (check.matches[0].match !== "书店") throw new Error("Legacy encoding lost");
                    return pdf;
                """.trimIndent()))
            }
            AssetStep.RenderPage -> {
                val metadata = JSONObject(result).getJSONObject("metadata")
                assertEquals(1, metadata.getInt("pageCount"))
                assertEquals(100, metadata.getInt("firstPageWidthPoints"))
                tools(tool("viewPdfPage", "url" to assetUrl(url), "page" to 1))
            }
            AssetStep.ReadImageMetadata -> {
                val part = history.last().getJSONArray("content").getJSONObject(1)
                val data = part.getJSONObject("image_url").getString("url")
                assertTrue(data, data.startsWith("data:image/png;base64,"))
                val bitmap = assertNotNullImage(Base64.getDecoder().decode(data.substringAfter(',')))
                try {
                    val pixel = bitmap.getPixel(bitmap.width / 2, bitmap.height / 2)
                    assertTrue(Color.red(pixel) >= 250 && Color.green(pixel) <= 5 && Color.blue(pixel) <= 5)
                }
                finally { bitmap.recycle() }
                pageSample = CodeModeFixture.assetHref(JSONObject(result).getJSONObject("sampleUrl"))
                tools(tool("viewImageMetadata", "url" to assetUrl(pageSample)))
            }
            AssetStep.Crop -> {
                val metadata = JSONObject(result).getJSONObject("metadata")
                assertEquals(700, metadata.getInt("width"))
                assertEquals(1400, metadata.getInt("height"))
                tools(tool("viewImage", "url" to assetUrl(pageSample),
                    "viewport" to json("x" to 50, "y" to 100, "width" to 80, "height" to 120)))
            }
            AssetStep.SearchSignature -> {
                val crop = JSONObject(result)
                assertEquals(80, crop.getInt("width"))
                assertEquals(120, crop.getInt("height"))
                tools(tool("exec", "code" to """
                    const found = await api.Ripgrep.search({asset:parseURL(${JSONObject.quote(url)}, "asset"), pattern:new Uint8Array([37,80,68,70,45])});
                    return {total:found.total, start:found.matches[0]?.start, end:found.matches[0]?.end};
                """.trimIndent()))
            }
            AssetStep.Finish -> {
                val row = JSONObject(result)
                assertEquals(1, row.getInt("total"))
                assertEquals(0, row.getInt("start"))
                assertEquals(5, row.getInt("end"))
                json("content" to AssetReply)
            }
        }
    }

    private fun diceReply(result: String, offered: Set<String>): JSONObject = when (dice.next()) {
        DiceStep.Activate -> tools(tool("activateSkill", "name" to "minirp://skills/${manifest.getString("packageName")}/Session"))
        DiceStep.RejectLegacyName -> tools(tool("roll_dice", "count" to 1, "sides" to 6))
        DiceStep.Roll -> {
            val failure = JSONObject(result)
            assertTrue(result, failure.has("error"))
            val diagnostic = failure.getJSONObject("diagnostic")
            assertEquals("exec", diagnostic.getString("tool"))
            assertEquals("script_error", diagnostic.getString("code"))
            val pluginTool = "rollDice"
            assertTrue("The plugin rollDice was not offered", pluginTool in offered)
            tools(tool("exec", "code" to """
                const client = await api.Skills.open(parseURL("minirp://skills/${manifest.getString("packageName")}/Session", "skill"));
                if (await client.rollCount.current() !== undefined) throw new Error("Unexpected initial state");
                const count = client.rollCount.next();
                const result = await client.rollDice({count:30, sides:1000, modifier:-7});
                if ((await count) !== result.rolls.length) throw new Error("Missing emission");
                for await (const latest of api.Hooks.stateFlow(client.rollCount)) {
                    if (latest !== 30) throw new Error("Incorrect replay");
                    break;
                }
                return result;
            """.trimIndent()))
        }
        DiceStep.CheckSession -> {
            val outcome = JSONObject(result)
            assertTrue("Workspace RPC returned " + outcome.optString("error").take(170), !outcome.has("error"))
            val rolls = outcome.getJSONArray("rolls")
            assertEquals(30, rolls.length())
            val values = (0 until rolls.length()).map(rolls::getInt)
            assertTrue(values.all { it in 1..1000 })
            assertEquals(values.sum() - 7, outcome.getInt("total"))
            tools(tool("sessionInfo"))
        }
        DiceStep.OpenNotes -> {
            val info = JSONObject(result)
            assertFalse("Session info RPC failed: $result", info.has("error"))
            assertEquals("fixture", info.getString("model"))
            assertEquals("fixture", info.getString("provider"))
            assertTrue(info.getInt("usedTokens") > 0)
            assertEquals(info.getInt("contextWindow") - info.getInt("usedTokens"), info.getInt("remainingTokens"))
            tools(tool("notes"))
        }
        DiceStep.ActivateAssets -> tools(tool("activateSkill", "name" to "Assets"))
        DiceStep.FindToken -> {
            val url = "minirp://assets/${manifest.getString("packageName")}/notes"
            tools(tool("exec", "code" to CodeModeFixture.search(url, "[A-Z]+-[0-9]+", regex = true, before = 1, after = 1).getString("code")))
        }
        DiceStep.ReplaceToken -> {
            val match = JSONObject(result).getJSONArray("matches").getJSONObject(0)
            assertEquals("Intro", match.getJSONArray("before").getString(0))
            assertEquals("TOKEN-42", match.getString("match"))
            assertEquals(4, match.getInt("column"))
            assertEquals("Closing", match.getJSONArray("after").getString(0))
            tools(tool("exec", "code" to CodeModeFixture.replace(notesUrl(), "TOKEN-42", "TOKEN-43").getString("code")))
        }
        DiceStep.FindBytes -> {
            assertEquals(result, 1, JSONObject(result).optInt("changes"))
            tools(tool("exec", "code" to """
                const found = await api.Ripgrep.search({asset:parseURL(${JSONObject.quote(notesUrl())}, "asset"), pattern:new Uint8Array([52,51])});
                return {total:found.total, start:found.matches[0]?.start};
            """.trimIndent()))
        }
        DiceStep.PatchBytes -> {
            val found = JSONObject(result)
            assertEquals(1, found.getInt("total"))
            val offset = found.getInt("start")
            tools(tool("exec", "code" to "return await api.Ripgrep.replace({asset:parseURL(${JSONObject.quote(notesUrl())}, 'asset'), edits:[{start:$offset,end:${offset + 2},expect:new Uint8Array([52,51]),replace:new Uint8Array([52,52])}]});"))
        }
        DiceStep.VerifyToken -> {
            assertEquals(result, 1, JSONObject(result).optInt("changes"))
            tools(tool("exec", "code" to CodeModeFixture.search(notesUrl(), "TOKEN-44").getString("code")))
        }
        DiceStep.Finish -> {
            assertEquals("TOKEN-44", JSONObject(result).getJSONArray("matches").getJSONObject(0).getString("match"))
            json("content" to DiceReply)
        }
    }

    private fun assetUrl(href: String) = json("type" to "asset", "href" to href)

    private fun notesUrl() = "minirp://assets/${manifest.getString("packageName")}/notes"

    private fun preview(vararg arguments: Pair<String, Any>) =
        tool("exec", "code" to "return await api.OpenUI.preview(${json(*arguments)});")

    private fun tools(vararg calls: JSONObject) =
        json("tool_calls" to JSONArray().apply { calls.forEachIndexed { i, call -> put(call.put("index", i)) } })

    private fun tool(name: String, vararg arguments: Pair<String, Any>) =
        CodeModeFixture.call("call-${callId.incrementAndGet()}", name, json(*arguments))
}
