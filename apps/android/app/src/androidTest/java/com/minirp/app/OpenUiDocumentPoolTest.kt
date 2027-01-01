package com.minirp.app

import android.webkit.WebView
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.click
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performScrollToKey
import com.minirp.app.ui.OpenUiDocument
import com.minirp.app.ui.OpenUiPage
import com.minirp.app.ui.OpenUiPool
import com.minirp.app.ui.OpenUiPreview
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.openUiPool
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class OpenUiDocumentPoolTest : OpenUiRendererFixture() {
    @Test
    fun scrollingPastAnotherCardKeepsTheLoadedDocumentAndFormState() {
        val program =
            """
            root = Col([Title("Trip calculator", "lg"), Button("Add a day", @Set(%days, %days + 1)), Text("Days " + %days)])
            %days = 2
            """
                .trimIndent()
                .replace('%', '$')
        val blocks = buildList {
            add(TraceBlock("other", openUi = "root = Col([Title(\"Another card\", \"lg\")])"))
            repeat(60) { add(TraceBlock("message-$it", content = "Message $it", user = true)) }
            add(TraceBlock("trip", openUi = program))
        }
        val scroll = LazyListState(firstVisibleItemIndex = Int.MAX_VALUE)
        compose.setContent { MaterialExpressiveTheme { TraceLog(blocks, false, list = scroll) } }
        compose.waitUntil(15_000) { textContains("Trip calculator") }
        click("Add a day")
        compose.waitUntil(5_000) { textContains("Days 3") }
        assertEquals("true", js("window.retainedDocument = true"))
        val transcript = compose.onNodeWithTag("transcript")
        transcript.performScrollToKey("open-ui:other")
        compose.runOnIdle {
            val visibleKeys = scroll.layoutInfo.visibleItemsInfo.map { it.key }
            assertTrue(visibleKeys.toString(), "open-ui:other" in visibleKeys)
            assertTrue(visibleKeys.toString(), "open-ui:trip" !in visibleKeys)
        }
        val otherRendered = "document.body.innerText.includes('Another card')"
        runCatching { compose.waitUntil(8_000) { js(otherRendered, cardId = "other") == "true" } }
            .getOrElse { failure ->
                val summary = "[location.href,document.readyState,document.body?.innerText]"
                throw AssertionError(
                    "Other card: ${js(summary, cardId = "other")}. First WebView: ${js(summary)}",
                    failure,
                )
            }
        assertEquals("false", js("window.retainedDocument === true", cardId = "other"))
        transcript.performScrollToKey("open-ui:trip")
        compose.waitUntil(5_000) { textContains("Days 3", cardId = "trip") }
        assertEquals("true", js("window.retainedDocument === true", cardId = "trip"))
        click("Add a day", cardId = "trip")
        compose.waitUntil(5_000) { textContains("Days 4", cardId = "trip") }
    }

    @Test
    fun denseTranscriptsShareDocumentsAcrossScreensWithIsolatedScopes() {
        val screen = mutableStateOf("conversation")
        fun blocks(label: String) = buildList {
            repeat(12) { index ->
                add(TraceBlock("dense-$index", openUi = "root = Title(\"$label card $index\", \"lg\")"))
                repeat(8) { add(TraceBlock("dense-gap-$index-$it", content = "Previous message", user = true)) }
            }
        }
        val conversation = blocks("Conversation")
        val history = blocks("History")
        val settings = blocks("Settings")
        compose.runOnIdle { compose.activity.openUiPool.trim() }
        compose.setContent {
            MaterialExpressiveTheme {
                androidx.compose.runtime.key(screen.value) {
                    val (list, scope) = when (screen.value) {
                        "history" -> history to "history-fixture"
                        "settings" -> settings to "settings-fixture"
                        else -> conversation to "conversation-fixture"
                    }
                    TraceLog(list, false, list = androidx.compose.foundation.lazy.rememberLazyListState(),
                        openUiScope = listOf(scope))
                }
            }
        }
        val transcript = compose.onNodeWithTag("transcript")
        fun scrollTo(index: Int, label: String) {
            transcript.performScrollToKey("open-ui:dense-$index")
            compose.waitUntil(10_000) { textContains("$label card $index", cardId = "dense-$index") }
        }
        for (index in 0..11) scrollTo(index, "Conversation")
        assertEquals("true", js("window.transcriptLease = true", cardId = "dense-11"))
        compose.runOnIdle { screen.value = "history" }
        scrollTo(11, "History")
        assertEquals("false", js("window.transcriptLease === true", cardId = "dense-11"))
        compose.runOnIdle { screen.value = "settings" }
        scrollTo(11, "Settings")
        compose.runOnIdle { screen.value = "conversation" }
        scrollTo(11, "Conversation")
        assertEquals("true", js("window.transcriptLease === true", cardId = "dense-11"))
    }

    @Test
    fun sharedPoolRecyclesAfterTenDetachedViewsAndReclaimsIdleMemory() {
        val pool = OpenUiPool()
        val surface = MiniRPWebViews.Surface.Reply
        fun document(index: Int) = OpenUiDocument(listOf("pool-fixture"), index.toString(), surface)
        compose.runOnIdle {
            val context = compose.activity
            val pages = List(12) { pool.acquire(context, surface, document(it)) }
            val checkedOut = mutableListOf<OpenUiPage>()
            try {
                pages.forEachIndexed { index, page -> pool.release(page, surface, document(index)) }
                val replacement = pool.acquire(context, surface, document(20)).also(checkedOut::add)
                assertTrue(replacement === pages[2])
                assertTrue(replacement.url.orEmpty().contains("document=1") || !replacement.hasDocumentContent)
                val retained = pool.acquire(context, surface, document(11)).also(checkedOut::add)
                assertTrue(retained === pages[11])
                pool.trim()
                val fresh = pool.acquire(context, surface, document(3)).also(checkedOut::add)
                assertTrue(pages.none { it === fresh })
            } finally {
                checkedOut.forEach { it.destroy() }
                pool.trim()
            }
        }
    }

    @Test
    fun offlinePreviewsProduceDistinctTextAndImagesAfterReusingTheView() {
        val activity = compose.activity
        val window = activity.findViewById<android.widget.FrameLayout>(android.R.id.content)
        val preview = OpenUiPreview(activity) { window }
        compose.setContent { androidx.compose.material3.Text("Preview fixture") }
        compose.runOnIdle { activity.openUiPool.trim() }
        val results = runBlocking {
            listOf("First isolated preview", "Second isolated preview").map { title ->
                preview.render(JSONObject().put("open_ui", "root = Title(\"$title\", \"lg\")")
                    .put("capture_image", true).put("width", 320))
            }
        }
        for ((index, result) in results.withIndex()) {
            assertTrue(result.toString(), result.getBoolean("rendered"))
            assertTrue(result.toString(), result.getJSONObject("screenshot").getBoolean("captured"))
            assertEquals(if (index == 0) "First isolated preview" else "Second isolated preview",
                result.getJSONObject("view").getString("text"))
        }
        assertTrue(results[0].getString("image_base64") != results[1].getString("image_base64"))
    }
}
