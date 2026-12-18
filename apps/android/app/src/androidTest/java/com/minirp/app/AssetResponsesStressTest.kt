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
            .writeText("""{"name":"Asset QA","chat_mode":"single","agentic_search":false}""")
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
        val guestArrived = CountDownLatch(1)
        val releaseGuest = CountDownLatch(1)
        try {
            MockWebServer().use { server ->
                val script = Scenario(text, image, pdf, video, fragmented, guestArrived, releaseGuest)
                server.dispatcher = object : Dispatcher() {
                    override fun dispatch(request: RecordedRequest): MockResponse = try {
                        when (request.url.encodedPath) {
                            "/guest-gate" -> {
                                guestArrived.countDown()
                                check(releaseGuest.await(100, TimeUnit.SECONDS)) { "Guest was not released by the Asset workload." }
                                MockResponse.Builder().body("container-output-verified").build()
                            }
                            "/v1/responses" -> script.respond(request, server.port)
                            else -> error("Unexpected fixture route: ${request.url.encodedPath}")
                        }
                    } catch (error: Throwable) {
                        failure.compareAndSet(null, error)
                        releaseGuest.countDown()
                        MockResponse.Builder().code(500).body("Fixture assertion failed").build()
                    }
                }
                server.start(InetAddress.getByName("127.0.0.1"), 0)
                val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
                try {
                    CoreClient(context, scope, seedDefaultPreset = false).use { core ->
                        core.send(json("op" to "configure", "provider" to json(
                            "url" to providerEndpoint(server.url("/v1").toString()), "protocol" to "responses", "model" to "fixture",
                            "input_modalities" to JSONArray(listOf("text", "image")), "context_window" to 1_000_000,
                            "background_compaction" to false
                        )))
                        val loaded = async(start = CoroutineStart.UNDISPATCHED) {
                            withTimeout(20_000) { core.events.first { it.optString("kind") == "loaded" } }
                        }
                        core.send(json("op" to "select_chat", "preset" to preset))
                        val room = loaded.await().getJSONObject("chat").getString("id")
                        core.send(json("op" to "message", "chat" to room, "text" to "Run the Asset stress workload.",
                            "attachments" to JSONArray(listOf(text, image, pdf, video, fragmented).map(Fixture::attachment))))
                        val answer = withTimeout(180_000) {
                            core.events.first {
                                failure.get()?.let { cause -> throw AssertionError("Responses fixture failed", cause) }
                                check(it.optString("kind") != "error") { it.optString("message") }
                                it.optString("kind") == "completed" && it.optString("agent") == "chat"
                            }
                        }
                        assertEquals("Asset stress complete.", answer.getString("text"))
                        assertEquals(220, script.views)
                        assertEquals(132, script.viewsWithGuestHeld)
                        assertEquals(80, script.samples)
                        Log.i("AssetResponsesQA", "220 verified reads, 132 while the guest was blocked, 80 image samples")
                    }
                } finally {
                    releaseGuest.countDown()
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
        private val text: Fixture,
        private val image: Fixture,
        private val pdf: Fixture,
        private val video: Fixture,
        private val fragmented: Fixture,
        private val guestArrived: CountDownLatch,
        private val releaseGuest: CountDownLatch
    ) {
        private data class Call(val name: String, val args: JSONObject, val verify: (JSONObject) -> Unit = {})
        private var pending = emptyList<Pair<String, Call>>()
        private var round = 0
        private var batch = 0
        private var stage = "activate-assets"
        private var jobKey = ""
        private var output = ""
        private var wasRunning = false
        private var lastSampleCount = 0
        @Volatile var views = 0
            private set
        @Volatile var viewsWithGuestHeld = 0
            private set
        @Volatile var samples = 0
            private set

        @Synchronized
        fun respond(request: RecordedRequest, port: Int): MockResponse {
            assertEquals("POST", request.method)
            val body = JSONObject(checkNotNull(request.body).utf8())
            assertTrue(body.getBoolean("stream"))
            val input = body.getJSONArray("input").objects()
            val offered = (body.optJSONArray("tools") ?: JSONArray()).objects().map { it.getString("name") }
            if (offered.isEmpty()) return responsesFixture("title", "fixture", text = "Asset QA")
            val results = input.filter { it.optString("type") == "function_call_output" }.groupBy { it.getString("call_id") }
            for ((id, call) in pending) {
                val result = JSONObject(checkNotNull(results[id]) { "Missing function_call_output for ${call.name}." }.single().getString("output"))
                check(!result.has("diagnostic") && !result.has("error")) { "${call.name} failed in $stage batch $batch: $result" }
                call.verify(result)
            }
            if (pending.any { it.second.name == "viewImage" }) {
                val media = input.mapNotNull { it.optJSONArray("content") }.flatMap { it.objects() }
                val delivered = media.count { it.optString("type") == "input_image" && it.optString("image_url").startsWith("data:image/") }
                check(delivered >= lastSampleCount + 4) { "Missing media sample after batch $batch ($delivered after $lastSampleCount)." }
                lastSampleCount = delivered
                samples += 4
            } else if (batch == 0) {
                lastSampleCount = input.mapNotNull { it.optJSONArray("content") }.flatMap { it.objects() }
                    .count { it.optString("type") == "input_image" }
            }

            val calls = when (stage) {
                "activate-assets" -> {
                    stage = "activate-container"
                    listOf(Call("activateSkill", json("names" to JSONArray(listOf("Assets")))))
                }
                "activate-container" -> {
                    stage = "batches"
                    listOf(Call("activateSkill", json("name" to "Workspace")))
                }
                "batches" -> when {
                    batch == 20 -> {
                        stage = "done"
                        check(viewsWithGuestHeld == 132)
                        emptyList()
                    }
                    batch == 4 && jobKey.isEmpty() -> listOf(
                        Call("startShell", json("command" to "curl -fsS --max-time 105 http://10.0.2.2:$port/guest-gate",
                            "seconds" to 120, "memoryMiB" to 512)) {
                            jobKey = it.getString("id")
                            output = CodeModeFixture.assetHref(it.getJSONObject("output"))
                            check(guestArrived.await(45, TimeUnit.SECONDS)) { "The qemu guest did not reach the test gate." }
                        }
                    )
                    batch == 4 && !wasRunning -> listOf(jobStatus {
                        assertEquals("running", it.getString("status"))
                        wasRunning = true
                    })
                    batch == 16 && releaseGuest.count != 0L -> {
                        assertEquals(132, viewsWithGuestHeld)
                        releaseGuest.countDown()
                        stage = "container-output"
                        listOf(jobStatus {})
                    }
                    else -> {
                        batch++
                        readers(batch in 5..16)
                    }
                }
                "container-output" -> {
                    val status = JSONObject(results.getValue(pending.single().first).single().getString("output"))
                    if (status.getString("status") == "running") {
                        Thread.sleep(100)
                        listOf(jobStatus {})
                    } else {
                        val job = status
                        assertEquals(job.toString(), "success", job.getString("status"))
                        assertEquals(output, CodeModeFixture.assetHref(job.getJSONObject("assetUrl")))
                        stage = "batches"
                        listOf(Call("exec", CodeModeFixture.search(output, "container-output-verified")) {
                            assertEquals("container-output-verified", it.getJSONArray("matches").getJSONObject(0).getString("match"))
                        })
                    }
                }
                else -> error("Unexpected request after the workload")
            }
            val ordinal = ++round
            pending = calls.mapIndexed { index, call ->
                check(CodeModeFixture.function(call.name, call.args).getString("name") in offered) {
                    "${call.name} was no longer offered during $stage."
                }
                "call_${ordinal}_$index" to call
            }
            return responsesFixture(ordinal.toString(), "fixture", pending.map { (id, call) ->
                val function = CodeModeFixture.function(call.name, call.args)
                MockFunctionCall(id, function.getString("name"), function.getString("arguments"))
            }, text = if (stage == "done") "Asset stress complete." else null)
        }

        private fun jobStatus(verify: (JSONObject) -> Unit) =
            Call("exec", CodeModeFixture.readJob(jobKey)) { verify(it) }

        private fun readers(concurrent: Boolean): List<Call> {
            fun read(name: String, args: JSONObject, verify: (JSONObject) -> Unit) = Call(name, args) {
                verify(it)
                views++
                if (concurrent) {
                    check(guestArrived.count == 0L && releaseGuest.count == 1L)
                    viewsWithGuestHeld++
                }
            }
            fun url(fixture: Fixture) = json("url" to json("type" to "asset", "href" to fixture.url))
            return listOf(
                read("viewUrlMetadata", url(text)) { assertEquals("text/plain", it.getString("mime")) },
                read("exec", CodeModeFixture.search(text.url, "needle-asset-qa")) {
                    assertEquals("needle-asset-qa", it.getJSONArray("matches").getJSONObject(0).getString("match"))
                },
                read("exec", CodeModeFixture.searchBytes(text.url, listOf(102, 105, 114, 115, 116))) {
                    assertEquals(0, it.getJSONArray("matches").getJSONObject(0).getInt("start"))
                },
                read("viewImageMetadata", url(image)) { assertEquals(32, it.getJSONObject("metadata").getInt("width")) },
                read("viewImage", url(image).put("viewport", json("x" to 3, "y" to 4, "width" to 8, "height" to 6))) {
                    assertEquals(8, it.getInt("width"))
                    check(CodeModeFixture.assetHref(it.getJSONObject("sampleUrl")).startsWith("minirp://assets/"))
                },
                read("viewPdfMetadata", url(pdf)) { assertEquals(1, it.getJSONObject("metadata").getInt("pageCount")) },
                read("viewPdfPage", url(pdf).put("page", 1)) { check(CodeModeFixture.assetHref(it.getJSONObject("sampleUrl")).startsWith("minirp://assets/")) },
                read("viewUrlMetadata", url(pdf)) { assertEquals("application/pdf", it.getString("mime")) },
                read("viewVideoMetadata", url(video)) {
                    val metadata = it.getJSONObject("metadata")
                    assertEquals(32, metadata.getInt("width"))
                    assertEquals(1000, metadata.getInt("durationMs"))
                },
                read("viewVideoFrame", url(video).put("startMs", 100)) {
                    assertEquals(32, it.getInt("sourceWidth"))
                    check(CodeModeFixture.assetHref(it.getJSONObject("sampleUrl")).startsWith("minirp://assets/"))
                },
                read("viewVideoFrame", url(fragmented).put("startMs", 100)) {
                    assertEquals(32, it.getInt("sourceWidth"))
                    check(CodeModeFixture.assetHref(it.getJSONObject("sampleUrl")).startsWith("minirp://assets/"))
                }
            )
        }

    }

    companion object {
        private fun JSONArray.objects() = (0 until length()).map(::getJSONObject)
        private fun json(vararg fields: Pair<String, Any>) = JSONObject(mapOf(*fields))
    }
}
