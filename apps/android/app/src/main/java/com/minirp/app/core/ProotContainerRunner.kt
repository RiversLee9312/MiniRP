package com.minirp.app.core

import android.content.Context
import android.net.ConnectivityManager
import android.net.LocalSocket
import android.net.LocalSocketAddress
import android.system.Os
import java.io.BufferedInputStream
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.util.concurrent.TimeUnit
import java.util.UUID
import java.nio.file.Files
import java.util.Comparator
import java.util.concurrent.ConcurrentHashMap
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.supervisorScope
import kotlinx.coroutines.withContext
import org.json.JSONObject

/** The persistent worktree is independent of the PRoot process and mailbox.
 * All revision writes occur in the host while the native tracer is frozen. */
internal class ProotContainerRunner(private val context: Context, private val base: File, private val store: LayerFsHost) {
    private val native = File(context.applicationInfo.nativeLibraryDir)
    private val launcher = native.resolve("libminirp_proot_exec.so")
    private val required = listOf(launcher, native.resolve("libminirp_proot.so"),
        native.resolve("libminirp_proot_loader.so"), native.resolve("libtalloc.so"), native.resolve("libandroid-shmem.so"))

    private class Active(val workspace: PersistentWorkspace, val child: Process, val control: LocalSocket) {
        val mutex = Mutex()
        var frozen = false
        var stopped = false
        var published = false
    }

    private val runs = ConcurrentHashMap<String, Active>()

    fun requireAvailable() {
        store.requireAvailable()
        check(required.all { it.isFile && it.canExecute() } &&
            "rootfs.tar" in context.assets.list("proot").orEmpty()) {
            "Install the MiniRP build with the Android workspace runtime."
        }
    }

    suspend fun control(event: JSONObject): JSONObject = withContext(Dispatchers.IO) {
        val instance = runs[LayerFsHost.runId(event.getString("run"))] ?: error("The workspace is closed.")
        instance.mutex.withLock {
            check(!instance.stopped && instance.child.isAlive) { "The workspace is closed." }
            when (event.getString("kind")) {
                "container_opened" -> instance.workspace.opened
                "container_published" -> {
                    instance.workspace.published(event)
                    instance.published = true
                    JSONObject()
                }
                "container_checkpoint" -> {
                    check(instance.frozen) { "The workspace is not frozen." }
                    instance.published = false
                    instance.workspace.capture(event)
                }
                "container_stop" -> {
                    check(instance.frozen && instance.published) { "The workspace was not frozen and published." }
                    supervisor(instance.control, 'S')
                    check(instance.child.waitFor(5, TimeUnit.SECONDS) && instance.child.exitValue() == 0) {
                        "The PRoot workspace did not shut down cleanly."
                    }
                    instance.workspace.closed(event)
                    instance.stopped = true
                    JSONObject()
                }
                else -> error("Unknown workspace operation.")
            }
        }
    }

    private fun removeRuntime(path: File) {
        if (!path.exists() && !Files.isSymbolicLink(path.toPath())) return
        // Do not follow guest-created symbolic links out of an old runtime root.
        Files.walk(path.toPath()).use { entries ->
            entries.sorted(Comparator.reverseOrder()).forEach { Files.delete(it) }
        }
    }

