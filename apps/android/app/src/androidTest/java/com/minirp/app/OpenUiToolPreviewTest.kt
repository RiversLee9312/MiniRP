package com.minirp.app

import android.view.KeyEvent
import android.view.View
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.Clipboard
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.click
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.decodeBlock
import com.minirp.app.ui.withToolTraceMetadata
import java.util.concurrent.atomic.AtomicReference
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class OpenUiToolPreviewTest : OpenUiRendererFixture() {
    @Test
    fun toolTraceUsesTheReadOnlySurfaceAndFallsBackForUnsupportedComponents() {
        val raw = """{"raw":"The original arguments"}"""
        val program = "root = Col([Title(\$title, \"md\"), Text(\$data.summary)])"
        fun presentation(title: String, summary: String) = JSONObject().put("program", program).put("title", title)
            .put("state", JSONObject().put("title", title).put("data", JSONObject().put("summary", summary)))
        val tool = mutableStateOf(decodeBlock(JSONObject()
            .put("id", "fixture-tool").put("tool", "fixture_tool")
            .put("tool_title", "Calendar settings").put("skill_title", "Preset editing")
            .put("arguments", raw).put("result", """{"raw":"Raw result fallback"}""")
            .put("tool_arguments_ui", presentation("Structured input", "Bound tool state"))
            .put("tool_result_ui", JSONObject().put("program", """root = Link("Unsupported link", "https://example.invalid")"""))))
        val copied = AtomicReference<String?>()
        compose.setContent {
            MaterialExpressiveTheme {
                val clipboard = LocalClipboard.current
                val testClipboard = remember(clipboard) {
                    object : Clipboard by clipboard {
                        override suspend fun setClipEntry(clipEntry: ClipEntry?) {
                            copied.set(clipEntry?.clipData?.getItemAt(0)?.text?.toString())
                        }
                    }
                }
                CompositionLocalProvider(LocalClipboard provides testClipboard) {
                    TraceLog(listOf(TraceBlock("fixture-thought", reasoning = "Fixture thought"), tool.value), expandThoughts = true)
                }
            }
        }
        compose.onNodeWithText("Preset editing").assertIsDisplayed()
        compose.onNodeWithText("Calendar settings").performClick()
        val argumentView = "fixture-tool:trace-arguments"
        compose.waitUntil(15_000) { textContains("Bound tool state", cardId = argumentView) }
        assertEquals("\"/assets/openui/tool.html\"", js("location.pathname", cardId = argumentView))
        assertEquals("true", js(
            """document.querySelector('meta[http-equiv="Content-Security-Policy"]').content.includes("connect-src 'none'")""",
            cardId = argumentView,
        ))
        compose.onNodeWithText("The original arguments", substring = true).assertDoesNotExist()
        val fallback = compose.onNodeWithText("Raw result fallback", substring = true)
        compose.waitUntil(15_000) { fallback.isDisplayed() }
        compose.onNodeWithTag("trace-copy:arguments").performClick()
        compose.waitUntil(5_000) { copied.get() == raw }
        compose.onNodeWithTag("trace-copy:result").assertIsDisplayed()

        compose.runOnIdle {
            tool.value = tool.value.withToolTraceMetadata(JSONObject()
                .put("tool_title", "Calendrier").put("skill_title", "Édition du préréglage")
                .put("tool_arguments_ui", presentation("Paramètres", "Données mises à jour"))
                .put("tool_result_ui", JSONObject.NULL))
        }
        compose.onNodeWithText("Calendrier").assertIsDisplayed()
        compose.onNodeWithText("Édition du préréglage").assertIsDisplayed()
        compose.waitUntil(10_000) { textContains("Données mises à jour", cardId = argumentView) }
        fallback.assertIsDisplayed()
        assertEquals("fixture_tool", tool.value.tool)
        assertEquals(raw, tool.value.arguments)

        val longValue = "第一段。".repeat(65) + "折叠后的末尾。"
        val nativeProgram = """
            root = ToolFacts(${'$'}rows, ${'$'}status, ${'$'}note, ${'$'}more, ${'$'}less)
            ${'$'}rows = []
            ${'$'}status = ""
            ${'$'}note = ""
            ${'$'}more = ""
            ${'$'}less = ""
        """.trimIndent()
        compose.runOnIdle {
            tool.value = tool.value.withToolTraceMetadata(JSONObject().put("tool_title", "设置日历")
                .put("tool_arguments_ui", JSONObject().put("program", nativeProgram).put("title", "设置日历")
                    .put("state", JSONObject().put("more", "展开").put("less", "收起").put("status", "").put("note", "")
                        .put("rows", JSONArray()
                            .put(JSONObject().put("label", "日历来源").put("value", "由插件管理"))
                            .put(JSONObject().put("label", "说明").put("value", longValue))))))
        }
        compose.onNodeWithText("设置日历").assertIsDisplayed()
        compose.waitUntil(10_000) { textContains("由插件管理", cardId = argumentView) }
        assertEquals("true", js(
            "!document.querySelector('.tool-fact-details').open && !!document.querySelector('.tool-fact-preview').getClientRects().length",
            cardId = argumentView,
        ))
        assertEquals("true", js(
            "document.querySelector('.tool-fact-toggle').click(); document.querySelector('.tool-fact-details').open",
            cardId = argumentView,
        ))
        assertEquals("true", js(
            "document.querySelector('.tool-fact-full').textContent.endsWith('折叠后的末尾。') && " +
                "getComputedStyle(document.querySelector('.tool-fact-full')).userSelect === 'text'",
            cardId = argumentView,
        ))
        assertEquals("true", js(
            "document.querySelector('.tool-fact-toggle').click(); !document.querySelector('.tool-fact-details').open",
            cardId = argumentView,
        ))
        js("window.retainedToolDocument = true", cardId = argumentView)
        val disclosure = compose.onNodeWithText("设置日历")
        repeat(3) {
            disclosure.performClick()
            compose.waitUntil(5_000) { js("true", cardId = argumentView) == null }
            disclosure.performClick()
            compose.waitUntil(5_000) { textContains("由插件管理", cardId = argumentView) }
            assertEquals("true", js("window.retainedToolDocument === true", cardId = argumentView))
        }
    }

    @SdkSuppress(minSdkVersion = 29)
    @Test
    fun openingAndClosingTheToolPreviewReturnsToTheSameTrace() {
        val rows = JSONArray()
        repeat(16) { rows.put(JSONObject().put("label", "Fixture row $it").put("value", "Fixture value $it")) }
        val args = JSONObject()
            .put("program", "root = ToolFacts(\$rows, \"\", \"\", \"More\", \"Less\")")
            .put("title", "Tall tool preview")
            .put("state", JSONObject().put("rows", rows))
        val tool = decodeBlock(JSONObject().put("id", "tall-tool").put("tool", "fixture_tool")
            .put("tool_title", "Preview fixture").put("tool_arguments_ui", args))
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(listOf(TraceBlock("thought", reasoning = "A thought"), tool), expandThoughts = true)
            }
        }
        val disclosure = compose.onNodeWithText("Preview fixture")
        val expand = compose.onNodeWithText(compose.activity.getString(R.string.expand))
        val close = compose.onNodeWithContentDescription(compose.activity.getString(R.string.close))
        val inline = "tall-tool:trace-arguments"
        val density = compose.activity.resources.displayMetrics.density
        disclosure.performClick()
        repeat(3) { attempt ->
            compose.waitUntil(15_000) { expand.isDisplayed() && textContains("Fixture row 0", cardId = inline) }
            val preview = compose.onNodeWithTag("open-ui-preview:$inline").fetchSemanticsNode().boundsInRoot
            assertTrue(preview.height <= 144 * density + 1)
            compose.activityRule.scenario.onActivity { activity ->
                val webView = checkNotNull(findWebView(activity.window.decorView, inline))
                assertEquals(View.IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS, (webView.parent as View).importantForAccessibility)
            }
            js("window.minirpTransferProbe = true", cardId = inline)
            expand.performClick()
            compose.waitUntil(8_000) {
                js("document.body.innerText.includes('Fixture row 15')", expanded = true) == "true"
            }
            assertEquals("true", js("window.minirpTransferProbe === true", expanded = true))
            val body = compose.onNodeWithTag("open-ui-expanded:$inline").fetchSemanticsNode().boundsInRoot
            assertTrue(body.height > preview.height)
            if (attempt == 1) InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
            else close.performClick()
            compose.waitUntil(8_000) { !close.isDisplayed() && textContains("Fixture row 0", cardId = inline) }
            assertEquals("true", js("window.minirpTransferProbe === true", cardId = inline))
        }
        disclosure.performClick()
        compose.waitUntil(5_000) { js("true", cardId = inline) == null }
    }

    @SdkSuppress(minSdkVersion = 29)
    @Test
    fun expandedToolFactCanScrollWithinItsInlineCard() {
        val excerpt = List(100) { "Excerpt line $it" }.joinToString("\n")
        val rows = JSONArray().put(JSONObject().put("label", "Text").put("value", excerpt))
        val result = JSONObject()
            .put("program", "root = ToolFacts(\$rows, \"\", \"\", \"More\", \"Less\")")
            .put("state", JSONObject().put("rows", rows))
        val tool = decodeBlock(JSONObject().put("id", "doc-fixture").put("tool", "read_doc")
            .put("tool_title", "Read documentation").put("tool_result_ui", result))
        val id = "doc-fixture:trace-result"
        val list = LazyListState()
        val following = List(28) { TraceBlock("following-$it", content = "Following reply $it") }
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(listOf(TraceBlock("thought", reasoning = "A thought"), tool) + following,
                    expandThoughts = true, list = list)
            }
        }
        compose.onNodeWithText("Read documentation").performClick()
        compose.waitUntil(12_000) { textContains("Excerpt line 0", id) }
        assertTrue(!textContains("Excerpt line 99", id))
        js("document.querySelector('.tool-fact-toggle').click()", cardId = id)
        compose.waitUntil(5_000) {
            js("""(() => {
                const field = document.querySelector('.tool-fact-full');
                return field.clientHeight > 0 && field.getBoundingClientRect().bottom <= innerHeight + 1;
            })()""", cardId = id) == "true"
        }
        compose.runOnIdle { list.requestScrollToItem(0) }
        compose.onNodeWithTag("open-ui-rendered:$id").assertIsDisplayed()
        val center = JSONArray(checkNotNull(js("""
            (() => {
                const field = document.querySelector('.tool-fact-full');
                const { x, y, width, height } = field.getBoundingClientRect();
                return [x + width / 2, y, y + height].map(value => value * devicePixelRatio);
            })()
        """.trimIndent(), cardId = id)))
        val origin = IntArray(2)
        val visible = android.graphics.Rect()
        compose.activityRule.scenario.onActivity { activity ->
            val fieldView = checkNotNull(findWebView(activity.window.decorView, id))
            fieldView.getLocationOnScreen(origin)
            assertTrue(fieldView.getLocalVisibleRect(visible))
        }
        compose.runOnIdle { assertTrue(list.canScrollForward) }
        val top = maxOf(visible.top.toFloat(), center.getDouble(1).toFloat())
        val bottom = minOf(visible.bottom.toFloat(), center.getDouble(2).toFloat())
        assertTrue("Substantial scrollable field should be visible, found ${bottom - top}px", bottom - top > 160)
        val x = origin[0] + center.getDouble(0).toFloat()
        val start = origin[1] + top + (bottom - top) * .8f
        val end = origin[1] + top + (bottom - top) * .2f
        swipeAt(x, start, end)
        compose.waitUntil(5_000) { js("document.querySelector('.tool-fact-full').scrollTop > 40", cardId = id) == "true" }
        compose.runOnIdle {
            assertEquals(0, list.firstVisibleItemIndex)
            assertEquals(0, list.firstVisibleItemScrollOffset)
        }
    }

    @SdkSuppress(minSdkVersion = 29)
    @Test
    fun expandedPageScrollsIndependentlyAndSheetStillDragsFromItsHeader() {
        val rows = (1..48).joinToString { "Text(\"Row $it\")" }
        val program = "root = Col([$rows])"
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(listOf(TraceBlock("long", openUi = program, openUiCollapsed = true)), false)
            }
        }
        val expand = compose.onNodeWithText(compose.activity.getString(R.string.expand))
        val sheet = compose.onNodeWithText(compose.activity.getString(R.string.interactive_reply))
        compose.waitUntil(15_000) { expand.isDisplayed() }
        expand.performClick()
        compose.waitUntil(15_000) {
            js("document.scrollingElement.scrollHeight > innerHeight", expanded = true) == "true"
        }
        compose.activityRule.scenario.onActivity { activity ->
            val view = checkNotNull(expandedWebView(activity))
            val visible = android.graphics.Rect()
            activity.window.decorView.getWindowVisibleDisplayFrame(visible)
            // Allow for the sheet drag handle, header and their padding.
            assertTrue(view.height >= visible.height() - 160 * view.resources.displayMetrics.density)
        }
        swipeExpanded(from = 0.75f, to = 0.25f)
        compose.waitUntil(5_000) { js("scrollY > 40", expanded = true) == "true" }
        swipeExpanded(from = 0.22f, to = 0.85f)
        swipeExpanded(from = 0.22f, to = 0.85f)
        compose.waitUntil(5_000) { js("scrollY === 0", expanded = true) == "true" }
        sheet.assertIsDisplayed()
        swipeExpanded(from = 0f, to = 0.8f, fromHeader = true)
        compose.waitUntil(5_000) { !sheet.isDisplayed() }
        compose.waitUntil(8_000) { expand.isDisplayed() }
    }
}
