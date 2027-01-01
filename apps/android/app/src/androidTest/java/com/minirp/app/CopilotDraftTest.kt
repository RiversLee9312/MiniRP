package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performScrollTo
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
import com.minirp.app.ui.EnsembleMemberToolbar
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PageScaffold
import com.minirp.app.ui.RoomPauseAction
import com.minirp.app.ui.RoomQuestionPrompt
import com.minirp.app.ui.TraceBlock
import kotlinx.coroutines.CompletableDeferred
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Rule
import org.junit.Test

class CopilotDraftTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    private val idle = CopilotState(enabled = true)
    private val working = idle.copy(working = true)
    private val replying = working.copy(awaitingStatus = true)
    private val status = CopilotUpdate("progress", "Checking the map.")
    private val prompt = CopilotQuestion("first", "Where next?",
        listOf(CopilotChoice("north", "North"), CopilotChoice("south", "South")), conversation = "lab")
    private val asking = idle.copy(question = prompt)
    private val current = mutableStateOf(idle)
    private val roomPaused = mutableStateOf(false)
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
                    ChatState(ready = true, preset = "fixture", chatId = "room", ensembleChats = emptyList(),
                        copilot = if (world == null) info else idle, roomPaused = roomPaused.value),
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
    fun manualPauseShowsOnlyCenteredStatusAndRestoresDraft() {
        var answered = false
        val info = CopilotState(enabled = true, question = prompt)
        val editor = AgentEditorDraft(null, null)
        editor.text.value = "Check the north platform."
        val prior = QuoteAttachment("map", "Platform map")
        editor.quotes.value = listOf(prior)
        compose.activityRule.scenario.onActivity { it.configureMiniRPWindow() }
        compose.setContent {
            MiniRPTheme {
                PageScaffold(
                    drawBehindNavigation = true,
                    topBar = {
                        EnsembleMemberToolbar(
                            "Station", back = {}, subtitle = stringResource(R.string.copilot), minimize = true,
                            pauseAction = { RoomPauseAction(roomPaused.value) { roomPaused.value = it } },
                        )
                    },
                    snackbarHost = {},
                ) {
                    AgentConversation(
                        ChatState(ready = true, preset = "fixture", chatId = "room", ensembleChats = emptyList(),
                            copilot = info, roomPaused = roomPaused.value,
                            blocks = listOf(TraceBlock("station", speaker = "Narrator",
                                content = "The last train has reached the station. Two platforms are still open."))),
                        AgentRole.Chat, Modifier, onCancel = {}, onModels = {}, onSend = { false },
                        onCopilotAnswer = { _, _, _ -> answered = true; true }, editorDraft = editor,
                    )
                }
            }
        }
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val hint = context.getString(R.string.core_error_room_paused)
        val toggle = compose.onNodeWithTag("room-pause-toggle")
        val attachment = compose.onNodeWithContentDescription(context.getString(R.string.add_attachment))
        attachment.assertIsDisplayed()
        toggle.performClick()
        compose.onNodeWithTag("copilot-choice-north").assertDoesNotExist()
        compose.onNodeWithTag("copilot-choice-south").assertDoesNotExist()
        compose.onNodeWithTag("composer-attachments").assertDoesNotExist()
        input.assertDoesNotExist()
        attachment.assertDoesNotExist()
        compose.onNodeWithTag("send").assertDoesNotExist()
        compose.onNodeWithTag("copilot-paused-hint").assertDoesNotExist()
        val status = compose.onNodeWithTag("copilot-activity-label").assertIsDisplayed()
        compose.onNodeWithText(hint).assertIsDisplayed()
        assertEquals(LiveRegionMode.Polite, compose.onNodeWithTag("copilot-activity")
            .fetchSemanticsNode().config[SemanticsProperties.LiveRegion])
        val cardCenter = compose.onNodeWithTag("composer-card").fetchSemanticsNode().boundsInRoot.center
        val statusCenter = status.fetchSemanticsNode().boundsInRoot.center
        assertEquals(cardCenter.x, statusCenter.x, 1f)
        assertEquals(cardCenter.y, statusCenter.y, 1f)
        assertFalse(answered)
        compose.onRoot().captureBottomBar("room-paused-status")
        toggle.performClick()
        compose.onNodeWithTag("copilot-choice-north").assertIsEnabled()
        input.assertIsEnabled()
        attachment.assertIsEnabled()
        compose.onNodeWithTag("send").assertIsEnabled()
        compose.onNodeWithText(hint).assertDoesNotExist()
        assertEquals("Check the north platform.", text)
        compose.runOnIdle { assertEquals(listOf(prior), editor.quotes.value) }
        compose.onNodeWithTag("copilot-choice-north").performScrollTo().assertIsDisplayed().performClick()
        compose.waitUntil(5_000) { answered }
        assertEquals(true, answered)
    }

    @Test
    fun pausingKeepsPendingSubmissionAliveUntilReceipt() {
        val editor = AgentEditorDraft(null, null)
        val pending = CompletableDeferred<Boolean>()
        receipt = pending
        open(editor)
        input.performImeAction()
        compose.waitForIdle()
        assertEquals("message" to "先看看地图", sent.single())
        compose.runOnIdle { roomPaused.value = true }
        input.assertDoesNotExist()
        compose.runOnIdle { pending.complete(true) }
        compose.waitUntil(5_000) { editor.text.value.isEmpty() }
        compose.runOnIdle { roomPaused.value = false }
        assertEquals("", text)
    }
}
