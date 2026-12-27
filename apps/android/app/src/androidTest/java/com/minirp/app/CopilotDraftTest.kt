package com.minirp.app

import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTextInputSelection
import androidx.compose.ui.text.TextRange
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.R
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentEditorDraft
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.QuoteAttachment
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.CopilotChoice
import com.minirp.app.ui.CopilotQuestion
import com.minirp.app.ui.CopilotState
import com.minirp.app.ui.CopilotUpdate
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.RoomQuestionPrompt
import kotlinx.coroutines.CompletableDeferred
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Rule
import org.junit.Test

class CopilotDraftTest {
    @get:Rule val compose = createComposeRule()

    private val idle = CopilotState(enabled = true)
    private val working = idle.copy(working = true)
    private val replying = working.copy(awaitingStatus = true)
    private val status = CopilotUpdate("progress", "Checking the map.")
    private val prompt = CopilotQuestion("first", "Where next?",
        listOf(CopilotChoice("north", "North"), CopilotChoice("south", "South")), conversation = "lab")
    private val asking = idle.copy(question = prompt)
    private val current = mutableStateOf(idle)
    private val environment = idle.copy(question = prompt.copy(id = "world"))
    private val input get() = compose.onNodeWithTag("composer")
    private val text get() = input.fetchSemanticsNode().config[SemanticsProperties.EditableText].text
    private val sent = mutableListOf<Pair<String, String>>()
    private var accept = false
    private var receipt: CompletableDeferred<Boolean>? = null

    private val sentQuotes = mutableListOf<String>()

    private fun open(editor: AgentEditorDraft? = null) {
        compose.setContent {
            MiniRPTheme {
                val info = current.value
                val world = if (info == environment) RoomQuestionPrompt(checkNotNull(info.question), "Narrator") { draft, _ ->
                    sent += "world" to draft.text
                    accept
                } else null
                AgentConversation(
                    ChatState(ready = true, preset = "fixture", chatId = "room", copilot = if (world == null) info else idle),
                    AgentRole.Chat, Modifier, onCancel = {}, onModels = {},
                    onSend = { draft ->
                        sent += (info.question?.id ?: "message") to draft.text
                        receipt?.await() ?: accept
                    },
                    onCopilotAnswer = { question, option, draft ->
                        sent += "${question.id}-$option" to draft.text
                        sentQuotes += draft.quotes.map { it.id }
                        current.value = replying
                        true
                    },
                    editorDraft = editor, environmentQuestion = world, showTranscript = false,
                    sceneKey = if (info == working) "market" else "station",
                )
            }
        }
        input.performClick().performTextInput("先看看地图")
    }

    @Test
    fun everyPanelTransitionPreservesEditorFocusSelectionAndText() {
        open()
        val selection = TextRange(1, 3)
        input.performTextInputSelection(selection)
        val id = input.fetchSemanticsNode().id
        val states = listOf(idle, working, working.copy(update = status), replying,
            replying.copy(responseAcknowledged = true, update = status),
            replying.copy(responseAcknowledged = true, update = status.copy(id = "long", text = "Reading the route and checking the next waypoint.")),
            idle.copy(waitingForCharacters = true), idle.copy(responseQueued = true, awaitingStatus = true),
            asking, asking.copy(question = prompt.copy(id = "second")), environment)
        fun show(info: CopilotState) {
            compose.runOnIdle { current.value = info }
            val node = input.assertIsFocused().fetchSemanticsNode()
            assertEquals(id, node.id)
            assertEquals(selection, node.config[SemanticsProperties.TextSelectionRange])
            assertEquals("先看看地图", node.config[SemanticsProperties.EditableText].text)
        }
        states.forEachIndexed { index, from ->
            show(from)
            for (to in states.drop(index + 1)) {
                show(to)
                show(from)
            }
        }
    }

    @Test
    fun lateReceiptDoesNotClearAnAnswerToANewQuestion() {
        val editor = AgentEditorDraft(null, null)
        val pending = CompletableDeferred<Boolean>()
        receipt = pending
        open(editor)
        input.performImeAction()
        compose.waitForIdle()
        assertEquals("message" to "先看看地图", sent.single())
        compose.runOnIdle {
            current.value = asking
            editor.text.value = "改走南边"
            pending.complete(true)
        }
        compose.waitForIdle()
        assertEquals("改走南边", text)
    }

    @Test
    fun choosingAnOptionOnlyAttachesQuotesAddedDuringTheQuestion() {
        val editor = AgentEditorDraft(null, null)
        val prior = QuoteAttachment("prior", "Unsent note")
        editor.quotes.value = listOf(prior)
        open(editor)
        compose.runOnIdle { current.value = asking }
        compose.runOnIdle { editor.quotes.value += QuoteAttachment("answer", "Map reference") }
        compose.onNodeWithTag("copilot-choice-north").performClick()
        compose.waitForIdle()
        assertEquals(listOf("answer"), sentQuotes)
        assertEquals(listOf(prior), editor.quotes.value)
        assertEquals("先看看地图", text)
    }

    @Test
    fun optionDoesNotSendTextAndFailedSubmissionKeepsDraft() {
        open()
        compose.runOnIdle { current.value = asking }
        compose.onNodeWithTag("copilot-choice-north").performClick()
        compose.waitForIdle()
        assertEquals("first-north" to "", sent.single())
        assertEquals("先看看地图", text)
        compose.runOnIdle { current.value = asking.copy(question = prompt.copy(id = "next")) }
        input.performClick().performImeAction()
        compose.waitForIdle()
        assertEquals("next" to "先看看地图", sent.last())
        assertEquals("先看看地图", text)
        compose.runOnIdle { accept = true }
        input.performImeAction()
        compose.waitUntil(5_000) { text.isEmpty() }
        compose.runOnIdle { current.value = idle }
        assertEquals("", text)
    }

    @Test
    fun manualPauseDisablesQuestionOptionsAndInputWithLocalizedHint() {
        var answered = false
        val info = CopilotState(enabled = true, question = prompt)
        val paused = mutableStateOf(true)
        compose.setContent {
            MiniRPTheme {
                AgentConversation(
                    ChatState(ready = true, preset = "fixture", chatId = "room", copilot = info,
                        roomPaused = paused.value),
                    AgentRole.Chat, Modifier, onCancel = {}, onModels = {}, onSend = { false },
                    onCopilotAnswer = { _, _, _ -> answered = true; true }, showTranscript = false)
            }
        }
        val hint = InstrumentationRegistry.getInstrumentation().targetContext.getString(R.string.core_error_room_paused)
        compose.onNodeWithTag("copilot-choice-north").assertIsNotEnabled()
        compose.onNodeWithTag("copilot-choice-south").assertIsNotEnabled()
        compose.onNodeWithTag("composer").assertIsNotEnabled()
        compose.onNodeWithTag("send").assertIsNotEnabled()
        compose.onNodeWithText(hint).assertIsDisplayed()
        assertEquals(LiveRegionMode.Polite, compose.onNodeWithTag("copilot-paused-hint")
            .fetchSemanticsNode().config[SemanticsProperties.LiveRegion])
        assertFalse(answered)
        compose.runOnIdle { paused.value = false }
        compose.onNodeWithTag("copilot-choice-north").assertIsEnabled()
        compose.onNodeWithTag("composer").assertIsEnabled()
        compose.onNodeWithTag("send").assertIsNotEnabled()
        compose.onNodeWithTag("copilot-choice-north").performClick()
        compose.waitUntil(5_000) { answered }
        assertEquals(true, answered)
    }
}
