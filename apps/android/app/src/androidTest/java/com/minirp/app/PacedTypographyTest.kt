package com.minirp.app

import android.os.SystemClock
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.text.TextLayoutResult
import com.minirp.app.ui.CopilotChoices
import com.minirp.app.ui.CopilotState
import com.minirp.app.ui.CopilotUpdate
import com.minirp.app.ui.LocalReadingAnimationSince
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.finishMarkdown
import com.minirp.app.ui.rememberPacedText
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class PacedTypographyTest {
    @get:Rule val compose = createComposeRule()

    @Test
    fun disablingReadingAnimationFinishesTheVisibleMessage() {
        val text = "A long ensemble message that should appear in full when reading is disabled."
        val since = mutableStateOf<Long?>(0L)
        val started = SystemClock.elapsedRealtime() - 10_000
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(LocalReadingAnimationSince provides since.value) {
                    Text(rememberPacedText(text, 60_000, started) {})
                }
            }
        }
        assertTrue(layout("A long").layoutInput.text.length < text.length)
        compose.runOnIdle { since.value = null }
        compose.waitUntil(5_000) { compose.onNodeWithText(text).isDisplayed() }
        compose.runOnIdle { since.value = SystemClock.elapsedRealtime() }
        assertTrue(compose.onNodeWithText(text).isDisplayed())
    }

    private fun layout(prefix: String): TextLayoutResult {
        val node = compose.onNodeWithText(prefix, substring = true, useUnmergedTree = true)
        compose.waitUntil(5_000) { node.isDisplayed() }
        val results = mutableListOf<TextLayoutResult>()
        node.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(results) }
        return results.single()
    }

    private fun checkReveal(prefix: String, complete: String, finish: () -> Unit) {
        val partial = layout(prefix)
        assertTrue(partial.layoutInput.text.length < complete.length)
        compose.runOnIdle(finish)
        val final = layout(complete)
        assertEquals(partial.layoutInput.style.fontSize, final.layoutInput.style.fontSize)
        assertEquals(partial.layoutInput.style.lineHeight, final.layoutInput.style.lineHeight)
        assertEquals(partial.layoutInput.style.fontWeight, final.layoutInput.style.fontWeight)
        val initialHeight = partial.getLineBottom(0) - partial.getLineTop(0)
        assertEquals(initialHeight, final.getLineBottom(0) - final.getLineTop(0), 0.1f)
    }

    private fun transcript(block: TraceBlock, prefix: String, complete: String) {
        val duration = mutableStateOf(60_000)
        val start = SystemClock.elapsedRealtime() - 38_000
        compose.setContent {
            MiniRPTheme {
                TraceLog(listOf(block.copy(revealMs = duration.value, revealedFrom = start)), false,
                    list = rememberLazyListState())
            }
        }
        checkReveal(prefix, complete) { duration.value = 0 }
    }

    @Test
    fun ensembleCharacterWithStageDirection() {
        val first = "（翻开桌上的地图，指了指北边的山口。）"
        val last = "从这里出发，天黑前应该可以到达山脚下的营地。"
        transcript(TraceBlock("character", speaker = "向导", content = "$first\n\n$last").finishMarkdown(),
            "从这里", last)
    }

    @Test
    fun ensembleMultilineDialogue() {
        val first = "（他把地图放回了桌上。）"
        val last = "河对面还有一条路，沿着小溪走就能看见。"
        transcript(TraceBlock("dialogue", speaker = "向导", content = "$first\n$last").finishMarkdown(),
            "（他把", "$first $last")
    }

    @Test
    fun restoredCharacterHeading() {
        val text = "The western lookout is closed"
        transcript(TraceBlock("history", speaker = "Guide", content = "## $text", deferredMarkdown = true), "The west", text)
    }

    @Test
    fun singleChatHeading() {
        val text = "The eastern lookout is open"
        transcript(TraceBlock("reply", content = "## $text"), "The east", text)
    }

    @Test
    fun playerLine() {
        val text = "I will check the eastern exit."
        transcript(TraceBlock("player", speaker = "Player", user = true, content = text), "I will", text)
    }

    @Test
    fun narratorLine() {
        val text = "The fog clears above the lake."
        transcript(TraceBlock("narrator", user = true, system = true, speaker = "Narrator", content = text), "The fog", text)
    }

    @Test fun copilotUpdate() {
        val text = "Checking the route to the coast."
        val update = mutableStateOf(CopilotUpdate("progress", text, 60_000, SystemClock.elapsedRealtime() - 30_000))
        compose.setContent {
            MiniRPTheme {
                CopilotChoices(CopilotState(update = update.value), answer = { _, _ -> false })
            }
        }
        checkReveal("Checking", text) { update.value = update.value.copy(revealMs = 0) }
    }
}
