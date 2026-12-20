package com.minirp.app

import android.content.ContextWrapper
import android.os.Handler
import android.os.HandlerThread
import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.view.FrameMetrics
import android.view.ViewTreeObserver
import android.view.Window
import android.view.accessibility.AccessibilityNodeInfo
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.semantics.SemanticsNode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.core.view.allViews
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
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.EnsembleChat
import com.minirp.app.ui.BubbleMessage
import com.minirp.app.ui.WorkspaceBubbles
import java.io.File
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicLong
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

    @Test fun profileBubbles() = profileWindow(longChat = false, bubbles = true)

    private fun profileWindow(longChat: Boolean, bubbles: Boolean = false) {
        val flag = when {
            bubbles -> "profileBubbles"
            longChat -> "profileLongChat"
            else -> "profilePresetMotion"
        }
        assumeTrue(android.os.Build.VERSION.SDK_INT >= 31 &&
            InstrumentationRegistry.getArguments().getString(flag) == "true")
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val coldLibrary = longChat && InstrumentationRegistry.getArguments().getString("coldLibrary") == "true"
        val captureMotion = !longChat && InstrumentationRegistry.getArguments().getString("capturePresetMotion") == "true"
        val scrollPreset = !longChat && InstrumentationRegistry.getArguments().getString("profilePresetScroll") == "true"
        val backgroundFixture = InstrumentationRegistry.getArguments().getString("profilePresetBackgroundFixture")
            ?.takeIf { !longChat && !bubbles }
        var recording: ParcelFileDescriptor? = null
        val directory = temporary.newFolder()
        val preset = if (backgroundFixture == null) UUID.randomUUID().toString() else "23924493-4bbb-46fa-b373-322eb980ebc1"
        val name = "Motion fixture"
        val config = org.json.JSONObject().put("name", name)
        val workspace = directory.resolve("workspace").apply { mkdirs() }
        if (backgroundFixture != null) {
            config.put("appearance", org.json.JSONObject().put("background_url", "minirp://assets/test.appearance/still"))
            workspace.writePresetLibrary(preset, config.toString())
            File(backgroundFixture).copyTo(workspace.resolve("plugins").apply { mkdirs() }.resolve("background-fixture.plugin"))
        } else workspace.resolve("presets").apply { mkdirs() }.resolve("$preset.json").writeText(config.toString())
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
            val overruns = sample.map {
                it.getMetric(FrameMetrics.TOTAL_DURATION) - it.getMetric(FrameMetrics.DEADLINE)
            }.sorted()
            val summary = "$label reachedMs=$latency frames=${sample.size} late=$late " +
                "overrunP95Ms=${ms(overruns[((overruns.size - 1) * .95).toInt()])} " +
                "animationMs=${p95(FrameMetrics.ANIMATION_DURATION)} syncMs=${p95(FrameMetrics.SYNC_DURATION)} " +
                "commandMs=${p95(FrameMetrics.COMMAND_ISSUE_DURATION)} " +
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
                    if (bubbles) {
                        val scenes = listOf("Bridge", "Radio", "Lab").mapIndexed { i, title ->
                            EnsembleChat(title, title, listOf("Ada"), bubbleEligible = true,
                                recentMessages = List(i + 1) { n -> BubbleMessage("$title-$n", "Ada", "$title message $n", false) })
                        }
                        val fixture = ChatState(ready = true, preset = preset, chatId = "preview", ensembleChats = scenes)
                        activity.setContent {
                            MiniRPTheme { WorkspaceBubbles(model, fixture, visible = true, showing = "Bridge") {} }
                        }
                    } else if (!coldLibrary) activity.setContent { MiniRP(model) }
                }
                until { model.state.value.ready }
                if (coldLibrary) {
                    // Migrate without composing any transcript or warming the rich text renderer.
                    scenario.onActivity { model.chooseChat(preset, chat) }
                    until { model.state.value.chatId == chat && !model.state.value.busy }
                    scenario.onActivity { model.chooseChat(preset) }
                    until { model.state.value.chatId.isEmpty() }
                    scenario.onActivity { activity -> activity.setContent { MiniRP(model) } }
                }
                if (bubbles) {
                    val app = instrumentation.targetContext
                    val dock = app.getString(R.string.chat_bubbles)
                    val close = app.getString(R.string.close)
                    fun find(label: String): AccessibilityNodeInfo? {
                        fun visit(node: AccessibilityNodeInfo): AccessibilityNodeInfo? {
                            if (node.isVisibleToUser && (node.contentDescription?.toString() == label ||
                                    node.text?.toString() == label)) return node
                            for (i in 0 until node.childCount) {
                                node.getChild(i)?.let { child -> visit(child)?.let { return it } }
                            }
                            return null
                        }
                        return instrumentation.uiAutomation.rootInActiveWindow
                            ?.takeIf { it.packageName == app.packageName }?.let(::visit)
                    }
                    fun click(label: String) {
                        var node = checkNotNull(find(label)) { "Missing bubble control: $label" }
                        while (!node.isClickable) node = checkNotNull(node.parent)
                        assertTrue(node.performAction(AccessibilityNodeInfo.ACTION_CLICK))
                    }
                    until { find(dock) != null }
                    repeat(4) { index ->
                        measure("bubble-open-$index", { click(dock) }, { find("Radio message 1") != null })
                        measure("bubble-switch-$index", { click("Lab") }, { find("Lab message 2") != null })
                        measure("bubble-close-$index", { click(close) }, { find(dock) != null })
                    }
                } else if (longChat) {
                    instrumentation.waitForIdleSync()
                    instrumentation.uiAutomation.waitForIdle(180, 5000)
                    // First access includes the one-time legacy JSON conversion. Open it
                    // again from home to measure a genuine Library read without a live room.
                    for (label in listOf(if (coldLibrary) "cold-library" else "legacy-import", "long-chat")) {
                        if (label == "long-chat") {
                            scenario.onActivity { model.chooseChat(preset) }
                            until { model.state.value.chatId.isEmpty() }
                            instrumentation.waitForIdleSync()
                            instrumentation.uiAutomation.waitForIdle(180, 5000)
                        }
                        val committed = AtomicLong()
                        val lastText = "End of answer 1500."
                        fun containsLast(node: SemanticsNode): Boolean =
                            (node.config.getOrNull(SemanticsProperties.Text)?.any { lastText in it.text } == true &&
                                !node.boundsInWindow.isEmpty) || node.children.any(::containsLast)
                        fun atLast(node: AccessibilityNodeInfo): Boolean =
                            node.isVisibleToUser && node.text?.contains(lastText) == true ||
                                (0 until node.childCount).any { node.getChild(it)?.let(::atLast) == true }
                        var loaded = false
                        val start = SystemClock.elapsedRealtime()
                        measure(label, { scenario.onActivity { activity ->
                            // UiAutomation may serve a previous accessibility tree long after
                            // drawing finishes. Independently observe the submitted content frame.
                            val decor = activity.window.decorView
                            val root = decor.allViews.filterIsInstance<ViewRootForTest>().first()
                            decor.viewTreeObserver.addOnPreDrawListener(object : ViewTreeObserver.OnPreDrawListener {
                                override fun onPreDraw(): Boolean {
                                    if (model.state.value.chatId == chat && containsLast(root.semanticsOwner.rootSemanticsNode)) {
                                        decor.viewTreeObserver.removeOnPreDrawListener(this)
                                        decor.viewTreeObserver.registerFrameCommitCallback {
                                            committed.set(SystemClock.elapsedRealtime() - start)
                                        }
                                    }
                                    return true
                                }
                            })
                            model.chooseChat(preset, chat)
                        } }, {
                            if (!loaded && model.state.value.chatId == chat) {
                                loaded = true
                                val first = model.state.value
                                val size = first.blocks.count { !it.id.startsWith("copy:") }
                                assertTrue("Expected only the last page: $size", size in 60..80)
                                assertTrue(first.olderTranscripts.containsKey(com.minirp.app.ui.AgentRole.Chat))
                                instrumentation.sendStatus(0, android.os.Bundle().apply {
                                    putString("stream", "\nFirst page: $size blocks in ${SystemClock.elapsedRealtime() - start} ms\n")
                                })
                            }
                            loaded && committed.get() > 0 && instrumentation.uiAutomation.rootInActiveWindow?.let(::atLast) == true
                        })
                        instrumentation.sendStatus(0, android.os.Bundle().apply {
                            putString("stream", "\n$label contentFrameMs=${committed.get()}\n")
                        })
                    }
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
                    val role = com.minirp.app.ui.AgentRole.Chat
                    val previous = model.state.value
                    val before = previous.olderTranscripts.getValue(role)
                    kotlinx.coroutines.runBlocking {
                        model.loadOlderTranscript(role, before)
                        model.loadOlderTranscript(role, before)
                    }
                    val paged = model.state.value
                    assertTrue(paged.olderTranscripts[role] != before)
                    assertTrue(paged.blocks.count { !it.id.startsWith("copy:") } in 120..160)
                    assertTrue(paged.blocks.takeLast(previous.blocks.size) == previous.blocks)

                } else {
                    scenario.onActivity { model.chooseChat(preset) }
                    if (backgroundFixture != null) {
                        fun hasBackground(node: SemanticsNode): Boolean =
                            node.config.getOrNull(SemanticsProperties.TestTag) == "preset-background" ||
                                node.children.any(::hasBackground)
                        until {
                            var displayed = false
                            scenario.onActivity { activity ->
                                displayed = activity.window.decorView.allViews.filterIsInstance<ViewRootForTest>()
                                    .any { hasBackground(it.semanticsOwner.rootSemanticsNode) }
                            }
                            displayed
                        }
                    }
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
                            if (node.isVisibleToUser && node.isEnabled && node.text?.toString() == name) return node
                            for (i in 0 until node.childCount) {
                                node.getChild(i)?.let { child -> title(child)?.let { return it } }
                            }
                            return null
                        }
                        var button: AccessibilityNodeInfo? = null
                        var previousBounds: android.graphics.Rect? = null
                        until {
                            button = instrumentation.uiAutomation.rootInActiveWindow
                                ?.let(::title)
                            while (button != null && button?.isClickable == false) button = button?.parent
                            // A previous Activity or a moving title can still be in the
                            // accessibility tree during the transition back to home.
                            val current = button?.takeIf { it.isEnabled && it.isVisibleToUser }
                                ?.let { android.graphics.Rect().also(it::getBoundsInScreen) }
                            val stable = current != null && !current.isEmpty && previousBounds == current
                            previousBounds = current
                            stable && model.state.value.canEnterPresetEditor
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
