package com.minirp.app

import android.content.Context
import android.os.Bundle
import android.os.SystemClock
import android.system.Os
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.ContainerHost
import com.minirp.app.core.LayerFsHost
import java.io.File
import java.io.FileOutputStream
import java.io.RandomAccessFile
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.TimeUnit
import java.util.zip.ZipFile
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import org.junit.runner.RunWith

/**
 * These explicitly invoked QA phases run in different Android app processes.
 * The external device harness stops only this synthetic QA application after
 * a crash marker, leaving the real persistent workspace and published state.
 */
@RunWith(AndroidJUnit4::class)
class LayerFsProcessRecoveryTest {
    private fun report(text: String) {
        InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply {
            putString("stream", "$text\n")
        })
    }

    private fun durable(file: File, value: JSONObject) {
        FileOutputStream(file).use { output ->
            output.write(value.toString().toByteArray())
            output.fd.sync()
        }
    }

    private class RunningWorkspace(
        private val host: ContainerHost,
        private val root: File,
        private val preset: String,
        private val room: String,
        var reference: JSONObject,
    ) {
        val parent = root.resolve("workspace-layerfs/working/$preset/$room")
        val tree = parent.resolve("guest-workspace")
        private val run = UUID.randomUUID().toString().replace("-", "").take(12)
        private val mailbox = root.resolve("container-runs/$run/mailbox.raw")
        private lateinit var running: Deferred<JSONObject>
        private var counter = 0
        private var frozen = false
        private val header = 64 * 1024
        var bootMillis = 0L
            private set

        private fun event(kind: String) = JSONObject(reference.toString()).put("kind", kind)
            .put("run", run).put("preset", preset).put("workspace", room)

        private fun send(request: JSONObject): String {
            val id = "%012x".format(++counter)
            val bytes = request.put("id", id).toString().toByteArray()
            check(bytes.size < header)
            RandomAccessFile(mailbox, "rw").use { file ->
                file.seek(0)
                file.write(bytes.copyOf(header))
                file.fd.sync()
            }
            return id
        }

        private suspend fun await(match: (JSONObject) -> Boolean): JSONObject = withTimeout(60_000) {
            while (true) {
                val reply = RandomAccessFile(mailbox, "r").use { file ->
                    val bytes = ByteArray(header)
                    file.readFully(bytes)
                    val size = bytes.indexOf(0).let { if (it < 0) bytes.size else it }
                    runCatching { JSONObject(String(bytes, 0, size, Charsets.UTF_8)) }.getOrNull()
                }
                if (reply != null && match(reply)) return@withTimeout reply
                check(running.isActive) { "The managed workspace exited before replying." }
                delay(20)
            }
            @Suppress("UNREACHABLE_CODE")
            JSONObject()
        }

        suspend fun start(scope: CoroutineScope, image: String): JSONObject {
            check(mailbox.parentFile!!.mkdirs())
            RandomAccessFile(mailbox, "rw").use { it.setLength(header + 128L * 1024 * 1024 + 4096) }
            val started = SystemClock.elapsedRealtime()
            running = scope.async(Dispatchers.IO) {
                host.handle(event("container_run").put("image", image).put("backend", "proot"))
            }
            val ready = await { it.has("ready") }
            assertTrue(ready.toString(), ready.getBoolean("ready"))
            assertEquals("proot", ready.getString("backend"))
            assertEquals("layerfs", ready.getString("workspace_storage"))
            val opened = host.handle(event("container_opened"))
            assertTrue(LayerFsHost.same(reference, opened.getJSONObject("requested")))
            reference = LayerFsHost.reference(opened.getJSONObject("reference"))
            host.handle(event("container_published"))
            bootMillis = SystemClock.elapsedRealtime() - started
            return opened
        }

        suspend fun shell(command: String, expected: String) {
            check(!frozen)
            val id = send(JSONObject().put("op", "shell").put("command", command)
                .put("seconds", 20).put("memory_mib", 256).put("size", 0).put("asset_output", false))
            val reply = await { it.optString("id") == id && !it.has("op") }
            assertEquals(reply.toString(), 0, reply.getInt("exit_code"))
            assertEquals(expected, reply.getString("output"))
            assertTrue(reply.getBoolean("frozen"))
            frozen = true
        }

        suspend fun capture(publish: Boolean = true): JSONObject {
            check(frozen)
            val result = host.handle(event("container_checkpoint"))
            reference = LayerFsHost.reference(result)
            if (publish) host.handle(event("container_published"))
            return result
        }

        suspend fun resume() {
            check(frozen)
            val id = send(JSONObject().put("op", "resume"))
            assertFalse(await { it.optString("id") == id && !it.has("op") }.getBoolean("frozen"))
            frozen = false
        }

        suspend fun stop() {
            if (!frozen) {
                val id = send(JSONObject().put("op", "checkpoint"))
                assertTrue(await { it.optString("id") == id && !it.has("op") }.getBoolean("frozen"))
                frozen = true
                capture()
            }
            host.handle(event("container_stop"))
            withTimeout(20_000) { running.await() }
        }

        suspend fun cleanup() {
            if (::running.isInitialized && running.isActive) running.cancelAndJoin()
        }
    }

    private fun lockProbe(context: Context, parent: File, tree: File, store: File, held: Boolean) {
        val executable = File(context.applicationInfo.nativeLibraryDir, "libminirp_layerfs_lock_probe.so")
        assertTrue("Missing test-only cross-process lock probe", executable.canExecute())
        val child = ProcessBuilder(executable.path, parent.resolve("lease").path, tree.path, store.path,
            if (held) "held" else "free").redirectErrorStream(true).start()
        try {
            assertTrue("Lease probe timeout", child.waitFor(10, TimeUnit.SECONDS))
            val output = child.inputStream.bufferedReader().use { it.readText() }.trim()
            assertEquals(0, child.exitValue())
            assertEquals(if (held) "F2FS_CROSS_PROCESS_LEASE_HELD_PASS" else "F2FS_CROSS_PROCESS_LEASE_RELEASED_PASS", output)
            report(output)
        } finally {
            if (child.isAlive) child.destroyForcibly()
        }
    }

    private fun unchanged(state: JSONObject, tree: File) {
        val info = Os.stat(tree.resolve("large").path)
        assertEquals(state.getLong("large_inode"), info.st_ino)
        assertEquals(state.getLong("large_mtime"), info.st_mtime)
        assertEquals(5L * 1024 * 1024, info.st_size)
    }

    private fun fileHash(file: File): String {
        val digest = MessageDigest.getInstance("SHA-256")
        file.inputStream().use { input ->
            val buffer = ByteArray(1024 * 1024)
            while (true) {
                val count = input.read(buffer)
                if (count < 0) break
                digest.update(buffer, 0, count)
            }
        }
        return digest.digest().joinToString("") { "%02x".format(it.toInt() and 0xff) }
    }

    private suspend fun migrateLegacy(app: Context, root: File, fixture: File, scope: CoroutineScope) {
        val host = ContainerHost(app, root)
        val runtime = host.handle(JSONObject().put("kind", "container_runtime"))
        val preset = UUID.randomUUID().toString()
        val room = UUID.randomUUID().toString()
        val project = UUID.randomUUID().toString()
        val branch = UUID.randomUUID().toString()
        val migrationRun = UUID.randomUUID().toString().replace("-", "").take(12)
        val migrationDir = root.resolve("container-runs/$migrationRun").apply { check(mkdirs()) }
        Os.chmod(migrationDir.path, 0b111_000_000)
        val raw = migrationDir.resolve("legacy.raw")
        val originalHash = "d1308aeaa62acf9a556e9ad915db169b49f44478a2125e8e4f075612b62796c9"
        ZipFile(fixture).use { zip ->
            val description = JSONObject(zip.getInputStream(zip.getEntry("manifest.json")).bufferedReader().use { it.readText() })
            assertEquals(originalHash, description.getString("sha256"))
            val length = description.getLong("size")
            assertEquals(512L * 1024 * 1024, length)
            val chunks = description.getJSONArray("chunks")
            RandomAccessFile(raw, "rw").use { disk ->
                disk.setLength(length)
                var lastEnd = 0L
                for (index in 0 until chunks.length()) {
                    val chunk = chunks.getJSONObject(index)
                    val offset = chunk.getLong("offset")
                    val bytes = zip.getInputStream(zip.getEntry(chunk.getString("name"))).use { it.readBytes() }
                    require(bytes.isNotEmpty() && bytes.size <= 1024 * 1024 && offset >= lastEnd)
                    lastEnd = offset + bytes.size
                    require(lastEnd <= length)
                    disk.seek(offset)
                    disk.write(bytes)
                }
                disk.fd.sync()
            }
        }
        Os.chmod(raw.path, 0b100_000_000)
        assertEquals(originalHash, fileHash(raw))
        host.handle(JSONObject().put("kind", "layerfs_store").put("preset", preset).put("operation", "ensure"))
        val initial = LayerFsHost.reference(host.handle(JSONObject().put("kind", "layerfs_store")
            .put("preset", preset).put("operation", "project-init").put("project", project).put("branch", branch)))
        val migrated = host.handle(JSONObject(initial.toString()).put("kind", "layerfs_store").put("preset", preset)
            .put("operation", "snapshot-commit").put("expected", initial.getString("revision")).put("legacy_run", migrationRun))
        assertEquals(originalHash, fileHash(raw))
        report("LEGACY_READONLY_IMPORT ms=${migrated.getLong("legacy_migration_ms")} raw_logical_bytes=${migrated.getLong("legacy_source_bytes")} pax_archive_bytes=${migrated.getLong("legacy_archive_bytes")}")
        val session = RunningWorkspace(host, root, preset, room, LayerFsHost.reference(migrated))
        try {
            val opened = session.start(scope, runtime.getString("image"))
            assertEquals(1, opened.getInt("materializations"))
            report("LEGACY_FIRST_MATERIALIZATION boot_ms=${session.bootMillis} bytes_materialized=${opened.getLong("bytes_materialized")}")
            session.shell("test \"\$(uname -m)\" = aarch64 && test \"\$(id -u)\" = 1000 && cat retained.txt", "fixture")
            session.capture()
            session.stop()
            assertEquals(originalHash, fileHash(raw))
            report("F2FS_LEGACY_FIRST_IMPORT_READONLY_PASS")
        } finally {
            session.cleanup()
        }
    }

    @Test
    fun persistentTreeAcrossRealProcessRestartsAndCrashes(): Unit = runBlocking {
        val args = InstrumentationRegistry.getArguments()
        val phase = args.getString("layerfsRecoveryPhase")
        assumeTrue("Enable the isolated process recovery probe explicitly.", !phase.isNullOrBlank())
        val id = checkNotNull(args.getString("layerfsRecoveryId"))
        require(id.matches(Regex("layerfs-process-[a-f0-9]{16}")))
        val app = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", app.packageName)
        val root = app.filesDir.canonicalFile.resolve(id)
        if (phase == "seed" || phase == "legacy") check(root.mkdir()) else check(root.isDirectory)
        check(root.canonicalFile == root.absoluteFile)
        if (phase == "legacy") {
            val fixture = File(checkNotNull(args.getString("layerfsLegacySparseFixture")))
            migrateLegacy(app, root, fixture, this)
            return@runBlocking
        }
        val stateFile = root.resolve("recovery-fixture.json")
        val state = if (phase == "seed") JSONObject().put("preset", UUID.randomUUID().toString())
            .put("room", UUID.randomUUID().toString()) else JSONObject(stateFile.readText())
        val preset = state.getString("preset")
        val room = state.getString("room")
        val host = ContainerHost(app, root)
        val runtime = host.handle(JSONObject().put("kind", "container_runtime"))
        assertEquals("proot", runtime.getString("backend"))
        assertEquals("layerfs", runtime.getString("workspace_storage"))
        val reference = if (phase == "seed") {
            host.handle(JSONObject().put("kind", "layerfs_store").put("preset", preset).put("operation", "ensure"))
            LayerFsHost.reference(host.handle(JSONObject().put("kind", "layerfs_store")
                .put("preset", preset).put("operation", "project-init")
                .put("project", UUID.randomUUID().toString()).put("branch", UUID.randomUUID().toString())))
        } else state.getJSONObject("reference")
        val session = RunningWorkspace(host, root, preset, room, reference)
        val store = root.resolve("layerfs/$preset")
        try {
            val opened = session.start(this, runtime.getString("image"))
            report("LAYERFS_PHASE $phase boot_ms=${session.bootMillis} materializations=${opened.getInt("materializations")} bytes_materialized=${opened.getLong("bytes_materialized")}")
            lockProbe(app, session.parent, session.tree, store, held = true)
            if (phase != "seed") {
                assertEquals(0, opened.getInt("materializations"))
                assertEquals(0L, opened.getLong("bytes_materialized"))
                unchanged(state, session.tree)
            }
            when (phase) {
                "seed" -> {
                    // Keep an actual SQLite connection with a committed WAL
                    // resident until the host's frozen clean stop kills it.
                    session.shell("""
                        set -e
                        python3 -B -c 'import mmap; open("large","wb").write(b"x"*(5*1024*1024)); open("small","wb").write(b"seed"); f=open("mapped","w+b"); f.truncate(4096); m=mmap.mmap(f.fileno(),4096); m[:4]=b"MMAP"; m.flush(); m.close(); f.close()'
                        python3 -B -c 'import sqlite3,time; db=sqlite3.connect("fixture.sqlite"); db.execute("PRAGMA journal_mode=WAL"); db.execute("PRAGMA wal_autocheckpoint=0"); db.execute("create table fixture(v text)"); db.execute("insert into fixture values (?)",("persisted",)); db.commit(); open("wal-ready","wb").write(b"1"); time.sleep(120)' &
                        while test ! -s wal-ready; do sleep .05; done
                        printf SEED_OK
                    """.trimIndent(), "SEED_OK")
                    val snapshot = session.capture()
                    val info = Os.stat(session.tree.resolve("large").path)
                    state.put("large_inode", info.st_ino).put("large_mtime", info.st_mtime)
                    assertTrue(session.tree.resolve("fixture.sqlite-wal").length() > 0)
                    report("SEED_CAPTURE bytes_read=${snapshot.getLong("snapshot_bytes_read")} bytes_written=${snapshot.getLong("snapshot_bytes_written")}")
                    session.stop()
                    state.put("reference", session.reference)
                    durable(stateFile, state)
                }
                "clean" -> {
                    assertTrue(LayerFsHost.same(reference, session.reference))
                    assertFalse(opened.has("recovery_bytes_read"))
                    assertTrue(session.tree.resolve("fixture.sqlite-wal").length() > 0)
                    session.shell("python3 -B -c 'import sqlite3,mmap; db=sqlite3.connect(\"file:fixture.sqlite?mode=ro\",uri=True); assert db.execute(\"select v from fixture\").fetchone()[0]==\"persisted\"; db.close(); f=open(\"mapped\",\"rb\"); m=mmap.mmap(f.fileno(),0,access=mmap.ACCESS_READ); assert m[:4]==b\"MMAP\"; print(\"WAL_MMAP_OK\",end=\"\")'", "WAL_MMAP_OK")
                    session.capture()
                    session.stop()
                    state.put("reference", session.reference)
                    durable(stateFile, state)
                    report("REAL_APP_PROCESS_CLEAN_REOPEN_ZERO_COPY_PASS")
                }
                "dirty-crash" -> {
                    session.shell("printf dirty >small; printf DIRTY_READY", "DIRTY_READY")
                    // No checkpoint capture or publication takes place.
                    report("LAYERFS_CRASH_DIRTY_READY")
                    awaitCancellation()
                }
                "recover-dirty" -> {
                    assertFalse(LayerFsHost.same(reference, session.reference))
                    assertEquals(1L, opened.getLong("recovery_files_read"))
                    assertEquals(5L, opened.getLong("recovery_bytes_read"))
                    assertTrue(opened.getLong("recovery_bytes_written") >= 0)
                    report("DIRTY_RECOVERY files_read=${opened.getLong("recovery_files_read")} bytes_read=${opened.getLong("recovery_bytes_read")} bytes_written=${opened.getLong("recovery_bytes_written")}")
                    session.shell("cat small", "dirty")
                    session.capture()
                    session.stop()
                    state.put("reference", session.reference)
                    durable(stateFile, state)
                    report("REAL_APP_PROCESS_DIRTY_TREE_RECOVERY_PASS")
                }
                "commit-crash" -> {
                    session.shell("printf unacked >small; printf UNACKED_READY", "UNACKED_READY")
                    val snapshot = session.capture(publish = false)
                    assertEquals(1L, snapshot.getLong("snapshot_files_read"))
                    assertEquals(7L, snapshot.getLong("snapshot_bytes_read"))
                    report("UNACKED_CAPTURE bytes_read=${snapshot.getLong("snapshot_bytes_read")} bytes_written=${snapshot.getLong("snapshot_bytes_written")}")
                    // The Core-facing published reference is deliberately old.
                    state.put("unacknowledged", session.reference)
                    durable(stateFile, state)
                    report("LAYERFS_CRASH_COMMIT_READY")
                    awaitCancellation()
                }
                "recover-commit" -> {
                    assertTrue(LayerFsHost.same(state.getJSONObject("unacknowledged"), session.reference))
                    assertEquals(0L, opened.getLong("recovery_bytes_read"))
                    assertEquals(0L, opened.getLong("recovery_files_read"))
                    report("UNACKED_RECOVERY bytes_read=${opened.getLong("recovery_bytes_read")} bytes_written=${opened.getLong("recovery_bytes_written")}")
                    session.shell("cat small", "unacked")
                    session.capture()
                    session.stop()
                    state.put("reference", session.reference)
                    durable(stateFile, state)
                    report("REAL_APP_PROCESS_UNACKNOWLEDGED_COMMIT_RECOVERY_PASS")
                }
                else -> error("Unknown explicit test phase")
            }
            lockProbe(app, session.parent, session.tree, store, held = false)
            unchanged(state, session.tree)
        } finally {
            session.cleanup()
        }
    }
}
