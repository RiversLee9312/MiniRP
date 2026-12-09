package com.minirp.app.ui

import com.minirp.app.MiniRPWebViews.Surface as WebSurface
import android.content.Context
import android.os.Handler
import android.os.Looper
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.widget.FrameLayout
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.animation.core.*
import androidx.compose.ui.viewinterop.AndroidView
import org.json.JSONObject

internal class OpenUiPageCache(private val scope: List<String>) {
    private val visible = mutableMapOf<String, OpenUiPage>()

    fun document(id: String, surface: WebSurface) = OpenUiDocument(scope, id, surface)
    fun showing(id: String, page: OpenUiPage) { visible[id] = page }
    fun hidden(id: String, page: OpenUiPage) { visible.remove(id, page) }

    fun park(id: String) {
        (visible[id]?.parent as? OpenUiSlot)?.unbind()
    }
}

internal fun openUiCacheKey(id: String, toolPresentation: Boolean): String =
    if (toolPresentation) "tool:$id" else "reply:$id"

internal class OpenUiSlot(context: Context) : FrameLayout(context) {
    private class Binding(
        val key: String,
        val cache: OpenUiPageCache?,
        val page: OpenUiPage,
        val surface: WebSurface,
        var onMessage: (JSONObject) -> Unit,
    )

    private val main = Handler(Looper.getMainLooper())
    private var previewOnly = false
    private val normalFocusability = descendantFocusability
    private var bound: Binding? = null
    private val messages = mutableListOf<JSONObject>()
    private var pendingHeight: JSONObject? = null
    private var scheduled = false
    private val publish = Runnable {
        scheduled = false
        val binding = bound ?: return@Runnable
        val height = pendingHeight
        val batch = messages.toList()
        pendingHeight = null
        messages.clear()
        // AndroidView.update can run during lazy-list measurement. Replay and
        // resize after layout returns, and drop callbacks from released holders.
        if (height != null) binding.onMessage(height)
        for (message in batch) {
            if (bound !== binding) break
            binding.onMessage(message)
        }
    }

    fun setPreviewOnly(value: Boolean) {
        if (previewOnly == value) return
        previewOnly = value
        if (value) findFocus()?.clearFocus()
        descendantFocusability = if (value) ViewGroup.FOCUS_BLOCK_DESCENDANTS else normalFocusability
        importantForAccessibility = if (value) View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS
            else View.IMPORTANT_FOR_ACCESSIBILITY_AUTO
    }

    override fun dispatchTouchEvent(event: MotionEvent): Boolean =
        !previewOnly && super.dispatchTouchEvent(event)

    fun bind(
        id: String,
        expanded: Boolean,
        pages: OpenUiPageCache?,
        toolPresentation: Boolean,
        onMessage: (JSONObject) -> Unit,
    ): OpenUiPage {
        val cacheKey = openUiCacheKey(id, toolPresentation)
        val existing = bound
        if (existing != null && existing.key == cacheKey && existing.cache === pages) {
            existing.onMessage = onMessage
            return existing.page
        }
        unbind()
        val surface = if (toolPresentation) WebSurface.Tool else WebSurface.Reply
        val page = context.openUiPool.acquire(context, surface, pages?.document(cacheKey, surface))
        pages?.showing(cacheKey, page)
        page.isVerticalScrollBarEnabled = expanded
        page.tag = id
        val binding = Binding(cacheKey, pages, page, surface, onMessage)
        bound = binding
        addView(page, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT))
        var replaying = true
        page.attach { message ->
            if (bound !== binding) return@attach
            when (message.optString("type")) {
                "height", "rendered", "error" -> {
                    if (message.optString("type") == "height") pendingHeight = message else messages.add(message)
                    if (!scheduled) {
                        scheduled = true
                        main.post(publish)
                    }
                }
                "state" -> {
                    // Live form changes must be saved before a following action
                    // closes the view. Cached state can replay during attachment.
                    if (replaying) main.post {
                        if (bound === binding) binding.onMessage(message)
                    } else binding.onMessage(message)
                }
                else -> binding.onMessage(message)
            }
        }
        replaying = false
        return page
    }

    fun unbind() {
        val binding = bound ?: return
        bound = null
        main.removeCallbacks(publish)
        pendingHeight = null
        messages.clear()
        scheduled = false
        val page = binding.page
        page.detach()
        removeView(page)
        binding.cache?.hidden(binding.key, page)
        context.openUiPool.release(page, binding.surface, binding.cache?.document(binding.key, binding.surface))
    }
}
