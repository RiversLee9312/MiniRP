package com.minirp.app

import android.os.Build
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.Clipboard
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.ConversationTopBar
import com.minirp.app.ui.FadingLazyColumn
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PinnedTraceHeader
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.TraceStep
import com.minirp.app.ui.formatTracePayload
import com.minirp.app.ui.traceEdgeFadeHeight
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class TraceToolDetailsTest : TraceComposeFixture() {
    @Composable
    private fun StandaloneStep(step: TraceBlock) {
        var expanded by remember { mutableStateOf(false) }
        TraceStep(step, 0, expanded, { expanded = !expanded })
    }

    @Test
    fun pinnedTraceAndPageTitleLeaveTheirBackgroundVisibleWithMatchingInk() {
        var dark by mutableStateOf(false)
        var titleText = Color.Unspecified
        var headerText = Color.Unspecified
        val backdrop = Color.Magenta
        compose.setContent {
            MiniRPTheme(darkTheme = dark) {
                Column {
                    Box(Modifier.fillMaxWidth().background(backdrop).testTag("toolbar-reference")) {
                        ConversationTopBar(title = { titleText = androidx.compose.material3.LocalContentColor.current },
                            navigationIcon = {}, actions = {}, windowInsets = WindowInsets(0, 0, 0, 0))
                    }
                    Box(Modifier.fillMaxWidth().size(40.dp).background(backdrop).testTag("pinned-background")) {
                        PinnedTraceHeader(Modifier.fillMaxSize()) {
                            headerText = androidx.compose.material3.LocalContentColor.current
                        }
                    }
                }
            }
        }
        fun verify() {
            compose.waitForIdle()
            for (tag in listOf("toolbar-reference", "pinned-background")) {
                val pixels = compose.onNodeWithTag(tag).captureToImage().toPixelMap()
                assertEquals(backdrop.toArgb(), pixels[pixels.width / 2, pixels.height / 2].toArgb())
            }
            assertEquals(titleText, headerText)
        }
        verify()
        compose.runOnIdle { dark = true }
        verify()
    }

    @Test
    fun pinnedAndNormalTitleEdgesHaveTheSameFadeOverContent() {
        var direction by mutableStateOf(LayoutDirection.Ltr)
        var offset = 0
        val backdrop = Color.Gray
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(LocalLayoutDirection provides direction) {
                    offset = with(LocalDensity.current) { 40.dp.roundToPx() }
                    Column {
                        for (pinned in listOf(false, true)) {
                            Box(Modifier.size(100.dp, 160.dp).background(backdrop).testTag("edge:$pinned")) {
                                FadingLazyColumn(Modifier.fillMaxSize(), rememberLazyListState(1),
                                    topFadeOffset = { if (pinned) offset else 0 }) {
                                    items(12) {
                                        Box(Modifier.fillMaxWidth().size(24.dp).drawBehind {
                                            drawRect(Color.Black)
                                            drawRect(Color.White, topLeft = Offset(size.width / 2f, 0f),
                                                size = androidx.compose.ui.geometry.Size(size.width / 2f, size.height))
                                        })
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        fun verify() {
            val normal = compose.onNodeWithTag("edge:false").captureToImage().toPixelMap()
            val pinned = compose.onNodeWithTag("edge:true").captureToImage().toPixelMap()
            val x = normal.width / 2 - 2
            val seam = offset / 2
            val normalEdge = normal[x, seam].red
            val pinnedEdge = pinned[x, offset + seam].red
            assertEquals(normalEdge, pinnedEdge, .05f)
            val clearContent = with(compose.density) { (traceEdgeFadeHeight + 4.dp).roundToPx() }
            assertEquals(Color.Black.toArgb(), normal[x, clearContent].toArgb())
            assertEquals(Color.Black.toArgb(), pinned[x, offset + clearContent].toArgb())
            if (Build.VERSION.SDK_INT >= 33) {
                assertTrue("The top edge mixes neighboring pixels", normalEdge > .05f)
                assertTrue("The bottom edge mixes neighboring pixels", normal[x, normal.height - seam].red > .05f)
            }
        }
        verify()
        compose.runOnIdle { direction = LayoutDirection.Rtl }
        verify()
    }

    @Test
    fun toolDetailsGrowAndShrinkAcrossFrames() {
        val list = LazyListState()
        val blocks = listOf(
            TraceBlock("motion", tool = "fixture_tool", result = "detail\n".repeat(15)),
            TraceBlock("after-motion", content = "The reply after the tool"),
        )
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(blocks, expandThoughts = true, list = list, expandActivity = true)
            }
        }
        val heading = compose.onNodeWithText("fixture tool")
        heading.assertIsDisplayed()
        fun height() = compose.runOnIdle {
            list.layoutInfo.visibleItemsInfo.first { it.key == "activity-step:motion" }.size
        }
        val closed = height()
        compose.mainClock.autoAdvance = false
        heading.performClick()
        compose.mainClock.advanceTimeBy(80)
        val opening = height()
        compose.mainClock.advanceTimeBy(1200)
        val open = height()
        heading.performClick()
        compose.mainClock.advanceTimeBy(80)
        val closing = height()
        assertTrue("Opening height $opening must be between $closed and $open", closed < opening && opening < open)
        assertTrue("Closing height $closing must be between $closed and $open", closed < closing && closing < open)
        compose.mainClock.advanceTimeBy(1200)
        assertEquals(closed, height())
    }

    @Test
    fun toolTraceFormatsJsonAndKeepsPayloadsIndependentlyExpandableAndCopyable() {
        val detail = "Long detail ".repeat(25) + "final argument"
        val arguments = """{"scope":"room","details":"$detail","tail":"short sibling"}"""
        val result = "Output detail\n".repeat(20) + "final result"
        var copied = ""
        compose.setContent {
            val clipboard = LocalClipboard.current
            val testClipboard = remember(clipboard) {
                object : Clipboard by clipboard {
                    override suspend fun setClipEntry(clipEntry: ClipEntry?) {
                        copied = clipEntry?.clipData?.getItemAt(0)?.text?.toString().orEmpty()
                    }
                }
            }
            MaterialExpressiveTheme {
                CompositionLocalProvider(LocalClipboard provides testClipboard) {
                    Column(Modifier.verticalScroll(rememberScrollState())) {
                        StandaloneStep(TraceBlock("reason", reasoning = "Explanation in prose"))
                        StandaloneStep(TraceBlock("tool", tool = "fixture_tool", arguments = arguments, result = result))
                    }
                }
            }
        }
        compose.onNodeWithText("fixture tool").performClick()
        val argumentField = checkNotNull(formatTracePayload(arguments).json).single()
        val argsToggle = compose.onNodeWithTag("trace-json-field:${argumentField.start}")
        val resultToggle = compose.onNodeWithTag("trace-toggle:result")
        val argsStart = compose.onNode(
            hasAnyAncestor(hasTestTag("trace-json:arguments")) and hasText("\n  \"scope\": \"room\",", substring = true),
            useUnmergedTree = true,
        )
        val output = compose.onNodeWithTag("trace-payload:result", useUnmergedTree = true)
        compose.waitUntil(5_000) { argsToggle.isDisplayed() }
        argsStart.assertTextContains("\n  \"scope\": \"room\",", substring = true)
        compose.onNodeWithText("short sibling", substring = true).assertIsDisplayed()
        compose.onNodeWithText("final argument", substring = true).assertDoesNotExist()
        compose.onNodeWithText("final result", substring = true).assertDoesNotExist()
        val toolLayouts = mutableListOf<TextLayoutResult>()
        argsStart.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(toolLayouts) }
        val proseLayouts = mutableListOf<TextLayoutResult>()
        compose.onNodeWithText("Explanation in prose")
            .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(proseLayouts) }
        assertEquals(FontFamily.Monospace, toolLayouts.single().layoutInput.style.fontFamily)
        assertTrue(proseLayouts.single().layoutInput.style.fontFamily != FontFamily.Monospace)
        compose.onNodeWithTag("trace-copy:arguments").performClick()
        compose.runOnIdle { assertEquals(arguments, copied) }
        argsToggle.performClick()
        compose.onNodeWithText("final argument", substring = true).assertExists()
        compose.onNodeWithText("short sibling", substring = true).assertExists()
        compose.onNodeWithText("final result", substring = true).assertDoesNotExist()
        argsToggle.performClick()
        compose.waitUntil(5_000) {
            compose.onAllNodesWithText("final argument", substring = true).fetchSemanticsNodes().isEmpty()
        }
        resultToggle.performClick()
        output.assertTextContains("final result", substring = true)
        compose.onNodeWithText("final argument", substring = true).assertDoesNotExist()
        compose.onNodeWithTag("trace-copy:result").performClick()
        compose.runOnIdle { assertEquals(result, copied) }
    }

    @Test
    fun manyShortJsonFieldsStartCollapsedAndScrollInsideTheirCard() {
        val result = (0..90).joinToString(prefix = "{", postfix = "}") { index ->
            if (index == 90) "\"tail\":\"End of payload\"" else "\"field$index\":$index"
        }
        compose.setContent {
            MaterialExpressiveTheme {
                StandaloneStep(TraceBlock("large-json", tool = "fixture_tool", result = result))
            }
        }
        compose.onNodeWithText("fixture tool").performClick()
        val toggle = compose.onNodeWithTag("trace-toggle:result")
        val json = compose.onNodeWithTag("trace-json:result", useUnmergedTree = true)
        val tail = compose.onNodeWithText("End of payload", substring = true)
        compose.waitUntil(5_000) { toggle.isDisplayed() }
        json.assertDoesNotExist()
        tail.assertDoesNotExist()
        toggle.performClick()
        compose.waitUntil(5_000) { json.isDisplayed() }
        val body = compose.onNodeWithTag("trace-payload-body:result")
        assertTrue(body.fetchSemanticsNode().boundsInRoot.height <= with(compose.density) { 280.dp.toPx() } + 1)
        body.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, 20_000f) }
        compose.waitUntil(5_000) {
            val scroll = body.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
            scroll.maxValue() > 0f && scroll.value() >= scroll.maxValue()
        }
        tail.assertIsDisplayed()
        toggle.performClick()
        json.assertDoesNotExist()
    }

    @Test
    fun traceJsonFormattingPreservesNumbersAndDuplicateNamesAndLeavesInvalidTextAlone() {
        val raw = """{"n":123456789012345678901,"n":-0.40,"nested":[true,null,{},[]]}"""
        val formatted = formatTracePayload(raw)
        assertTrue(formatted.json != null)
        assertTrue(formatted.value.contains("\n  \"n\": 123456789012345678901,\n  \"n\": -0.40"))
        assertTrue(formatted.value.contains("\n    true,\n    null,\n    {},\n    []"))
        for (source in listOf("{notJson: true}", "{} trailing", "[1,]", "A plain result")) {
            val presentation = formatTracePayload(source)
            assertEquals(source, presentation.value)
            assertTrue(presentation.json == null)
        }
    }
}
