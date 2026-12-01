package com.minirp.app

import android.annotation.SuppressLint
import android.content.Context
import android.webkit.WebSettings
import android.webkit.WebView
import com.minirp.app.ui.OpenUiPage

/** Construction policy is shared; each owner retains documents only within its own scope. */
internal object MiniRPWebViews {
    enum class Surface { Reply, Tool, OfflinePreview }

    fun openUi(context: Context, surface: Surface, prepare: Boolean = false) =
        OpenUiPage(context, false, offline = surface == Surface.OfflinePreview,
            toolPresentation = surface == Surface.Tool, prepare = prepare)

    fun browser(context: Context) = WebView(context).apply {
        configure(this)
        settings.domStorageEnabled = true
        settings.cacheMode = WebSettings.LOAD_NO_CACHE
        settings.setGeolocationEnabled(false)
        settings.userAgentString = settings.userAgentString.replace("; wv", "")
    }

    fun crypto(context: Context) = WebView(context).apply {
        configure(this)
        settings.blockNetworkLoads = true
    }

    @SuppressLint("SetJavaScriptEnabled")
    fun configure(view: WebView) {
        view.settings.apply {
            javaScriptEnabled = true
            allowFileAccess = false
            allowContentAccess = false
            javaScriptCanOpenWindowsAutomatically = false
            setSupportMultipleWindows(false)
        }
    }
}
