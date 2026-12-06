package com.minirp.app.ui

import android.content.Context
import android.content.MutableContextWrapper
import android.view.ViewGroup
import com.minirp.app.MiniRPApplication
import com.minirp.app.MiniRPWebViews
import com.minirp.app.MiniRPWebViews.Surface

internal val Context.openUiPool: OpenUiPool
    get() = (applicationContext as MiniRPApplication).openUiPool

internal data class OpenUiDocument(val scope: List<String>, val id: String, val surface: Surface)

/** The application owns this pool. Only the main thread lends or returns views. */
internal class OpenUiPool {
    private data class Entry(val document: OpenUiDocument?, val surface: Surface, val page: OpenUiPage)
    private val idle = ArrayDeque<Entry>()
    private var inUse = 0

    fun acquire(context: Context, surface: Surface, document: OpenUiDocument? = null): OpenUiPage {
        val cached = if (document == null) null else take { it.document == document }
        val spare = cached ?: take { it.document == null && it.surface == surface }
        val recycled = if (spare == null && idle.size + inUse >= Capacity) take { it.surface == surface } else null
        val page = spare ?: recycled ?: create(context, surface)
        (page.context as MutableContextWrapper).baseContext = context
        if (recycled != null || cached == null && page.hasDocumentContent) page.replaceDocument()
        inUse++
        return page
    }

    fun release(page: OpenUiPage, surface: Surface, document: OpenUiDocument? = null) {
        inUse--
        if (page.failed) {
            page.destroy()
            return
        }
        if (document != null) take { it.document == document }?.destroy()
        (page.context as MutableContextWrapper).baseContext = page.context.applicationContext
        idle.addLast(Entry(document, surface, page))
        while (idle.size > Capacity) remove(idle.removeFirst()).destroy()
    }

    fun canPrime(surface: Surface): Boolean =
        idle.size < Capacity && idle.none { it.document == null && it.surface == surface }

    fun prime(host: ViewGroup, surface: Surface) {
        if (!canPrime(surface)) return
        val page = create(host.context, surface, prepare = true)
        host.addView(page, ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
        idle.addLast(Entry(null, surface, page))
    }

    fun takePrepared(surface: Surface): OpenUiPage? =
        take { it.document == null && it.surface == surface }

    fun dismissStaging(host: ViewGroup) {
        for (entry in idle) {
            if (entry.page.parent === host) {
                remove(entry)
                entry.page.onPause()
                (entry.page.context as MutableContextWrapper).baseContext = host.context.applicationContext
            }
        }
    }

    fun trim() {
        while (idle.isNotEmpty()) remove(idle.removeFirst()).destroy()
    }

    private inline fun take(matches: (Entry) -> Boolean): OpenUiPage? {
        val iterator = idle.iterator()
        while (iterator.hasNext()) {
            val item = iterator.next()
            if (!matches(item) && !item.page.failed) continue
            iterator.remove()
            val page = remove(item)
            if (!page.failed) return page
            page.destroy()
        }
        return null
    }

    private fun create(context: Context, surface: Surface, prepare: Boolean = false) =
        MiniRPWebViews.openUi(MutableContextWrapper(context), surface, prepare)

    private fun remove(entry: Entry) = entry.page.also { (it.parent as? ViewGroup)?.removeView(it) }

    companion object {
        const val Capacity = 10
    }
}
