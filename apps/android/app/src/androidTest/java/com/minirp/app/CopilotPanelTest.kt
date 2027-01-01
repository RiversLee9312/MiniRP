package com.minirp.app

import android.os.SystemClock
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.ComposeTimeoutException
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToIndex
import androidx.compose.ui.test.performSemanticsAction
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentEditorDraft
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.CopilotChoice
import com.minirp.app.ui.CopilotChoices
import com.minirp.app.ui.CopilotHistorySheet
import com.minirp.app.ui.CopilotQuestion
import com.minirp.app.ui.CopilotState
import com.minirp.app.ui.CopilotUpdate
import com.minirp.app.ui.EnsembleActivityRoster
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PageScaffold
import java.util.concurrent.atomic.AtomicReference
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class CopilotPanelTest : CopilotWindowFixture() {
    @Test
    fun updatesUseOnePanelAndRemainVisibleAfterResume() {
        val info = mutableStateOf(CopilotState(enabled = true, working = true, awaitingStatus = true))
        compose.setContent { MiniRPTheme { CopilotChoices(info.value, answer = { _, _ -> false }) } }
        val replyLabel = compose.activity.getString(R.string.copilot_replying)
        compose.onNodeWithTag("copilot-response-placeholder").assertExists()
        compose.onNode(hasContentDescription(replyLabel) and
            hasAnyAncestor(hasTestTag("copilot-response-placeholder"))).assertExists()
        assertEquals(0, compose.onAllNodesWithText(replyLabel, useUnmergedTree = true).fetchSemanticsNodes().size)
        fun update(id: String, text: String) {
            compose.runOnIdle {
                info.value = info.value.copy(status = text, responseAcknowledged = true,
                    update = CopilotUpdate(id, text))
            }
            compose.waitUntil(5_000) { compose.onNodeWithText(text).isDisplayed() }
            compose.onNodeWithTag("copilot-response-placeholder").assertDoesNotExist()
        }
        update("a", "I’ll check the map.")
        update("b", "The exit is west.")
        compose.runOnIdle {
            info.value = info.value.copy(awaitingStatus = false, responseAcknowledged = false, working = false)
        }
        compose.onNodeWithText("The exit is west.").assertExists()
        update("c", "Here is the route.")
        compose.runOnIdle { info.value = info.value.copy(awaitingStatus = true, responseAcknowledged = false) }
        compose.onNodeWithTag("copilot-response-placeholder").assertExists()
        assertEquals(0, compose.onAllNodesWithText(replyLabel, useUnmergedTree = true).fetchSemanticsNodes().size)
        update("d", "I’ll check the bridge.")
    }

    @Test
    fun ensembleQuestionRevealsTextWithoutMovingItsOptions() {
        val optionText = "Check under the bench — look between the bench and the wall before opening the cabinet."
        val question = mutableStateOf(CopilotQuestion("fixture", "Where should we look for the missing key?",
            listOf(CopilotChoice("bench", optionText, 30_000)),
            revealMs = 30_000, startedAt = SystemClock.elapsedRealtime(), conversation = "lab"))
        var selected = ""
        compose.setContent {
            MiniRPTheme(darkTheme = false) {
                CopilotChoices(CopilotState(enabled = true, question = question.value), { _, option ->
                    selected = option
                    true
                })
            }
        }
        val option = compose.onNodeWithTag("copilot-choice-bench")
        val prompt = compose.onNodeWithTag("copilot-question-text")
        val before = option.fetchSemanticsNode().boundsInRoot
        val partial = prompt.captureToImage().asAndroidBitmap()
        compose.onNodeWithText(optionText, useUnmergedTree = true).assertExists()
        compose.runOnIdle { question.value = question.value.copy(startedAt = SystemClock.elapsedRealtime() - 30_000) }
        val complete = prompt.captureToImage().asAndroidBitmap()
        assertEquals(before, option.fetchSemanticsNode().boundsInRoot)
        assertFalse(partial.sameAs(complete))
        option.performClick()
        compose.runOnIdle { assertEquals("bench", selected) }
    }

    @Test
    fun historyAndTraceUseTheSavedMessagesSceneForBranching() {
        val choices = mutableListOf<Triple<String, String, Boolean>>()
        val actor = JSONObject().put("id", "reply").put("content", "Ada closes the hatch")
            .put("role", "assistant").put("speaker", "Ada").put("version", "saved")
        val response = JSONObject().put("items", JSONArray().put(JSONObject().put("block", actor)
            .put("branch_conversation", "lab")))
        val trace = androidx.compose.runtime.mutableStateOf(false)
        compose.setContent {
            MiniRPTheme {
                CopilotHistorySheet(trace.value, {}, { response }, null, { ByteArray(0) },
                    onBranch = { block, scene, after -> choices += Triple(block, scene, after) })
            }
        }
        val action = compose.onNode(hasContentDescription(compose.activity.getString(R.string.branch_chat)) and hasAnyAncestor(isDialog()))
        for (mode in listOf(false, true)) {
            compose.runOnIdle { trace.value = mode }
            compose.waitUntil(8_000) { action.isDisplayed() }
            action.performClick()
            compose.onNode(isDialog()).captureBottomBar(if (mode) "copilot-trace-branch" else "copilot-history-branch")
        }
        assertEquals(listOf(Triple("reply", "lab", true), Triple("reply", "lab", true)), choices)
    }

    @Test
    fun longFullReplyScrollsAndCollapsesInsideTheComposer() {
        val reply = (1..36).joinToString("\n") { "Report $it from the second deck." }
        val message = "Check the second deck."
        val draft = AgentEditorDraft(null, null).apply { text.value = message }
        val submitted = AtomicReference<String>()
        val state = ChatState(ready = true, preset = "fixture", chatId = "room",
            copilot = CopilotState(enabled = true, update = CopilotUpdate("full-test", reply)))
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        compose.setContent {
            MiniRPTheme {
                FixtureWindow(compact = true) {
                    PageScaffold(topBar = {}, snackbarHost = {}, drawBehindNavigation = true) {
                        AgentConversation(state, AgentRole.Chat, Modifier.fillMaxSize(), onCancel = {},
                            onSend = { submitted.set(it.text); true }, onModels = {}, editorDraft = draft,
                            showTranscript = false, onCopilotAnswer = { _, _, _ -> false },
                            composerStatus = {
                                EnsembleActivityRoster(emptyList(), emptyList(), emptyList(), emptyList(), emptyMap(), null)
                            })
                    }
                }
            }
        }
        val viewport = compose.onNodeWithTag("copilot-status-full-scroll")
        val header = compose.onNodeWithTag("copilot-status-full-header")
        val toggle = compose.onNodeWithTag("copilot-status-full-toggle")
        val input = compose.onNodeWithTag("composer")
        val send = compose.onNodeWithTag("send")
        fun assertActions() {
            toggle.assertIsDisplayed()
            input.assertIsDisplayed().assertTextContains(message)
            send.assertIsDisplayed().assertIsEnabled()
        }
        fun scrollRange() = viewport.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
        try {
            viewport.assertIsDisplayed()
            compose.onNodeWithText(reply).assertIsDisplayed()
            assertActions()
            val headerBounds = header.fetchSemanticsNode().boundsInRoot
            val viewportBounds = viewport.fetchSemanticsNode().boundsInRoot
            val inputBounds = input.fetchSemanticsNode().boundsInRoot
            val sendBounds = send.fetchSemanticsNode().boundsInRoot
            assertTrue(headerBounds.bottom <= viewportBounds.top)
            assertTrue(viewportBounds.bottom <= inputBounds.top)
            val scroll = scrollRange()
            assertTrue("The constrained reply must scroll", scroll.maxValue() > 0f)
            framePhase("reply-scroll") {
                val middle = scroll.maxValue() / 2
                viewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, middle - scroll.value()) }
                compose.waitUntil(5_000) {
                    scroll.value() > 0f && scroll.value() < scroll.maxValue() &&
                        kotlin.math.abs(scroll.value() - middle) <= 1f
                }
            }
            assertEquals(headerBounds, header.fetchSemanticsNode().boundsInRoot)
            assertEquals(inputBounds, input.fetchSemanticsNode().boundsInRoot)
            assertEquals(sendBounds, send.fetchSemanticsNode().boundsInRoot)
            assertActions()
            compose.onRoot().captureBottomBar("copilot-full-reply-overflow")
            framePhase("reply-disclosure-compact") {
                toggle.performClick()
                compose.waitUntil(5_000) { !viewport.isDisplayed() }
                assertActions()
                toggle.performClick()
                compose.waitUntil(5_000) { viewport.isDisplayed() }
                assertTrue("The expanded reply must still scroll", scrollRange().maxValue() > 0f)
                assertActions()
            }
            send.performClick()
            compose.waitUntil(5_000) { submitted.get() == message }
        } catch (error: AssertionError) {
            throw AssertionError("Compact Composer reply layout: ${replyLayout()}", error)
        } catch (error: ComposeTimeoutException) {
            throw AssertionError("Compact Composer reply layout: ${replyLayout()}", error)
        }
    }

    @Test
    fun historyAndTracePrependASecondPageAtTheScrollEdge() {
        val calls = mutableListOf<Int?>()
        compose.setContent {
            val mode = androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf(false) }
            val trace = mode.value
            androidx.compose.runtime.key(trace) {
                MiniRPTheme {
                    CopilotHistorySheet(trace, onDismiss = { mode.value = true }, load = { before ->
                        calls += before
                        val rows = if (before == null) 60..119 else 0..59
                        JSONObject().put("before", if (before == null) 60 else JSONObject.NULL)
                            .put("items", JSONArray(rows.map { index ->
                                JSONObject().put("kind", "copilot_status").put("id", "status-$index")
                                    .put("style", if (index % 3 == 0) "full" else "compact")
                                    .put("text", "Copilot update $index")
                            }))
                    }, displayAssets = null, loadThumbnail = { error("No attachment") })
                }
            }
        }
        repeat(2) {
            val history = compose.onNodeWithTag("transcript")
            compose.waitUntil(8_000) { compose.onNodeWithText("Copilot update 119").isDisplayed() }
            history.performScrollToIndex(0)
            compose.waitUntil(8_000) { calls.size >= (it + 1) * 2 }
            history.performScrollToIndex(0)
            compose.waitUntil(8_000) { compose.onNodeWithText("Copilot update 0").isDisplayed() }
            compose.onNodeWithText(compose.activity.getString(R.string.load_more)).assertDoesNotExist()
            compose.onNode(isDialog()).captureBottomBar(if (it == 0) "copilot-history-paged" else "copilot-trace-paged")
            if (it == 0) compose.onNodeWithContentDescription(compose.activity.getString(R.string.close)).performClick()
        }
        assertEquals(listOf(null, 60, null, 60), calls)
    }
}
