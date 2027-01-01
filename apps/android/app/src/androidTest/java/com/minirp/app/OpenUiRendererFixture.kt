package com.minirp.app

import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.inspector.WindowInspector
import android.webkit.WebView
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.width
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.test.platform.app.InstrumentationRegistry
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Rule

abstract class OpenUiRendererFixture {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    protected fun textContains(text: String, cardId: String? = null): Boolean =
        js("document.body.innerText.includes(${JSONObject.quote(text)})", cardId = cardId) == "true"

    protected fun click(
        label: String? = null,
        cardId: String? = null,
        selector: String = "button,a[href]",
        expanded: Boolean = false,
    ) {
        compose.waitForIdle()
        val center =
            JSONArray(
                checkNotNull(
                    js(
                        """
            (() => {
                const label = ${label?.let(JSONObject::quote) ?: "null"};
                const button = [...document.querySelectorAll(${JSONObject.quote(selector)})]
                    .find(element => label === null || element.innerText.trim() === label);
                if (!button) return null;
                        window.lastTestClick = null;
                        button.addEventListener("click", () => { window.lastTestClick = button.innerText; }, { once: true });
                const { x, y, width, height } = button.getBoundingClientRect();
                return [(x + width / 2) * devicePixelRatio, (y + height / 2) * devicePixelRatio];
            })()
        """
                            .trimIndent(),
                        expanded = expanded,
                        cardId = cardId,
                    )
                )
            )
        val origin = IntArray(2)
        compose.activityRule.scenario.onActivity { activity ->
            val view = if (expanded) expandedWebView(activity) else findWebView(activity.window.decorView, cardId)
            checkNotNull(view).getLocationOnScreen(origin)
        }
        val x = origin[0] + center.getDouble(0).toFloat()
        val y = origin[1] + center.getDouble(1).toFloat()
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val pressedAt = SystemClock.uptimeMillis()
        for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) {
            val event = MotionEvent.obtain(pressedAt, SystemClock.uptimeMillis(), action, x, y, 0)
            try {
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                check(automation.injectInputEvent(event, true))
            } finally {
                event.recycle()
            }
        }
        compose.waitUntil(3000) { js("window.lastTestClick != null", expanded = expanded, cardId = cardId) == "true" }
    }

    protected fun swipeExpanded(from: Float, to: Float, fromHeader: Boolean = false) {
        compose.waitForIdle()
        val frame = IntArray(4)
        compose.activityRule.scenario.onActivity {
            val view = checkNotNull(expandedWebView(it))
            view.getLocationOnScreen(frame)
            frame[2] = view.width
            frame[3] = view.height
        }
        val x = frame[0] + frame[2] / 2f
        val start = frame[1] + if (fromHeader) -frame[2] * 0.05f else frame[3] * from
        val end = frame[1] + frame[3] * to
        swipeAt(x, start, end)
    }

    protected fun swipeAt(x: Float, start: Float, end: Float, endX: Float = x) {
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val downTime = SystemClock.uptimeMillis()
        for (step in 0..14) {
            val action =
                when (step) {
                    0 -> MotionEvent.ACTION_DOWN
                    14 -> MotionEvent.ACTION_UP
                    else -> MotionEvent.ACTION_MOVE
                }
            val y = start + (end - start) * step / 14f
            val currentX = x + (endX - x) * step / 14f
            val event = MotionEvent.obtain(downTime, SystemClock.uptimeMillis(), action, currentX, y, 0)
            try {
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                check(automation.injectInputEvent(event, true))
            } finally {
                event.recycle()
            }
            SystemClock.sleep(16)
        }
    }

    protected fun js(code: String, expanded: Boolean = false, cardId: String? = null): String? {
        val result = AtomicReference<String?>()
        val complete = CountDownLatch(1)
        compose.activityRule.scenario.onActivity { activity ->
            val view =
                if (expanded) expandedWebView(activity)
                else findWebView(activity.window.decorView, cardId)
            if (view == null) complete.countDown()
            else
                view.evaluateJavascript(code) { value ->
                    result.set(value)
                    complete.countDown()
                }
        }
        return if (complete.await(3, TimeUnit.SECONDS)) result.get() else null
    }

    protected fun expandedWebView(activity: ComponentActivity): WebView? =
        WindowInspector.getGlobalWindowViews()
            .asSequence()
            .filter { it != activity.window.decorView && it.isShown }
            .mapNotNull(::findWebView)
            .firstOrNull()

    protected fun findWebView(view: View, cardId: String? = null): WebView? =
        when (view) {
            is WebView -> view.takeIf { cardId == null || it.tag == cardId }
            is ViewGroup ->
                (0 until view.childCount).firstNotNullOfOrNull {
                    findWebView(view.getChildAt(it), cardId)
                }
            else -> null
        }
}
