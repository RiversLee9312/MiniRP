package com.minirp.app

import android.os.SystemClock
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.click
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipe
import androidx.compose.ui.test.swipeDown
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import kotlin.math.roundToInt
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test

class TraceViewportTest : TraceComposeFixture() {
    @Test
    fun expandedTraceKeepsItsReadingPositionWhileStreaming() {
        val blocks =
            mutableStateOf(
                listOf(TraceBlock("chat", reasoning = "Chat reasoning")) +
                    List(110) { index ->
                        TraceBlock("row-$index", reasoning = "Activity row $index")
                    }
            )
        lateinit var list: LazyListState
        compose.setContent {
            list = rememberLazyListState(initialFirstVisibleItemIndex = Int.MAX_VALUE)
            MaterialExpressiveTheme { TraceLog(blocks.value, expandThoughts = true, list = list) }
        }
        val root = compose.onNodeWithTag("pinned:activity:chat")
        compose.waitUntil(5_000) { root.isDisplayed() }
        val viewport = compose.onNodeWithTag("transcript")
        assertTrue(
            root.fetchSemanticsNode().boundsInRoot.top <=
                viewport.fetchSemanticsNode().boundsInRoot.top + 1
        )
        root.performTouchInput {
            swipe(
                center,
                center + Offset(0f, height * 7.5f),
                durationMillis = 600,
            )
        }
        compose.waitUntil(5_000) { root.isDisplayed() }
        fun readingAnchor() = compose.runOnIdle {
            assertTrue(list.canScrollForward)
            val first =
                list.layoutInfo.visibleItemsInfo.single { it.index == list.firstVisibleItemIndex }
            first.key to list.firstVisibleItemScrollOffset
        }
        val anchor = readingAnchor()
        compose.runOnIdle {
            blocks.value +=
                TraceBlock("streaming", reasoning = "More results", streaming = true)
        }
        assertEquals(anchor, readingAnchor())
        root.assertIsDisplayed()
        root.performClick()
        root.assertDoesNotExist()
        compose.onNodeWithText("More results").assertDoesNotExist()
    }

