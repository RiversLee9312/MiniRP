package com.minirp.app.core

import android.content.Context
import android.system.Os
import android.util.AtomicFile
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.util.UUID
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.supervisorScope
import kotlinx.coroutines.withContext
import org.json.JSONObject
import org.json.JSONArray

internal class LayerFsHost(context: Context, private val workspace: File) {
    private val native = File(context.applicationInfo.nativeLibraryDir)

    fun requireAvailable() {
        check(native.resolve("libminirp_layerfs.so").canExecute()) { "Install the MiniRP build with the LayerFS runtime." }
    }

    suspend fun handle(event: JSONObject): JSONObject {
        val preset = uuid(event.getString("preset"))
        val op = event.getString("operation")
        check(op in setOf("ensure", "project-init", "branch-fork", "inspect", "snapshot-commit", "backup", "verify-backup", "restore"))
        val request = JSONObject().put("op", op)
        for (key in listOf("project", "branch", "revision", "tree", "expected"))
            if (event.has(key)) request.put(key, event.getString(key))
        if (op in setOf("backup", "verify-backup", "restore")) {
            val owner = uuid(event.getString("source_preset"))
            check(op == "restore" || owner == preset)
            val parent = workspace.canonicalFile.resolve("trash").resolve("archive-" + runId(event.getString("archive")))
                .resolve("layerfs").resolve(owner)
            privateDirectory(parent)
            val archive = parent.resolve("store.tar")
            unlinked(archive)
            check(if (op == "backup") !archive.exists() else archive.isFile)
            request.put(if (op == "backup") "output" else "input", archive.path)
            val roots = event.getJSONArray("roots")
            check(roots.length() > 0)
            val verified = JSONArray()
            for (index in 0 until roots.length()) verified.put(reference(roots.getJSONObject(index)))
            request.put("roots", verified)
        }
        val migration = event.optString("legacy_run")
        if (migration.isNotEmpty()) {
            check(op == "snapshot-commit")
            val directory = workspace.canonicalFile.resolve("container-runs").resolve(runId(migration))
            unlinked(directory)
            val source = directory.resolve("legacy.raw")
            val target = directory.resolve("legacy.tar")
            unlinked(source)
            check(source.isFile && !target.exists())
            val started = System.nanoTime()
            val sourceBytes = source.length()
            val child = process(native.resolve("libminirp_layerfs_legacy.so"), directory,
                listOf(source.name, target.name))
            run(child, null)
            check(target.isFile) { "The legacy disk could not be safely migrated. The original checkpoint was retained." }
            request.put("input", target.path)
            return invoke(preset, request)
                .put("legacy_migration_ms", TimeUnit.NANOSECONDS.toMillis(System.nanoTime() - started))
                .put("legacy_source_bytes", sourceBytes)
                .put("legacy_archive_bytes", target.length())
        }
        return invoke(preset, request)
    }

    suspend fun invoke(preset: String, request: JSONObject): JSONObject {
        val path = workspace.canonicalFile.resolve("layerfs").resolve(uuid(preset))
        privateDirectory(path)
        request.remove("tree")
        request.put("store", path.path)
        val response = JSONObject(run(process(native.resolve("libminirp_layerfs.so"), path, emptyList()), request.toString()))
        if (!response.optBoolean("ok"))
            throw IOException("LayerFS operation failed (" + response.optJSONObject("error")?.optString("code", "Unknown") + ").")
        for (name in listOf("project", "branch")) if (request.has(name)) {
            val scope = request.getString(name)
            check(!response.has(name) || response.getString(name) == scope) { "LayerFS returned a different workspace scope." }
            response.put(name, scope)
        }
        return response
    }

    private fun process(executable: File, cwd: File, args: List<String>) =
        ProcessBuilder(listOf(executable.path) + args).directory(cwd).apply {
            environment().clear()
            environment()["PATH"] = "/system/bin"
            environment()["LD_LIBRARY_PATH"] = native.path
        }.start()

