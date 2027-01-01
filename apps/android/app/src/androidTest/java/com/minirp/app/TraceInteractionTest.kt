package com.minirp.app

import android.content.Context
import android.os.SystemClock
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.Clipboard
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.text.TextLayoutResult
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.navigationevent.NavigationEventDispatcher
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentPanel
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.finishMarkdown
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class TraceInteractionTest : TraceComposeFixture() {
    @Test
    fun longPressCopiesUserMessageWithoutABranchVersion() {
        val text = "The balcony is open.\nI’ll meet you there."
        val copy = ApplicationProvider.getApplicationContext<Context>().getString(R.string.copy)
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
            MiniRPTheme {
                CompositionLocalProvider(LocalClipboard provides testClipboard) {
                    TraceLog(listOf(TraceBlock("player", user = true, content = text)), expandThoughts = false)
                }
            }
        }

        compose.onNodeWithText(text).performTouchInput { longClick() }
        compose.onNodeWithText(copy).assertIsDisplayed().performClick()
        compose.runOnIdle { assertEquals(text, copied) }
        compose.onNodeWithText(copy).assertDoesNotExist()
    }

    @Test
    fun pacedMarkdownKeepsHeadingAndParagraphTypography() {
        val message = TraceBlock("formatted", content = "# Scene heading\n\nA **formatted** paragraph.").finishMarkdown()
        val start = SystemClock.elapsedRealtime()
        compose.setContent {
            MiniRPTheme {
                TraceLog(listOf(message.copy(revealMs = 4500, revealedFrom = start)), expandThoughts = false,
                    list = rememberLazyListState())
            }
        }
        fun layout(label: String, substring: Boolean = false): TextLayoutResult {
            val layouts = mutableListOf<TextLayoutResult>()
            compose.onNodeWithText(label, substring = substring).performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
            return layouts.single()
        }
        compose.waitUntil(4000) { compose.onNodeWithText("A formatted", substring = true).isDisplayed() }
        compose.onNodeWithText("A formatted paragraph.").assertDoesNotExist()
        val heading = layout("Scene heading").layoutInput.style
        val body = layout("A formatted", substring = true).layoutInput.style
        assertTrue(heading.fontSize.value > body.fontSize.value)
        compose.waitUntil(5000) { compose.onNodeWithText("A formatted paragraph.").isDisplayed() }
        assertEquals(heading, layout("Scene heading").layoutInput.style)
        assertEquals(body, layout("A formatted paragraph.").layoutInput.style)
    }

    @Test
    fun presetEditorKeepsItsFocusedDraftWhenTheDrawerLocksAndTheFirstWorkerAppears() {
        assertEditorStaysMounted(AgentRole.Preset)
    }

    @Test
    fun worldEditorKeepsItsFocusedDraftWhenTheFirstWorkerAppears() {
        assertEditorStaysMounted(AgentRole.World)
    }

    private fun assertEditorStaysMounted(role: AgentRole) {
        var mounted = 0
        var disposed = 0
        var canSwitchPreset by mutableStateOf(true)
        var locked by mutableStateOf(role == AgentRole.Preset)
        var blocks by mutableStateOf(emptyList<TraceBlock>())
        val testTag = "persistent-agent-editor"
        val draft = "Unsent editor draft"
        compose.setContent {
            MaterialExpressiveTheme {
                AgentPanel(role, blocks, null, onClose = {}, locked = locked, canSwitchPreset = canSwitchPreset,
                    conversation = { modifier ->
                        DisposableEffect(Unit) {
                            mounted++
                            onDispose { disposed++ }
                        }
                        var value by remember { mutableStateOf("") }
                        Box(modifier) {
                            OutlinedTextField(value, { value = it }, Modifier.testTag(testTag))
                        }
                    })
            }
        }
        val editor = compose.onNodeWithTag(testTag)
        editor.performTextInput(draft)
        editor.assertIsFocused()
        compose.runOnIdle { canSwitchPreset = false }
        editor.assertTextContains(draft).assertIsFocused()
        compose.runOnIdle {
            val worker = if (role == AgentRole.Preset)
                TraceBlock("first-worker", "PluginAgent", content = "Worker reply", pluginRun = "fixture", pluginAgentName = "Worker")
            else TraceBlock("first-worker", "BrowserAgent", content = "Worker reply", parentAgent = role.id)
            blocks = listOf(worker)
        }
        compose.onNodeWithTag("subagents-action").assertIsDisplayed()
        editor.assertTextContains(draft).assertIsFocused()
        compose.runOnIdle {
            locked = false
            canSwitchPreset = true
        }
        editor.assertTextContains(draft).assertIsFocused()
        compose.runOnIdle {
            assertEquals(1, mounted)
            assertEquals(0, disposed)
        }
    }

    @Test
    fun worldWorkerSheetFollowsPredictiveBackAndKeepsTheEditorAttached() {
        val input = DirectNavigationEventInput()
        var disposed = 0
        lateinit var dispatcher: NavigationEventDispatcher
        compose.setContent {
            MiniRPTheme {
                val worker = TraceBlock("worker", "BrowserAgent", content = "Worker reply", parentAgent = AgentRole.World.id)
                AgentPanel(AgentRole.World, listOf(worker), null, onClose = {}, snackbarHost = {
                    val owner = checkNotNull(LocalNavigationEventDispatcherOwner.current)
                    SideEffect { dispatcher = owner.navigationEventDispatcher }
                }, conversation = { modifier ->
                    DisposableEffect(Unit) { onDispose { disposed++ } }
                    Text("Editor stays mounted", modifier)
                })
            }
        }
        val action = compose.onNodeWithTag("subagents-action")
        val title = compose.onNode(hasText(label(R.string.subagents)) and hasAnyAncestor(isDialog()))
        val openWorkers = checkNotNull(action.fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        compose.runOnIdle {
            openWorkers()
            openWorkers()
        }
        val dialog = compose.onNode(isDialog())
        dialog.assertIsDisplayed()
        title.assertIsDisplayed()
        val pages = compose.onNodeWithTag("subagent-sheet-pages")
        val open = pages.fetchSemanticsNode().boundsInRoot.width
        val target = compose.runOnIdle { dispatcher.also { it.addInput(input) } }
        fun drag() = compose.runOnIdle {
            input.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT))
            input.backProgressed(NavigationEvent(progress = .45f, swipeEdge = NavigationEvent.EDGE_LEFT))
        }
        try {
            drag()
            assertTrue(pages.fetchSemanticsNode().boundsInRoot.width < open)
            compose.runOnIdle { input.backCancelled() }
            assertEquals(open, pages.fetchSemanticsNode().boundsInRoot.width, 1f)
            drag()
            compose.runOnIdle { input.backCompleted() }
            dialog.assertDoesNotExist()
            compose.onNodeWithText("Editor stays mounted").assertIsDisplayed()
            compose.runOnIdle { assertEquals(0, disposed) }
        } finally {
            if (dialog.isDisplayed()) compose.runOnIdle { target.removeInput(input) }
        }
    }

    @Test
    fun pacingUsesCharacterPrefixesEvenWhenTheAssistantReplyHasMarkdown() {
        val plain = "Character message with a visible ending."
        val assistant = TraceBlock("assistant", content = "**Character** message with a visible ending.").finishMarkdown()
        val terms = listOf(
            TraceBlock("manual", user = true, content = "Player message with a visible ending."),
            assistant,
            TraceBlock("system", agent = "ChatAgent", speaker = "Narrator", system = true, user = true,
                content = "Narration with a visible ending."),
        )
        val started = SystemClock.elapsedRealtime()
        val paced = mutableStateOf(true)
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(terms.map { it.copy(revealMs = if (paced.value) 9_000 else 0, revealedFrom = started) },
                    expandThoughts = false)
            }
        }
        compose.waitUntil(5_000) { compose.onNodeWithText("Char", substring = true).isDisplayed() }
        compose.onNodeWithText(plain).assertDoesNotExist()
        compose.onNodeWithText("Player message with a visible ending.").assertDoesNotExist()
        compose.onNodeWithText("Narration with a visible ending.").assertDoesNotExist()
        compose.runOnIdle { paced.value = false }
        compose.onNodeWithText(plain).assertIsDisplayed()
        compose.onNodeWithText("Narration with a visible ending.").assertIsDisplayed()
    }

    @Test
    fun remoteTranscriptPagesFollowFastScrollWithoutMovingTheReader() {
        fun page(start: Int) = List(80) { TraceBlock("row-${start + it}", user = true, content = "Row ${start + it}") }
        lateinit var list: LazyListState
        val requested = mutableListOf<String>()
        compose.setContent {
            list = rememberLazyListState(initialFirstVisibleItemIndex = Int.MAX_VALUE)
            var blocks by remember { mutableStateOf(page(160)) }
            var cursor by remember { mutableStateOf<String?>("80") }
            MaterialExpressiveTheme {
                TraceLog(blocks, expandThoughts = false, list = list, historyKey = "room",
                    olderCursor = cursor, loadOlder = { before ->
                        requested.add(before)
                        kotlinx.coroutines.yield()
                        blocks = page(before.toInt()) + blocks
                        cursor = if (before == "80") "0" else null
                    })
            }
        }
        compose.onNodeWithText("Row 239").assertIsDisplayed()
        compose.waitUntil(5000) { list.layoutInfo.totalItemsCount == 81 }
        for (start in listOf(160, 80)) {
            compose.runOnIdle { list.requestScrollToItem(0) }
            compose.waitUntil(5000) { list.layoutInfo.totalItemsCount == 321 - start }
            compose.runOnIdle {
                // Content padding may also expose the preceding row above the scroll anchor.
                assertEquals("message:row-$start", list.layoutInfo.visibleItemsInfo.first { it.index == list.firstVisibleItemIndex }.key)
                assertEquals(0, list.firstVisibleItemScrollOffset)
            }
        }
        compose.runOnIdle { list.requestScrollToItem(0) }
        compose.onNodeWithText("Row 0").assertIsDisplayed()
        compose.runOnIdle { assertEquals(listOf("80", "0"), requested) }
    }

    @Test
    fun longTranscriptOpensAtLatestAndPrependsWithoutMovingTheReader() {
        val blocks = List(240) {
            if (it == 0) TraceBlock("turn-0", content = "**History turn 0**", deferredMarkdown = true)
            else TraceBlock("turn-$it", user = true, content = "History turn $it")
        }
        lateinit var list: LazyListState
        compose.setContent {
            list = rememberLazyListState(initialFirstVisibleItemIndex = Int.MAX_VALUE)
            MaterialExpressiveTheme { TraceLog(blocks, expandThoughts = false, list = list) }
        }
        compose.onNodeWithText("History turn 239").assertIsDisplayed()
        compose.waitUntil(5000) { list.layoutInfo.totalItemsCount == com.minirp.app.ui.TranscriptWindowSize + 1 }
        repeat(3) {
            val before = list.layoutInfo.totalItemsCount
            val anchor = "message:turn-${blocks.size - (before - 1) + 3}"
            compose.runOnIdle { list.requestScrollToItem(3) }
            compose.waitUntil(5000) { list.layoutInfo.totalItemsCount > before }
            // The previous leading row now has more history above it.
            compose.runOnIdle {
                assertTrue(list.firstVisibleItemIndex > 3)
                assertEquals(anchor, list.layoutInfo.visibleItemsInfo.first { it.index == list.firstVisibleItemIndex }.key)
            }
        }
        compose.runOnIdle { list.requestScrollToItem(0) }
        compose.onNodeWithText("History turn 0").assertIsDisplayed()
    }

    @Test
    fun timestampGroupsRespectGapsAndUndatedHistory() {
        val start = 1_700_000_000_000L
        fun message(id: String, time: Long) =
            TraceBlock(id, user = true, content = id, sentAtMs = time)
        val blocks = listOf(message("old", 0), message("first", start),
            message("same", start + 1000), message("next", start + 301_000))
        compose.setContent { MaterialExpressiveTheme { TraceLog(blocks, expandThoughts = false) } }
        compose.onAllNodesWithTag("transcript-time").assertCountEquals(2)
    }

    @Test
    fun sendingTakesPrecedenceUntilTheMessageIsAccepted() {
        val state = mutableStateOf(ChatState(
            ready = true, preset = "fixture", chatId = "fixture-chat",
            generating = AgentRole.Chat, submitting = AgentRole.Chat,
            blocks = listOf(TraceBlock("user", user = true, content = "Hello")),
        ))
        compose.setContent {
            MaterialExpressiveTheme {
                AgentConversation(
                    state.value, AgentRole.Chat,
                    onCancel = {}, onSend = { false }, onModels = {},
                )
            }
        }
        compose.onNodeWithText(label(R.string.sending)).assertIsDisplayed()
        compose.onNodeWithText(label(R.string.running)).assertDoesNotExist()
        compose.runOnIdle { state.value = state.value.copy(submitting = null) }
        compose.onNodeWithText(label(R.string.sending)).assertDoesNotExist()
        compose.onNodeWithText(label(R.string.running)).assertIsDisplayed()
    }

    @Test
    fun thinkingPlaceholderDoesNotReturnDuringAToolOrBetweenToolAndReply() {
        val user = TraceBlock("user", user = true, content = "Find an answer")
        val running = label(R.string.running)
        val state =
            mutableStateOf(
                ChatState(
                    chatId = "fixture",
                    busy = true,
                    generating = AgentRole.Chat,
                    blocks = listOf(user),
                )
            )
        compose.setContent {
            MaterialExpressiveTheme {
                AgentConversation(
                    state.value,
                    AgentRole.Chat,
                    onCancel = {},
                    onSend = { false },
                    onModels = {},
                )
            }
        }
        compose.onAllNodesWithText(running).assertCountEquals(1)
        val search = TraceBlock("search", tool = "search", running = true)
        val done = TraceBlock("fetch", "SearchAgent", tool = "realFetch", result = "Done")
        compose.runOnIdle { state.value = state.value.copy(blocks = listOf(user, search, done)) }
        compose.onAllNodesWithText(running).assertCountEquals(1)
        compose.runOnIdle {
            state.value =
                state.value.copy(blocks = listOf(user, search.copy(running = false), done))
        }
        compose.onAllNodesWithText(running).assertCountEquals(0)
    }
}
