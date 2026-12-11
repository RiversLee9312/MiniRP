package com.minirp.app

import android.content.ContextWrapper
import android.os.Handler
import android.os.HandlerThread
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.view.FrameMetrics
import android.view.Window
import android.view.accessibility.AccessibilityNodeInfo
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.io.File
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class PresetFrameTimingTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test fun profileLongChat() = profileWindow(longChat = true)
    @Test fun profileRealWindow() = profileWindow(longChat = false)

    private fun profileWindow(longChat: Boolean) {
        val flag = if (longChat) "profileLongChat" else "profilePresetMotion"
        assumeTrue(android.os.Build.VERSION.SDK_INT >= 31 &&
            InstrumentationRegistry.getArguments().getString(flag) == "true")
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val captureMotion = !longChat && InstrumentationRegistry.getArguments().getString("capturePresetMotion") == "true"
        val scrollPreset = !longChat && InstrumentationRegistry.getArguments().getString("profilePresetScroll") == "true"
        var recording: ParcelFileDescriptor? = null
        val directory = temporary.newFolder()
        val preset = UUID.randomUUID().toString()
        val name = "Motion fixture"
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json")
            .writeText("""{"name":"$name"}""")
        val chat = UUID.randomUUID().toString()
        if (scrollPreset) {
            val editorRows = org.json.JSONArray()
            repeat(80) { index ->
                editorRows.put(org.json.JSONObject().put("kind", "assistant").put("agent", "PresetAgent")
                    .put("id", "preset-reply-$index").put("content", "Preset note ${index + 1}. " +
                        "The survey remains open until the measurements are checked."))
            }
            directory.resolve("workspace/preset_sessions/$preset").apply { mkdirs() }.resolve("blocks.json")
                .writeText(editorRows.toString())
        } else if (longChat) {
            val blocks = org.json.JSONArray()
            val messages = org.json.JSONArray()
            repeat(1500) { i ->
                for ((role, text) in listOf("user" to "Ruler question ${i + 1}.", "assistant" to
                    ("**Answer** ${i + 1}.\n\n" + "| A | B |\n|---|---|\n| \$x^2\$ | value |\n\n".repeat(3) + "\nEnd of answer ${i + 1}."))) {
                    messages.put(org.json.JSONObject().put("role", role).put("content", text))
                    blocks.put(org.json.JSONObject().put("kind", role).put("agent", if (role == "user") "chat" else "ChatAgent")
                        .put("id", "$role-$i").put("content", text))
                }
            }
            directory.resolve("workspace/conversations/$preset").apply { mkdirs() }.resolve("$chat.json")
                .writeText(org.json.JSONObject().put("id", chat).put("preset", preset).put("name", "History")
                    .put("messages", messages).put("blocks", blocks).toString())
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
            directory.resolve("preferences.preferences_pb")
        })
        val handler = HandlerThread("FrameMetrics").apply { start() }
        val frames = CopyOnWriteArrayList<FrameMetrics>()
        val listener = Window.OnFrameMetricsAvailableListener { _, metrics, _ -> frames += FrameMetrics(metrics) }
        lateinit var model: ChatViewModel
        fun until(check: () -> Boolean) {
            val end = SystemClock.elapsedRealtime() + 10000
            while (!check()) {
                assertTrue("Timed out waiting for navigation", SystemClock.elapsedRealtime() < end)
                SystemClock.sleep(25)
            }
        }
        fun measure(label: String, action: () -> Unit, reached: () -> Boolean) {
            frames.clear()
            val start = System.nanoTime()
            action()
            until(reached)
            val latency = (System.nanoTime() - start) / 1_000_000
            SystemClock.sleep(650)
            val sample = frames.filter { it.getMetric(FrameMetrics.INTENDED_VSYNC_TIMESTAMP) >= start }
            assertTrue("Expected rendered frames", sample.size >= 3)
            fun ms(nanos: Long) = (nanos / 100_000) / 10.0
            fun p95(metric: Int): Double {
                val values = sample.map { it.getMetric(metric) }.sorted()
                return ms(values[((values.size - 1) * .95).toInt()])
            }
            val late = sample.count { it.getMetric(FrameMetrics.TOTAL_DURATION) > it.getMetric(FrameMetrics.DEADLINE) }
            val stall = sample.sortedBy { it.getMetric(FrameMetrics.INTENDED_VSYNC_TIMESTAMP) }
                .zipWithNext { previous, current -> current.getMetric(FrameMetrics.INTENDED_VSYNC_TIMESTAMP) -
                    previous.getMetric(FrameMetrics.INTENDED_VSYNC_TIMESTAMP) }.filter { it < 250_000_000 }.maxOrNull() ?: 0
            val summary = "$label reachedMs=$latency frames=${sample.size} late=$late " +
                "p95Ms=${p95(FrameMetrics.TOTAL_DURATION)} measureMs=${p95(FrameMetrics.LAYOUT_MEASURE_DURATION)} " +
                "drawMs=${p95(FrameMetrics.DRAW_DURATION)} gpuMs=${p95(FrameMetrics.GPU_DURATION)} gapMs=${ms(stall)}"
            android.util.Log.i("MiniRPMotion", summary)
            instrumentation.sendStatus(0, android.os.Bundle().apply { putString("stream", "\n$summary\n") })
        }
        try {
            ActivityScenario.launch(ComponentActivity::class.java).use { scenario ->
                scenario.onActivity { activity ->
                    val app = activity.application
                    val context = object : ContextWrapper(app) { override fun getFilesDir(): File = directory }
                    model = ViewModelProvider.create(activity, viewModelFactory {
                        initializer { ChatViewModel(app, context, preferences) }
                    })[ChatViewModel::class.java]
                    activity.window.addOnFrameMetricsAvailableListener(listener, Handler(handler.looper))
                    activity.setContent { MiniRP(model) }
                }
                until { model.state.value.ready }
                if (longChat) {
                    instrumentation.waitForIdleSync()
                    instrumentation.uiAutomation.waitForIdle(180, 5000)
                    val start = SystemClock.elapsedRealtime()
                    fun atLast(node: AccessibilityNodeInfo): Boolean =
                        node.isVisibleToUser && node.text?.contains("End of answer 1500.") == true ||
                            (0 until node.childCount).any { node.getChild(it)?.let(::atLast) == true }
                    var loaded = false
                    measure("long-chat", { scenario.onActivity { model.chooseChat(preset, chat) } }, {
                        if (!loaded && model.state.value.chatId == chat) {
                            loaded = true
                            android.util.Log.i("MiniRPMotion", "long-chat loaded=" + (SystemClock.elapsedRealtime() - start))
                        }
                        loaded && instrumentation.uiAutomation.rootInActiveWindow?.let(::atLast) == true
                    })
                    val viewport = instrumentation.targetContext.resources.displayMetrics
                    val x = viewport.widthPixels / 2
                    val from = viewport.heightPixels / 3
                    val to = viewport.heightPixels * 2 / 3
                    measure("long-chat scroll", {
                        repeat(3) {
                            instrumentation.uiAutomation.executeShellCommand("input swipe $x $from $x $to 350").use {
                                android.os.ParcelFileDescriptor.AutoCloseInputStream(it).readBytes()
                            }
                        }
                    }, { true })

                } else {
                    scenario.onActivity { model.chooseChat(preset) }
                    val back = DirectNavigationEventInput()
                    scenario.onActivity { it.navigationEventDispatcher.addInput(back) }
                    fun drag() {
                        scenario.onActivity { back.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT)) }
                        for (step in 1..16) {
                            scenario.onActivity {
                                back.backProgressed(NavigationEvent(progress = step * 0.045f, swipeEdge = NavigationEvent.EDGE_LEFT))
                            }
                            SystemClock.sleep(12)
                        }
                    }
                    repeat(if (scrollPreset) 1 else 5) { index ->
                        fun title(node: AccessibilityNodeInfo): AccessibilityNodeInfo? {
                            if (node.isVisibleToUser && (node.text?.toString() == name || node.isHeading && node.isClickable)) return node
                            for (i in 0 until node.childCount) {
                                node.getChild(i)?.let { child -> title(child)?.let { return it } }
                            }
                            return null
                        }
                        var button: AccessibilityNodeInfo? = null
                        until {
                            button = instrumentation.uiAutomation.rootInActiveWindow
                                ?.let(::title)
                            while (button != null && button?.isClickable == false) button = button?.parent
                            button != null
                        }
                        if (index == 0 && captureMotion) {
                            // Start recording only after the isolated preset and title are on screen.
                            recording = instrumentation.uiAutomation.executeShellCommand(
                                "screenrecord --time-limit 20 --bit-rate 10000000 /data/local/tmp/minirp-preset-motion-fixture.mp4",
                            )
                            SystemClock.sleep(750)
                        }
                        val bounds = android.graphics.Rect().also { button!!.getBoundsInScreen(it) }
                        measure("open-$index", {
                            instrumentation.sendPointerSync(android.view.MotionEvent.obtain(SystemClock.uptimeMillis(), SystemClock.uptimeMillis(),
                                android.view.MotionEvent.ACTION_DOWN, bounds.exactCenterX(), bounds.exactCenterY(), 0))
                            instrumentation.sendPointerSync(android.view.MotionEvent.obtain(SystemClock.uptimeMillis(), SystemClock.uptimeMillis(),
                                android.view.MotionEvent.ACTION_UP, bounds.exactCenterX(), bounds.exactCenterY(), 0))
                        },
                            { model.state.value.presetEditorOpen })
                        if (scrollPreset) {
                            val window = instrumentation.uiAutomation.rootInActiveWindow
                            val viewport = android.graphics.Rect().also { window.getBoundsInScreen(it) }
                            val x = viewport.centerX()
                            val top = viewport.top + viewport.height() / 3
                            val bottom = viewport.bottom - viewport.height() / 4
                            profileFrames(instrumentation.targetContext.packageName, "MiniRPMotion", "phase=editor-scroll") {
                                for ((from, to) in listOf(bottom to top, top to bottom)) {
                                    val scroll = instrumentation.uiAutomation.executeShellCommand("input swipe $x $from $x $to 350")
                                    ParcelFileDescriptor.AutoCloseInputStream(scroll).use { it.readBytes() }
                                }
                            }
                        }
                        if (index < 2) {
                            measure("back-$index", { scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() } },
                                { !model.state.value.presetEditorOpen })
                        } else {
                            measure("cancel-$index", { drag(); scenario.onActivity { back.backCancelled() } },
                                { model.state.value.presetEditorOpen })
                            measure("commit-$index", { drag(); scenario.onActivity { back.backCompleted() } },
                                { !model.state.value.presetEditorOpen })
                        }
                    }
                    scenario.onActivity { it.navigationEventDispatcher.removeInput(back) }
                    recording?.let { ParcelFileDescriptor.AutoCloseInputStream(it).use { output -> output.readBytes() } }
                    recording = null
                }
                scenario.onActivity { it.window.removeOnFrameMetricsAvailableListener(listener) }
            }
        } finally {
            recording?.close()
            handler.quitSafely()
            scope.cancel()
        }
    }
}