    @Test
    fun anExpandedToolCanBeClosedFromItsPinnedHeading() {
        val blocks = listOf(
            TraceBlock("sticky-lead", reasoning = "Earlier activity\n".repeat(8)),
            TraceBlock("sticky-tool", tool = "fixture_tool", result = "Output detail\n".repeat(30)),
        ) + List(80) { TraceBlock("following-$it", content = "Following speech $it") }
        val list = LazyListState()
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(blocks, expandThoughts = true, list = list, expandActivity = true)
            }
        }
        compose.onNodeWithText("fixture tool").performClick()
        compose.onRoot().captureBottomBar("trace-tool-inline")
        val lead = compose.onNodeWithTag("pinned:activity:sticky-lead")
        val heading = compose.onNodeWithTag("pinned:activity-step:sticky-tool")
        val viewport = compose.onNodeWithTag("transcript")
        val stepIndex = 2
        val margin = with(compose.density) { 8.dp.roundToPx() }
        compose.runOnIdle { list.requestScrollToItem(1) }
        lead.assertIsDisplayed()
        val bounds = lead.fetchSemanticsNode().boundsInRoot
        val target = (bounds.bottom - viewport.fetchSemanticsNode().boundsInRoot.top).roundToInt()
        fun placeStepAt(distance: Int) {
            compose.runOnIdle {
                list.requestScrollToItem(stepIndex, -list.layoutInfo.viewportStartOffset - distance)
            }
        }
        placeStepAt(target + margin)
        lead.assertIsDisplayed()
        heading.assertDoesNotExist()
        val toolTitle = compose.onNodeWithText("fixture tool", useUnmergedTree = true).assertIsDisplayed()
        val inlineLeft = toolTitle.fetchSemanticsNode().boundsInRoot.left
        placeStepAt(target - margin)
        compose.waitUntil(5_000) { heading.isDisplayed() }
        val title = heading.fetchSemanticsNode().boundsInRoot
        assertTrue(title.top >= lead.fetchSemanticsNode().boundsInRoot.bottom - 1)
        assertTrue(title.height >= with(compose.density) { 48.dp.toPx() } - 1)
        compose.onAllNodesWithText("fixture tool").assertCountEquals(1)
        val pinnedTitle = compose.onNode(hasText("fixture tool") and hasAnyAncestor(hasTestTag("pinned:activity-step:sticky-tool")),
            useUnmergedTree = true)
        assertEquals(inlineLeft, pinnedTitle.fetchSemanticsNode().boundsInRoot.left, 1f)
        compose.onRoot().captureBottomBar("trace-tool-pinned")
        heading.performClick()
        heading.assertDoesNotExist()
        compose.onNodeWithTag("trace-payload-body:result").assertDoesNotExist()
        compose.onNodeWithText("fixture tool").assertIsDisplayed()
    }

    @Test
    fun traceHeaderReturnsToTheListOnScrollOrCollapse() {
        val blocks = List(40) { TraceBlock("motion-$it", reasoning = "Thought $it") } +
            List(60) { TraceBlock("after-$it", content = "Reply $it") }
        val list = LazyListState()
        compose.setContent {
            MaterialExpressiveTheme { TraceLog(blocks, expandThoughts = true, list = list) }
        }
        val pinned = compose.onNodeWithTag("pinned:activity:motion-0")
        compose.mainClock.autoAdvance = false
        fun scroll(index: Int, ms: Long) {
            compose.runOnIdle { list.requestScrollToItem(index) }
            // LazyColumn applies the request during a platform layout pass before the
            // pinned overlay sees it. Advance animation time only after that pass.
            compose.waitUntil(5_000) {
                compose.mainClock.advanceTimeByFrame()
                list.layoutInfo.visibleItemsInfo.any { it.index == index && it.offset == 0 }
            }
            compose.mainClock.advanceTimeByFrame()
            compose.waitForIdle()
            compose.mainClock.advanceTimeBy(ms)
        }
        scroll(5, 260)
        pinned.assertIsDisplayed()
        scroll(0, 48)
        pinned.assertDoesNotExist()
        scroll(5, 260)
        scroll(45, 48)
        pinned.assertDoesNotExist()
        scroll(5, 260)
        pinned.performClick()
        compose.mainClock.advanceTimeBy(48)
        pinned.assertDoesNotExist()
    }

    @Test
    fun pinnedTraceMovesWithTheBottomOfItsRegionBeforeItLeavesTheViewport() {
        val steps = 40
        val blocks = List(steps) { TraceBlock("step-$it", reasoning = "Trace detail $it") } +
            List(80) { TraceBlock("following-$it", content = "Following reply $it") }
        val list = LazyListState()
        compose.setContent {
            MaterialExpressiveTheme { TraceLog(blocks, expandThoughts = true, list = list) }
        }
        val heading = compose.onNodeWithTag("pinned:activity:step-0")
        val viewport = compose.onNodeWithTag("transcript")
        val halfHeight = with(compose.density) { 20.dp.roundToPx() }
        compose.runOnIdle { list.requestScrollToItem(steps - 1) }
        heading.assertIsDisplayed()
        val fixed = heading.fetchSemanticsNode().boundsInRoot
        assertTrue(fixed.height >= 2 * halfHeight - 1)
        fun placeEndAt(distance: Int) {
            compose.runOnIdle {
                val layout = list.layoutInfo
                val last = layout.visibleItemsInfo.single { it.index == steps }
                list.requestScrollToItem(steps, last.size - layout.viewportStartOffset - distance)
            }
        }
        placeEndAt(halfHeight)
        heading.assertIsDisplayed()
        val edge = viewport.fetchSemanticsNode().boundsInRoot.top
        assertTrue(kotlin.math.abs(heading.fetchSemanticsNode().boundsInRoot.bottom - edge - halfHeight) <= 2)
        placeEndAt(halfHeight / 2)
        assertTrue(kotlin.math.abs(heading.fetchSemanticsNode().boundsInRoot.bottom - edge - halfHeight / 2) <= 2)
        placeEndAt(-1)
        heading.assertDoesNotExist()
    }

    @Test
    fun expandingTraceAtLatestKeepsTheJumpButtonStableAcrossFrames() = checkTraceAtLatest(historySize = 0)

    @Test
    fun expandingTheLatestTraceKeepsItsPositionWithScrollableHistory() = checkTraceAtLatest(historySize = 16)

    @Test
    fun openingALongStreamingTraceKeepsItsAnimatedRowsInTheLazyViewport() {
        val list = LazyListState(firstVisibleItemIndex = Int.MAX_VALUE)
        val blocks = mutableStateOf(List(160) { index -> TraceBlock("step-$index", reasoning = "Activity step $index") })
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(blocks.value, expandThoughts = false, list = list, modifier = Modifier.size(320.dp, 300.dp))
            }
        }
        val heading = compose.onNodeWithText(label(R.string.reasoning))
        heading.assertIsDisplayed()
        val bottom = traceRowOffset(list, "latest-edge")
        compose.mainClock.autoAdvance = false
        try {
            heading.performClick()
            var peakRows = 0
            repeat(20) { frame ->
                if (frame == 3) compose.runOnIdle {
                    blocks.value += TraceBlock("stream", reasoning = "New activity", streaming = true)
                }
                compose.mainClock.advanceTimeByFrame()
                val visible = compose.runOnIdle {
                    list.layoutInfo.visibleItemsInfo.count { (it.key as? String)?.startsWith("activity-step:") == true }
                }
                peakRows = maxOf(peakRows, visible)
                assertEquals(bottom, traceRowOffset(list, "latest-edge"), 1f)
            }
            assertTrue("A 300 dp viewport composed $peakRows animated activity rows", peakRows in 1..16)
        } finally {
            compose.mainClock.autoAdvance = true
        }
    }

    private fun checkTraceAtLatest(historySize: Int) {
        val blocks = List(historySize) { TraceBlock("previous-$it", content = "Earlier reply $it") } +
            TraceBlock("bottom", reasoning = "An explanation.\n".repeat(60))
        val list = LazyListState(firstVisibleItemIndex = Int.MAX_VALUE)
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(blocks, expandThoughts = false, list = list, modifier = Modifier.size(320.dp, 300.dp))
            }
        }
        val latest = compose.onNodeWithContentDescription(label(R.string.latest_message))
        val heading = compose.onNodeWithText(label(R.string.reasoning))
        val bottom = traceRowOffset(list, "latest-edge")
        latest.assertDoesNotExist()
        compose.mainClock.autoAdvance = false
        try {
            repeat(2) {
                heading.performTouchInput { click(Offset(width * 0.1f, center.y)) }
                repeat(20) { frame ->
                    compose.mainClock.advanceTimeByFrame()
                    assertEquals("Trace bottom on frame $frame", bottom, traceRowOffset(list, "latest-edge"), 1f)
                    latest.assertDoesNotExist()
                }
            }
            heading.performClick()
            compose.mainClock.advanceTimeBy(400)
        } finally {
            compose.mainClock.autoAdvance = true
        }
        compose.onNodeWithTag("transcript").performTouchInput { swipeDown(durationMillis = 600) }
        latest.assertIsDisplayed()
        latest.performClick()
        compose.waitUntil(5_000) { !list.canScrollForward }
        latest.assertDoesNotExist()
    }

    @Test
    fun expandingAndCollapsingAnEarlierTraceKeepsTheFollowingReplyInPlace() {
        val list = LazyListState()
        val blocks = listOf(
            TraceBlock("before", content = "Before the trace"),
            TraceBlock("middle", reasoning = (1..7).joinToString("\n") { "Detail line $it" }),
            TraceBlock("after", content = "The reply immediately after the trace"),
        ) + List(24) { TraceBlock("history-$it", content = "Later reply $it") }
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(blocks, expandThoughts = false, list = list, modifier = Modifier.size(320.dp, 300.dp))
            }
        }
        val heading = compose.onNodeWithText(label(R.string.reasoning))
        val latest = compose.onNodeWithContentDescription(label(R.string.latest_message))
        val anchor = traceRowOffset(list, "message:after:0")
        latest.assertIsDisplayed()
        compose.mainClock.autoAdvance = false
        try {
            repeat(2) {
                heading.performClick()
                repeat(20) {
                    compose.mainClock.advanceTimeByFrame()
                    assertEquals(anchor, traceRowOffset(list, "message:after:0"), 1f)
                    latest.assertIsDisplayed()
                }
            }
        } finally {
            compose.mainClock.autoAdvance = true
        }
    }

    @Test
    fun expandingToolDetailsKeepsTheStepBottomFixed() {
        val list = LazyListState()
        val blocks = listOf(
            TraceBlock("tool", tool = "lookup_fixture", result = "The saved tool result."),
            TraceBlock("after-tool", content = "The reply after the tool"),
        ) + List(20) { TraceBlock("later-tool-$it", content = "Later reply $it") }
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(blocks, expandThoughts = true, list = list, expandActivity = true, modifier = Modifier.size(320.dp, 300.dp))
            }
        }
        val anchor = traceRowOffset(list, "message:after-tool:0")
        compose.onNodeWithText("lookup fixture").performClick()
        compose.onNodeWithText("The saved tool result.").assertIsDisplayed()
        assertEquals(anchor, traceRowOffset(list, "message:after-tool:0"), 1f)
    }

    private fun traceRowOffset(list: LazyListState, key: String): Float {
        compose.waitForIdle()
        val rows = list.layoutInfo.visibleItemsInfo
        return checkNotNull(rows.firstOrNull { it.key == key }) {
            "Missing anchor $key. Visible rows: " + rows.joinToString { "${it.key}@${it.offset}" }
        }.offset.toFloat()
    }

    @Test
    fun recordTraceAnchoring() {
        assumeTrue(BuildConfig.APPLICATION_ID.endsWith(".qa") &&
            InstrumentationRegistry.getArguments().getString("traceVisual") == "true")
        val list = LazyListState()
        val earlier = List(14) { TraceBlock("earlier-$it", content = "Earlier reply " + (it + 1)) }
        val blocks = earlier + listOf(
            TraceBlock("before", content = "The reply before the trace"),
            TraceBlock("middle", reasoning = (1..8).joinToString("\n") { "Visible trace detail $it" }),
            TraceBlock("after", content = "The reply after the trace"),
        ) + List(55) { TraceBlock("history-$it", content = "Later reply " + (it + 1)) } +
            TraceBlock("latest", reasoning = (1..20).joinToString("\n") { "Latest trace detail $it" })
        compose.setContent {
            MiniRPTheme {
                Column(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.surface).padding(vertical = 24.dp)) {
                    Text("Trace expansion", Modifier.padding(horizontal = 16.dp, vertical = 12.dp),
                        style = MaterialTheme.typography.titleLarge)
                    TraceLog(blocks, expandThoughts = false, list = list, modifier = Modifier.fillMaxWidth().weight(1f))
                }
            }
        }
        val heading = compose.onNodeWithText(label(R.string.reasoning))
        val latest = compose.onNodeWithContentDescription(label(R.string.latest_message))
        val offset = with(compose.density) { 260.dp.roundToPx() }
        compose.runOnIdle { list.requestScrollToItem(earlier.size + 1, -offset) }
        val middleBottom = traceRowOffset(list, "message:after:0")
        SystemClock.sleep(900)
        fun demonstrate(anchor: String, expected: Float, atLatest: Boolean) {
            compose.mainClock.autoAdvance = false
            try {
                repeat(2) {
                    heading.performTouchInput { click(Offset(width * 0.1f, center.y)) }
                    repeat(16) {
                        compose.mainClock.advanceTimeByFrame()
                        assertEquals(expected, traceRowOffset(list, anchor), 1f)
                        if (atLatest) latest.assertDoesNotExist() else latest.assertIsDisplayed()
                        SystemClock.sleep(35)
                    }
                    SystemClock.sleep(750)
                }
            } finally {
                compose.mainClock.autoAdvance = true
            }
        }
        demonstrate("message:after:0", middleBottom, atLatest = false)
        latest.performClick()
        compose.waitUntil(5_000) { !list.canScrollForward }
        val latestBottom = traceRowOffset(list, "latest-edge")
        SystemClock.sleep(1_000)
        demonstrate("latest-edge", latestBottom, atLatest = true)
        SystemClock.sleep(450)
    }

    @Test
    fun growingVisibleTraceKeepsItsReadingPositionUntilReturningToLatest() {
        val trace = TraceBlock("live-trace", reasoning = "Thinking line\n".repeat(160), streaming = true)
        val blocks = mutableStateOf(listOf(trace))
        val list = LazyListState(firstVisibleItemIndex = Int.MAX_VALUE)
        compose.setContent {
            MaterialExpressiveTheme { TraceLog(blocks.value, expandThoughts = true, list = list) }
        }
        val transcript = compose.onNodeWithTag("transcript")
        transcript.performTouchInput { swipeDown(durationMillis = 600) }
        fun traceOffset() = compose.runOnIdle {
            assertTrue(list.canScrollForward)
            list.layoutInfo.visibleItemsInfo.single { it.key == "activity-step:live-trace" }.offset
        }
        val offset = traceOffset()
        repeat(3) {
            compose.runOnIdle {
                blocks.value = listOf(trace.copy(reasoning = trace.reasoning + "New line\n".repeat(8 * (it + 1))))
            }
            assertEquals(offset, traceOffset())
        }
        val latest = compose.onNodeWithContentDescription(label(R.string.latest_message))
        latest.performClick()
        compose.waitUntil(5_000) { !latest.isDisplayed() }
        compose.runOnIdle {
            blocks.value = listOf(trace.copy(reasoning = trace.reasoning + "More at the end\n".repeat(30)))
        }
        compose.runOnIdle { assertTrue(!list.canScrollForward) }
    }
}