    private suspend fun run(child: Process, request: String?): String = withContext(Dispatchers.IO) {
        supervisorScope {
            val stdout = async { child.inputStream.bufferedReader().use { it.readText() } }
            val stderr = async { child.errorStream.use { input -> val buffer = ByteArray(8192); while (input.read(buffer) >= 0) { } } }
            try {
                child.outputStream.bufferedWriter().use { writer -> if (request != null) { writer.write(request); writer.newLine() } }
                while (child.isAlive) delay(20)
                val output = stdout.await()
                stderr.await()
                check(child.exitValue() == 0) { "The LayerFS operation failed. The working directory and original checkpoint were retained." }
                output
            } finally {
                withContext(NonCancellable) {
                    if (child.isAlive) {
                        child.destroy()
                        if (!child.waitFor(5, TimeUnit.SECONDS)) { child.destroyForcibly(); child.waitFor() }
                    }
                }
            }
        }
    }

    companion object {
        fun uuid(value: String): String = value.also {
            require(UUID.fromString(it).toString() == it && it != "00000000-0000-0000-0000-000000000000")
        }

        fun runId(value: String): String = value.also { require(it.matches(Regex("[0-9a-f]{12}"))) }

        fun unlinked(path: File) {
            check(path.absoluteFile == path.canonicalFile) { "Linked workspace path." }
        }

        fun privateDirectory(path: File) {
            unlinked(path)
            check(path.isDirectory || path.mkdirs()) { "Could not create the private workspace directory." }
            Os.chmod(path.path, 0b111_000_000)
        }

        fun reference(value: JSONObject): JSONObject {
            val revision = value.getString("revision")
            val tree = value.getString("tree")
            require(revision.matches(Regex("(12|32)[0-9a-f]{64}")) && tree.matches(Regex("[0-9a-f]{64}")))
            return JSONObject().put("project", uuid(value.getString("project"))).put("branch", uuid(value.getString("branch")))
                .put("revision", revision).put("tree", tree)
        }

        fun same(left: JSONObject?, right: JSONObject?): Boolean =
            left != null && right != null && reference(left).toString() == reference(right).toString()
    }
}

/** A persistent real directory has an independent, host-only write lease and
 * a durable revision marker. Guest processes cannot access these files. */
internal class PersistentWorkspace(base: File, private val store: LayerFsHost, request: JSONObject) : AutoCloseable {
    private val preset = LayerFsHost.uuid(request.getString("preset"))
    private val room = LayerFsHost.uuid(request.getString("workspace"))
    val directory = base.canonicalFile.resolve("workspace-layerfs").resolve("working").resolve(preset).resolve(room)
    val tree = directory.resolve("guest-workspace")
    private val stateFile = directory.resolve("state.json")
    private val leaseFile = directory.resolve("lease")
    private val lease: RandomAccessFile
    private val lock: java.nio.channels.FileLock
    private var state: JSONObject

    init {
        LayerFsHost.privateDirectory(directory)
        for (path in listOf(tree, stateFile, leaseFile)) LayerFsHost.unlinked(path)
        lease = RandomAccessFile(leaseFile, "rw")
        try {
            lock = lease.channel.tryLock() ?: throw IOException("The workspace is already open.")
            state = if (stateFile.isFile) JSONObject(AtomicFile(stateFile).readFully().toString(Charsets.UTF_8)) else JSONObject()
        } catch (error: Throwable) { lease.close(); throw error }
    }

    val reference: JSONObject get() = LayerFsHost.reference(state.getJSONObject("reference"))
    private var materializations = 0
    private var bytesMaterialized = 0L
    private var recovery: JSONObject? = null
    val opened: JSONObject get() = JSONObject().put("reference", reference).put("requested", state.optJSONObject("requested"))
        .put("materializations", materializations).put("bytes_materialized", bytesMaterialized).also { result ->
            recovery?.let { counters(result, it, "recovery") }
        }

    private fun counters(destination: JSONObject, source: JSONObject, prefix: String) {
        for (name in listOf("files_read", "bytes_read", "bytes_written")) {
            if (source.has(name)) destination.put("${prefix}_$name", source.getLong(name))
        }
    }

