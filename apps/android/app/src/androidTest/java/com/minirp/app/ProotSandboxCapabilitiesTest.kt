package com.minirp.app

import android.content.Context
import android.content.ComponentName
import android.content.Intent
import android.content.ServiceConnection
import android.os.Bundle
import android.os.DeadObjectException
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.ParcelFileDescriptor
import android.system.Os
import android.system.OsConstants
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.util.concurrent.TimeUnit
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class ProotSandboxCapabilitiesTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun nativeSandboxCapabilities() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("prootCapabilities") == "true")
        val context = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", context.packageName)
        val probe = File(context.applicationInfo.nativeLibraryDir, "libminirp_proot_sandbox_probe.so")
        assertTrue("Build the isolated native capability probe.", probe.isFile)
        val root = temporary.newFolder()
        val allowed = File(root, "allowed").apply { assertTrue(mkdir()) }
        val outside = File(root, "outside").apply { assertTrue(mkdir()) }
        val output = File(root, "report.txt")
        val child = ProcessBuilder(probe.path, allowed.path, outside.path)
            .redirectErrorStream(true).redirectOutput(output).start()
        try {
            assertTrue("Capability probe timed out.", child.waitFor(15, TimeUnit.SECONDS))
            val instrumentation = InstrumentationRegistry.getInstrumentation()
            instrumentation.sendStatus(2, android.os.Bundle().apply {
                putString("stream", "PROOT_CAPABILITIES\n${output.readText()}\n")
            })
            assertEquals(0, child.exitValue())
        } finally {
            if (child.isAlive) child.destroyForcibly().waitFor()
        }
    }

    @Test
    fun seccompFileBrokerCapabilities() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("prootCapabilities") == "true")
        val context = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", context.packageName)
        val probe = File(context.applicationInfo.nativeLibraryDir, "libminirp_proot_seccomp_broker_probe.so")
        assertTrue(probe.isFile)
        val root = temporary.newFolder()
        val output = File(root, "report.txt")
        val child = ProcessBuilder(probe.path, root.path)
            .redirectErrorStream(true).redirectOutput(output).start()
        try {
            assertTrue("Seccomp notification probe timed out.", child.waitFor(15, TimeUnit.SECONDS))
            InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply {
                putString("stream", "PROOT_SECCOMP_BROKER\n${output.readText()}\n")
            })
            assertEquals(0, child.exitValue())
        } finally {
            if (child.isAlive) child.destroyForcibly().waitFor()
        }
    }

    @Test
    fun nativeTraceeGuardCapabilities() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("prootCapabilities") == "true")
        val context = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", context.packageName)
        val probe = File(context.applicationInfo.nativeLibraryDir, "libminirp_proot_tracee_guard_test.so")
        assertTrue(probe.isFile)
        val output = File(temporary.newFolder(), "guard-results.txt")
        val child = ProcessBuilder(probe.path).redirectErrorStream(true).redirectOutput(output).start()
        try {
            assertTrue("Tracee guard probe timed out.", child.waitFor(15, TimeUnit.SECONDS))
            InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply {
                putString("stream", "PROOT_TRACEE_GUARD\n${output.readText()}\n")
            })
            assertEquals(0, child.exitValue())
        } finally {
            if (child.isAlive) child.destroyForcibly().waitFor()
        }
    }

    @Test
    fun isolatedDirectoryCapabilities() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("prootCapabilities") == "true")
        val context = ApplicationProvider.getApplicationContext<Context>()
        assertEquals("com.minichat.app.qa", context.packageName)
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        for (sharedMode in listOf(false, true)) {
            val root = temporary.newFolder()
            val allowed = File(root, "allowed").apply { assertTrue(mkdir()) }
            val fixture = File(allowed, "fixture").apply { writeText("fixture") }
            val outside = File(root, "outside").apply { writeText("unrelated fixture") }
            // Widen only the one disposable directory's owner/group/other bits.
            // The synthetic private parent itself is never made traversable.
            Os.chmod(allowed.path, if (sharedMode) 0b111_111_111 else 0b111_000_000)
            Os.chmod(fixture.path, if (sharedMode) 0b110_110_110 else 0b110_000_000)
            val bound = CountDownLatch(1)
            var service: Messenger? = null
            val replies = LinkedBlockingQueue<Bundle>()
            val connection = object : ServiceConnection {
                override fun onServiceConnected(name: ComponentName, binder: IBinder) {
                    service = Messenger(binder)
                    bound.countDown()
                }
                override fun onServiceDisconnected(name: ComponentName) = Unit
            }
            val receiver = Messenger(Handler(Looper.getMainLooper()) { message ->
                replies.add(message.data)
                true
            })
            val intent = Intent().setClassName(context, "com.minirp.app.ProotFdProbeService")
            assertTrue(context.bindIsolatedService(intent, Context.BIND_AUTO_CREATE,
                if (sharedMode) "probeShared" else "probeOwner", context.mainExecutor, connection))
            try {
                assertTrue("Isolated service failed to bind.", bound.await(10, TimeUnit.SECONDS))
                fun query(payload: Bundle): Bundle {
                    val request = Message.obtain(null, 1).apply {
                        replyTo = receiver
                        data = payload
                    }
                    checkNotNull(service).send(request)
                    return checkNotNull(replies.poll(10, TimeUnit.SECONDS)) { "Isolated FD probe did not reply." }
                }
                val ping = query(Bundle().apply { putBoolean("ping", true) })
                assertEquals("alive", ping.getString("report"))
                assertTrue(ping.getInt("uid") != android.os.Process.myUid())
                val fileResponse = ParcelFileDescriptor.open(fixture, ParcelFileDescriptor.MODE_READ_ONLY).use { file ->
                    query(Bundle().apply {
                        putParcelable("file", file)
                        putString("outside", outside.path)
                    })
                }
                val fileReport = checkNotNull(fileResponse.getString("report"))
                assertTrue(fileReport, fileReport.contains("file_read=0 file_write=9"))
                assertTrue(fileReport, !fileReport.contains("outside_read=0"))
                assertEquals("fixture", fixture.readText())
                val directoryFd = Os.open(allowed.path, OsConstants.O_RDONLY, 0)
                val descriptor = try {
                    ParcelFileDescriptor.dup(directoryFd)
                } finally {
                    Os.close(directoryFd)
                }
                val response = try {
                    descriptor.use { directory ->
                        ParcelFileDescriptor.open(fixture, ParcelFileDescriptor.MODE_READ_ONLY).use { file ->
                            query(Bundle().apply {
                                putParcelable("directory", directory)
                                putParcelable("file", file)
                                putString("outside", outside.path)
                            })
                        }
                    }
                } catch (_: DeadObjectException) {
                    // Binder may reject the directory transfer before the
                    // service sees the request. Record the real boundary and
                    // independently determine whether the service still lives.
                    val stillAlive = runCatching { query(Bundle().apply { putBoolean("ping", true) })
                        .getString("report") == "alive" }.getOrDefault(false)
                    instrumentation.sendStatus(2, Bundle().apply {
                        putString("stream", "PROOT_FD_PROBE shared_mode=$sharedMode distinct_uid=true file_fd_pass=true directory_transfer_rejected=true service_still_alive=$stillAlive\n")
                    })
                    null
                }
                if (response != null) {
                    val report = checkNotNull(response.getString("report"))
                    val distinctUid = response.getInt("uid") != android.os.Process.myUid()
                    instrumentation.sendStatus(2, Bundle().apply {
                        putString("stream", "PROOT_FD_PROBE shared_mode=$sharedMode distinct_uid=$distinctUid $report\n")
                    })
                    assertTrue(distinctUid)
                    assertTrue(report, !report.contains("outside_read=0"))
                    assertTrue(fixture.readText() in listOf("fixture", "changed"))
                }
            } finally {
                context.unbindService(connection)
            }
        }
    }
}