    suspend fun run(directory: File, event: JSONObject): JSONObject = withContext(Dispatchers.IO) {
        requireAvailable()
        val run = directory.canonicalFile
        check(run.parentFile == directory.parentFile!!.canonicalFile && run.name == directory.name)
        Os.chmod(run.path, 0b111_000_000)
        val mailbox = run.resolve("mailbox.raw")
        val persisted = PersistentWorkspace(base, store, event)
        persisted.use { workspace ->
            workspace.prepare(event)
            val root = workspace.directory.resolve("proot-root")
            val tmp = workspace.directory.resolve("guest-tmp")
            val hostTmp = run.resolve("host-tmp")
            for (path in listOf(root, tmp, hostTmp)) {
                removeRuntime(path)
                LayerFsHost.privateDirectory(path)
            }
            val log = run.resolve("proot.log")
            prepareRoot(root, hostTmp, log)
            val resolver = root.resolve("etc/resolv.conf")
            check(resolver.isFile && resolver.canonicalFile == resolver)
            val manager = context.getSystemService(ConnectivityManager::class.java)
            val dns = manager?.getLinkProperties(manager.activeNetwork)?.dnsServers.orEmpty()
            resolver.writeText(dns.joinToString("") { "nameserver ${it.hostAddress}\n" })
            val endpoint = "minirp-proot-${UUID.randomUUID()}"
            val child = process(listOf(launcher.path, "--worker", root.canonicalPath,
                workspace.tree.canonicalPath, tmp.canonicalPath, endpoint), hostTmp, log).start()
            val runId = LayerFsHost.runId(event.getString("run"))
            try {
                val guestOutput = BufferedInputStream(child.inputStream)
                val pid = supervisorPid(child, guestOutput)
                connectSupervisor(endpoint, child, pid).use { control ->
                    val instance = Active(workspace, child, control)
                    check(runs.putIfAbsent(runId, instance) == null)
                    try {
                        val readiness = worker(JSONObject().put("op", "ready").put("scan_legacy", event.optBoolean("scan_legacy")), mailbox, child, guestOutput)
                        check(readiness.optBoolean("workspace_verified") && readiness.optString("guest_arch") == "aarch64") {
                            "The PRoot ARM64 workspace could not be verified."
                        }
                        publish(mailbox, readiness.put("ready", true).put("backend", "proot").put("workspace_storage", "layerfs")
                            .put("workspace_fs", true).put("unlimited_shell", true))

                        var previous = ""
                        while (true) {
                            if (instance.mutex.withLock { instance.stopped }) break
                            val request = request(mailbox)
                            val id = request?.optString("id").orEmpty()
                            if (request == null || !id.matches(Regex("[0-9a-f]{12}")) || id == previous) {
                                delay(20)
                                continue
                            }
                            previous = id
                            instance.mutex.withLock {
                                check(child.isAlive) { "The PRoot workspace stopped." }
                                val op = request.getString("op")
                                if (instance.frozen && op != "checkpoint") {
                                    supervisor(control, 'R')
                                    instance.frozen = false
                                }
                                if (op == "shell") supervisor(control, 'B')
                                val response = when (op) {
                                    "resume", "checkpoint" -> JSONObject()
                                    "shell", "filesystem" -> worker(request, mailbox, child, guestOutput)
                                    else -> error("Unknown workspace operation.")
                                }
                                if (op == "shell") {
                                    if (response.optString("error").isNotEmpty() || interrupted(mailbox, id))
                                        supervisor(control, 'C')
                                    supervisor(control, 'E')
                                }
                                if (!instance.frozen && (op == "checkpoint" || op == "shell" || response.optBoolean("changed"))) {
                                    supervisor(control, 'F')
                                    instance.frozen = true
                                    instance.published = false
                                }
                                publish(mailbox, response.put("id", id).put("frozen", instance.frozen))
                            }
                        }
                    } finally { runs.remove(runId, instance) }
                }
            } finally {
                withContext(NonCancellable) { terminate(child) }
                removeRuntime(root)
                removeRuntime(tmp)
            }
            JSONObject()
        }
    }
    private fun process(args: List<String>, tmp: File, log: File): ProcessBuilder =
        ProcessBuilder(args).directory(tmp).redirectError(ProcessBuilder.Redirect.appendTo(log)).apply {
            environment().clear()
            environment()["PATH"] = "/system/bin"
            environment()["LD_LIBRARY_PATH"] = native.path
            environment()["TMPDIR"] = tmp.path
        }

    private suspend fun prepareRoot(root: File, tmp: File, log: File) = supervisorScope {
        val child = process(listOf("/system/bin/tar", "-xf", "-", "-C", root.path), tmp, log)
            .redirectOutput(ProcessBuilder.Redirect.appendTo(log)).start()
        val input = async(Dispatchers.IO) {
            child.outputStream.use { output -> context.assets.open("proot/rootfs.tar").use { it.copyTo(output) } }
        }
        try {
            while (child.isAlive) {
                if (input.isCompleted) input.await()
                delay(20)
            }
            input.await()
            check(child.exitValue() == 0) { "Could not extract the PRoot Linux image." }
        } finally {
            withContext(NonCancellable) { terminate(child); input.cancelAndJoin() }
        }
    }

    private fun readLine(stream: BufferedInputStream, maximum: Int): String {
        val header = java.io.ByteArrayOutputStream()
        while (true) {
            val byte = stream.read()
            check(byte >= 0 && header.size() < maximum) { "Invalid PRoot worker response." }
            if (byte == 10) return header.toString("UTF-8")
            header.write(byte)
        }
    }

    private suspend fun supervisorPid(child: Process, stream: BufferedInputStream): Int = supervisorScope {
        val receive = async(Dispatchers.IO) { readLine(stream, 128) }
        try {
            repeat(250) {
                if (receive.isCompleted) {
                    val report = receive.await()
                    val match = Regex("MINIRP_PROOT_SUPERVISOR ([0-9]+)").matchEntire(report)
                    val pid = match?.groupValues?.get(1)?.toIntOrNull()
                    check(pid != null && pid > 0 && pid != android.os.Process.myPid()) { "Invalid PRoot supervisor startup." }
                    return@supervisorScope pid
                }
                check(child.isAlive) { "The PRoot supervisor failed to start." }
                delay(20)
            }
            throw IOException("The PRoot supervisor did not report its identity.")
        } finally {
            if (!receive.isCompleted) withContext(NonCancellable) { terminate(child); receive.cancelAndJoin() }
        }
    }