    private fun write(phase: String, reference: JSONObject, published: JSONObject?, transition: JSONObject? = null, requested: JSONObject? = null) {
        val next = JSONObject().put("version", 1).put("phase", phase).put("reference", reference)
            .put("published", published ?: JSONObject.NULL).put("transition", transition ?: JSONObject.NULL)
            .put("requested", requested ?: JSONObject.NULL)
        val file = AtomicFile(stateFile)
        val output = file.startWrite()
        try {
            output.write(next.toString().toByteArray())
            file.finishWrite(output)
        } catch (error: Throwable) { file.failWrite(output); throw error }
        val fd = Os.open(directory.path, android.system.OsConstants.O_RDONLY or
            android.system.OsConstants.O_CLOEXEC or android.system.OsConstants.O_NOFOLLOW, 0)
        try {
            if (!android.system.OsConstants.S_ISDIR(Os.fstat(fd).st_mode))
                throw IOException("The workspace state parent is not a directory.")
            Os.fsync(fd)
        } finally { Os.close(fd) }
        state = next
    }

    private suspend fun invoke(op: String, reference: JSONObject, withTree: Boolean = false): JSONObject {
        val request = JSONObject(reference.toString()).put("op", op)
        if (withTree) request.put("input_tree", tree.path).put("index", room).put("tree_format", "proot-link2symlink")
        return store.invoke(preset, request)
    }

    private suspend fun head(reference: JSONObject): JSONObject =
        LayerFsHost.reference(invoke("inspect", JSONObject().put("project", reference.getString("project"))
            .put("branch", reference.getString("branch"))))

    suspend fun prepare(request: JSONObject) {
        var target = LayerFsHost.reference(request)
        val requested = JSONObject(target.toString())
        if (state.length() == 0) {
            check(!tree.exists()) { "An unregistered workspace directory was preserved." }
            LayerFsHost.privateDirectory(tree)
            write("applying", target, null)
        } else check(state.getInt("version") == 1 && tree.isDirectory) { "The persisted workspace directory is missing or invalid." }
        val applied = reference
        val published = state.optJSONObject("published")
        when (state.getString("phase")) {
            "active" -> {
                val latest = head(applied)
                check(listOf(applied, published, latest, state.optJSONObject("requested")).any { LayerFsHost.same(it, target) }) {
                    "An interrupted workspace has unpublished changes. Recover its previous conversation before switching revisions."
                }
                val committed = commit(latest)
                target = LayerFsHost.reference(committed)
                write("active", target, published, requested = requested)
                recovery = committed
                return
            }
            "applying" -> {
                check(LayerFsHost.same(target, applied)) { "Reopen the interrupted workspace revision to complete recovery." }
                materialize(target, state.optJSONObject("transition"))
            }
            "clean" -> {
                if (!LayerFsHost.same(target, applied)) {
                    write("applying", target, published, applied)
                    materialize(target, applied)
                }
            }
            else -> error("Invalid persisted workspace state.")
        }
        if (!LayerFsHost.same(head(target), target)) {
            val fork = JSONObject(target.toString()).put("branch", UUID.randomUUID().toString())
            target = LayerFsHost.reference(invoke("branch-fork", fork))
        }
        write("active", target, published, requested = requested)
    }

    private suspend fun materialize(target: JSONObject, from: JSONObject?) {
        if (from?.optString("tree") == target.getString("tree")) return
        val args = JSONObject(target.toString())
        if (from != null) args.put("from", from.getString("revision"))
        val result = invoke("materialize", args, true)
        materializations++
        bytesMaterialized += result.optLong("bytes_written")
    }

    private suspend fun commit(previous: JSONObject): JSONObject =
        invoke("snapshot-commit", JSONObject(previous.toString())
            .put("expected", previous.getString("revision")), true)

    suspend fun capture(request: JSONObject): JSONObject {
        check(LayerFsHost.same(reference, request)) { "The workspace revision changed." }
        val committed = commit(head(reference))
        val next = LayerFsHost.reference(committed)
        write("active", next, state.optJSONObject("published"))
        return LayerFsHost.reference(next).also { counters(it, committed, "snapshot") }
    }

    fun published(request: JSONObject) {
        check(LayerFsHost.same(reference, request)) { "The workspace revision changed." }
        write("active", reference, reference)
    }

    fun closed(request: JSONObject) {
        check(LayerFsHost.same(reference, request) && LayerFsHost.same(reference, state.optJSONObject("published"))) {
            "The final workspace revision was not published."
        }
        write("clean", reference, reference)
    }

    override fun close() { lock.release(); lease.close() }
}
