package com.minirp.app.ui

import com.minirp.app.MiniRPWebViews
import android.app.Activity
import android.os.Handler
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.os.Looper
import android.os.MessageQueue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewStartUpConfig
import java.util.concurrent.ForkJoinPool

internal val LocalOpenUiWarmPool = staticCompositionLocalOf<OpenUiWarmPool?> { null }

/** Only pristine documents enter this pool. Bound forms stay in their conversation cache. */
internal class OpenUiWarmPool(private val context: Activity) {
    private val handler = Handler(Looper.getMainLooper())
    private val replenish = Runnable { schedule() }
    private var staging: FrameLayout? = null
    private val queue = Looper.getMainLooper().queue
    private val spare = mutableMapOf<Boolean, OpenUiPage>()
    private var active = false
    private var starting = false
    private var supported = false
    private var pending: MessageQueue.IdleHandler? = null

    @androidx.annotation.OptIn(WebViewCompat.ExperimentalAsyncStartUp::class)
    fun start() {
        active = true
        if (supported) schedule()
        else if (!starting) {
            starting = true
            val config = WebViewStartUpConfig.Builder(ForkJoinPool.commonPool()).build()
            WebViewCompat.startUpWebView(context.applicationContext, config) {
                supported = OpenUiPage.isSupported()
                schedule()
            }
        }
    }

    private fun schedule() {
        if (!active || !supported || pending != null || spare.size >= 2) return
        val idle = MessageQueue.IdleHandler {
            pending = null
            val tool = spare.containsKey(false)
            if (active && !spare.containsKey(tool)) {
                val host = staging ?: object : FrameLayout(context) {
                    override fun dispatchTouchEvent(ev: MotionEvent) = false
                }.also {
                    it.alpha = 0f
                    it.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
                    it.descendantFocusability = ViewGroup.FOCUS_BLOCK_DESCENDANTS
                    // Chromium keeps page scale across reparenting. Give the priming document
                    // a window-sized viewport so the first visible layout starts at normal zoom.
                    context.findViewById<ViewGroup>(android.R.id.content).addView(it, 0,
                        FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
                    staging = it
                }
                val page = MiniRPWebViews.openUi(context, if (tool) MiniRPWebViews.Surface.Tool else MiniRPWebViews.Surface.Reply, prepare = true)
                host.addView(page, ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
                spare[tool] = page
            }
            if (spare.size < 2) handler.postDelayed(replenish, 750)
            false
        }
        pending = idle
        queue.addIdleHandler(idle)
    }

    fun take(tool: Boolean): OpenUiPage? {
        val page = spare.remove(tool)
        if (page != null) {
            staging?.removeView(page)
            pending?.let(queue::removeIdleHandler)
            pending = null
            handler.removeCallbacks(replenish)
            handler.postDelayed(replenish, 750)
        }
        if (page?.failed == true) { page.destroy(); return null }
        return page
    }

    fun stop() {
        active = false
        pending?.let(queue::removeIdleHandler)
        pending = null
        handler.removeCallbacks(replenish)
        staging?.let { host -> host.removeAllViews(); (host.parent as? ViewGroup)?.removeView(host) }
        staging = null
        spare.values.forEach { it.destroy() }
        spare.clear()
    }
}
