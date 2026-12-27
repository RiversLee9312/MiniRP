package com.minirp.app.core

import android.content.Context
import android.widget.FrameLayout
import com.minirp.app.BuildConfig
import com.minirp.app.data.Preferences
import com.minirp.app.data.ProviderUrl
import com.minirp.app.ui.OpenUiPreview
import java.io.File
import java.io.IOException
import java.io.OutputStream
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.net.ssl.SSLException
import kotlinx.coroutines.*
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.flow.receiveAsFlow
import okhttp3.Call
import okhttp3.Callback
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import org.json.JSONArray
import org.json.JSONObject

/** The platform boundary performs only I/O. All agent decisions stay in the NativeAOT core. */
internal class CoreClient(
    private val context: Context,
    private val scope: CoroutineScope,
    seedDefaultPreset: Boolean = false,
    private val preferences: Preferences = Preferences(context),
    private val turnProtection: TurnProtection? = null,
    preferredPreset: String = "",
) : AutoCloseable {
    private val owner = SupervisorJob()
    private val clientScope = CoroutineScope(scope.coroutineContext + owner)
    private val commands = Channel<JSONObject>(Channel.UNLIMITED)
    private val closing = AtomicBoolean()
    private val cleanup = CompletableDeferred<Unit>()
    private val workspace = context.filesDir.resolve("workspace").apply { mkdirs() }
    private val handle =
        NativeBridge.create(
            workspace.path.toByteArray(),
            seedDefaultPreset,
            preferredPreset.toByteArray(),
        )
    private val http =
        OkHttpClient.Builder()
            .connectTimeout(20, TimeUnit.SECONDS)
            .readTimeout(180, TimeUnit.SECONDS)
            .build()
    private val streamingHttp = http.newBuilder().readTimeout(0, TimeUnit.SECONDS).build()
    private val calls = ConcurrentHashMap<String, Call>()
    private val platformJobs = ConcurrentHashMap<String, Job>()
    private val scripts = PluginScripts(cryptoContext = context.applicationContext, output = { send(it) })
    private val container = ContainerHost(context, workspace)
    private val assetCommands = AssetCommandHost(context, workspace)
    private val openUiPreview = OpenUiPreview(context) { previewWindow?.invoke() }
    private val pluginHttp =
        http.newBuilder().followRedirects(false).followSslRedirects(false).build()
    private val archiveProgress = ConcurrentHashMap<String, suspend (Int) -> Unit>()
    private val replies = ConcurrentHashMap<String, CompletableDeferred<JSONObject>>()
    private val mutableEvents = Channel<JSONObject>(Channel.UNLIMITED)
    private val nativeEventWait = NativeBridge.supportsEventWait()
    private val uiFrames = if (nativeEventWait) UiEventFrames(clientScope, mutableEvents) else null
    val events = mutableEvents.receiveAsFlow()
    var browser: (suspend (JSONObject) -> JSONObject)? = null
    var picker: (suspend (JSONObject) -> JSONObject)? = null
    internal var previewWindow: (() -> FrameLayout?)? = null

    private val assets = CoreAssetTransfers({ query(it) }, ::send, ::takeBinary)

    init {
        check(handle != 0L) { "Could not initialize native core" }
        if (android.os.Build.VERSION.SDK_INT >= 29) NativeBridge.enableCodeModeRunVm(handle)
        scope.coroutineContext[Job]?.invokeOnCompletion { close() }
        if (assetCommands.available("curl")) send(JSONObject().put("op", "_curl_available"))
        if (assetCommands.available("ffmpeg") && assetCommands.available("ffprobe")) {
            send(JSONObject().put("op", "_ffmpeg_available"))
        }
        clientScope.launch(Dispatchers.IO) {
            val temporary = Regex("transfer-[0-9a-f-]{36}|preset-background-[0-9]+\\.media")
            val stale = System.currentTimeMillis() - TimeUnit.DAYS.toMillis(1)
            context.cacheDir.listFiles()?.forEach { file ->
                if (file.isFile && temporary.matches(file.name) && file.lastModified() < stale) file.delete()
            }
        }
        clientScope.launch(Dispatchers.IO) {
            for (command in commands) {
                val result =
                    JSONObject(
                        NativeBridge.dispatch(handle, command.toString().toByteArray())
                            .toString(Charsets.UTF_8)
                    )
                if (result.has("error")) {
                    if (command.has("request")) result.put("request", command.optString("request"))
                    val error = localizeCoreEvent(result.put("kind", "error").put("message", result.optString("error")), context)
                    val reply = replies.remove(command.optString("request"))
                    if (reply != null) reply.complete(error) else mutableEvents.send(error)
                }
            }
        }
        clientScope.launch(Dispatchers.IO) {
            while (isActive) {
                if (nativeEventWait) {
                    val ready = awaitNativeEvents(
                        wait = { NativeBridge.waitForEvents(handle) },
                        stop = { NativeBridge.stopWaitingForEvents(handle) },
                    )
                    if (!ready) break
                }
                val events = JSONArray(NativeBridge.poll(handle).toString(Charsets.UTF_8))
                for (event in events.coalescedDeltas()) {
                    when (event.optString("kind")) {
                        "run_state" -> if (turnProtection != null) withContext(Dispatchers.Main.immediate) {
                            turnProtection.runChanged(owner, event.getString("session"), event.getString("run"), event.getString("status"))
                        }
                        "http_request" -> startPlatformJob(event.getString("id")) { request(event) }
                        "browser_request" ->
                            startPlatformJob(event.getString("id")) {
                                val reply =
                                    JSONObject()
                                        .put("op", "io_reply")
                                        .put("id", event.getString("id"))
                                try {
                                    reply.put(
                                        "result",
                                        browser?.invoke(event) ?: error("Browser unavailable"),
                                    )
                                } catch (error: Exception) {
                                    reply.put("error", error.message ?: "Browser failed")
                                }
                                send(reply)
                            }
                        "plugin_script",
                        "plugin_verify",
                        "plugin_sign",
                        "plugin_secret",
                        "agent_asset_sample",
                        "container_runtime",
                        "container_run",
                        "container_opened",
                        "container_checkpoint",
                        "container_published",
                        "container_stop",
                        "layerfs_store",
                        "curl_download",
                        "ffmpeg_run",
                        "open_ui_catalog",
                        "open_ui_preview",
                        "plugin_http",
                        "plugin_picker" -> {
                            val id = event.getString("id")
                            val script =
                                if (event.getString("kind") == "plugin_script") {
                                    scripts.prepare(event, ::takeBinary) { transfer, bytes ->
                                        check(
                                            NativeBridge.writeBinary(
                                                handle,
                                                transfer.toByteArray(),
                                                bytes,
                                            )
                                        ) {
                                            "Binary transfer was rejected."
                                        }
                                    }
                                } else null
                            startPlatformJob(id) { pluginRequest(event, script) }
                        }
                        "plugin_isolate_close" -> retireIsolate(event.getString("isolate"))
                        "cancel_io" -> {
                            val id = event.optString("id")
                            platformJobs.remove(id)?.cancel()
                            calls[id]?.cancel()
                        }
                        else -> dispatchEvent(event)
                    }
                }
                if (!nativeEventWait) delay(16)
            }
        }
    }

    private suspend fun dispatchEvent(event: JSONObject) {
        localizeCoreEvent(event, context)
        event.optJSONObject("failure")?.let { localizeCoreEvent(it, context) }
        val kind = event.optString("kind")
        val request = event.optString("request")
        if (kind == "archive_progress") {
            archiveProgress[request]?.invoke(event.getInt("percent"))
            return
        }
        val reply = if (kind == "busy" || kind == "models_loading") null else replies.remove(request)
        if (request.startsWith("asset:")) {
            if (reply?.complete(event) != true) releaseAssetReply(event)
            return
        }
        // The preset snapshot must reach the same collector before its live deltas.
        val publish = when (kind) {
            "preset_opened" -> reply != null || event.optBoolean("selected")
            "room_pause" -> true
            else -> reply == null
        }
        if (publish) {
            if (uiFrames != null) uiFrames.publish(event) else mutableEvents.send(event)
        }
        reply?.complete(event)
    }

    private fun releaseAssetReply(event: JSONObject) {
        val result = event.optJSONObject("result") ?: return
        result.optString("handle").takeIf(String::isNotEmpty)?.let(assets::closeAsset)
        result.optString("transfer").takeIf(String::isNotEmpty)?.let { NativeBridge.takeBinary(handle, it.toByteArray()) }
    }

    private fun startPlatformJob(id: String, work: suspend () -> Unit) {
        val job = clientScope.launch(Dispatchers.IO, start = CoroutineStart.LAZY) { work() }
        platformJobs[id] = job
        job.invokeOnCompletion { platformJobs.remove(id, job) }
        job.start()
    }

    @OptIn(DelicateCoroutinesApi::class, ExperimentalCoroutinesApi::class)
    private fun retireIsolate(isolate: String) {
        val close = scripts.detach(isolate) ?: return
        // A detached runtime still needs closing if the client stops before this job starts.
        clientScope.launch(Dispatchers.IO, start = CoroutineStart.ATOMIC) {
            withContext(NonCancellable) { close() }
        }
    }

    private suspend fun pluginRequest(event: JSONObject, script: (suspend () -> JSONObject)?) {
        val id = event.getString("id")
        val reply = JSONObject().put("op", "io_reply").put("id", id)
        try {
            val result =
                when (event.getString("kind")) {
                    "plugin_script" -> checkNotNull(script).invoke()
                    "plugin_verify" -> PluginVerifier.verify(event)
                    "plugin_sign" -> PluginSigner.sign(workspace, event)
                    "plugin_secret" -> preferences.pluginSecret(event)
                    "open_ui_catalog" -> openUiPreview.catalog(event)
                    "open_ui_preview" -> openUiPreview.render(event)
                    "agent_asset_sample" ->
                        AgentMediaSampler.sample(
                            context.filesDir.resolve("workspace/attachments"),
                            event,
                            context.applicationContext,
                        )
                    "plugin_http" -> pluginHttpRequest(event)
                    "container_runtime", "container_run", "container_opened", "container_checkpoint",
                    "container_published", "container_stop", "layerfs_store" -> container.handle(event)
                    "curl_download", "ffmpeg_run" -> assetCommands.handle(event)
                    else -> picker?.invoke(event) ?: error("No picker is available")
                }
            reply.put("result", result)
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            reply.put("error", failure.message ?: "Plugin request failed")
        }
        send(reply)
    }

    private suspend fun pluginHttpRequest(event: JSONObject): JSONObject {
        val address = requireNotNull(ProviderUrl.read(event.optJSONObject("url"))) { "Expected a WebURL for the HTTP request." }
        val builder = Request.Builder().url(address.href)
        val headers = event.optJSONObject("headers") ?: JSONObject()
        headers.keys().forEach {
            if (!it.equals("Host", true)) builder.header(it, headers.getString(it))
        }
        val method = event.getString("method")
        builder.method(
            method,
            if (method == "GET" || method == "HEAD") null
            else
                event
                    .optString("body")
                    .toRequestBody(
                        (headers.optString("content-type").ifBlank { "text/plain" }).toMediaType()
                    ),
        )
        val call = pluginHttp.newCall(builder.build())
        call.timeout().timeout(event.optLong("timeout_ms", 15_000), TimeUnit.MILLISECONDS)
        return suspendCancellableCoroutine { continuation ->
            continuation.invokeOnCancellation { call.cancel() }
            call.enqueue(
                object : Callback {
                    override fun onFailure(call: Call, e: IOException) {
                        continuation.resumeWith(Result.failure(e))
                    }

                    override fun onResponse(call: Call, response: Response) {
                        continuation.resumeWith(
                            runCatching {
                                response.use {
                                    val source = it.body.source()
                                    check(!source.request(1_048_577)) {
                                        "Plugin HTTP response exceeded 1 MiB."
                                    }
                                    val output = JSONObject()
                                    it.headers.names().forEach { name ->
                                        output.put(
                                            name.lowercase(),
                                            it.headers.values(name).joinToString(", "),
                                        )
                                    }
                                    JSONObject()
                                        .put("status", it.code)
                                        .put("headers", output)
                                        .put("body", source.readUtf8())
                                }
                            }
                        )
                    }
                }
            )
        }
    }

    fun send(command: JSONObject) {
        commands.trySend(command)
    }

    fun takeBinary(id: String): ByteArray =
        checkNotNull(NativeBridge.takeBinary(handle, id.toByteArray())) {
            "Binary chunk is unavailable."
        }

    suspend fun readAsset(
        url: String, limit: Int, agent: String = "", attachment: JSONObject? = null,
    ): ByteArray = assets.readAsset(url, limit, agent, attachment)

    internal suspend fun savePresetBackground(preset: String, url: String, frame: String, destination: File): String =
        assets.savePresetBackground(preset, url, frame, destination)

    internal suspend fun readPresetAvatar(preset: String, participant: String, url: String): ByteArray =
        assets.readPresetAvatar(preset, participant, url)

    internal suspend fun readChatAvatar(preset: String, room: String, scene: String, url: String) =
        assets.readChatAvatar(preset, room, scene, url)

    internal suspend fun displayAssetInfo(request: JSONObject): JSONObject = assets.displayAssetInfo(request)

    internal suspend fun saveDisplayAsset(request: JSONObject, output: OutputStream) = assets.saveDisplayAsset(request, output)

    internal suspend fun openDisplayMedia(request: JSONObject, accepts: (String) -> Boolean): Pair<String, java.io.InputStream>? =
        assets.openDisplayMedia(request, accepts)

    @OptIn(ExperimentalCoroutinesApi::class)
    internal suspend fun exportArchive(command: JSONObject, progress: suspend (Int) -> Unit) {
        val id = java.util.UUID.randomUUID().toString()
        archiveProgress[id] = progress
        try {
            query(command.put("op", "archive_export").put("progress", true), timeoutMillis = null, requestId = id)
        } finally {
            archiveProgress.remove(id)
        }
    }

    suspend fun query(command: JSONObject, timeoutMillis: Long? = 20_000, requestId: String = java.util.UUID.randomUUID().toString()): JSONObject {
        val asset = command.optString("op") in setOf("asset_open", "display_asset_open", "preset_background_open", "preset_avatar_open", "chat_avatar_open", "asset_pull")
        val id = (if (asset) "asset:" else "") + requestId
        val reply = CompletableDeferred<JSONObject>()
        replies[id] = reply
        var delivered = false
        try {
            currentCoroutineContext().ensureActive()
            if (!commands.trySend(command.put("request", id)).isSuccess) throw CancellationException("The chat engine is closed.")
            val result =
                if (timeoutMillis == null) reply.await()
                else
                    withTimeoutOrNull(timeoutMillis) { reply.await() } ?: error("Request timed out")
            check(result.optString("kind") !in setOf("error", "models_error")) { result.optString("message") }
            check(!result.has("error")) { result.optString("error") }
            delivered = true
            return result
        } finally {
            replies.remove(id, reply)
            if (asset && !delivered && !reply.completeExceptionally(CancellationException()))
                runCatching { reply.getCompleted() }.getOrNull()?.let(::releaseAssetReply)
        }
    }

    private suspend fun request(event: JSONObject) {
        val id = event.getString("id")
        val reply = { data: String, done: Boolean, status: Int ->
            send(
                JSONObject()
                    .put("op", "io_reply")
                    .put("id", id)
                    .put("data", data)
                    .put("done", done)
                    .put("status", status)
            )
        }
        try {
            val headers = event.optJSONObject("headers") ?: JSONObject()
            val address = requireNotNull(ProviderUrl.read(event.optJSONObject("url"))) { "Expected a WebURL for the HTTP request." }
            val builder = Request.Builder().url(address.href)
            headers.keys().forEach { builder.header(it, headers.getString(it)) }
            builder.header("User-Agent", "Mini Agent Harness/${BuildConfig.VERSION_NAME}")
            if (event.optString("method") == "POST")
                builder.post(
                    event.optString("body").toRequestBody("application/json".toMediaType())
                )
            val streaming = event.optBoolean("stream")
            val call = (if (streaming) streamingHttp else http).newCall(builder.build())
            calls[id] = call
            currentCoroutineContext().ensureActive()
            call.execute().use { response ->
                if (!response.isSuccessful || !streaming) {
                    reply(response.body.string(), true, response.code)
                } else {
                    response.body.byteStream().use { reader ->
                        val bytes = ByteArray(8192)
                        while (true) {
                            val count = reader.read(bytes)
                            if (count < 0) break
                            send(
                                JSONObject()
                                    .put("op", "io_reply")
                                    .put("id", id)
                                    .put(
                                        "data_base64",
                                        android.util.Base64.encodeToString(
                                            bytes,
                                            0,
                                            count,
                                            android.util.Base64.NO_WRAP,
                                        ),
                                    )
                                    .put("status", response.code)
                            )
                        }
                    }
                    reply("", true, response.code)
                }
            }
        } catch (error: Exception) {
            currentCoroutineContext().ensureActive()
            val retryable = error is IOException && error !is SSLException && calls[id]?.isCanceled() != true
            send(
                JSONObject()
                    .put("op", "io_reply")
                    .put("id", id)
                    .put("error", error.message ?: "Network failed")
                    .put("network_error", retryable)
            )
        } finally {
            calls.remove(id)
        }
    }

    suspend fun closeAndWait() {
        close()
        cleanup.await()
    }

    override fun close() {
        if (!closing.compareAndSet(false, true)) return
        val cleanupTask = CoroutineScope(Dispatchers.IO).async {
            try {
                // The Core and host pumps remain alive until the resident
                // workspaces have completed their final frozen checkpoint.
                query(JSONObject().put("op", "_workspace_shutdown"), timeoutMillis = 120_000)
            } catch (error: Exception) {
                android.util.Log.w("MiniRP", "Workspace shutdown did not complete.")
                throw error
            } finally {
                commands.close()
                for (reply in replies.values) reply.cancel(CancellationException("The chat engine is closed."))
                if (nativeEventWait) NativeBridge.stopWaitingForEvents(handle)
                owner.cancel()
                if (turnProtection != null) withContext(Dispatchers.Main.immediate) {
                    turnProtection.clearRuns(owner)
                }
                calls.values.forEach(Call::cancel)
                owner.join()
                try {
                    uiFrames?.flush()
                } finally {
                    mutableEvents.close()
                    try { scripts.close() }
                    finally { NativeBridge.destroy(handle) }
                }
            }
        }
        cleanupTask.invokeOnCompletion { error -> if (error == null) cleanup.complete(Unit) else cleanup.completeExceptionally(error) }
    }
}
