package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.pdf.PdfDocument
import android.util.Log
import androidx.test.core.app.ApplicationProvider
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.CoreClient
import java.io.File
import java.net.InetAddress
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async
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
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class AssetResponsesStressTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun responsesAssetViewersKeepWorkingWhileARealContainerJobRuns() = runBlocking<Unit> {
        val app = ApplicationProvider.getApplicationContext<Context>()
        assumeTrue("Run this stress test with -Pminirp.isolatedTest=true", app.packageName.endsWith(".qa"))
        val directory = temporary.newFolder()
        val workspace = directory.resolve("workspace")
        val preset = UUID.randomUUID().toString()
        workspace.resolve("presets").apply { mkdirs() }.resolve("$preset.json")
            .writeText("""{"name":"Asset QA","chat_mode":"single","search_enabled":false}""")
        val attachments = workspace.resolve("attachments").apply { mkdirs() }
        val text = Fixture(attachments, "markers.txt", "text/plain").apply {
            file.writeText("first marker\nneedle-asset-qa\nlast marker\n")
        }
        val image = Fixture(attachments, "fixture.png", "image/png").apply {
            val bitmap = Bitmap.createBitmap(32, 24, Bitmap.Config.ARGB_8888)
            try {
                bitmap.eraseColor(Color.GREEN)
                file.outputStream().use { check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)) }
            } finally {
                bitmap.recycle()
            }
        }
        val pdf = Fixture(attachments, "fixture.pdf", "application/pdf").apply {
            val document = PdfDocument()
            try {
                val page = document.startPage(PdfDocument.PageInfo.Builder(64, 48, 1).create())
                page.canvas.drawColor(Color.BLUE)
                document.finishPage(page)
                file.outputStream().use(document::writeTo)
            } finally {
                document.close()
            }
        }
        val video = Fixture(attachments, "fixture.mp4", "video/mp4").apply {
            val assets = InstrumentationRegistry.getInstrumentation().context.assets
            assets.open("asset-responses/fixture.mp4").use { source -> file.outputStream().use { source.copyTo(it) } }
        }
        val fragmented = Fixture(attachments, "fragmented.mp4", "video/mp4").apply {
            val assets = InstrumentationRegistry.getInstrumentation().context.assets
            assets.open("asset-responses/fragmented.mp4").use { source -> file.outputStream().use { source.copyTo(it) } }
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        try {
            MockWebServer().use { server ->
                val script = Scenario(server, text, image, pdf, video, fragmented)
                server.dispatcher = object : Dispatcher() {
                    override fun dispatch(request: RecordedRequest): MockResponse = try {
                        when (request.url.encodedPath) {
                            "/v1/responses" -> {
                                assertEquals("POST", request.method)
                                script.respond(JSONObject(checkNotNull(request.body).utf8()))
                            }
                            else -> error("Unexpected fixture route: ${request.url.encodedPath}")
                        }
                    } catch (error: Throwable) {
                        failure.compareAndSet(null, error)
                        MockResponse.Builder().code(400).body("Fixture assertion failed").build()
                    }
                }
                server.start(InetAddress.getByName("127.0.0.1"), 0)
                val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
                CoreClient(context, scope, seedDefaultPreset = false).use { core ->
                    core.send(json("op" to "configure", "provider" to json(
                        "url" to providerEndpoint(server.url("/v1").toString()), "protocol" to "responses", "model" to "fixture",
                        "input_modalities" to JSONArray(listOf("text", "image")), "context_window" to 1_000_000,
                        "background_compaction" to false
                    ), "agents" to json("env" to JSONObject())))
                    val loaded = async(start = CoroutineStart.UNDISPATCHED) {
                        withTimeout(20_000) { core.events.first { it.optString("kind") == "loaded" } }
                    }
                    core.send(json("op" to "select_chat", "preset" to preset))
                    val room = loaded.await().getJSONObject("chat").getString("id")
                    core.send(json("op" to "message", "chat" to room, "text" to "Run the Asset stress workload.",
                        "attachments" to JSONArray(listOf(text, image, pdf, video, fragmented).map(Fixture::attachment))))
                    val answer = withTimeout(420_000) {
                        core.events.first {
                            failure.get()?.let { cause -> throw AssertionError("Responses fixture failed", cause) }
                            check(it.optString("kind") != "error") { it.optString("message") }
                            it.optString("kind") == "completed" && it.optString("agent") == "chat"
                        }
                    }
                    assertEquals("Asset stress complete.", answer.getString("text"))
                    assertEquals(44, script.views)
                    assertEquals(16, script.mediaSamples)
                    Log.i("AssetResponsesQA", "44 verified reads, 16 media samples delivered while the container job ran")
                }
            }
        } finally {
            scope.cancel()
        }
    }

    private class Fixture(directory: File, private val name: String, private val mime: String) {
        private val id = UUID.randomUUID().toString()
        val file = directory.resolve(id)
        val url = "minirp://assets/minirp.attachments/$id"
        fun attachment() = json("id" to id, "name" to name, "mime" to mime)
    }

    private class Scenario(
        private val server: MockWebServer,
        private val text: Fixture,
        private val image: Fixture,
        private val pdf: Fixture,
        private val video: Fixture,
        private val fragmented: Fixture
    ) {
        private data class Call(val name: String, val args: JSONObject, val verify: (JSONObject) -> Unit = {})
        private var pending = emptyList<Pair<String, Call>>()
        private var stage = "activate-assets"
        private var initialSamples = 0
        private var lastSampleCount = 0
        @Volatile var views = 0
            private set
        @Volatile var mediaSamples = 0
            private set

        @Synchronized
        fun respond(body: JSONObject): MockResponse {
            assertTrue(body.getBoolean("stream"))
            val offered = (body.optJSONArray("tools") ?: JSONArray()).objects().map { it.getString("name") }
            val input = body.getJSONArray("input").objects()
            val results = input.filter { it.optString("type") == "function_call_output" }.groupBy { it.getString("call_id") }
            for ((id, call) in pending) {
                val result = JSONObject(checkNotNull(results[id]) { "Missing function_call_output for ${call.name}." }
                    .single().getString("output"))
                check(!result.has("diagnostic") && !result.has("error")) { "${call.name} failed: $result" }
                call.verify(result)
            }
            if (pending.any { it.second.name == "exec" } || stage == "verify") {
                val media = input.mapNotNull { it.optJSONArray("content") }.flatMap { it.objects() }
                val delivered = media.count { it.optString("type") == "input_image" && it.optString("image_url").startsWith("data:image/") }
                check(delivered >= lastSampleCount + 16) {
                    "Missing Responses media samples: $delivered after $lastSampleCount."
                }
                lastSampleCount = delivered
                mediaSamples = delivered - initialSamples
            } else if (stage == "activate-assets") {
                lastSampleCount = input.mapNotNull { it.optJSONArray("content") }.flatMap { it.objects() }
                    .count { it.optString("type") == "input_image" && it.optString("image_url").startsWith("data:image/") }
                initialSamples = lastSampleCount
            }
            val calls = when (stage) {
                "activate-assets" -> {
                    stage = "activate-workspace"
                    listOf(Call("activateSkill", json("names" to JSONArray(listOf("Assets")))))
                }
                "activate-workspace" -> {
                    stage = "exec"
                    listOf(Call("activateSkill", json("name" to "Workspace")))
                }
                "exec" -> {
                    stage = "verify"
                    val code = viewScript()
                    listOf(Call("exec", json("code" to code, "timeoutSeconds" to 360.0)) {
                        val result = it
                        views = result.getInt("views")
                        assertEquals(44, views)
                        assertEquals("success", result.getString("status"))
                        assertEquals("container-output-verified", result.getString("output"))
                        assertTrue(result.getString("assetHref").startsWith("minirp://assets/"))
                    })
                }
                "verify" -> {
                    stage = "done"
                    emptyList()
                }
                else -> error("Unexpected request after the workload")
            }
            val requestId = "asset-${System.nanoTime()}-${calls.size}"
            pending = calls.mapIndexed { index, call ->
                check(CodeModeFixture.function(call.name, call.args).getString("name") in offered) {
                    "${call.name} was no longer offered during $stage."
                }
                "$requestId-$index" to call
            }
            return responsesFixture(requestId, "fixture", pending.map { (id, call) ->
                val function = CodeModeFixture.function(call.name, call.args)
                MockFunctionCall(id, function.getString("name"), function.getString("arguments"))
            }, text = if (stage == "done") "Asset stress complete." else null)
        }

        private fun viewScript(): String {
            fun asset(fixture: Fixture) = "{type:\"asset\",href:${JSONObject.quote(fixture.url)}}"
            return """
                return await (async () => {
                    const textUrl = ${asset(text)};
                    const imageUrl = ${asset(image)};
                    const pdfUrl = ${asset(pdf)};
                    const videoUrl = ${asset(video)};
                    const fragmentedUrl = ${asset(fragmented)};
                    const viewer = await api.Skills.open("Assets");
                    const flow = await api.Workspace.startShell({
                        command: "sleep 45; printf container-output-verified",
                        seconds: 120, memoryMiB: 512
                    });
                    let views = 0;
                    const checkAsset = value => {
                        if (value?.type !== "asset" || !String(value.href).startsWith("minirp://assets/"))
                            throw new Error("Invalid sample AssetURL: " + JSON.stringify(value));
                    };
                    for (let round = 0; round < 4; round++) {
                        const textMeta = await viewer.viewUrlMetadata({url: textUrl});
                        if (textMeta.mime !== "text/plain") throw new Error("Unexpected text MIME: " + textMeta.mime);
                        views++;
                        const hit = await api.Ripgrep.search({asset: textUrl, pattern: "needle-asset-qa", regex: false, limit: 1});
                        if (hit.total !== 1 || hit.matches[0].match !== "needle-asset-qa") throw new Error("Text search failed");
                        views++;
                        const bytes = await api.Ripgrep.search({asset: textUrl,
                            pattern: new Uint8Array([102, 105, 114, 115, 116])});
                        if (bytes.matches?.[0]?.start !== 0) throw new Error("Byte search failed");
                        views++;
                        const imageMeta = await viewer.viewImageMetadata({url: imageUrl});
                        if (imageMeta.metadata.width !== 32) throw new Error("Image metadata mismatch");
                        views++;
                        const crop = await viewer.viewImage({url: imageUrl, viewport: {x: 3, y: 4, width: 8, height: 6}});
                        if (crop.width !== 8) throw new Error("Image crop mismatch");
                        checkAsset(crop.sampleUrl);
                        views++;
                        const pdfMeta = await viewer.viewPdfMetadata({url: pdfUrl});
                        if (pdfMeta.metadata.pageCount !== 1) throw new Error("PDF metadata mismatch");
                        views++;
                        const page = await viewer.viewPdfPage({url: pdfUrl, page: 1});
                        checkAsset(page.sampleUrl);
                        views++;
                        const pdfAsset = await viewer.viewUrlMetadata({url: pdfUrl});
                        if (pdfAsset.mime !== "application/pdf") throw new Error("Unexpected PDF MIME");
                        views++;
                        const videoMeta = await viewer.viewVideoMetadata({url: videoUrl});
                        if (videoMeta.metadata.width !== 32 || videoMeta.metadata.durationMs !== 1000)
                            throw new Error("Video metadata mismatch");
                        views++;
                        const frame = await viewer.viewVideoFrame({url: videoUrl, startMs: 100});
                        if (frame.sourceWidth !== 32) throw new Error("Video frame width mismatch");
                        checkAsset(frame.sampleUrl);
                        views++;
                        const fragmentedFrame = await viewer.viewVideoFrame({url: fragmentedUrl, startMs: 100});
                        if (fragmentedFrame.sourceWidth !== 32) throw new Error("Fragmented video frame width mismatch");
                        checkAsset(fragmentedFrame.sampleUrl);
                        views++;
                    }
                    const watch = await flow.watch();
                    const duringPage = await flow.readHistory();
                    const during = duringPage.items[duringPage.items.length - 1];
                    if (during.status !== "running") throw new Error("The container job ended before the Asset views: " + during.status);
                    let terminal = null;
                    for await (const state of watch) if (state.status !== "running") { terminal = state; break; }
                    if (!terminal) {
                        const page = await flow.readHistory();
                        terminal = page.items[page.items.length - 1];
                    }
                    if (!terminal || terminal.status !== "success" || terminal.exitCode !== 0 ||
                        terminal.output !== "container-output-verified")
                        throw new Error("Unexpected Shell Flow terminal state: " + JSON.stringify(terminal));
                    return {views, status: terminal.status, output: terminal.output,
                            assetHref: terminal.assetUrl?.href ?? ""};
                })();
            """.trimIndent()
        }
    }

    companion object {
        private fun JSONArray.objects() = (0 until length()).map(::getJSONObject)
        private fun json(vararg fields: Pair<String, Any>) = JSONObject(mapOf(*fields))
    }
}
