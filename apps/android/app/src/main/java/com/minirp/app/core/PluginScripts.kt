package com.minirp.app.core

import android.content.Context
import android.os.Build
import android.util.Log
import com.caoccao.javet.enums.V8ValueType
import com.caoccao.javet.interop.V8Host
import com.caoccao.javet.interop.V8Runtime
import com.caoccao.javet.interop.callback.IJavetDirectCallable
import com.caoccao.javet.interop.callback.JavetCallbackContext
import com.caoccao.javet.interop.callback.JavetCallbackType
import com.caoccao.javet.values.primitive.V8ValueBoolean
import com.caoccao.javet.values.primitive.V8ValueString
import com.caoccao.javet.values.reference.V8ValueFunction
import com.caoccao.javet.values.reference.V8ValueObject
import com.caoccao.javet.values.reference.V8ValueTypedArray
import java.io.IOException
import java.nio.ByteBuffer
import java.nio.CharBuffer
import java.nio.charset.CodingErrorAction
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap
import kotlin.coroutines.coroutineContext
import kotlinx.coroutines.CancellableContinuation
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeout
import org.json.JSONObject

internal class PluginScripts(
    private val cryptoContext: Context? = null,
    private val output: (JSONObject) -> Unit = {},
    private val createRuntime: () -> V8Runtime = { V8Host.getV8Instance().createV8Runtime() }
) {
    private val isolates = ConcurrentHashMap<String, Runner>()
    private val codeModeCache = CodeModeCache()

    fun prepare(
        request: JSONObject,
        read: (String) -> ByteArray,
        write: (String, ByteArray) -> Unit,
    ): suspend () -> JSONObject {
        val id = request.getString("isolate")
        val runVm = request.optBoolean("run_vm")
        val action = request.getString("action")
        if (request.has("code_mode_bundle") && (!runVm || action != "load"))
            return { error("Expected a Code Mode bundle load") }
        val resolved = try { if (runVm && action == "load") codeModeCache.resolve(request) else request }
            catch (failure: Exception) { return { throw failure } }
        if (resolved == null) return { JSONObject().put("bundle_missing", true) }
        val runner =
            if (action == "load")
                isolates.computeIfAbsent(id) { Runner(cryptoContext, createRuntime, runVm, codeModeCache, output) }
            else isolates[id]
        return script@{
            check(Build.VERSION.SDK_INT >= 29) { "V8 plugins require Android 10 or later." }
            if (runner == null && runVm && action == "reset_context") return@script JSONObject()
            checkNotNull(runner) { "Plugin isolate is closed" }
            check(runner.runVm == runVm) { "Mismatched script isolate lifetime" }
            try {
                val result = runner.step(resolved, read, write)
                if (runVm && action == "load" && resolved.has("code_mode_bundle")) result.put("bundle_cached", true)
                result
            } finally {
                if (runner.retired) isolates.remove(id, runner)
            }
        }
    }

    fun detach(id: String): (suspend () -> Unit)? {
        val runner = isolates.remove(id) ?: return null
        runner.retire()
        return {
            try {
                runner.close()
            } catch (failure: Exception) {
                Log.w("MiniRP", "V8 isolate cleanup failed", failure)
            }
        }
    }

    suspend fun close() {
        for (id in isolates.keys.toList()) detach(id)?.invoke()
    }

    private class Runner(
        private val cryptoContext: Context?, private val createRuntime: () -> V8Runtime,
        val runVm: Boolean, private val codeModeCache: CodeModeCache,
        private val output: (JSONObject) -> Unit,
    ) {
        private val mutex = Mutex()
        private val interruption = Any()
        private var execution: CancellableContinuation<*>? = null
        private var runtime: V8Runtime? = null
        private var crypto: V8ValueObject? = null
        private var cryptoProvider: PluginWebCrypto? = null
        private var codeModeBridge: V8ValueObject? = null
        private var loaded = false
        private var contextEpoch = 0L
        private var contextId: String? = null
        private var loadRun: String? = null
        private var preparedRun: String? = null
        private var activeRun: String? = null
        private val startedRuns = HashSet<String>()
        private var consoleInstalled = false
        private var codeModeScript = false
        private var outputRun: String? = null
        private var outputIsolate: String? = null
        private var outputFailure: IOException? = null
        @Volatile
        var retired = false
            private set

        suspend fun step(
            request: JSONObject,
            read: (String) -> ByteArray,
            write: (String, ByteArray) -> Unit,
        ): JSONObject = mutex.withLock {
            check(!retired) { "Plugin isolate is closed" }
            val action = request.getString("action")
            val guestOutput = action == "start" || action == "resume"
            coroutineContext.ensureActive()
            if (runVm && !admitRunRequest(request, action)) return@withLock JSONObject()
            if (action == "load") codeModeScript = runVm || isCodeModeLoad(request)
            if (guestOutput) {
                outputRun = request.getString("run")
                outputIsolate = request.getString("isolate")
                outputFailure = null
            }
            try {
                if (runVm && action == "reset_context") {
                    discardContext()
                    return@withLock JSONObject()
                }
                if (runVm && action == "load" && loaded) discardContext()
                val current = runtime ?: createRuntime().also { runtime = it }
                val direct = withRuntime(current) { ensureActive ->
                    if (!consoleInstalled && codeModeScript) {
                        installConsoleSink(current)
                        consoleInstalled = true
                    }
                    if (!loaded && request.optString("web_crypto").isNotEmpty()) {
                        crypto = PluginWebCrypto.install(current, request.getString("web_crypto"))
                        cryptoProvider = cryptoContext?.let { PluginWebCrypto(it, request.getString("web_crypto_provider")) }
                    }
                    execute(current, loaded, request, read, write, ensureActive)
                }
                throwIfOutputFailed()
                if (action == "load") loaded = true
                if (direct != null) return@withLock direct
                if (runVm && action == "prepare") {
                    check(crypto?.let { bridge -> withRuntime(current) { bridge.invokeString("take") }.isEmpty() } != false) {
                        "Code Mode preparation requested a host operation"
                    }
                    return@withLock JSONObject().put("prepared", true)
                }
                crypto?.let { bridge ->
                    withTimeout(60_000) {
                        while (true) {
                            val pending = withRuntime(current) { bridge.invokeString("take") }
                            if (pending.isEmpty()) break
                            val context = coroutineContext
                            val reply = checkNotNull(cryptoProvider).run(pending) {
                                context.ensureActive()
                                if (retired) throw CancellationException("Plugin isolate is closed")
                            }
                            withRuntime(current) { bridge.invokeVoid("reply", reply) }
                        }
                    }
                }
                if (runVm && action in setOf("commit", "finish")) activeRun = null
                if (action in setOf("load", "finish") || runVm && action == "commit") JSONObject()
                else withRuntime(current) { poll(current, request, write) }.also { throwIfOutputFailed() }
            } catch (failure: Throwable) {
                if (runVm) {
                    // Cancellation/timeout may have interrupted V8. Do not keep a
                    // partially executed guest or any of its Java-side handles.
                    runCatching { discardContext() }.exceptionOrNull()?.let {
                        failure.addSuppressed(it)
                        runCatching { closeLocked() }.exceptionOrNull()?.let(failure::addSuppressed)
                    }
                } else runCatching { closeLocked() }.exceptionOrNull()?.let(failure::addSuppressed)
                throw failure
            } finally {
                if (guestOutput) {
                    outputRun = null
                    outputIsolate = null
                    outputFailure = null
                }
            }
        }

        private fun installConsoleSink(runtime: V8Runtime) {
            val callback = IJavetDirectCallable.NoThisAndNoResult<Exception> { args ->
                val stderr = (args.getOrNull(0) as? V8ValueBoolean)?.value ?: false
                val text = (args.getOrNull(1) as? V8ValueString)?.value ?: ""
                recordConsole(stderr, text)
            }
            val context = JavetCallbackContext(
                "consoleOutput",
                JavetCallbackType.DirectCallNoThisAndNoResult,
                callback,
            )
            runtime.createV8ValueFunction(context).use { sink ->
                runtime
                    .getExecutor(
                        "(sink => { globalThis.__minirpConsoleSink = (stderr, text) => { sink(Boolean(stderr), String(text)); }; return {}; })"
                    )
                    .execute<V8ValueFunction>()
                    .use { install -> install.call<V8ValueObject>(null, sink).use {} }
            }
        }

        private fun recordConsole(stderr: Boolean, text: String) {
            val run = outputRun ?: return
            val isolate = outputIsolate ?: return
            try {
                output(
                    JSONObject()
                        .put("op", "plugin_script_output")
                        .put("isolate", isolate)
                        .put("run", run)
                        .put("stderr", stderr)
                        .put("text", text)
                )
            } catch (failure: Throwable) {
                if (outputFailure == null) {
                    outputFailure = IOException("Code Mode console output failed: ${failure.message}", failure)
                }
            }
        }

        private fun throwIfOutputFailed() {
            val failure = outputFailure ?: return
            outputFailure = null
            throw failure
        }

        private fun admitRunRequest(request: JSONObject, action: String): Boolean {
            val context = request.getString("run_vm_context")
            val run = request.getString("run")
            val epoch = when (val value = request.get("run_vm_epoch")) {
                is Int -> value.toLong()
                is Long -> value
                else -> error("Invalid Code Mode context epoch")
            }
            check(UUID.fromString(context).toString() == context && UUID.fromString(run).toString() == run && epoch > 0) {
                "Invalid Code Mode context identity"
            }
            if (action == "load") {
                check(isCodeModeLoad(request) && epoch > contextEpoch) { "Obsolete Code Mode context" }
                contextEpoch = epoch
                contextId = context
                loadRun = run
                preparedRun = null
                activeRun = null
                startedRuns.clear()
                return true
            }
            if (context != contextId || epoch != contextEpoch) {
                if (action == "reset_context") {
                    if (epoch <= contextEpoch) return false
                    contextEpoch = epoch
                    contextId = context
                    return true
                }
                error("Obsolete Code Mode context")
            }
            if (action == "reset_context") return true
            check(loaded) { "Code Mode context has not loaded" }
            if (action == "prepare") {
                check(run == loadRun && preparedRun == null && startedRuns.isEmpty()) { "Obsolete Code Mode preparation" }
                preparedRun = run
                return true
            }
            if (action == "start") {
                check(activeRun == null && (preparedRun == null || preparedRun == run) && startedRuns.add(run)) {
                    "Code Mode execution is already started or retired"
                }
                preparedRun = null
                activeRun = run
                return true
            }
            check(action in setOf("resume", "finish", "commit", "chunk") && activeRun == run) {
                "Obsolete Code Mode execution"
            }
            return true
        }

        private suspend fun <T> withRuntime(current: V8Runtime, work: (() -> Unit) -> T): T =
            current.getGuard(if (runVm) TrustedExecutionGuardMillis else OrdinaryPluginGuardMillis)
                .apply { setDebugModeEnabled(true) }.use { guard ->
                suspendCancellableCoroutine { continuation ->
                    continuation.invokeOnCancellation {
                        synchronized(interruption) {
                            if (execution === continuation) {
                                // Termination can arrive just before V8 starts executing.
                                guard.setTimeoutMillis(1)
                                current.terminateExecution()
                            }
                        }
                    }
                    synchronized(interruption) {
                        execution = continuation
                        if (retired) continuation.cancel()
                    }
                    val ensureActive = {
                        if (!continuation.isActive)
                            throw CancellationException("Plugin execution was cancelled")
                    }
                    val result = runCatching {
                        ensureActive()
                        work(ensureActive)
                    }
                    synchronized(interruption) { execution = null }
                    continuation.resumeWith(result)
                }
            }

        private fun execute(
            runtime: V8Runtime,
            loaded: Boolean,
            request: JSONObject,
            read: (String) -> ByteArray,
            write: (String, ByteArray) -> Unit,
            ensureActive: () -> Unit,
        ): JSONObject? {
            val action = request.getString("action")
            if (action == "load") {
                if (!loaded) {
                    runtime.allowEval(false)
                    if (runVm && isCodeModeLoad(request)) {
                        codeModeCache.execute(runtime, request.getString("bootstrap"), false)
                        codeModeCache.execute(runtime, request.getString("source"), true)
                        codeModeBridge = runtime.globalObject.get("__minirp")
                    } else {
                        runtime.getExecutor(request.getString("bootstrap")).executeVoid()
                        val modules = request.optJSONObject("modules")
                        if (modules != null) PluginModules(modules).load(runtime, request.getString("entry"))
                        else runtime.getExecutor(request.getString("source")).executeVoid()
                    }
                }
                return null
            }
            check(loaded) { "Plugin isolate has not loaded" }
            if (runVm) {
                return executeCodeMode(runtime, request, read, write, ensureActive)
            }
            val rawRun = request.getString("run")
            val run = quote(rawRun)
            when (action) {
                "finish" -> runtime
                    .getExecutor("__minirp.finish($run,${request.optBoolean("abort")})")
                    .executeVoid()
                "start" -> {
                    if (request.has("payloadTransfer")) {
                        feedTransfer(
                            runtime, rawRun, "start", request.getString("payloadTransfer"),
                            request.getLong("payloadBytes"), null, read, ensureActive,
                        )
                    } else {
                        runtime
                            .getExecutor(
                                "__minirp.start(" + run + "," + quote(request.getString("payload")) + ")"
                            )
                            .executeVoid()
                    }
                }
                "pull" -> runtime.getExecutor("__minirp.pull($run)").executeVoid()
                "chunk" -> {
                    ensureActive()
                    return chunk(runtime, request, write, ensureActive)
                }
                else -> {
                    val replies = request.getJSONArray("replies")
                    for (index in 0 until replies.length()) {
                        ensureActive()
                        val reply = replies.getJSONObject(index)
                        if (reply.has("__minirpReplyTransfer")) {
                            val binary = reply.optString("transfer")
                            val bytes = if (binary.isEmpty()) null else read(binary).also {
                                check(it.isNotEmpty() && it.size <= 65536) { "Invalid incoming binary chunk." }
                            }
                            feedTransfer(
                                runtime, rawRun, "reply", reply.getString("__minirpReplyTransfer"),
                                reply.getLong("__minirpReplyBytes"), bytes, read, ensureActive,
                            )
                            continue
                        }
                        val transfer = reply.optString("transfer")
                        if (transfer.isEmpty()) {
                            runtime
                                .getExecutor(
                                    "__minirp.reply(" + run + "," + quote(reply.toString()) + ")"
                                )
                                .executeVoid()
                        } else {
                            val bytes = read(transfer)
                            ensureActive()
                            runtime.createV8ValueTypedArray(V8ValueType.Uint8Array, bytes.size).use {
                                array ->
                                check(array.fromBytes(bytes))
                                runtime.globalObject.get<V8ValueObject>("__minirp").use { bridge ->
                                    bridge.invokeVoid(
                                        "reply",
                                        request.getString("run"),
                                        reply.toString(),
                                        array,
                                    )
                                }
                            }
                        }
                    }
                }
            }
            return null
        }

        private fun chunk(
            runtime: V8Runtime,
            request: JSONObject,
            write: (String, ByteArray) -> Unit,
            ensureActive: () -> Unit,
        ): JSONObject {
            ensureActive()
            val run = quote(request.getString("run"))
            val packed = runtime.getExecutor("__minirp.takeOutputChunk($run,16384)").executeString()
            check(packed.isNotEmpty() && (packed[0] == '0' || packed[0] == '1')) { "Invalid plugin output chunk." }
            val bytes = packed.substring(1).toByteArray(Charsets.UTF_8)
            check(bytes.isNotEmpty() && bytes.size <= 65536) { "Invalid plugin output chunk." }
            ensureActive()
            write(request.getString("upload"), bytes)
            return JSONObject().put("chunk", true).put("chunkDone", packed[0] == '1')
        }

        private fun feedTransfer(
            runtime: V8Runtime,
            rawRun: String,
            kind: String,
            transferId: String,
            expected: Long,
            bytes: ByteArray?,
            read: (String) -> ByteArray,
            ensureActive: () -> Unit,
        ) {
            check(transferId.isNotEmpty() && expected > 0) { "Missing incoming plugin transfer." }
            runtime.globalObject.get<V8ValueObject>("__minirp").use { bridge ->
                bridge.invokeVoid("beginInput", rawRun, kind)
                val decoder = Charsets.UTF_8.newDecoder()
                    .onMalformedInput(CodingErrorAction.REPORT)
                    .onUnmappableCharacter(CodingErrorAction.REPORT)
                var total = 0L
                while (total < expected) {
                    ensureActive()
                    val part = read(transferId)
                    check(part.isNotEmpty() && part.size <= 65536) { "Invalid plugin transfer chunk." }
                    total += part.size
                    check(total <= expected) { "Plugin transfer exceeded its declared length." }
                    val input = ByteBuffer.wrap(part)
                    val output = CharBuffer.allocate(part.size + 4)
                    val finalChunk = total == expected
                    while (true) {
                        val result = decoder.decode(input, output, finalChunk)
                        if (result.isUnderflow) break
                        check(!result.isError && !result.isOverflow) { "Invalid plugin transfer text." }
                    }
                    if (finalChunk && decoder.flush(output).isOverflow) {
                        error("Invalid plugin transfer text.")
                    }
                    output.flip()
                    if (output.hasRemaining()) {
                        val chars = CharArray(output.remaining())
                        output.get(chars)
                        bridge.invokeVoid("chunkInput", rawRun, String(chars))
                    }
                }
                ensureActive()
                if (bytes == null) bridge.invokeVoid("endInput", rawRun, kind)
                else {
                    check(bytes.isNotEmpty() && bytes.size <= 65536) { "Invalid incoming binary chunk." }
                    runtime.createV8ValueTypedArray(V8ValueType.Uint8Array, bytes.size).use { array ->
                        check(array.fromBytes(bytes))
                        bridge.invokeVoid("endInput", rawRun, kind, array)
                    }
                }
            }
        }

        private fun executeCodeMode(
            runtime: V8Runtime,
            request: JSONObject,
            read: (String) -> ByteArray,
            write: (String, ByteArray) -> Unit,
            ensureActive: () -> Unit,
        ): JSONObject? {
            val bridge = checkNotNull(codeModeBridge)
            val run = request.getString("run")
            when (request.getString("action")) {
                "prepare" -> {
                    if (request.has("payloadTransfer")) {
                        feedTransfer(
                            runtime, run, "prepare", request.getString("payloadTransfer"),
                            request.getLong("payloadBytes"), null, read, ensureActive,
                        )
                    } else {
                        check(bridge.invokeBoolean("prepare", run, request.getString("payload"))) {
                            "Code Mode preparation failed"
                        }
                    }
                }
                "start" -> {
                    if (request.has("payloadTransfer")) {
                        feedTransfer(
                            runtime, run, "start", request.getString("payloadTransfer"),
                            request.getLong("payloadBytes"), null, read, ensureActive,
                        )
                    } else bridge.invokeVoid("start", run, request.getString("payload"))
                }
                "finish" -> bridge.invokeVoid("finish", run, request.optBoolean("abort"))
                "commit" -> bridge.invokeVoid("commit", run)
                "chunk" -> {
                    ensureActive()
                    return chunk(runtime, request, write, ensureActive)
                }
                "resume" -> {
                    val replies = request.getJSONArray("replies")
                    for (index in 0 until replies.length()) {
                        ensureActive()
                        val reply = replies.getJSONObject(index)
                        if (reply.has("__minirpReplyTransfer")) {
                            check(reply.optString("transfer").isEmpty()) {
                                "Code Mode replies cannot carry binary frames."
                            }
                            feedTransfer(
                                runtime, run, "reply", reply.getString("__minirpReplyTransfer"),
                                reply.getLong("__minirpReplyBytes"), null, read, ensureActive,
                            )
                            continue
                        }
                        val transfer = reply.optString("transfer")
                        if (transfer.isEmpty()) bridge.invokeVoid("reply", run, reply.toString())
                        else {
                            val bytes = read(transfer)
                            ensureActive()
                            runtime.createV8ValueTypedArray(V8ValueType.Uint8Array, bytes.size).use { array ->
                                check(array.fromBytes(bytes))
                                bridge.invokeVoid("reply", run, reply.toString(), array)
                            }
                        }
                    }
                }
            }
            return null
        }

        private fun poll(runtime: V8Runtime, request: JSONObject, write: (String, ByteArray) -> Unit): JSONObject {
            if (runVm) {
                val bridge = checkNotNull(codeModeBridge)
                val run = request.getString("run")
                val result = JSONObject(bridge.invokeString("poll", run))
                if (result.optBoolean("binary")) bridge.invoke<V8ValueTypedArray>("takeBytes", run).use { data ->
                    check(data.length in 1..65_536) { "Invalid outgoing asset chunk." }
                    write(request.getString("upload"), data.toBytes())
                }
                return result
            }
            val run = quote(request.getString("run"))
            val result = JSONObject(runtime.getExecutor("__minirp.poll($run)").executeString())
            if (result.optBoolean("binary")) {
                runtime
                    .getExecutor("__minirp.takeBytes($run)")
                    .execute<V8ValueTypedArray>()
                    .use { data ->
                        check(data.length in 1..65_536) { "Invalid outgoing asset chunk." }
                        write(request.getString("upload"), data.toBytes())
                    }
            }
            return result
        }

        fun retire() {
            synchronized(interruption) {
                retired = true
                execution?.cancel()
            }
        }

        suspend fun close() = mutex.withLock { closeLocked() }

        private suspend fun discardContext() {
            loaded = false
            activeRun = null
            preparedRun = null
            consoleInstalled = false
            codeModeScript = false
            val priorProvider = cryptoProvider
            val priorCrypto = crypto
            val priorBridge = codeModeBridge
            cryptoProvider = null
            crypto = null
            codeModeBridge = null
            try { priorProvider?.close() }
            finally {
                try { priorBridge?.close() }
                finally {
                    try { priorCrypto?.close() }
                    finally { runtime?.resetContext() }
                }
            }
        }

        private suspend fun closeLocked() {
            retired = true
            val former = runtime
            runtime = null
            loaded = false
            consoleInstalled = false
            codeModeScript = false
            try { cryptoProvider?.close() }
            finally {
                try { codeModeBridge?.close() }
                finally {
                    try { crypto?.close() }
                    finally { former?.close() }
                }
            }
        }

        private fun quote(text: String) =
            JSONObject.quote(text).replace("\u2028", "\\u2028").replace("\u2029", "\\u2029")

        companion object {
            // Ordinary plugins keep the short guard; trusted Code Mode Run
            // contexts use a separate long guard and are interrupted by real
            // job cancellation/terminateExecution plus the existing V8 memory
            // protection.
            private const val OrdinaryPluginGuardMillis = 2_000L
            private const val TrustedExecutionGuardMillis = 15_000L
        }
    }

    private class CodeModeCache {
        private val fields = listOf("bootstrap", "source", "web_crypto", "web_crypto_provider")
        private data class Bundle(val id: String, val values: List<String>)
        private data class Compiled(val source: String, val bytes: ByteArray)
        private var bundle: Bundle? = null
        private var interpreter: Compiled? = null
        private var bootstrap: Compiled? = null

        @Synchronized
        fun resolve(request: JSONObject): JSONObject? {
            if (!request.has("code_mode_bundle")) return request
            val id = request.getString("code_mode_bundle")
            check(id.matches(Regex("[0-9a-f]{64}"))) { "Invalid Code Mode bundle identity" }
            if (fields.none(request::has)) {
                val cached = bundle?.takeIf { it.id == id } ?: return null
                return JSONObject(request.toString()).also { copy ->
                    fields.zip(cached.values).forEach { (field, value) -> copy.put(field, value) }
                }
            }
            check(isCodeModeLoad(request)) { "Expected bundled Code Mode bootstrap" }
            val values = fields.map { request.get(it) as? String ?: error("Incomplete Code Mode bundle") }
            val fingerprint = buildString {
                append("MiniRP.CodeMode.bundle.v1\n")
                values.forEach { append(it.length).append(':').append(it) }
            }
            val actual = MessageDigest.getInstance("SHA-256").digest(fingerprint.toByteArray(Charsets.UTF_8))
                .joinToString("") { "%02x".format(it.toInt() and 255) }
            check(actual == id && (bundle == null || bundle == Bundle(id, values))) { "Code Mode bundle mismatch" }
            if (bundle == null) bundle = Bundle(id, values)
            return request
        }

        fun execute(runtime: V8Runtime, source: String, isBootstrap: Boolean) {
            val cached = synchronized(this) { if (isBootstrap) bootstrap else interpreter }
            val cachedBytes = cached?.takeIf { it.source == source }?.bytes
            val script = if (cachedBytes == null) runtime.getExecutor(source).compileV8Script()
                else try { runtime.getExecutor(source, cachedBytes).compileV8Script() }
                catch (_: com.caoccao.javet.exceptions.JavetException) { runtime.getExecutor(source).compileV8Script() }
            script.use {
                if (cached == null) {
                    val bytes = runCatching { it.cachedData }.getOrNull()
                    if (bytes != null && bytes.isNotEmpty() && bytes.size <= 8 * 1024 * 1024) synchronized(this) {
                        if (isBootstrap && bootstrap == null) bootstrap = Compiled(source, bytes)
                        if (!isBootstrap && interpreter == null) interpreter = Compiled(source, bytes)
                    }
                }
                it.executeVoid()
            }
        }
    }

    companion object {
        private fun isCodeModeLoad(request: JSONObject) = request.optString("run").isNotEmpty() &&
            request.isNull("modules") && request.optString("source").startsWith("const __minirpPatchSource = ")
    }
}
