package com.minirp.app

import android.content.Context
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.width
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.click
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeDown
import androidx.compose.ui.test.swipeLeft
import androidx.compose.ui.test.swipeUp
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.test.core.app.ApplicationProvider
import com.mikepenz.markdown.model.State as MarkdownState
import com.mikepenz.markdown.model.parseMarkdown
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.Choice
import com.minirp.app.ui.Composer
import com.minirp.app.ui.DeleteLibraryChoice
import com.minirp.app.ui.LibraryChoiceRow
import com.minirp.app.ui.SavedModel
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import kotlinx.coroutines.CompletableDeferred
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class ComposerTest {
    @get:Rule val compose = createComposeRule()

    @Test
    fun compactAgentModelSelectorsStayOnOneRowAndRemainReachable() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val chat = Choice("chat", "Chat model with a long display name ".repeat(3))
        val search = Choice("search", "Search model with a long display name ".repeat(3))
        var opened: AgentRole? = null
        compose.setContent {
            CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr) {
                MaterialExpressiveTheme {
                    Box(Modifier.width(300.dp)) {
                        AgentConversation(
                            state = ChatState(
                                chatId = "chat",
                                professionalMode = true,
                                agenticSearch = false,
                                assignments = mapOf(
                                    AgentRole.Chat to SavedModel("provider", chat),
                                    AgentRole.Search to SavedModel("provider", search),
                                ),
                            ),
                            agent = AgentRole.Chat,
                            onCancel = {},
                            onSend = { false },
                            onModels = { opened = it },
                        )
                    }
                }
            }
        }
        val chatChip = compose.onNodeWithTag("agent-model:chat")
        val searchChip = compose.onNodeWithTag("agent-model:search")
        val strip = compose.onNodeWithTag("agent-models")
        chatChip.assertIsDisplayed()
        val rowTop = chatChip.fetchSemanticsNode().boundsInRoot.top
        val scroll = strip.fetchSemanticsNode().config[SemanticsProperties.HorizontalScrollAxisRange]
        assertTrue(scroll.maxValue() > 0f)
        val composer = compose.onNodeWithTag("composer")
        val card = compose.onNodeWithTag("composer-card")
        val send = compose.onNodeWithContentDescription(context.getString(R.string.send))
        val add = compose.onNodeWithContentDescription(context.getString(R.string.add_attachment))
        val sendBefore = send.fetchSemanticsNode().boundsInRoot
        val addBefore = add.fetchSemanticsNode().boundsInRoot
        composer.assertIsDisplayed()
        assertEquals(sendBefore.center.y, addBefore.center.y, 1f)
        assertEquals(sendBefore.center.y, strip.fetchSemanticsNode().boundsInRoot.center.y, 1f)
        card.captureBottomBar("composer-model-overflow-start")
        strip.performTouchInput { swipeLeft() }
        compose.waitUntil { scroll.value() > 0f }
        searchChip.performScrollTo()
        searchChip.assertIsDisplayed()
        assertEquals(rowTop, searchChip.fetchSemanticsNode().boundsInRoot.top, 1f)
        assertEquals(sendBefore, send.fetchSemanticsNode().boundsInRoot)
        assertEquals(addBefore, add.fetchSemanticsNode().boundsInRoot)
        card.captureBottomBar("composer-model-overflow-end")
        compose.onNodeWithText(context.getString(R.string.search_subagent)).assertIsDisplayed()
        compose.onNodeWithText(search.name).assertIsDisplayed()
        searchChip.performTouchInput { click() }
        compose.runOnIdle { assertEquals(AgentRole.Search, opened) }
    }

    @Test
    fun thoughtsExpandAndCollapseOnSuccessiveTaps() {
        val label =
            ApplicationProvider.getApplicationContext<Context>().getString(R.string.reasoning)
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(listOf(TraceBlock("fold", "EnvAgent", reasoning = "Trace details")), false)
            }
        }
        compose.onNodeWithText("Trace details").assertDoesNotExist()
        compose.onNodeWithText(label).performClick()
        compose.onNodeWithText("Trace details").assertIsDisplayed()
        compose.onNodeWithText(label).performClick()
        compose.onNodeWithText("Trace details").assertDoesNotExist()
    }

    @Test
    fun inputGrowsThenKeepsItsHeightWhileTextScrolls() {
        compose.setContent { MaterialExpressiveTheme { Composer(false, {}, {}) } }
        compose.waitForIdle()
        val input = compose.onNodeWithTag("composer")
        val original = input.fetchSemanticsNode().boundsInRoot.height
        input.performTextInput("Line\n".repeat(4))
        compose.waitForIdle()
        val expanded = input.fetchSemanticsNode().boundsInRoot.height
        input.performTextInput("Line\n".repeat(20))
        compose.waitForIdle()
        val maximum = input.fetchSemanticsNode().boundsInRoot.height
        input.performTextInput("Line\n".repeat(30))
        compose.waitForIdle()
        val afterMoreInput = input.fetchSemanticsNode().boundsInRoot.height
        assertTrue(expanded > original)
        assertTrue(maximum > expanded)
        assertTrue(kotlin.math.abs(afterMoreInput - maximum) < 1f)
    }

    @Test
    fun markdownKeepsStructureWhileTheResponseIsStreaming() {
        val block =
            mutableStateOf(
                TraceBlock("stream", content = "# Heading\n\n**Bold words**\n\n", streaming = true)
            )
        compose.setContent { MaterialExpressiveTheme { TraceLog(listOf(block.value), false) } }
        compose.waitUntil(5_000) { compose.onNodeWithText("Heading").isDisplayed() }
        compose.onNodeWithText("Bold words").assertIsDisplayed()
        compose.onNodeWithText("# Heading", substring = true).assertDoesNotExist()
        compose.runOnIdle {
            block.value =
                block.value.copy(content = block.value.content + "A second paragraph.\n\n")
        }
        compose.waitUntil(5_000) { compose.onNodeWithText("A second paragraph.").isDisplayed() }
        compose.onNodeWithText("Heading").assertIsDisplayed()
    }

    @Test
    fun markdownTableWrapsHeadersAndLongCellsDuringAndAfterStreaming() {
        val heading = "A heading with enough text to wrap across several lines"
        val value = "long-identifier-" + "x".repeat(120)
        val source = "| $heading | Result |\n| --- | --- |\n| `$value` **visible ending** | Done |\n"
        val block = mutableStateOf(TraceBlock("table", content = source, streaming = true))
        compose.setContent {
            MaterialExpressiveTheme {
                Box(Modifier.width(320.dp)) { TraceLog(listOf(block.value), false) }
            }
        }
        fun assertWrapped(text: String) {
            val node = compose.onNodeWithText(text, substring = true, useUnmergedTree = true)
            compose.waitUntil(5_000) { node.isDisplayed() }
            val layouts = mutableListOf<TextLayoutResult>()
            node.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { action ->
                assertTrue(action(layouts))
            }
            val layout = layouts.single()
            assertTrue(layout.lineCount > 1)
            assertTrue((0 until layout.lineCount).none(layout::isLineEllipsized))
            assertEquals(layout.layoutInput.text.length, layout.getLineEnd(layout.lineCount - 1))
        }
        assertWrapped(heading)
        assertWrapped("visible ending")
        val finished = parseMarkdown(source) as MarkdownState.Success
        compose.runOnIdle { block.value = block.value.copy(streaming = false, markdown = finished) }
        assertWrapped(heading)
        assertWrapped("visible ending")
    }

    @Test
    fun branchUsesThePressedMessage() {
        var branched = ""
        val label =
            ApplicationProvider.getApplicationContext<Context>().getString(R.string.branch_edit_message)
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(
                    listOf(TraceBlock("selected", content = "Checkpoint message", user = true, version = "v1")),
                    false,
                    onBranch = { branched = it },
                )
            }
        }
        compose.onNodeWithText("Checkpoint message").performTouchInput { longClick() }
        compose.onNodeWithText(label).performClick()
        compose.runOnIdle { assertEquals("selected", branched) }
    }

    @Test
    fun longPressSendUsesSystemRoleWhileGenerating() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        var sent: Pair<String, Boolean>? = null
        compose.setContent {
            MaterialExpressiveTheme {
                Composer(
                    busy = true,
                    preparing = false,
                    onCancel = {},
                    allowAttachments = false,
                    onSubmit = { message ->
                        sent = message.text to message.system
                        true
                    },
                )
            }
        }
        compose.onNodeWithTag("composer").performTextInput("Keep it short")
        compose.onNodeWithContentDescription(context.getString(R.string.steer)).assertIsDisplayed()
        compose.onNodeWithTag("send").performTouchInput { longClick() }
        compose.onNodeWithText(context.getString(R.string.send_as_system)).performClick()
        compose.runOnIdle { assertEquals("Keep it short" to true, sent) }
    }

    @Test
    fun longPressChatAndPresetRequiresConfirmation() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val selected = mutableStateOf<Pair<Choice, Boolean>?>(null)
        val deleted = mutableListOf<String>()
        compose.setContent {
            MaterialExpressiveTheme {
                androidx.compose.foundation.layout.Column {
                    val chat = Choice("chat", "A library chat")
                    val preset = Choice("preset", "A library preset")
                    LibraryChoiceRow(chat, false, true, {}, { selected.value = chat to false })
                    LibraryChoiceRow(preset, false, true, {}, { selected.value = preset to true })
                }
                selected.value?.let { (choice, preset) ->
                    DeleteLibraryChoice(choice, preset, { selected.value = null }) {
                        deleted += choice.id
                        selected.value = null
                    }
                }
            }
        }
        compose.onNodeWithText("A library chat").performTouchInput { longClick() }
        compose.onNodeWithText(context.getString(R.string.delete)).performClick()
        compose.onNodeWithText(context.getString(R.string.cancel)).performClick()
        compose.runOnIdle { assertTrue(deleted.isEmpty()) }
        compose.onNodeWithText("A library chat").performTouchInput { longClick() }
        compose.onNodeWithText(context.getString(R.string.delete)).performClick()
        compose.onNodeWithText(context.getString(R.string.delete_chat)).performClick()
        compose.onNodeWithText("A library preset").performTouchInput { longClick() }
        compose.onNodeWithText(context.getString(R.string.delete)).performClick()
        compose.onNodeWithText(context.getString(R.string.delete_preset_detail)).assertIsDisplayed()
        compose.onNodeWithText(context.getString(R.string.delete_preset)).performClick()
        compose.runOnIdle { assertEquals(listOf("chat", "preset"), deleted) }
    }

    @Test
    fun scrollingAwayStaysAwayWhenANewStreamStartsAndButtonReturnsToLatest() {
        val context = ApplicationProvider.getApplicationContext<Context>()
        val blocks =
            mutableStateOf(
                List(50) { index ->
                    TraceBlock("old-$index", user = true, content = "Message $index")
                }
            )
        compose.setContent { MaterialExpressiveTheme { TraceLog(blocks.value, false) } }
        compose.onNodeWithTag("transcript").performTouchInput { swipeDown(durationMillis = 140) }
        val latest =
            compose.onNodeWithContentDescription(context.getString(R.string.latest_message))
        latest.assertIsDisplayed()
        compose.runOnIdle {
            blocks.value =
                blocks.value +
                    TraceBlock("new", content = "Newest streamed line\n\n", streaming = true)
        }
        latest.assertIsDisplayed()
        compose.runOnIdle {
            val stream = blocks.value.last()
            blocks.value =
                blocks.value.dropLast(1) +
                    stream.copy(content = stream.content + "Streaming off screen.\n\n".repeat(12))
        }
        latest.assertIsDisplayed()
        latest.performClick()
        compose.waitUntil(5_000) { !latest.isDisplayed() }
    }

    @Test
    fun reversingAFlingAcrossFinishedMarkdownKeepsTheSameReadingAnchor() {
        val messages =
            List(30) { index ->
                val text = buildString {
                    appendLine("# Reply $index")
                    appendLine()
                    repeat(6) { paragraph ->
                        appendLine(
                            "Paragraph $paragraph **bold**. " +
                                "Extra words for wrapping. ".repeat(paragraph * 4)
                        )
                        appendLine()
                    }
                }
                TraceBlock(
                    "reply-$index",
                    content = text,
                    markdown = parseMarkdown(text) as MarkdownState.Success,
                )
            }
        lateinit var list: LazyListState
        compose.setContent {
            MaterialExpressiveTheme {
                list =
                    rememberLazyListState(
                        initialFirstVisibleItemIndex = 60,
                        initialFirstVisibleItemScrollOffset = 12,
                    )
                TraceLog(messages, false, list = list)
            }
        }
        val transcript = compose.onNodeWithTag("transcript")
        fun geometry() = compose.runOnIdle {
            list.layoutInfo.visibleItemsInfo.map { Triple(it.key, it.offset, it.size) }
        }
        val before = geometry()
        assertTrue(before.size > 1)
        try {
            compose.mainClock.autoAdvance = false
            transcript.performTouchInput { swipeDown(durationMillis = 65) }
            compose.mainClock.advanceTimeBy(48)
            val older = compose.runOnIdle { list.firstVisibleItemIndex }
            assertTrue(older < 60)
            transcript.performTouchInput { swipeUp(durationMillis = 65) }
            compose.mainClock.advanceTimeBy(48)
            assertTrue(compose.runOnIdle { list.firstVisibleItemIndex } > older)
        } finally {
            compose.mainClock.autoAdvance = true
        }
        compose.runOnIdle { list.requestScrollToItem(60, 12) }
        assertEquals(before, geometry())
    }

    @Test
    fun composerKeepsDraftUntilTheInputIsAccepted() {
        val acceptance = CompletableDeferred<Boolean>()
        compose.setContent {
            MaterialExpressiveTheme {
                Composer(
                    false,
                    false,
                    {},
                    allowAttachments = false,
                    onSubmit = {
                        acceptance.await()
                    },
                )
            }
        }
        compose.onNodeWithTag("composer").performTextInput("Pending reply")
        compose.onNodeWithTag("send").performClick()
        compose.onNodeWithText("Pending reply").assertIsDisplayed()
        acceptance.complete(false)
        compose.onNodeWithText("Pending reply").assertIsDisplayed()
    }
}
