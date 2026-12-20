package com.minirp.app

import android.content.Context
import android.os.SystemClock
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.ContainerHost
import com.minirp.app.core.LayerFsHost
import java.io.File
import java.io.RandomAccessFile
import java.util.UUID
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

/** Target-only production PRoot workspace, persistence and cancellation benchmark. */
@RunWith(AndroidJUnit4::class)
class ContainerBackendTimingProbe {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun prootGuestShellSqliteAndReopenTiming(): Unit = runBlocking {
        assumeTrue("Enable the explicit container timing probe.",
            InstrumentationRegistry.getArguments().getString("containerBackendTiming") == "true")
        val context = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", context.packageName)
        measure(context)
    }

    private suspend fun measure(context: Context): Unit = kotlinx.coroutines.coroutineScope {
        val root = temporary.newFolder()
        val host = ContainerHost(context, root)
        val runtime = host.handle(JSONObject().put("kind", "container_runtime"))
        assertEquals("proot", runtime.getString("backend"))
        assertEquals("layerfs", runtime.getString("workspace_storage"))
        val image = runtime.getString("image")
        val preset = UUID.randomUUID().toString()
        val room = UUID.randomUUID().toString()
        val project = UUID.randomUUID().toString()
        val branch = UUID.randomUUID().toString()
        host.handle(JSONObject().put("kind", "layerfs_store").put("preset", preset).put("operation", "ensure"))
        var reference = LayerFsHost.reference(host.handle(JSONObject().put("kind", "layerfs_store")
            .put("preset", preset).put("operation", "project-init").put("project", project).put("branch", branch)))
        var run = "0123456789ab"
        var directory = File(root, "container-runs/$run").apply { mkdirs() }
        val header = 64 * 1024
        var mailbox = File(directory, "mailbox.raw")
        val tree = root.resolve("workspace-layerfs/working/$preset/$room/guest-workspace")
        fun control(kind: String) = JSONObject(reference.toString()).put("kind", kind).put("run", run)
            .put("preset", preset).put("workspace", room)
        fun startRuntime() = async(Dispatchers.IO) {
            host.handle(control("container_run").put("image", image).put("backend", "proot"))
        }
        fun createMailbox() {
            RandomAccessFile(mailbox, "rw").use { it.setLength(header + 128L * 1024 * 1024 + 4096) }
        }
        createMailbox()
        val timings = linkedMapOf<String, Long>()
        val start = SystemClock.elapsedRealtime()
        var running = startRuntime()
        try {
            fun send(request: JSONObject, payload: ByteArray? = null) {
                val data = request.toString().toByteArray(Charsets.UTF_8)
                RandomAccessFile(mailbox, "rw").use { file ->
                    if (payload != null) {
                        file.seek(header.toLong())
                        file.write(payload)
                    }
                    file.seek(0)
                    file.write(data.copyOf(header))
                    file.fd.sync()
                }
            }
            suspend fun awaitReply(match: (JSONObject) -> Boolean): JSONObject = withTimeout(60_000) {
                while (true) {
                    val reply = RandomAccessFile(mailbox, "r").use { file ->
                        val data = ByteArray(header)
                        file.readFully(data)
                        val length = data.indexOf(0).let { if (it == -1) data.size else it }
                        runCatching { JSONObject(String(data, 0, length, Charsets.UTF_8)) }.getOrNull()
                    }
                    if (reply != null && match(reply)) return@withTimeout reply
                    check(running.isActive) { "Container stopped before replying." }
                    delay(25)
                }
                @Suppress("UNREACHABLE_CODE") JSONObject()
            }
            val ready = awaitReply { it.has("ready") }
            timings["boot"] = SystemClock.elapsedRealtime() - start
            assertTrue(ready.toString(),ready.getBoolean("ready"))
            assertEquals("aarch64", ready.getString("guest_arch"))
            assertTrue(ready.getBoolean("workspace_verified"))
            assertEquals("proot", ready.getString("backend"))
            assertEquals("layerfs", ready.getString("workspace_storage"))
            val opened = host.handle(control("container_opened"))
            reference = LayerFsHost.reference(opened.getJSONObject("reference"))
            host.handle(control("container_published"))
            var request = 1
            suspend fun capture() {
                reference = LayerFsHost.reference(host.handle(control("container_checkpoint")))
                host.handle(control("container_published"))
            }
            suspend fun resume(response: JSONObject) {
                if (!response.getBoolean("frozen")) return
                capture()
                val id = "%012x".format(request++)
                send(JSONObject().put("op", "resume").put("id", id))
                assertFalse(awaitReply { it.optString("id") == id && !it.has("op") }.getBoolean("frozen"))
            }
            suspend fun command(label: String, shell: String, expected: String) {
                val id = "%012x".format(request++)
                val clock = SystemClock.elapsedRealtime()
                send(JSONObject().put("op", "shell").put("id", id).put("command", shell).put("seconds", 15)
                    .put("memory_mib", 256).put("size", 0).put("asset_output", false))
                val answer = awaitReply { it.optString("id") == id && !it.has("op") }
                timings[label] = SystemClock.elapsedRealtime() - clock
                assertEquals(answer.toString(), 0, answer.getInt("exit_code"))
                assertEquals(expected,answer.getString("output"))
                assertTrue(answer.getBoolean("frozen"))
                resume(answer)
            }
            command("backend_witness", "test ! -s /proc/cmdline && printf BACKEND_OK", "BACKEND_OK")
            command("shell", "set -e; test \"\$(uname -m)\" = aarch64; test \"\$(id -u)\" = 1000; test \"\$(id -g)\" = 1000; printf fixture >/workspace/checkpoint; test \"\$(cat /workspace/checkpoint)\" = fixture; printf SHELL_OK", "SHELL_OK")
            command("python_sqlite", "python3 -B -c 'import asyncio,sqlite3,ssl,zipfile,pip,csv; db=sqlite3.connect(\"/workspace/test.sqlite\"); db.execute(\"create table fixture(value text)\"); db.execute(\"insert into fixture values (?)\",(\"persisted\",)); db.commit(); db.close(); print(\"SQLITE_OK\",end=\"\")'", "SQLITE_OK")
            command("reopen", "python3 -B -c 'import sqlite3; db=sqlite3.connect(\"/workspace/test.sqlite\"); assert db.execute(\"select value from fixture\").fetchone()[0]==\"persisted\"; print(\"REOPEN_OK\",end=\"\")'", "REOPEN_OK")
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("stream", "PROOT_HOST_COMPARE_MS ${timings.entries.joinToString(" ") { "${it.key}=${it.value}" }}\n")
            })

