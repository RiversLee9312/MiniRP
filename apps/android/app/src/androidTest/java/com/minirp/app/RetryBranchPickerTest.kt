package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.material3.Surface
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.*
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test

class RetryBranchPickerTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    private val ids = listOf("original", "second", "third")
    private val requests = mutableListOf<Pair<String, String>>()
    private val index = mutableIntStateOf(1)

    private fun show(narrow: Boolean = false) {
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(
                    LocalLayoutDirection provides if (narrow) LayoutDirection.Rtl else LayoutDirection.Ltr,
                    LocalDensity provides Density(LocalDensity.current.density, if (narrow) 2f else 1f),
                ) {
                    val branches = decodeBlock(JSONObject().put("id", "end")
                        .put("retry_index", index.intValue).put("retry_branches", org.json.JSONArray(ids))).retryBranches
                    BranchMotionHost {
                        Surface(Modifier.safeDrawingPadding().width(if (narrow) 260.dp else 400.dp)
                            .branchEntrance(ids[index.intValue]).testTag("actions")) {
                            ReplyActions("example", "end", true, { error("forked") },
                                onReplay = { error("replayed") }, retryId = "input",
                                branches = branches, onSwitchBranch = { block, target ->
                                    requests += block to target
                                    index.intValue = ids.indexOf(target)
                                }, onDetails = if (narrow) ({}) else null)
                        }
                    }
                }
            }
        }
    }

    private fun node(tag: String) = compose.onNodeWithTag("$tag:end")
    private fun position(value: Int) = compose.onNodeWithContentDescription(
        compose.activity.getString(R.string.branch_position, value, ids.size)
    ).assertIsDisplayed()

    @Test
    fun switchesExistingSiblingsInBothDirectionsWithoutReplaying() {
        show()
        position(2)
        val picker = node("branch-picker").getUnclippedBoundsInRoot()
        val fork = node("branch-reply").getUnclippedBoundsInRoot()
        assertEquals(compose.onNodeWithTag("actions").getUnclippedBoundsInRoot().right, picker.right)
        assertTrue(picker.left >= fork.right && picker.top < fork.bottom)
        compose.onRoot().captureBottomBar("branch-switch")
        node("branch-next").performClick()
        position(3)
        node("branch-next").assertIsNotEnabled()
        node("branch-previous").performClick()
        position(2)
        node("branch-previous").performClick()
        position(1)
        node("branch-previous").assertIsNotEnabled()
        compose.runOnIdle { assertEquals(listOf("end" to "third", "end" to "second", "end" to "original"), requests) }
    }

    @Test
    fun narrowRtlLargeTextKeepsControlsAndReversesMidTransition() {
        show(narrow = true)
        position(2)
        val picker = node("branch-picker").getUnclippedBoundsInRoot()
        assertEquals(compose.onNodeWithTag("actions").getUnclippedBoundsInRoot().left, picker.left)
        assertTrue(picker.top >= node("reply-details").getUnclippedBoundsInRoot().bottom)
        assertTrue(node("branch-previous").getUnclippedBoundsInRoot().left >
            node("branch-next").getUnclippedBoundsInRoot().right)
        compose.onRoot().captureBottomBar("branch-switch-rtl-large")
        compose.mainClock.autoAdvance = false
        try {
            node("branch-next").performClick()
            compose.mainClock.advanceTimeBy(80)
            node("branch-previous").performClick()
            compose.mainClock.advanceTimeBy(80)
            node("branch-picker").assertIsDisplayed()
        } finally {
            compose.mainClock.autoAdvance = true
        }
        position(2)
        compose.runOnIdle { assertEquals(listOf("end" to "third", "end" to "second"), requests) }
    }

    @Test
    fun streamingInputPickerKeepsItsGapFromTheBubble() = checkStreamingInputPicker(LayoutDirection.Ltr)

    @Test
    fun streamingInputPickerKeepsItsGapAndEndAlignmentInWideRtlViewport() = checkStreamingInputPicker(LayoutDirection.Rtl)

    private fun checkStreamingInputPicker(direction: LayoutDirection) {
        val branches = RetryBranches.parse(ids.size, 1, ids::get)
        val message = TraceBlock("input", user = true, content = "Where next?", version = "saved", retryBranches = branches)
        var reply by mutableStateOf(TraceBlock("answer", content = "North", streaming = true))
        var finished by mutableStateOf(false)
        val viewport = if (direction == LayoutDirection.Rtl) Modifier.size(360.dp, 240.dp) else Modifier.size(312.dp, 360.dp)
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(LocalLayoutDirection provides direction) {
                    TraceLog(
                        if (finished) listOf(message, reply, TraceBlock("footer", version = "saved", retryBranches = branches,
                            replyEnd = ReplyEnd(reply.content, reply.id, message.id))) else listOf(message, reply),
                        expandThoughts = false,
                        modifier = Modifier.safeDrawingPadding().then(viewport),
                        onSwitchBranch = { _, _ -> },
                    )
                }
            }
        }

        val bubble = compose.onNodeWithTag("user-message:input")
        val picker = compose.onNodeWithTag("branch-picker:input")
        fun assertInputPickerPlacement() {
            val bounds = bubble.getUnclippedBoundsInRoot()
            val controls = picker.assertIsDisplayed().getUnclippedBoundsInRoot()
            assertTrue(controls.top - bounds.bottom in 3.dp..5.dp)
            if (direction == LayoutDirection.Rtl) assertEquals(bounds.left, controls.left)
            else assertEquals(bounds.right, controls.right)
            compose.onNodeWithTag("branch-next:input").assertIsEnabled()
        }
        assertInputPickerPlacement()
        compose.runOnIdle { reply = reply.copy(content = "North, through the open gate.") }
        compose.waitUntil(10_000) { compose.onNodeWithText("North, through the open gate.").isDisplayed() }
        assertInputPickerPlacement()
        compose.runOnIdle {
            reply = reply.copy(streaming = false)
            finished = true
        }
        picker.assertDoesNotExist()
        compose.onNodeWithTag("branch-picker:footer").assertIsDisplayed()
    }

    @Test
    fun switchingBackToLongHistoryFindsFooterThenRespectsScrollingAndJumpToLatest() {
        fun transcript(position: Int, before: Int, after: Int) = buildList {
            val branches = RetryBranches.parse(ids.size, position, ids::get)
            repeat(before) { add(TraceBlock("before-$it", user = true, content = "Earlier $it")) }
            add(TraceBlock("input-$position", user = true, content = "Flag?", version = "saved", retryBranches = branches))
            add(TraceBlock("answer-$position", content = "North"))
            add(TraceBlock("end-$position", version = "saved", retryBranches = branches,
                replyEnd = ReplyEnd("North", "answer-$position", "input-$position")))
            repeat(after) { add(TraceBlock("later-$it", user = true, content = "Later $it")) }
        }
        val child = transcript(1, 0, 0)
        var original by mutableStateOf(transcript(0, 140, 400))
        compose.setContent {
            MiniRPTheme {
                BranchMotionHost {
                    val owner = ids[index.intValue]
                    key(owner) {
                        TraceLog(if (index.intValue == 1) child else original, false,
                            Modifier.safeDrawingPadding().height(360.dp).branchEntrance(owner),
                            historyKey = owner, branchWorkspace = owner,
                            onSwitchBranch = { _, target -> index.intValue = ids.indexOf(target) })
                    }
                }
            }
        }
        compose.onNodeWithTag("branch-previous:end-1").performClick()
        val footer = compose.onNodeWithTag("branch-next:end-0")
        compose.waitUntil(10_000) { footer.isDisplayed() }
        compose.onRoot().captureBottomBar("branch-long-anchor")
        val timeline = compose.onNodeWithTag("transcript")
        timeline.performScrollToKey("message:later-56")
        compose.waitUntil(10_000) { compose.onNodeWithText("Later 56").isDisplayed() }
        compose.runOnIdle { original = original + TraceBlock("last", user = true, content = "Latest") }
        compose.onNodeWithText("Later 56").assertIsDisplayed()
        footer.assertIsNotDisplayed()
        timeline.performScrollToKey("message:later-95")
        compose.onNodeWithText("Later 95").assertIsDisplayed()
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.latest_message)).performClick()
        compose.waitUntil(10_000) { compose.onNodeWithText("Latest").isDisplayed() }
    }
}
