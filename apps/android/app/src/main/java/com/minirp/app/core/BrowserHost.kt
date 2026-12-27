package com.minirp.app.core

import android.annotation.SuppressLint
import com.minirp.app.MiniRPWebViews
import com.minirp.app.data.WebUrl
import android.content.Context
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import kotlin.coroutines.resume
import kotlinx.coroutines.*
import org.json.JSONObject
import org.json.JSONTokener

/**
 * Disposable WebViews expose fixed semantic operations, never arbitrary model-supplied code.
 * Android uses the application's shared WebView profile, not an isolated browser profile,
 * so runtime configuration reports browser_isolated_profile=false and Search uses API mode.
 */
class BrowserHost(private val context: Context) : AutoCloseable {
    private val pages = mutableMapOf<String, WebView>()
    private val script by lazy {
        context.assets.open("browser.js").bufferedReader().use { it.readText() }
    }
    private val turndown by lazy {
        context.assets.open("turndown.js").bufferedReader().use { it.readText() }
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun page(job: String): WebView =
        pages.getOrPut(job) {
            MiniRPWebViews.browser(context).apply {
                layout(0, 0, 1280, 900)
                webViewClient =
                    object : WebViewClient() {
                        override fun shouldOverrideUrlLoading(
                            view: WebView,
                            request: WebResourceRequest,
                        ): Boolean = request.url.scheme !in setOf("http", "https")
                    }
            }
        }

    private suspend fun evaluate(view: WebView, source: String): String =
        withContext(Dispatchers.Main.immediate) {
            suspendCancellableCoroutine { continuation ->
                view.evaluateJavascript(source) { result -> continuation.resume(result) }
            }
        }.let { result -> (JSONTokener(result).nextValue() as? String) ?: result }

    suspend fun execute(event: JSONObject): JSONObject =
        withContext(Dispatchers.IO) {
            withTimeout(120_000) {
                val job = event.getString("job")
                val tool = event.getString("tool")
                if (tool == "browser_close") {
                    withContext(Dispatchers.Main.immediate) { pages.remove(job)?.destroy() }
                    return@withTimeout JSONObject().put("closed", true)
                }
                val args = event.optJSONObject("arguments") ?: JSONObject()
                val address = if (tool == "browser_navigate") {
                    requireNotNull(WebUrl.read(args.optJSONObject("url"))) { "Expected a web URL object." }
                } else null
                val view = withContext(Dispatchers.Main.immediate) { page(job) }
                when (tool) {
                    "browser_navigate" -> {
                        withContext(Dispatchers.Main.immediate) { view.loadUrl(requireNotNull(address).href) }
                        delay(500)
                        for (attempt in 0 until 80) {
                            if (evaluate(view, "document.readyState") == "complete") break
                            delay(100)
                        }
                    }
                    "browser_wait" -> delay(args.optInt("seconds", 1).coerceIn(1, 10) * 1000L)
                }
                evaluate(view, script)
                val result = if (tool == "capture_page") {
                    evaluate(view, turndown)
                    evaluate(view, "JSON.stringify(window.minirp.startWait())")
                    var readiness: JSONObject? = null
                    val waitStarted = System.nanoTime()
                    while (readiness == null) {
                        val state = evaluate(view, "JSON.stringify(window.minirp.waitState())")
                        if (state.isNotBlank() && state != "null") readiness = JSONObject(state)
                        else if (System.nanoTime() - waitStarted > 7_000_000_000L) {
                            readiness = JSONObject().put("stable", false).put("timed_out", true)
                        } else {
                            delay(100)
                        }
                    }
                    val metadata = JSONObject(
                        evaluate(view, "JSON.stringify(window.minirp.capture(${readiness.toString()}))")
                    )
                    val body = StringBuilder()
                    var offset = 0
                    val length = metadata.getInt("length")
                    while (offset < length) {
                        body.append(
                            evaluate(
                                view,
                                "window.minirp.content.slice($offset,${offset + 16000})",
                            )
                        )
                        offset += 16000
                    }
                    metadata.put("content", body.toString())
                    metadata.optJSONArray("frame_errors")?.let { frames ->
                        for (index in 0 until frames.length()) {
                            frames.optJSONObject(index)?.let { frame ->
                                frame.put("url", WebUrl.parse(frame.optString("url"))?.toJson() ?: JSONObject.NULL)
                            }
                        }
                    }
                    metadata
                } else {
                    val json = JSONObject.quote(args.toString())
                    JSONObject(
                        evaluate(
                            view,
                            "JSON.stringify(window.minirp.perform(${JSONObject.quote(tool)},JSON.parse($json)))",
                        )
                    )
                }
                result.put("url", WebUrl.parse(result.optString("url"))?.toJson() ?: JSONObject.NULL)
            }
        }

    override fun close() {
        pages.values.forEach(WebView::destroy)
        pages.clear()
    }
}
