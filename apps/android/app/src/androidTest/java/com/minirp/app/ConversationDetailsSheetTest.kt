package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.navigationevent.findViewTreeNavigationEventDispatcherOwner
import com.minirp.app.ui.*
import kotlinx.coroutines.CompletableDeferred
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import java.text.NumberFormat

class ConversationDetailsSheetTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    private fun label(id: Int) = compose.activity.getString(id)
    private val sample = ConversationDetails(
        messages = 8, requests = 3, tools = 1, inputTokens = 6000, outputTokens = 1000,
        cachedTokens = 2300, reasoningTokens = 85, contextTokens = 500, contextWindow = 2000,
        estimated = true, partial = true, model = "Fixture model", durationMs = 1938, firstTextMs = 310,
    )

    @Test
    fun professionalModeControlsBothEntryPointsAndDismissesOpenDetails() {
        var enabled by mutableStateOf(false)
        val loaded = mutableListOf<Pair<String, String>>()
        val blocks = listOf(
            TraceBlock("answer", content = "Fixture"),
            TraceBlock("end", version = "snapshot", replyEnd = ReplyEnd("Fixture", "answer"),
                branchConversation = "scene"),
        )
        compose.setContent {
            MiniRPTheme {
                val state = ChatState(chatId = "fixture", professionalMode = enabled)
                val details = rememberDetailsActions(state.professionalMode, state.chatId) { block, scene ->
                    loaded += block to scene
                    sample
                }
                Column {
                    ChatToolbar(state, {}, {}, {}, details = details)
                    TraceLog(blocks, false, Modifier.weight(1f), onBranchReply = {}, onReplyDetails = details?.reply)
                }
            }
        }
        val menu = compose.onNodeWithContentDescription(label(R.string.more_options))
        val session = compose.onNodeWithText(label(R.string.conversation_details))
        val reply = compose.onNodeWithTag("reply-details:end")
        val sheet = compose.onNodeWithTag("details-sheet")
        reply.assertDoesNotExist()
        menu.performClick()
        session.assertDoesNotExist()
        compose.onNodeWithText(label(R.string.world)).performClick()
        compose.runOnIdle {
            assertTrue(loaded.isEmpty())
            enabled = true
        }
        val branch = compose.onNodeWithTag("branch-reply:end").fetchSemanticsNode().boundsInRoot
        val info = reply.assertContentDescriptionEquals(label(R.string.reply_details)).fetchSemanticsNode().boundsInRoot
        assertEquals(branch.center.y, info.center.y, 1f)
        assertTrue(!branch.overlaps(info))
        reply.performClick()
        sheet.assertIsDisplayed().captureBottomBar("details-reply")
        val locale = compose.activity.resources.configuration.locales[0]
        compose.onNodeWithText(NumberFormat.getIntegerInstance(locale).format(7000)).assertIsDisplayed()
        compose.onNodeWithText(label(R.string.details_partial)).performScrollTo().assertIsDisplayed()
        compose.onNodeWithText(NumberFormat.getPercentInstance(locale).format(.25)).performScrollTo().assertIsDisplayed()
        compose.onNodeWithText(label(R.string.details_estimated)).performScrollTo().assertIsDisplayed()
        compose.onNodeWithText(label(R.string.details_messages)).assertDoesNotExist()
        compose.runOnIdle {
            assertEquals(listOf("end" to "scene"), loaded)
            enabled = false
        }
        sheet.assertDoesNotExist()
        reply.assertDoesNotExist()
        compose.runOnIdle { enabled = true }
        sheet.assertDoesNotExist()
        menu.performClick()
        session.performClick()
        sheet.assertIsDisplayed().captureBottomBar("details-session")
        compose.onNodeWithText(label(R.string.details_messages)).performScrollTo().assertIsDisplayed()
        compose.runOnIdle {
            assertEquals(listOf("end" to "scene", "" to ""), loaded)
            enabled = false
        }
        sheet.assertDoesNotExist()
    }

    @Test
    fun largeRtlSheetRetriesAndRestoresCancelledPredictiveBack() {
        var open by mutableStateOf(true)
        var attempts = 0
        compose.setContent {
            CompositionLocalProvider(
                LocalLayoutDirection provides LayoutDirection.Rtl,
                LocalDensity provides Density(LocalDensity.current.density, 1.5f),
            ) {
                MiniRPTheme(darkTheme = true) {
                    if (open) ConversationDetailsSheet(false, {
                        if (attempts++ == 0) error("Fixture")
                        sample.copy(model = "Long model name ".repeat(12))
                    }, { open = false })
                }
            }
        }
        compose.onNodeWithText(label(R.string.details_load_failed)).assertIsDisplayed()
        compose.onNodeWithText(label(R.string.retry)).performScrollTo().performClick()
        val last = compose.onNodeWithText(label(R.string.details_first_text))
        last.performScrollTo().assertIsDisplayed()
        val sheet = compose.onNodeWithTag("details-sheet")
        val view = (sheet.fetchSemanticsNode().root as ViewRootForTest).view
        val input = DirectNavigationEventInput()
        val dispatcher = compose.runOnIdle {
            checkNotNull(view.findViewTreeNavigationEventDispatcherOwner()).navigationEventDispatcher.apply { addInput(input) }
        }
        try {
            val close = compose.onNodeWithContentDescription(label(R.string.close))
            val width = close.assertIsDisplayed().fetchSemanticsNode().boundsInRoot.width
            fun start() = compose.runOnIdle {
                input.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_RIGHT))
                input.backProgressed(NavigationEvent(progress = .55f, swipeEdge = NavigationEvent.EDGE_RIGHT))
            }
            start()
            assertTrue(close.fetchSemanticsNode().boundsInRoot.width < width)
            compose.runOnIdle { input.backCancelled() }
            assertEquals(width, close.fetchSemanticsNode().boundsInRoot.width, 1f)
            last.assertIsDisplayed()
            start()
            compose.runOnIdle { input.backCompleted() }
            sheet.assertDoesNotExist()
            compose.runOnIdle { assertEquals(2, attempts) }
        } finally {
            compose.runOnIdle { dispatcher.removeInput(input) }
        }
    }

    @Test
    fun loadingAndScrollingKeepBothDetailsSheetsAtTheSameAnchor() {
        var selected by mutableStateOf<Boolean?>(null)
        var loading = CompletableDeferred<ConversationDetails>()
        compose.setContent {
            CompositionLocalProvider(LocalDensity provides Density(LocalDensity.current.density, 1.5f)) {
                MiniRPTheme(darkTheme = true) {
                    selected?.let { reply ->
                        ConversationDetailsSheet(reply, { loading.await() }, { selected = null },
                            sentAtMs = if (reply) 1_700_000_000_000L else 0L)
                    }
                }
            }
        }
        for (reply in listOf(false, true)) {
            compose.runOnIdle {
                loading = CompletableDeferred()
                selected = reply
            }
            val sheet = compose.onNodeWithTag("details-sheet")
            val body = compose.onNodeWithTag("details-scroll")
            val close = compose.onNodeWithContentDescription(label(R.string.close))
            val anchor = sheet.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val header = close.fetchSemanticsNode().boundsInRoot
            fun assertAnchor() {
                val current = sheet.fetchSemanticsNode().boundsInRoot
                assertEquals(anchor.top, current.top, 1f)
                assertEquals(anchor.bottom, current.bottom, 1f)
                assertEquals(header.top, close.fetchSemanticsNode().boundsInRoot.top, 1f)
            }
            compose.mainClock.autoAdvance = false
            try {
                compose.runOnIdle { loading.complete(sample.copy(model = "Long model name ".repeat(40))) }
                repeat(16) {
                    compose.mainClock.advanceTimeBy(32)
                    assertAnchor()
                }
            } finally {
                compose.mainClock.autoAdvance = true
            }
            fun scroll() = body.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
            assertTrue(scroll().maxValue() > 0f)
            body.performTouchInput { swipeUp(durationMillis = 450) }
            assertTrue("The details body must scroll", scroll().value() > 0f)
            assertAnchor()
            val last = compose.onNodeWithText(label(R.string.details_first_text))
            last.performScrollTo().assertIsDisplayed()
            val scrolled = scroll().value()
            body.performTouchInput {
                val start = Offset(center.x, height * .2f)
                swipe(start, start + Offset(0f, minOf(scrolled / 2, height * .5f)), durationMillis = 450)
            }
            val reversed = scroll().value()
            assertTrue("Reverse scrolling must consume the gesture: $scrolled -> $reversed", reversed < scrolled)
            assertAnchor()
            last.performScrollTo().assertIsDisplayed()
            sheet.captureBottomBar(if (reply) "details-reply-scroll" else "details-session-scroll")
            close.performClick()
            sheet.assertDoesNotExist()
        }
    }

    @Test
    fun openingDetailsFromTheEditorKeepsTheDraftAndShowsMissingUsage() {
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        val state = ChatState(chatId = "fixture", professionalMode = true)
        compose.setContent {
            MiniRPTheme {
                val details = rememberDetailsActions(state.professionalMode, state.chatId) { _, _ ->
                    ConversationDetails(messages = 1)
                }
                AgentPanel(AgentRole.World, emptyList(), null, {}, details = details, conversation = { modifier ->
                    AgentConversation(state, AgentRole.World, modifier, {}, { false }, {})
                })
            }
        }
        val field = compose.onNodeWithTag("composer")
        field.performTouchInput { click() }
        val decor = compose.activity.window.decorView
        fun keyboardVisible() = ViewCompat.getRootWindowInsets(decor)?.isVisible(WindowInsetsCompat.Type.ime()) == true
        compose.waitUntil(8_000) { keyboardVisible() }
        field.performTextInput("Unsent draft")
        compose.onNodeWithContentDescription(label(R.string.conversation_details)).performClick()
        compose.waitUntil(8_000) { !keyboardVisible() }
        compose.onNodeWithText(label(R.string.details_unavailable)).assertIsDisplayed()
        compose.onNodeWithTag("details-total", useUnmergedTree = true).assertDoesNotExist()
        compose.onNodeWithTag("details-context").assertDoesNotExist()
        compose.onNodeWithContentDescription(label(R.string.close)).performClick()
        compose.onNodeWithTag("details-sheet").assertDoesNotExist()
        field.assertTextContains("Unsent draft")
    }
}
