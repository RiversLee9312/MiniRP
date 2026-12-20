package com.minirp.app

import android.content.Context
import android.os.SystemClock
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.io.RandomAccessFile
import java.nio.file.Files
import java.util.concurrent.TimeUnit
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.After
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

/** Synthetic, explicitly enabled native PRoot process tests for the isolated QA APK. */
@RunWith(AndroidJUnit4::class)
class ProotNativeRuntimeTest {
    @get:Rule val temporary = TemporaryFolder(ApplicationProvider.getApplicationContext<Context>().filesDir)

    @After
    fun removeFixtureSymlinks() {
        // The rootfs contains normal Linux absolute symlinks. Delete only
        // those links before the test rule recursively removes our fixtures.
        Files.walk(temporary.root.toPath()).use { paths ->
            paths.filter(Files::isSymbolicLink).forEach(Files::delete)
        }
    }

    @Test
    fun realShellSqliteAndCancellation() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("prootNativeRuntime") == "true")
        val context = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", context.packageName)
        val native = File(context.applicationInfo.nativeLibraryDir)
        val supervisor = File(native, "libminirp_proot_test_exec.so")
        val tracer = File(native, "libminirp_proot.so")
        val loader = File(native, "libminirp_proot_loader.so")
        listOf(supervisor, tracer, loader).forEach { assertTrue("Missing real PRoot runtime.", it.isFile) }
        val root = temporary.newFolder()
        val guest = File(root, "rootfs").apply { assertTrue(mkdir()) }
        val archive = File(root, "rootfs.tar")
        val extracting = SystemClock.elapsedRealtime()
        context.assets.open("proot/rootfs.tar").use { input ->
            archive.outputStream().use { output -> input.copyTo(output) }
        }
        val extract = ProcessBuilder("/system/bin/tar", "-xf", archive.path, "-C", guest.path)
            .redirectErrorStream(true).redirectOutput(File(root, "extract.txt")).start()
        assertTrue("Rootfs extraction timeout.", extract.waitFor(60, TimeUnit.SECONDS))
        assertEquals(0, extract.exitValue())
        assertTrue(java.nio.file.Files.exists(File(guest, "bin/sh").toPath(), java.nio.file.LinkOption.NOFOLLOW_LINKS))
        report("PROOT_EXTRACT_MS=${SystemClock.elapsedRealtime() - extracting}")

        fun child(workspace: File, scratch: File, output: File, command: String): Process {
            return ProcessBuilder(supervisor.path, "--", tracer.path, "--kill-on-exit", "-r", guest.path,
                "-i", "1000:1000", "-w", "/workspace", "-b", "${workspace.path}:/workspace",
                "-b", "/dev/null:/dev/null", "-b", "/dev/zero:/dev/zero", "-b", "/dev/urandom:/dev/urandom",
                "/bin/sh", "-c", command).redirectErrorStream(true).redirectOutput(output).apply {
                environment().clear()
                environment().putAll(mapOf("PROOT_LOADER" to loader.path, "PROOT_TMP_DIR" to scratch.path,
                    "PATH" to "/usr/bin:/bin", "HOME" to "/workspace", "TMPDIR" to "/tmp", "LANG" to "C.UTF-8"))
            }.start()
        }

        fun checkCommand(workspace: File, scratch: File, command: String, expected: String): Long {
            val output = File(scratch, "command.log")
            val clock = SystemClock.elapsedRealtime()
            val process = child(workspace, scratch, output, command)
            try {
                assertTrue("PRoot command timed out.", process.waitFor(15, TimeUnit.SECONDS))
                val diagnostic = output.readText().replace(root.path, "<probe>").replace(native.path, "<native>")
                assertEquals("PRoot command output: ${diagnostic.take(300)}", 0, process.exitValue())
                assertEquals(expected, output.readText())
                return SystemClock.elapsedRealtime() - clock
            } finally {
                if (process.isAlive) {
                    process.destroy()
                    assertTrue("PRoot supervisor cleanup failed.", process.waitFor(7, TimeUnit.SECONDS))
                }
            }
        }

        repeat(3) { trial ->
            val workspace = File(root, "work-$trial").apply { assertTrue(mkdir()) }
            val scratch = File(root, "tmp-$trial").apply { assertTrue(mkdir()) }
            val shell = checkCommand(workspace, scratch,
                "set -e; test \"\$(uname -m)\" = aarch64; test \"\$(id -u)\" = 1000; test \"\$(id -g)\" = 1000; printf fixture >/workspace/checkpoint; test \"\$(cat /workspace/checkpoint)\" = fixture; printf SHELL_OK", "SHELL_OK")
            val sqlite = checkCommand(workspace, scratch,
                "python3 -B -c 'import asyncio,sqlite3,ssl,zipfile,pip,csv; db=sqlite3.connect(\"/workspace/test.sqlite\"); db.execute(\"create table fixture(value text)\"); db.execute(\"insert into fixture values (?)\",(\"persisted\",)); db.commit(); db.close(); print(\"SQLITE_OK\",end=\"\")'", "SQLITE_OK")
            val reopen = checkCommand(workspace, scratch,
                "python3 -B -c 'import sqlite3; db=sqlite3.connect(\"/workspace/test.sqlite\"); assert db.execute(\"select value from fixture\").fetchone()[0]==\"persisted\"; print(\"REOPEN_OK\",end=\"\")'", "REOPEN_OK")
            report("PROOT_COMPARE_MS trial=${trial + 1} shell=$shell python_sqlite=$sqlite reopen=$reopen")
        }

        for (detached in listOf(false, true)) {
            val workspace = File(root, "cancel-$detached").apply { assertTrue(mkdir()) }
            val scratch = File(root, "cancel-tmp-$detached").apply { assertTrue(mkdir()) }
            val body = "printf committed >/workspace/saved; printf ready >/workspace/ready; sleep 4; printf late >/workspace/late"
            val command = if (detached) "/bin/busybox setsid /bin/sh -c '$body' & wait" else body
            val output = File(scratch, "cancel.log")
            val process = child(workspace, scratch, output, command)
            try {
                val deadline = SystemClock.elapsedRealtime() + 5000
                while (!File(workspace, "ready").isFile && process.isAlive && SystemClock.elapsedRealtime() < deadline)
                    Thread.sleep(20)
                assertTrue("Synthetic child did not start.", File(workspace, "ready").isFile)
                val start = SystemClock.elapsedRealtime()
                process.destroy()
                assertTrue("PRoot cancellation timed out.", process.waitFor(6, TimeUnit.SECONDS))
                val delay = SystemClock.elapsedRealtime() - start
                assertEquals("PRoot supervisor did not confirm cleanup.", 143, process.exitValue())
                Thread.sleep(4300)
                assertEquals("committed", File(workspace, "saved").readText())
                assertFalse("A cancelled descendant wrote later.", File(workspace, "late").exists())
                report("PROOT_CANCEL detached=$detached ms=$delay committed_preserved=true delayed_write_absent=true")
            } finally {
                if (process.isAlive) {
                    process.destroy()
                    assertTrue("PRoot supervisor cleanup failed.", process.waitFor(7, TimeUnit.SECONDS))
                }
            }
        }

        val completedWorkspace = File(root, "completed").apply { assertTrue(mkdir()) }
        val completedScratch = File(root, "completed-tmp").apply { assertTrue(mkdir()) }
        checkCommand(completedWorkspace, completedScratch,
            "/bin/busybox setsid /bin/sh -c 'sleep 4; printf late >/workspace/late' & printf EXIT_OK", "EXIT_OK")
        Thread.sleep(4300)
        assertFalse("A detached command remained after a successful return.", File(completedWorkspace, "late").exists())
        report("PROOT_NORMAL_EXIT_BACKGROUND_CLEANUP_PASS")
    }

    @Test
    fun nativeExt4RoundTrip() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("prootNativeRuntime") == "true")
        val context = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", context.packageName)
        val native = File(context.applicationInfo.nativeLibraryDir)
        val root = temporary.newFolder()
        val raw = File(root, "branch.raw")
        RandomAccessFile(raw, "rw").use { it.setLength(512L * 1024 * 1024) }
        fun nativeCommand(name: String, vararg args: String) {
            val executable = File(native, "libminirp_$name.so")
            assertTrue(executable.isFile)
            val output = File(root, "native.log")
            val process = ProcessBuilder(listOf(executable.path) + args).redirectErrorStream(true)
                .redirectOutput(output).apply {
                    environment()["LD_LIBRARY_PATH"] = native.path
                    environment()["TMPDIR"] = root.path
                }.start()
            try {
                assertTrue("$name timeout", process.waitFor(30, TimeUnit.SECONDS))
                val report = output.readText().replace(root.path, "<probe>").replace(native.path, "<native>")
                assertEquals("$name: ${report.take(300)}", 0, process.exitValue())
            } finally {
                if (process.isAlive) process.destroyForcibly().waitFor()
            }
        }
        nativeCommand("mke2fs", "-qF", "-t", "ext4", "-b", "4096", "-m", "0", "-i", "65536",
            "-E", "root_owner=1000:1000,nodiscard", raw.path)
        nativeCommand("e2fsck", "-fn", raw.path)
        val tree = File(root, "tree").apply { assertTrue(mkdir()) }
        nativeCommand("ext4", "extract", raw.path, tree.path)
        File(tree, "fixture").writeText("committed")
        nativeCommand("ext4", "sync", raw.path, tree.path)
        nativeCommand("e2fsck", "-fn", raw.path)
        nativeCommand("ext4", "verify", raw.path, tree.path)
        val reopened = File(root, "reopened").apply { assertTrue(mkdir()) }
        nativeCommand("ext4", "extract", raw.path, reopened.path)
        assertEquals("committed", File(reopened, "fixture").readText())
        report("PROOT_EXT4_NATIVE_ROUND_TRIP_PASS")
    }

    private fun report(message: String) {
        InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
            putString("stream", "$message\n")
        })
    }
}
