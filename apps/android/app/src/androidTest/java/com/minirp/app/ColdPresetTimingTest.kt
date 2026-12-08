package com.minirp.app

import android.app.Activity
import android.app.Application
import android.content.ContextWrapper
import android.content.Intent
import android.graphics.Rect
import android.os.Bundle
import android.os.Handler
import android.os.HandlerThread
import android.os.SystemClock
import android.os.Trace
import android.view.FrameMetrics
import android.view.MotionEvent
import android.view.Window
import android.view.accessibility.AccessibilityNodeInfo
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.ui.ChatViewModel
import java.io.File
import java.util.UUID
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class ColdPresetTimingTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test fun firstOpenFromColdLauncher() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext.applicationContext as MiniRPApplication
        val args = InstrumentationRegistry.getArguments()
        assumeTrue(android.os.Build.VERSION.SDK_INT >= 31 && app.packageName.endsWith(".qa") &&
            args.getString("profileColdPreset") == "true")

        val directory = temporary.newFolder()
        val fixture = "Cold preset timing fixture"
        val id = UUID.randomUUID().toString()
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$id.json")
            .writeText(JSONObject().put("name", fixture).toString())
        val scope = CoroutineScope(Dispatchers.IO)
        val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
            directory.resolve("preferences.preferences_pb")
        })
        kotlinx.coroutines.runBlocking {
            preferences.save(JSONArray(), JSONObject().put("preset", id).put("onboarding_complete", true)
                .put("preset_home_hint_seen", args.getString("coldPresetHint") != "true"))
        }
        val handler = HandlerThread("ColdPresetFrames").apply { start() }
        val frames = ConcurrentLinkedQueue<FrameMetrics>()
        val listener = Window.OnFrameMetricsAvailableListener { _, frame, _ -> frames += FrameMetrics(frame) }
        val started = CountDownLatch(1)
        lateinit var activity: MainActivity
        lateinit var model: ChatViewModel
        val setup = object : Application.ActivityLifecycleCallbacks {
            override fun onActivityPreCreated(current: Activity, state: Bundle?) {
                if (current !is MainActivity) return
                activity = current
                current.window.addOnFrameMetricsAvailableListener(listener, Handler(handler.looper))
                started.countDown()
                val context = object : ContextWrapper(app) { override fun getFilesDir(): File = directory }
                model = ViewModelProvider.create(app.chatModels, viewModelFactory {
                    initializer { ChatViewModel(app, context, preferences) }
                })[ChatViewModel::class.java]
            }
            override fun onActivityCreated(current: Activity, state: Bundle?) {}
            override fun onActivityStarted(current: Activity) {}
            override fun onActivityResumed(current: Activity) {}
            override fun onActivityPaused(current: Activity) {}
            override fun onActivityStopped(current: Activity) {}
            override fun onActivitySaveInstanceState(current: Activity, state: Bundle) {}
            override fun onActivityDestroyed(current: Activity) {}
        }

        app.registerActivityLifecycleCallbacks(setup)
        try {
            val launch = checkNotNull(app.packageManager.getLaunchIntentForPackage(app.packageName))
            val start = System.nanoTime()
            app.startActivity(launch.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            assertTrue("The launcher activity did not start", started.await(12, TimeUnit.SECONDS))
            var title: AccessibilityNodeInfo? = null
            await("preset title") {
                title = instrumentation.uiAutomation.rootInActiveWindow?.findVisibleText(fixture)
                title?.let { it.isClickable && it.isEnabled } == true
            }
            val bounds = Rect().also { checkNotNull(title).getBoundsInScreen(it) }
            val tap = System.nanoTime()
            Trace.beginAsyncSection("Cold preset first tap", 1)
            val down = SystemClock.uptimeMillis()
            for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
                MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, bounds.exactCenterX(), bounds.exactCenterY(), 0)
                    .also { instrumentation.sendPointerSync(it); it.recycle() }
            }
            await("preset editor") {
                model.state.value.presetEditorOpen &&
                    instrumentation.uiAutomation.rootInActiveWindow?.let { root ->
                        root.findVisibleText(app.getString(R.string.preset)) != null && root.hasVisibleInput()
                    } == true
            }
            Trace.endAsyncSection("Cold preset first tap", 1)
            val shown = System.nanoTime()
            SystemClock.sleep(250)
            val frameWindow = frames.filter { it.stamp() in tap..(shown + 100_000_000) }.sortedBy { it.stamp() }
            assertTrue("Real window frames were not recorded", frameWindow.size >= 3)
            val late = frameWindow.count { it.getMetric(FrameMetrics.TOTAL_DURATION) > it.getMetric(FrameMetrics.DEADLINE) }
            fun ms(n: Long) = n / 100_000 / 10.0
            val firstFrame = frames.firstOrNull { it.stamp() >= start }?.stamp() ?: tap
            android.util.Log.i("MiniRPCold", "launchToFirstFrame=${ms(firstFrame - start)} launchToTap=${ms(tap - start)} tapToEditor=${ms(shown - tap)} frames=${frameWindow.size} late=$late")
            for ((before, after) in frameWindow.zipWithNext().sortedByDescending { it.second.stamp() - it.first.stamp() }.take(5)) {
                android.util.Log.i("MiniRPCold", "gap=${ms(after.stamp()-before.stamp())} afterTap=${ms(before.stamp()-tap)} " +
                    "preceding=${ms(before.getMetric(FrameMetrics.TOTAL_DURATION))} total=${ms(after.getMetric(FrameMetrics.TOTAL_DURATION))} " +
                    "layout=${ms(after.getMetric(FrameMetrics.LAYOUT_MEASURE_DURATION))} " +
                    "anim=${ms(after.getMetric(FrameMetrics.ANIMATION_DURATION))} draw=${ms(after.getMetric(FrameMetrics.DRAW_DURATION))}")
            }
        } finally {
            app.unregisterActivityLifecycleCallbacks(setup)
            if (started.count == 0L) instrumentation.runOnMainSync {
                activity.window.removeOnFrameMetricsAvailableListener(listener)
                activity.finish()
                app.chatModels.clear()
            }
            handler.quitSafely()
            scope.cancel()
        }
    }

    private fun FrameMetrics.stamp() = getMetric(FrameMetrics.INTENDED_VSYNC_TIMESTAMP)

    private fun AccessibilityNodeInfo.findVisibleText(label: String): AccessibilityNodeInfo? {
        if (isVisibleToUser && text?.toString() == label) return this
        for (i in 0 until childCount) getChild(i)?.findVisibleText(label)?.let { return it }
        return null
    }

    private fun AccessibilityNodeInfo.hasVisibleInput(): Boolean {
        if (isVisibleToUser && isEnabled && isEditable) return true
        return (0 until childCount).any { getChild(it)?.hasVisibleInput() == true }
    }

    private inline fun await(label: String, check: () -> Boolean) {
        val end = SystemClock.uptimeMillis() + 12_000
        while (!check()) {
            assertTrue("Timed out waiting for $label", SystemClock.uptimeMillis() < end)
            SystemClock.sleep(8)
        }
    }
}
