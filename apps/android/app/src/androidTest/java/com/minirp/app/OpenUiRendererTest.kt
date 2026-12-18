package com.minirp.app

import android.os.SystemClock
import android.graphics.Bitmap
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.view.inspector.WindowInspector
import android.webkit.WebView
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.Clipboard
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToKey
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.click
import androidx.compose.ui.unit.dp
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.OpenUiInteractions
import com.minirp.app.ui.OpenUiDocument
import com.minirp.app.ui.OpenUiPage
import com.minirp.app.ui.OpenUiPool
import com.minirp.app.ui.OpenUiPreview
import com.minirp.app.ui.openUiPool
import com.minirp.app.ui.AssetDownloader
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.openUiTheme
import com.minirp.app.ui.DisplayAssets
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.decodeBlock
import com.minirp.app.ui.withToolTraceMetadata
import com.mikepenz.markdown.model.State
import com.mikepenz.markdown.model.parseMarkdown
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.util.concurrent.CountDownLatch
import kotlinx.coroutines.runBlocking
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class OpenUiRendererTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun preparedReplyDocumentRendersItsFirstCard() {
        val pool = com.minirp.app.ui.OpenUiWarmPool(compose.activity)
        val root = compose.activity.findViewById<android.view.ViewGroup>(android.R.id.content)
        fun measure(page: com.minirp.app.ui.OpenUiPage, start: Long): Long {
            val painted = CountDownLatch(1)
            compose.activityRule.scenario.onActivity {
                page.tag = "startup-card"
                root.addView(page, 600, 320)
                page.attach { event ->
                    if (event.optString("type") == "rendered") page.postVisualStateCallback(1,
                        object : WebView.VisualStateCallback() {
                            override fun onComplete(id: Long) { painted.countDown() }
                        })
                }
                page.render(JSONObject().put("program", "root = Text(\"Startup fixture\")").put("theme", JSONObject()).toString()) { null }
            }
            assertTrue(painted.await(15, TimeUnit.SECONDS))
            val elapsed = SystemClock.elapsedRealtime() - start
            compose.waitUntil(5_000) {
                js("Math.abs(visualViewport.scale - 1) < .02 && Math.abs(visualViewport.width * devicePixelRatio - 600) < 2",
                    cardId = "startup-card") == "true"
            }
            compose.activityRule.scenario.onActivity { root.removeView(page); page.destroy() }
            return elapsed
        }
        val freshStart = SystemClock.elapsedRealtime()
        lateinit var cold: com.minirp.app.ui.OpenUiPage
        compose.activityRule.scenario.onActivity { cold = com.minirp.app.ui.OpenUiPage(it, false) }
        val coldMs = measure(cold, freshStart)
        try {
            compose.activityRule.scenario.onActivity { it.openUiPool.trim(); pool.start() }
            // Wait for the offscreen renderer to commit a priming component before timing user demand.
            compose.waitUntil(15_000) {
                js("Boolean(document.querySelector('[data-openui-intelligent-mode]'))") == "true"
            }
            var warm: com.minirp.app.ui.OpenUiPage? = null
            compose.waitUntil(15_000) {
                compose.activityRule.scenario.onActivity {
                    if (warm == null) warm = it.openUiPool.takePrepared(MiniRPWebViews.Surface.Reply)
                }
                warm != null
            }
            val page = requireNotNull(warm)
            val warmMs = measure(page, SystemClock.elapsedRealtime())
            android.util.Log.i("MiniRP.CardTiming", "fresh_ms=$coldMs prepared_ms=$warmMs")
        } finally { compose.activityRule.scenario.onActivity { pool.stop() } }
    }

    @Test
    fun datePickerUsesArabicControlsAndWritesTheSelectedIsoDate() {
        val id = "arabic-date-picker"
        var page: OpenUiPage? = null
        val program = "root = Col([DatePicker(\$date, \"موعد\", \"2027-02-10\", \"2027-02-25\"), Text(\$date)])\n\$date = \"\""
        try {
            compose.activityRule.scenario.onActivity { activity ->
                val view = OpenUiPage(activity, ownsVerticalScroll = false).also { page = it }
                view.tag = id
                activity.findViewById<ViewGroup>(android.R.id.content)
                    .addView(view, ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)
                view.render(JSONObject().put("program", program).put("theme", JSONObject())
                    .put("locale", "ar-EG").put("rtl", true).put("expanded", true).toString()) { null }
            }
            val trigger = ".card-date-field > button"
            compose.waitUntil(15_000) { textContains("اختر تاريخًا", cardId = id) }
            assertEquals("\"rtl\"", js("document.documentElement.dir", cardId = id))
            click(cardId = id, selector = trigger)
            compose.waitUntil(5_000) {
                js("Boolean(document.querySelector('[aria-label=\"الشهر التالي\"]'))", cardId = id) == "true"
            }
            assertEquals("true", js("""
                (() => {
                  const grid = document.querySelector('.card-date-calendar [dir=rtl][lang=ar-EG]');
                  return Boolean(grid && /فبراير/.test(grid.querySelector('select').selectedOptions[0].text) &&
                    /السَّبْت|السبت/.test(grid.querySelector('th').getAttribute('aria-label')) &&
                    grid.querySelector('[data-day="2027-02-09"] button').disabled);
                })()
                """.trimIndent(), cardId = id))
            click(cardId = id, selector = "[data-day='2027-02-15'] button")
            compose.waitUntil(5_000) { textContains("2027-02-15", cardId = id) }
            assertEquals("true", js("""
                document.querySelector('.card-date-field > button').textContent.includes(
                  new Intl.DateTimeFormat('ar-EG', { calendar: 'gregory', dateStyle: 'medium' }).format(new Date(2027, 1, 15)))
                """.trimIndent(), cardId = id))
        } finally {
            compose.activityRule.scenario.onActivity { activity ->
                page?.let { view ->
                    activity.findViewById<ViewGroup>(android.R.id.content).removeView(view)
                    view.destroy()
                }
            }
        }
    }

    @Test
    fun openCardFollowsPresetPaletteAndThemeWithoutReloading() {
        val seed = mutableStateOf(Color(0xFFB93554))
        val dark = mutableStateOf(false)
        val expectedFocus = AtomicReference<String>()
        compose.setContent {
            MiniRPTheme(darkTheme = dark.value, seedColor = seed.value) {
                val color = MaterialTheme.colorScheme.openUiTheme().getString("intelligentFocus")
                SideEffect { expectedFocus.set(color) }
                TraceLog(listOf(TraceBlock("palette-card", openUi = "root = Text(\"Palette fixture\")")), false)
            }
        }
        val focus = """getComputedStyle(document.querySelector("[data-openui-intelligent-mode]")).getPropertyValue("--openui-intelligent-focus").trim()"""
        compose.waitUntil(15_000) { textContains("Palette fixture", cardId = "palette-card") }
        assertEquals(JSONObject.quote(expectedFocus.get()), js(focus, cardId = "palette-card"))
        val original = expectedFocus.get()
        js("window.paletteFixture = true", cardId = "palette-card")
        compose.runOnIdle { seed.value = Color(0xFF148347) }
        compose.waitUntil(10_000) {
            expectedFocus.get() != original && js(focus, cardId = "palette-card") == JSONObject.quote(expectedFocus.get())
        }
        compose.runOnIdle { dark.value = true }
        compose.waitUntil(10_000) {
            js("document.documentElement.style.colorScheme", cardId = "palette-card") == "\"dark\"" &&
                js(focus, cardId = "palette-card") == JSONObject.quote(expectedFocus.get())
        }
        assertEquals("true", js("window.paletteFixture", cardId = "palette-card"))
    }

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

    @Test
    fun downloadsReplyLinksAndRendersAnAssetImageInsideTheCard() {
        val url = "minirp://assets/minirp.agent/12345678-1234-1234-1234-123456789abc"
        val png = ByteArrayOutputStream().also { output ->
            val bitmap = Bitmap.createBitmap(12, 8, Bitmap.Config.ARGB_8888)
            try { bitmap.compress(Bitmap.CompressFormat.PNG, 100, output) }
            finally { bitmap.recycle() }
        }.toByteArray()
        val request = AtomicReference<JSONObject?>()
        val loaded = AtomicReference<JSONObject?>()
        val assets = DisplayAssets(AssetDownloader(request::set), "preset", "room", "conversation") { info, accepts ->
            loaded.set(info)
            if (accepts("image/png")) "image/png" to ByteArrayInputStream(png) else null
        }
        val markdown = "[Save report]($url)"
        val program = """root = Col([Image("$url", "Report preview"), Link("Save from card", "$url")])"""
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(
                    listOf(
                        TraceBlock("report-reply", content = markdown, markdown = parseMarkdown(markdown) as State.Success),
                        TraceBlock("report-card", openUi = program),
                    ),
                    false,
                    displayAssets = assets,
                )
            }
        }
        compose.waitUntil(15_000) {
            js("document.querySelector('img')?.naturalWidth", cardId = "report-card") == "12"
        }
        fun assertAssetUrl(request: JSONObject) {
            val address = request.getJSONObject("url")
            assertEquals("asset", address.getString("type"))
            assertEquals(url, address.getString("href"))
        }
        assertEquals("report-card", loaded.get()!!.getString("block"))
        assertAssetUrl(loaded.get()!!)
        click("Save from card", cardId = "report-card")
        compose.waitUntil(3_000) { request.get()?.optString("block") == "report-card" }
        assertAssetUrl(request.get()!!)
        compose.onNodeWithText("Save report").performTouchInput { click() }
        compose.waitUntil(3_000) { request.get()?.optString("block") == "report-reply" }
        assertAssetUrl(request.get()!!)
    }

    @Test
    fun openUiTablesWrapLongValuesAndKeepWideColumnsReachable() {
        val longText = "x".repeat(120) + "-visible-ending"
        val markdown = "| Header | Two | Three | Four | Result |\n| --- | --- | --- | --- | --- |\n| $longText | B | C | D | Done |"
        val program = """
            root = Col([wide, markdown])
            wide = Table(["One", "Two", "Three", "Four", "Five"], [["$longText", "B", "C", "D", "Last column"]])
            markdown = Markdown(${JSONObject.quote(markdown)})
        """.trimIndent()
        compose.setContent {
            MaterialExpressiveTheme {
                Box(Modifier.width(320.dp)) { TraceLog(listOf(TraceBlock("tables", openUi = program)), false) }
            }
        }
        compose.waitUntil(10_000) {
            js("document.querySelectorAll('table').length", cardId = "tables") == "2"
        }
        val measurements = js(
            """
            (() => {
                const [wide, markdown] = document.querySelectorAll("table");
                function wraps(table) {
                    const cell = table.querySelector("td");
                    const text = document.createRange();
                    text.selectNodeContents(cell);
                    const style = getComputedStyle(cell);
                    return style.whiteSpace === "normal" && style.textOverflow === "clip" &&
                        text.getClientRects().length > 1 && cell.textContent.endsWith("-visible-ending");
                }
                const viewport = wide.parentElement;
                return [wraps(wide), wraps(markdown), viewport.scrollWidth > viewport.clientWidth];
            })()
            """.trimIndent(),
            cardId = "tables",
        )
        assertEquals("[true,true,true]", measurements)
        swipeTable("tables", 0)
        swipeTable("tables", 1)
    }

    @Test
    fun collapsedOpenUiKeepsWideTablesReachable() {
        val headings = (1..10).joinToString { "\"Column $it\"" }
        val cells = (1..10).joinToString { "\"Value $it\"" }
        val program = "root = Table([$headings], [[$cells]])"
        compose.setContent {
            MaterialExpressiveTheme {
                Box(Modifier.width(320.dp)) {
                    TraceLog(listOf(TraceBlock("collapsed-table", openUi = program, openUiCollapsed = true)), false)
                }
            }
        }
        compose.waitUntil(10_000) {
            js(
                """document.documentElement.classList.contains("read-only") &&
                    document.querySelector("table")?.parentElement.scrollWidth > innerWidth""",
                cardId = "collapsed-table",
            ) == "true"
        }
        swipeTable("collapsed-table", 0)
        compose.onNodeWithText(compose.activity.getString(R.string.expand)).assertIsDisplayed()
    }

    private fun swipeTable(cardId: String, index: Int) {
        compose.onNodeWithTag("open-ui-rendered:$cardId").assertIsDisplayed()
        val origin = IntArray(2)
        compose.activityRule.scenario.onActivity { activity ->
            checkNotNull(findWebView(activity.window.decorView, cardId)).getLocationOnScreen(origin)
        }
        val bounds = JSONArray(checkNotNull(js("""
                (() => {
                  const port = document.querySelectorAll('table')[$index].parentElement;
                  const { left, top, right, bottom } = port.getBoundingClientRect();
                  const x = Math.max(0, left), width = Math.min(right, innerWidth) - x;
                  const y = (Math.max(0, top) + Math.min(bottom, innerHeight)) / 2;
                  return [x + width * .8, x + width * .2, y].map(value => value * devicePixelRatio);
                })()
            """.trimIndent(), cardId = cardId)))
        val y = origin[1] + bounds.getDouble(2).toFloat()
        swipeAt(origin[0] + bounds.getDouble(0).toFloat(), y, y, origin[0] + bounds.getDouble(1).toFloat())
        compose.waitUntil(5_000) {
            js("Math.abs(document.querySelectorAll('table')[$index].parentElement.scrollLeft) > 20", cardId = cardId) == "true"
        }
    }

    @Test
    fun pluginCardRefreshesFromItsStoredStateWithoutReloadingTheWebView() {
        val program =
            """
            root = Col([Title("Station", "md"), Text(%line)])
            %line = "No change"
            """
                .trimIndent()
                .replace('%', '$')
        val card =
            mutableStateOf(
                TraceBlock(
                    "station",
                    openUi = program,
                    openUiState = """{"line":"Gate open."}""",
                )
            )
        compose.setContent { MaterialExpressiveTheme { TraceLog(listOf(card.value), false) } }
        compose.waitUntil(15_000) { textContains("Gate open.") }
        assertEquals("true", js("window.retainedDocument = true"))
        compose.runOnIdle {
            card.value =
                card.value.copy(openUiState = """{"line":"Gate closed."}""", openUiRevision = 1)
        }
        compose.waitUntil(8_000) { textContains("Gate closed.") }
        assertEquals("true", js("window.retainedDocument === true"))
    }

    @Test
    fun streamsAReplyAndSupportsLocalComputationAndAConversationAction() {
        val program =
            """
            root = Col([title, controls, total, apply])
            title = Title("Trip calculator", "lg")
            controls = Button("Add a day", @Set(%days, %days + 1))
            total = Text("Total " + (%days * 125))
            apply = Button("Use this budget", @ToAssistant("Plan my trip", {days: %days}))
            %days = 2
            """
                .trimIndent()
                .replace('%', '$')
        val block =
            mutableStateOf(
                TraceBlock("trip", openUi = program.substringBefore("controls ="), streaming = true)
            )
        val answer = AtomicReference<Pair<String, JSONObject>?>()
        val interactions =
            OpenUiInteractions(
                reply = { _, text, data ->
                    answer.set(text to data)
                    true
                },
                restore = { "" },
                save = { _, _ -> },
            )
        compose.setContent {
            MaterialExpressiveTheme { TraceLog(listOf(block.value), false, openUi = interactions) }
        }
        compose.waitUntil(15000) { textContains("Trip calculator") }
        compose.runOnIdle { block.value = block.value.copy(openUi = program, streaming = false) }
        compose.waitUntil(15000) { textContains("Total 250") }
        click("Add a day")
        compose.waitUntil(10000) { textContains("Total 375") }
        assertNull(answer.get())
        click("Use this budget")
        compose.waitUntil(10000) { answer.get() != null }
        assertEquals("Plan my trip", answer.get()!!.first)
        assertEquals(3, answer.get()!!.second.getJSONObject("context").getInt("days"))
    }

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

    @Test
    fun filtersAChartAndSubmitsOnlyTheSelectedPlan() {
        val program =
            """
            root = Col([Title("Compare plans", "lg"), form, chart])
            form = Form([SegmentedControl(%plan, ["Basic", "Plus"]), Button("Compare this plan", @ToAssistant("Compare my plan", {plan: %plan}))])
            chart = Chart("bar", @Filter(data, "group", "==", %plan), "name", ["cost"])
            data = [{group: "Basic", name: "Basic monthly", cost: 15}, {group: "Plus", name: "Plus monthly", cost: 25}]
            %plan = "Basic"
            %unrelated = "Keep this local"
            """
                .trimIndent()
                .replace('%', '$')
        val answer = AtomicReference<JSONObject?>()
        val interactions =
            OpenUiInteractions(
                reply = { _, _, data ->
                    answer.set(data)
                    true
                },
                restore = { "" },
                save = { _, _ -> },
            )
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(
                    listOf(TraceBlock("plans", openUi = program)),
                    false,
                    openUi = interactions,
                )
            }
        }
        compose.waitUntil(15000) { textContains("Basic monthly") }
        compose.onNodeWithText(compose.activity.getString(R.string.expand)).assertDoesNotExist()
        click("Plus")
        compose.waitUntil(10000) { textContains("Plus monthly") }
        assertNull(answer.get())
        click("Compare this plan")
        compose.waitUntil(10000) { answer.get() != null }
        val context = answer.get()!!.getJSONObject("context")
        assertEquals("Plus", context.getString("plan"))
        assertEquals(1, context.length())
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

    private fun textContains(text: String, cardId: String? = null): Boolean =
        js("document.body.innerText.includes(${JSONObject.quote(text)})", cardId = cardId) == "true"

    private fun click(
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

    private fun swipeExpanded(from: Float, to: Float, fromHeader: Boolean = false) {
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

    private fun swipeAt(x: Float, start: Float, end: Float, endX: Float = x) {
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

    private fun js(code: String, expanded: Boolean = false, cardId: String? = null): String? {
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

    private fun expandedWebView(activity: ComponentActivity): WebView? =
        WindowInspector.getGlobalWindowViews()
            .asSequence()
            .filter { it != activity.window.decorView && it.isShown }
            .mapNotNull(::findWebView)
            .firstOrNull()

    private fun findWebView(view: View, cardId: String? = null): WebView? =
        when (view) {
            is WebView -> view.takeIf { cardId == null || it.tag == cardId }
            is ViewGroup ->
                (0 until view.childCount).firstNotNullOfOrNull {
                    findWebView(view.getChildAt(it), cardId)
                }
            else -> null
        }
}