            suspend fun filesystem(method: String, path: String, extra: JSONObject = JSONObject(),
                                   body: ByteArray? = null): Pair<JSONObject, ByteArray> {
                val id = "%012x".format(request++)
                extra.put("op", "filesystem").put("id", id).put("method", method).put("path", path)
                send(extra, body)
                val response = awaitReply { it.optString("id") == id && !it.has("op") }
                val bytes = if (method == "read" && !response.has("error")) {
                    ByteArray(response.getInt("size")).also { payload ->
                        RandomAccessFile(mailbox, "r").use { disk ->
                            disk.seek(header.toLong())
                            disk.readFully(payload)
                        }
                    }
                } else ByteArray(0)
                resume(response)
                return response to bytes
            }
            val created = filesystem("file", "asset-fixture", JSONObject().put("create", true)).first
            assertTrue(created.toString(), created.getBoolean("changed"))
            val bytes = byteArrayOf(1, 0, 0x7f, -1, 2, 3)
            val written = filesystem("write", "asset-fixture", JSONObject().put("version", created.getString("version"))
                .put("size", bytes.size), bytes).first
            assertTrue(written.toString(), written.getBoolean("changed"))
            assertArrayEquals(bytes, filesystem("read", "asset-fixture").second)
            assertTrue(filesystem("read", "../outside-fixture").first.has("error"))
            command("create_symlink", "ln -s /workspace/checkpoint /workspace/link-fixture && printf LINK_OK", "LINK_OK")
            assertTrue(filesystem("read", "link-fixture").first.has("error"))
            command("hardlink_scope", "ln checkpoint alias-fixture && test \"\$(stat -c %i checkpoint)\" = \"\$(stat -c %i alias-fixture)\" && " +
                "! ln -s /workspace/.l2s.checkpoint0001 forged-fixture 2>/dev/null && " +
                "! ln checkpoint /tmp/foreign-link 2>/dev/null && rm alias-fixture && printf LINK_SCOPE_OK", "LINK_SCOPE_OK")
            val backgroundId = "%012x".format(request++)
            send(JSONObject().put("op", "shell").put("id", backgroundId)
                .put("command", "(sleep 1; printf resident >/workspace/background) & printf BG_OK")
                .put("seconds", 15).put("memory_mib", 256).put("size", 0).put("asset_output", false))
            val background = awaitReply { it.optString("id") == backgroundId && !it.has("op") }
            assertEquals(background.toString(), 0, background.getInt("exit_code"))
            assertEquals("BG_OK", background.getString("output"))
            assertTrue(background.getBoolean("frozen"))
            // The backend's frozen receipt must represent actual quiescence,
            // not merely that the shell returned while its child kept writing.
            delay(1500)
            assertFalse("A resident process wrote during the frozen checkpoint.",
                tree.resolve("background").exists())
            resume(background)
            command("background_read", "for n in \$(seq 1 30); do test -f /workspace/background && break; sleep .1; done; test \"\$(cat /workspace/background)\" = resident && printf BG_READ_OK", "BG_READ_OK")
            val cancelId = "%012x".format(request++)
            val body = "printf committed >/workspace/cancel-saved; sleep 7; printf late >/workspace/cancel-late"
            val script = "/bin/busybox setsid /bin/sh -c '$body' & wait"
            send(JSONObject().put("op", "shell").put("id", cancelId).put("command", script).put("seconds", 12)
                .put("memory_mib", 256).put("size", 0).put("asset_output", false))
            delay(2000)
            RandomAccessFile(mailbox, "rw").use { file ->
                file.seek(header + 128L * 1024 * 1024)
                file.write(cancelId.toByteArray(Charsets.US_ASCII))
                file.fd.sync()
            }
            val cancelled = awaitReply { it.optString("id") == cancelId && !it.has("op") }
            assertTrue(cancelled.toString(), cancelled.has("error"))
            resume(cancelled)
            delay(6000)
            command("cancel_cleanup", "test \"\$(cat /workspace/cancel-saved)\" = committed && test ! -e /workspace/cancel-late && printf CANCEL_OK", "CANCEL_OK")
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("stream", "PROOT_HOST_ASSET_BACKGROUND_CANCEL_PASS\n")
            })
            suspend fun stop() {
                val id = "%012x".format(request++)
                send(JSONObject().put("op", "checkpoint").put("id", id))
                assertTrue(awaitReply { it.optString("id") == id && !it.has("op") }.getBoolean("frozen"))
                capture()
                host.handle(control("container_stop"))
                withTimeout(20_000) { running.await() }
            }
            val unchanged = tree.resolve("checkpoint")
            val before = android.system.Os.stat(unchanged.path)
            stop()
            run = "0123456789ac"
            directory = File(root, "container-runs/$run").apply { mkdirs() }
            mailbox = File(directory, "mailbox.raw")
            createMailbox()
            val reopenStart = SystemClock.elapsedRealtime()
            running = startRuntime()
            assertTrue(awaitReply { it.has("ready") }.getBoolean("ready"))
            val reopened = host.handle(control("container_opened"))
            reference = LayerFsHost.reference(reopened.getJSONObject("reference"))
            host.handle(control("container_published"))
            assertEquals(0, reopened.getInt("materializations"))
            assertEquals(0L, reopened.getLong("bytes_materialized"))
            val after = android.system.Os.stat(unchanged.path)
            assertEquals(before.st_ino, after.st_ino)
            assertEquals(before.st_size, after.st_size)
            assertEquals(before.st_mtime, after.st_mtime)
            timings["clean_reopen"] = SystemClock.elapsedRealtime() - reopenStart
            command("persistent_sqlite", "python3 -B -c 'import sqlite3; db=sqlite3.connect(\"/workspace/test.sqlite\"); assert db.execute(\"select value from fixture\").fetchone()[0]==\"persisted\"; print(\"REOPEN_OK\",end=\"\")'", "REOPEN_OK")
            stop()
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("stream", "PROOT_LAYERFS_CLEAN_REOPEN_ZERO_COPY_PASS clean_reopen_ms=${timings["clean_reopen"]}\n")
            })
        } catch (error: Throwable) {
            val log = File(directory, "proot.log")
            val lines = if (log.isFile) log.readLines().takeLast(15) else emptyList()
            val diagnostic = lines.joinToString("\n").replace(root.path, "<probe>").replace(root.canonicalPath, "<probe>")
                .replace(context.applicationInfo.nativeLibraryDir, "<native>")
            InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("stream", "PROOT_HOST_DIAGNOSTIC\n$diagnostic\n")
            })
            throw error
        } finally {
            if (running.isActive) running.cancelAndJoin()
        }
    }
}
