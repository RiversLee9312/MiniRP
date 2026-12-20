package com.minirp.app

import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import com.minirp.app.core.NativeBridge
import com.minirp.app.core.UiEventFrames
import com.minirp.app.core.awaitNativeEvents
import java.io.File
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class NativeEventWaitTest {
    @get:Rule val temporary by lazy { TemporaryFolder(ApplicationProvider.getApplicationContext<android.content.Context>().cacheDir) }

    @Test
    fun cancellationLatchesStopBeforeDestroy() = cancellationLatchesStopBeforeDestroy(File(temporary.newFolder(), "workspace"))

    internal fun cancellationLatchesStopBeforeDestroy(workspace: File) = runBlocking {
        assertTrue(NativeBridge.supportsEventWait())
        workspace.mkdirs()
        val handle = NativeBridge.create(workspace.path.toByteArray(), false)
        assertTrue(handle != 0L)
        try {
            val entered = CompletableDeferred<Unit>()
            val reader = async(Dispatchers.IO) {
                while (true) {
                    val ready = awaitNativeEvents({entered.complete(Unit); NativeBridge.waitForEvents(handle)},
                        { NativeBridge.stopWaitingForEvents(handle) })
                    if (!ready) break
                    JSONArray(NativeBridge.poll(handle).toString(Charsets.UTF_8))
                }
            }
            entered.await()
            withTimeout(2_000) { reader.cancelAndJoin() }
            // Cancellation can occur between two polls. Explicit close also
            // latches the stop signal so a later wait cannot race teardown.
            NativeBridge.stopWaitingForEvents(handle)
            assertFalse(NativeBridge.waitForEvents(handle))
        } finally { NativeBridge.destroy(handle) }
    }

    @Test
    fun streamingFramesPreserveTextAndBoundaryOrder() = runBlocking {
        val events = Channel<JSONObject>(Channel.UNLIMITED)
        val frames = UiEventFrames(this, events)
        val expected = (0 until 250).joinToString("") { "$it;" }
        for (index in 0 until 250) frames.publish(JSONObject().put("kind","delta").put("block","a").put("type","text").put("text","$index;"))
        frames.publish(JSONObject().put("kind","reply_end"))
        frames.publish(JSONObject().put("kind","delta").put("block","b").put("type","text").put("text","next"))
        val text = StringBuilder()
        withTimeout(2_000) {
            while (true) {
                val event = events.receive()
                if (event.getString("kind") == "reply_end") break
                text.append(event.getString("text"))
            }
            assertEquals(expected, text.toString())
            assertEquals("next", events.receive().getString("text"))
        }
        frames.flush()
    }
}