    private suspend fun connectSupervisor(endpoint: String, child: Process, pid: Int): LocalSocket {
        repeat(250) {
            check(child.isAlive) { "The PRoot supervisor failed to start." }
            val socket = LocalSocket()
            try {
                socket.connect(LocalSocketAddress(endpoint, LocalSocketAddress.Namespace.ABSTRACT))
                val peer = socket.peerCredentials
                check(peer.uid == android.os.Process.myUid() && peer.pid == pid) {
                    "Invalid PRoot supervisor identity."
                }
                socket.soTimeout = 10_000
                return socket
            } catch (_: IOException) { socket.close() }
            catch (error: Throwable) { socket.close(); throw error }
            delay(20)
        }
        throw IOException("The PRoot supervisor did not become available.")
    }

    private fun supervisor(control: LocalSocket, command: Char) {
        control.outputStream.write(command.code)
        control.outputStream.flush()
        check(control.inputStream.read() == command.code) { "The PRoot supervisor did not acknowledge workspace control." }
    }

    private suspend fun worker(request: JSONObject, mailbox: File, child: Process,
        stream: BufferedInputStream): JSONObject = supervisorScope {
        val input = async(Dispatchers.IO) {
            child.outputStream.write((request.toString() + "\n").toByteArray(Charsets.UTF_8))
            if (request.optString("op") == "filesystem" && request.optString("method") == "write") {
                val size = request.getLong("size")
                require(size in 0..MAX_ASSET)
                RandomAccessFile(mailbox, "r").use { disk ->
                    disk.seek(HEADER.toLong())
                    var left = size
                    val buffer = ByteArray(65536)
                    while (left > 0) {
                        val length = minOf(left, buffer.size.toLong()).toInt()
                        disk.readFully(buffer, 0, length)
                        child.outputStream.write(buffer, 0, length)
                        left -= length
                    }
                }
            }
            child.outputStream.flush()
        }
        val output = async(Dispatchers.IO) {
            val result = JSONObject(readLine(stream, HEADER))
            val size = if (request.optString("op") == "shell" || request.optString("method") == "read") result.optLong("size") else 0L
            require(size in 0..MAX_ASSET)
            RandomAccessFile(mailbox, "rw").use { disk ->
                disk.seek(HEADER.toLong())
                var left = size
                val buffer = ByteArray(65536)
                while (left > 0) {
                    val length = stream.read(buffer, 0, minOf(left, buffer.size.toLong()).toInt())
                    check(length > 0) { "Incomplete PRoot worker response." }
                    disk.write(buffer, 0, length)
                    left -= length
                }
            }
            result
        }
        var completed = false
        try {
            var cancelled = false
            while (!input.isCompleted || !output.isCompleted) {
                if (!child.isAlive) {
                    check(request.optString("op") == "shutdown") { "The PRoot worker stopped before responding." }
                    // The supervisor can exit normally just before the async
                    // reader drains its final shutdown response from the pipe.
                    break
                }
                if (input.isCompleted) input.await()
                if (output.isCompleted) output.await()
                if (!cancelled && input.isCompleted && request.optString("op") == "shell" && interrupted(mailbox, request.getString("id"))) {
                    child.outputStream.write(("cancel " + request.getString("id") + "\n").toByteArray(Charsets.US_ASCII))
                    child.outputStream.flush()
                    cancelled = true
                }
                delay(20)
            }
            input.await()
            val response = output.await()
            completed = true
            response
        } finally {
            if (!completed) withContext(NonCancellable) {
                terminate(child)
                input.cancelAndJoin()
                output.cancelAndJoin()
            }
        }
    }

    private fun terminate(child: Process) {
        if (!child.isAlive) return
        child.destroy()
        if (!child.waitFor(5, TimeUnit.SECONDS)) {
            child.destroyForcibly()
            child.waitFor()
        }
    }

    private fun interrupted(mailbox: File, id: String): Boolean = RandomAccessFile(mailbox, "r").use { disk ->
        disk.seek(HEADER + MAX_ASSET)
        val bytes = ByteArray(12)
        disk.readFully(bytes)
        bytes.toString(Charsets.US_ASCII) == id
    }

    private fun request(mailbox: File): JSONObject? = RandomAccessFile(mailbox, "r").use { disk ->
        val bytes = ByteArray(HEADER)
        disk.readFully(bytes)
        val length = bytes.indexOf(0).takeIf { it >= 0 } ?: HEADER
        if (length == 0) return@use null
        try { JSONObject(String(bytes, 0, length, Charsets.UTF_8)).takeIf { it.has("op") } }
        catch (_: org.json.JSONException) { null }
    }

    private fun publish(mailbox: File, result: JSONObject) {
        val bytes = result.toString().toByteArray(Charsets.UTF_8)
        check(bytes.size < HEADER)
        RandomAccessFile(mailbox, "rw").use { disk -> disk.write(bytes.copyOf(HEADER)) }
    }

    private companion object {
        const val HEADER = 64 * 1024
        const val MAX_ASSET = 128L * 1024 * 1024
    }
}
