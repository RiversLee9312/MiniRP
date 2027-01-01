package com.minirp.app

import android.graphics.Bitmap
import android.os.SystemClock
import android.view.ViewGroup
import android.webkit.WebView
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.width
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.click
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.unit.dp
import com.mikepenz.markdown.model.State
import com.mikepenz.markdown.model.parseMarkdown
import com.minirp.app.ui.AssetDownloader
import com.minirp.app.ui.DisplayAssets
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.OpenUiInteractions
import com.minirp.app.ui.OpenUiPage
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.openUiPool
import com.minirp.app.ui.openUiTheme
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class OpenUiRendererTest : OpenUiRendererFixture() {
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
}
