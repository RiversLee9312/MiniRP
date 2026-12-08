package com.minirp.app.ui

import com.minirp.app.MiniRPWebViews.Surface
import android.app.Activity
import android.os.Handler
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import android.os.Looper
import android.os.MessageQueue
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewStartUpConfig
import java.util.concurrent.ForkJoinPool

/** Prime one spare at a time, using the same capacity as detached cards. */
internal class OpenUiWarmPool(private val context: Activity) {
    private val pool = context.openUiPool
    private val handler = Handler(Looper.getMainLooper())
    private val replenish = Runnable { schedule() }
    private var staging: FrameLayout? = null
    private val queue = Looper.getMainLooper().queue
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
        if (!active || !supported || pending != null || nextSurface() == null) return
        val idle = MessageQueue.IdleHandler {
            pending = null
            val surface = nextSurface()
            if (active && surface != null) {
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
                presetTrace("OpenUI prime spare WebView") { pool.prime(host, surface) }
            }
            if (nextSurface() != null) handler.postDelayed(replenish, 750)
            false
        }
        pending = idle
        queue.addIdleHandler(idle)
    }

    private fun nextSurface() = if (pool.canPrime(Surface.Reply)) Surface.Reply
        else Surface.Tool.takeIf(pool::canPrime)

    fun stop() {
        active = false
        pending?.let(queue::removeIdleHandler)
        pending = null
        handler.removeCallbacks(replenish)
        staging?.let { host -> pool.dismissStaging(host); (host.parent as? ViewGroup)?.removeView(host) }
        staging = null
    }
}
