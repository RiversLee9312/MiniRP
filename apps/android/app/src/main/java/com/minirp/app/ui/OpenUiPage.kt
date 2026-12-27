package com.minirp.app.ui

import com.minirp.app.MiniRPWebViews
import android.content.Context
import android.graphics.RectF
import android.net.Uri
import android.view.MotionEvent
import android.view.ViewConfiguration
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.animation.core.*
import androidx.compose.ui.graphics.Color
import androidx.webkit.WebViewAssetLoader
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import java.io.ByteArrayInputStream
import java.io.InputStream
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import kotlin.math.abs

internal class OpenUiPage(
    context: Context,
    var ownsVerticalScroll: Boolean,
    private val offline: Boolean = false,
    private val toolPresentation: Boolean = false,
    private val prepare: Boolean = false,
) : WebView(context) {
    var previewOnly = false
    private var ready = false
    private var latest = ""
    private var initialState: JSONObject? = null
    private var height: JSONObject? = null
    private var status: JSONObject? = null
    private var pendingState: JSONObject? = null
    private var pendingPreviewError: JSONObject? = null
    private var document = 0
    private var rendererGone = false
    private val frameAssembler = OpenUiFrameAssembler()
    private var previewInvocation: String? = null
    private var previewFailed = false
    private data class MediaReader(val document: Int, val open: suspend (String) -> Pair<String, InputStream>?)
    private data class ScrollRegion(val bounds: RectF, val horizontal: Boolean, val vertical: Boolean)
    private var scrollRegions: List<ScrollRegion> = emptyList()
    private val touchSlop = ViewConfiguration.get(context).scaledTouchSlop
    private var downX = 0f
    private var downY = 0f
    private var canPanHorizontally = false
    private var canPanVertically = false
    private var holdingGesture = false
    private var directionDecided = false
    var callback: ((JSONObject) -> Unit)? = null
    @Volatile private var mediaReader: MediaReader? = null
    val hasDocumentContent: Boolean get() = latest.isNotEmpty()
    val failed: Boolean
        get() = rendererGone || status?.optString("type").let { it == "error" || it == "page_error" }

    private val assetLoader =
        WebViewAssetLoader.Builder()
            .setDomain("minirp-ui.invalid")
            .addPathHandler("/assets/", WebViewAssetLoader.AssetsPathHandler(context.applicationContext))
            .build()

    init {
        MiniRPWebViews.configure(this)
        settings.useWideViewPort = true
        setBackgroundColor(android.graphics.Color.TRANSPARENT)
        isVerticalScrollBarEnabled = ownsVerticalScroll
        webViewClient =
            object : WebViewClient() {
                override fun onPageCommitVisible(view: WebView, url: String) {
                    if (Uri.parse(url).getQueryParameter("document") == document.toString()) alpha = 1f
                }

                override fun onPageFinished(view: WebView, url: String) {
                    if (document > 0 && Uri.parse(url).getQueryParameter("document") == document.toString()) clearHistory()
                }

                override fun shouldOverrideUrlLoading(
                    view: WebView,
                    request: WebResourceRequest,
                ): Boolean = true

                override fun shouldInterceptRequest(
                    view: WebView,
                    request: WebResourceRequest,
                ): WebResourceResponse? {
                    val uri = request.url
                    if (toolPresentation) {
                        val local = uri.scheme == "https" && uri.authority == "minirp-ui.invalid" &&
                            request.method == "GET" && ToolResources.matches(uri.encodedPath.orEmpty())
                        return if (local) assetLoader.shouldInterceptRequest(uri) ?: unavailable() else unavailable()
                    }
                    if (uri.scheme == "https" && uri.authority == "minirp-ui.invalid" &&
                        uri.encodedPath.orEmpty().startsWith(AssetResourcePath)) {
                        val url = Uri.decode(uri.encodedPath.orEmpty().removePrefix(AssetResourcePath))
                        val reader = mediaReader
                        if (request.isForMainFrame || request.method != "GET" || !isDisplayAssetUrl(url) ||
                            reader == null || uri.getQueryParameter("document") != reader.document.toString())
                            return unavailable()
                        val media = runCatching { runBlocking { reader.open(url) } }.getOrNull() ?: return unavailable()
                        return WebResourceResponse(media.first, null, 200, "OK",
                            mapOf("Cache-Control" to "no-store", "X-Content-Type-Options" to "nosniff"), media.second)
                    }
                    return assetLoader.shouldInterceptRequest(uri) ?: if (offline) unavailable() else null
                }

                override fun onReceivedError(
                    view: WebView,
                    request: WebResourceRequest,
                    error: WebResourceError,
                ) {
                    if (request.isForMainFrame && request.url.getQueryParameter("document") == document.toString()) pageError()
                }

                override fun onRenderProcessGone(
                    view: WebView,
                    detail: RenderProcessGoneDetail,
                ): Boolean {
                    rendererGone = true
                    pageError()
                    return true
                }
            }
        WebViewCompat.addWebMessageListener(this, "MiniRPSurface", setOf(Origin)) {
            _,
            message,
            source,
            isMainFrame,
            _ ->
            if (!isMainFrame || source.toString().trimEnd('/') != Origin)
                return@addWebMessageListener
            val text = message.data ?: return@addWebMessageListener
            if (text.length > OpenUiWebMessageLimit) {
                failPreview(
                    "preview-frame-limit",
                    "A preview message exceeded the $OpenUiWebMessageLimit-character WebView message limit.",
                )
                return@addWebMessageListener
            }
            val event = try {
                JSONObject(text)
            } catch (_: Exception) {
                if (previewInvocation != null)
                    failPreview("preview-frame-invalid", "An Android preview message was not valid JSON.")
                return@addWebMessageListener
            }
            if (event.optString("document") != document.toString()) return@addWebMessageListener
            if (event.optString("type") == OpenUiFrameType) {
                acceptFrame(event, text.length)
                return@addWebMessageListener
            }
            if (event.has("previewInvocation") && event.optString("previewInvocation") != previewInvocation)
                return@addWebMessageListener
            dispatch(event)
        }
        loadDocument()
    }

    private fun dispatch(event: JSONObject) {
        when (event.optString("type")) {
            "ready" -> {
                ready = true
                if (prepare && latest.isEmpty()) {
                    evaluateJavascript("""window.renderOpenUi({prepare:true, program:'root = Text("")', theme:{}})""", null)
                } else sendLatest()
            }
            "height" -> if (latest.isNotEmpty()) receive(event)
            "rendered", "error" -> receive(event)
            else -> if (!toolPresentation) receive(event)
        }
    }

    private fun acceptFrame(event: JSONObject, frameChars: Int) {
        val invocation = previewInvocation ?: return
        if (previewFailed || event.optString("previewInvocation") != invocation) return
        val data = event.opt("data") as? String
        if (data == null) {
            failPreview("preview-frame-invalid", "A preview frame omitted its data.")
            return
        }
        val result = try {
            frameAssembler.accept(
                event.optString("stream"),
                event.optInt("index", -1),
                event.optInt("total", -1),
                data,
                frameChars,
            )
        } catch (_: OutOfMemoryError) {
            OpenUiFrameResult.Rejected("resource_exhausted", "The preview result could not be assembled in memory.")
        }
        when (result) {
            OpenUiFrameResult.Pending -> Unit
            is OpenUiFrameResult.Complete -> {
                val message = try {
                    JSONObject(result.message)
                } catch (_: OutOfMemoryError) {
                    failPreview("resource_exhausted", "The preview result could not be assembled in memory.")
                    return
                } catch (_: Exception) {
                    null
                }
                if (message == null) {
                    failPreview("preview-frame-invalid", "The reassembled preview result is not valid JSON.")
                    return
                }
                if (message.optString("document") != document.toString() ||
                    message.optString("previewInvocation") != invocation
                ) {
                    failPreview("preview-frame-scope", "The reassembled preview result is outside the active preview invocation.")
                    return
                }
                if (message.optString("type") != "preview_result") {
                    failPreview("preview-frame-scope", "Only the authorized preview result may use framed delivery.")
                    return
                }
                dispatch(message)
            }
            is OpenUiFrameResult.Rejected -> failPreview(result.code, result.message)
        }
    }

    private fun failPreview(code: String, message: String) {
        val invocation = previewInvocation ?: return
        if (previewFailed) return
        previewFailed = true
        frameAssembler.reset()
        val event = JSONObject()
            .put("type", "preview_error")
            .put("code", code)
            .put("message", message)
            .put("document", document.toString())
            .put("previewInvocation", invocation)
        if (callback != null) callback?.invoke(event) else pendingPreviewError = event
    }

    fun replaceDocument() {
        stopLoading()
        document++
        ready = false
        latest = ""
        initialState = null
        pendingState = null
        pendingPreviewError = null
        previewInvocation = null
        previewFailed = false
        frameAssembler.reset()
        height = null
        status = null
        scrollRegions = emptyList()
        releaseGesture()
        mediaReader = null
        clearFocus()
        scrollTo(0, 0)
        alpha = 0f
        loadDocument()
    }

    private fun loadDocument() {
        val entry = if (toolPresentation) "tool.html" else "index.html"
        loadUrl("$Origin/assets/openui/$entry?document=$document")
    }

    fun setMediaReader(open: (suspend (String) -> Pair<String, InputStream>?)?) {
        mediaReader = open?.let { MediaReader(document, it) }
    }

    fun attach(onMessage: (JSONObject) -> Unit) {
        callback = onMessage
        onResume()
        height?.let(onMessage)
        status?.let(onMessage)
        pendingState?.let(onMessage)
        pendingState = null
        pendingPreviewError?.let(onMessage)
        pendingPreviewError = null
    }

    fun detach() {
        releaseGesture()
        callback = null
        previewInvocation = null
        previewFailed = false
        pendingPreviewError = null
        frameAssembler.reset()
        mediaReader = null
        clearFocus()
        onPause()
    }

    private fun unavailable() = WebResourceResponse(
        "text/plain", "utf-8", 403, "Asset unavailable", emptyMap(),
        ByteArrayInputStream(ByteArray(0)),
    )

    private fun pageError() {
        frameAssembler.reset()
        receive(JSONObject().put("type", if (offline) "page_error" else "error"))
    }

    private fun receive(event: JSONObject) {
        when (event.optString("type")) {
            "height" -> {
                height = event
                scrollRegions = event.scrollBounds()
            }
            "rendered",
            "error", "page_error" -> status = event
            "state" -> if (callback == null) pendingState = event
        }
        callback?.invoke(event)
    }

    fun render(payload: String, previewInvocation: String? = null, restore: () -> String?) {
        this.previewInvocation = previewInvocation
        previewFailed = false
        frameAssembler.reset()
        if (latest == payload) return
        if (latest.isEmpty()) {
            initialState = restore()?.let { runCatching { JSONObject(it) }.getOrNull() }
        }
        latest = payload
        sendLatest()
    }

    override fun dispatchTouchEvent(event: MotionEvent): Boolean {
        if (event.actionMasked == MotionEvent.ACTION_DOWN) {
            downX = event.x
            downY = event.y
            val regions = scrollRegions.filter { it.bounds.contains(downX, downY) }
            canPanHorizontally = regions.any { it.horizontal }
            canPanVertically = ownsVerticalScroll || regions.any { it.vertical }
            if (previewOnly && !canPanHorizontally && !canPanVertically) return false
            directionDecided = ownsVerticalScroll
            holdingGesture = canPanHorizontally || canPanVertically
            if (holdingGesture) parent?.requestDisallowInterceptTouchEvent(true)
        } else if (event.actionMasked == MotionEvent.ACTION_MOVE && holdingGesture && !directionDecided) {
            val dx = abs(event.x - downX)
            val dy = abs(event.y - downY)
            if (maxOf(dx, dy) > touchSlop) {
                directionDecided = true
                if (if (dx > dy) !canPanHorizontally else !canPanVertically) releaseGesture()
            }
        }
        val handled = super.dispatchTouchEvent(event)
        if (!handled || event.actionMasked == MotionEvent.ACTION_UP || event.actionMasked == MotionEvent.ACTION_CANCEL)
            releaseGesture()
        return handled
    }

    private fun releaseGesture() {
        if (holdingGesture) parent?.requestDisallowInterceptTouchEvent(false)
        holdingGesture = false
    }

    private fun JSONObject.scrollBounds(): List<ScrollRegion> {
        val regions = optJSONArray("scrollRegions") ?: return emptyList()
        return (0 until regions.length().coerceAtMost(64)).mapNotNull { index ->
            val bounds = regions.optJSONArray(index) ?: return@mapNotNull null
            val left = bounds.optDouble(0).toFloat()
            val top = bounds.optDouble(1).toFloat()
            val right = bounds.optDouble(2).toFloat()
            val bottom = bounds.optDouble(3).toFloat()
            if (listOf(left, top, right, bottom).any { !it.isFinite() } || right <= left || bottom <= top) null
            else ScrollRegion(RectF(left, top, right, bottom), bounds.optBoolean(4), bounds.optBoolean(5))
        }
    }

    private fun sendLatest() {
        if (!ready || latest.isEmpty()) return
        val payload = initialState?.let { JSONObject(latest).put("initialState", it).toString() }
        initialState = null
        val argument =
            JSONObject.quote(payload ?: latest)
                .replace("\u2028", "\\u2028")
                .replace("\u2029", "\\u2029")
        evaluateJavascript("window.renderOpenUi(JSON.parse($argument));", null)
    }

    companion object {
        private const val Origin = "https://minirp-ui.invalid"
        private const val AssetResourcePath = "/asset-resource/"
        private val ToolResources = Regex("/assets/openui/(?:tool\\.html|surface\\.(?:css|js)|[a-zA-Z0-9_-]+\\.(?:woff2?|ttf))")

        fun isSupported() = WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)
    }
}
