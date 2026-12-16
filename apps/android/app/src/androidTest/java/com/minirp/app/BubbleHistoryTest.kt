package com.minirp.app

import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.key
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performClick
import com.minirp.app.ui.BubbleJump
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotDisplayed
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performScrollToKey
import androidx.compose.ui.test.performScrollToIndex
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.BubbleHistory
import com.minirp.app.ui.BubbleMessage
import com.minirp.app.ui.EnsembleChat
import org.junit.Assert.assertTrue
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class BubbleHistoryTest {
    @get:Rule val compose = createComposeRule()

    @Test fun newMessagesWaitForTheReaderToJumpBackAndSwitchingChannelsResetsScroll() {
        fun channel(name: String, newest: Int) = EnsembleChat(name, name, emptyList(),
            recentMessages = (newest - 4..newest).map { BubbleMessage("$it", "Actor", "$name $it", false) })
        val chat = mutableStateOf(channel("A", 5))
        lateinit var current: LazyListState
        compose.setContent {
            MaterialExpressiveTheme {
                val history = key(chat.value.id) { rememberLazyListState(initialFirstVisibleItemIndex = Int.MAX_VALUE) }
                androidx.compose.runtime.SideEffect { current = history }
                Column {
                    BubbleJump(history, history.canScrollForward, chat.value.unread > 0)
                    BubbleHistory(chat.value, Modifier.height(112.dp), history)
                }
            }
        }
        compose.onNodeWithText("A 5").assertIsDisplayed()
        compose.onNodeWithText("A 1").assertIsNotDisplayed()
        compose.onNodeWithTag("bubbleHistory").performScrollToKey("1")
        compose.runOnIdle {
            val messages = chat.value.recentMessages
            chat.value = chat.value.copy(recentMessages = messages.dropLast(1) + messages.last().copy(content = "Edited"))
        }
        compose.onNodeWithText("A 1").assertIsDisplayed()
        compose.onNodeWithText("Edited").assertIsNotDisplayed()
        compose.runOnIdle { chat.value = channel("A", 6).copy(unread = 1) }
        compose.onNodeWithText("A 6").assertIsNotDisplayed()
        compose.onNodeWithText("A 2").assertIsDisplayed()
        compose.mainClock.autoAdvance = false
        try {
            compose.onNodeWithTag("bubbleLatest").assertIsDisplayed().performClick()
            var intermediate = false
            repeat(12) {
                compose.mainClock.advanceTimeByFrame()
                if (compose.runOnUiThread { current.canScrollBackward && current.canScrollForward }) intermediate = true
            }
            assertTrue("Expected a smooth return to the latest message", intermediate)
        } finally {
            compose.mainClock.autoAdvance = true
        }
        compose.onNodeWithText("A 6").assertIsDisplayed()
        compose.onNodeWithTag("bubbleLatest").assertDoesNotExist()
        compose.runOnIdle { chat.value = channel("A", 7) }
        compose.onNodeWithText("A 7").assertIsDisplayed()
        compose.onNodeWithTag("bubbleHistory").performScrollToKey("3")
        compose.onNodeWithText("A 3").assertIsDisplayed()
        compose.runOnIdle { chat.value = channel("B", 6) }
        compose.onNodeWithText("B 6").assertIsDisplayed()
        compose.onNodeWithText("B 2").assertIsNotDisplayed()
    }

    @Test fun readingAnchorSurvivesTailGrowthAndEvictionOfAnOlderPreview() {
        fun message(id: Int, lines: Int = 1) =
            BubbleMessage("$id", "Actor", List(lines) { "Line $id" }.joinToString("\n"), false)
        val chat = mutableStateOf(EnsembleChat("A", "A", emptyList(),
            recentMessages = listOf(message(1, 3), message(2), message(3), message(4), message(5))))
        compose.setContent {
            MaterialExpressiveTheme {
                BubbleHistory(chat.value, Modifier.height(112.dp), rememberLazyListState())
            }
        }
        compose.onNodeWithTag("bubbleHistory").performScrollToIndex(2)
        fun anchor() = compose.onNodeWithText("Line 3").assertIsDisplayed().fetchSemanticsNode().boundsInRoot.top
        val initial = anchor()
        compose.runOnIdle {
            chat.value = chat.value.copy(recentMessages = chat.value.recentMessages.dropLast(1) + message(5, 8))
        }
        assertEquals(initial, anchor(), 1f)
        compose.runOnIdle {
            chat.value = chat.value.copy(recentMessages = chat.value.recentMessages.drop(1) + message(6, 6))
        }
        assertEquals(initial, anchor(), 1f)
        compose.onNodeWithText(message(6, 6).content).assertIsNotDisplayed()
    }
}
