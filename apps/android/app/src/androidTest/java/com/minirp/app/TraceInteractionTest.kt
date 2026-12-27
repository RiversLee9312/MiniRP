package com.minirp.app

import android.content.Context
import android.os.Build
import android.os.SystemClock
import android.provider.Settings
import android.view.KeyEvent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.graphics.toPixelMap
import com.minirp.app.ui.PinnedTraceHeader
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.OutlinedTextField
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.Clipboard
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.click
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipe
import androidx.compose.ui.test.swipeDown
import androidx.test.core.app.ApplicationProvider
import androidx.test.platform.app.InstrumentationRegistry
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.navigationevent.NavigationEventDispatcher
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.FadingLazyColumn
import com.minirp.app.ui.AgentPanel
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.ConversationTopBar
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.TraceStep
import com.minirp.app.ui.traceEdgeFadeHeight
import com.minirp.app.ui.finishMarkdown
import com.minirp.app.ui.SubagentAction
import com.minirp.app.ui.subagentCount
import com.minirp.app.ui.formatTracePayload
import kotlin.math.roundToInt
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test

class TraceInteractionTest {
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
    @get:Rule val compose = createComposeRule()

    private fun label(id: Int) = ApplicationProvider.getApplicationContext<Context>().getString(id)

    @Composable
    private fun StandaloneStep(step: TraceBlock) {
        var expanded by remember { mutableStateOf(false) }
        TraceStep(step, 0, expanded, { expanded = !expanded })
    }

    @Test
    fun pinnedTraceAndPageTitleLeaveTheirBackgroundVisibleWithMatchingInk() {
        var dark by mutableStateOf(false)
        var titleText = Color.Unspecified
        var headerText = Color.Unspecified
        val backdrop = Color.Magenta
        compose.setContent {
            MiniRPTheme(darkTheme = dark) {
                Column {
                    Box(Modifier.fillMaxWidth().background(backdrop).testTag("toolbar-reference")) {
                        ConversationTopBar(title = { titleText = androidx.compose.material3.LocalContentColor.current },
                            navigationIcon = {}, actions = {}, windowInsets = WindowInsets(0, 0, 0, 0))
                    }
                    Box(Modifier.fillMaxWidth().size(40.dp).background(backdrop).testTag("pinned-background")) {
                        PinnedTraceHeader(Modifier.fillMaxSize()) {
                            headerText = androidx.compose.material3.LocalContentColor.current
                        }
                    }
                }
            }
        }
        fun verify() {
            compose.waitForIdle()
            for (tag in listOf("toolbar-reference", "pinned-background")) {
                val pixels = compose.onNodeWithTag(tag).captureToImage().toPixelMap()
                assertEquals(backdrop.toArgb(), pixels[pixels.width / 2, pixels.height / 2].toArgb())
            }
            assertEquals(titleText, headerText)
        }
        verify()
        compose.runOnIdle { dark = true }
        verify()
    }

    @Test
    fun pinnedAndNormalTitleEdgesHaveTheSameFadeOverContent() {
        var direction by mutableStateOf(LayoutDirection.Ltr)
        var offset = 0
        val backdrop = Color.Gray
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(LocalLayoutDirection provides direction) {
                    offset = with(LocalDensity.current) { 40.dp.roundToPx() }
                    Column {
                        for (pinned in listOf(false, true)) {
                            Box(Modifier.size(100.dp, 160.dp).background(backdrop).testTag("edge:$pinned")) {
                                FadingLazyColumn(Modifier.fillMaxSize(), rememberLazyListState(1),
                                    topFadeOffset = { if (pinned) offset else 0 }) {
                                    items(12) {
                                        Box(Modifier.fillMaxWidth().size(24.dp).drawBehind {
                                            drawRect(Color.Black)
                                            drawRect(Color.White, topLeft = Offset(size.width / 2f, 0f),
                                                size = androidx.compose.ui.geometry.Size(size.width / 2f, size.height))
                                        })
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }
        fun verify() {
            val normal = compose.onNodeWithTag("edge:false").captureToImage().toPixelMap()
            val pinned = compose.onNodeWithTag("edge:true").captureToImage().toPixelMap()
            val x = normal.width / 2 - 2
            val seam = offset / 2
            val normalEdge = normal[x, seam].red
            val pinnedEdge = pinned[x, offset + seam].red
            assertEquals(normalEdge, pinnedEdge, .05f)
            val clearContent = with(compose.density) { (traceEdgeFadeHeight + 4.dp).roundToPx() }
            assertEquals(Color.Black.toArgb(), normal[x, clearContent].toArgb())
            assertEquals(Color.Black.toArgb(), pinned[x, offset + clearContent].toArgb())
            if (Build.VERSION.SDK_INT >= 33) {
                assertTrue("The top edge mixes neighboring pixels", normalEdge > .05f)
                assertTrue("The bottom edge mixes neighboring pixels", normal[x, normal.height - seam].red > .05f)
            }
        }
        verify()
        compose.runOnIdle { direction = LayoutDirection.Rtl }
        verify()
    }

    @Test
    fun toolDetailsGrowAndShrinkAcrossFrames() {
        val list = LazyListState()
        val blocks = listOf(
            TraceBlock("motion", tool = "fixture_tool", result = "detail\n".repeat(15)),
            TraceBlock("after-motion", content = "The reply after the tool"),
        )
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(blocks, expandThoughts = true, list = list, expandActivity = true)
            }
        }
        val heading = compose.onNodeWithText("fixture tool")
        heading.assertIsDisplayed()
        fun height() = compose.runOnIdle {
            list.layoutInfo.visibleItemsInfo.first { it.key == "activity-step:motion" }.size
        }
        val closed = height()
        compose.mainClock.autoAdvance = false
        heading.performClick()
        compose.mainClock.advanceTimeBy(80)
        val opening = height()
        compose.mainClock.advanceTimeBy(1200)
        val open = height()
        heading.performClick()
        compose.mainClock.advanceTimeBy(80)
        val closing = height()
        assertTrue("Opening height $opening must be between $closed and $open", closed < opening && opening < open)
        assertTrue("Closing height $closing must be between $closed and $open", closed < closing && closing < open)
        compose.mainClock.advanceTimeBy(1200)
        assertEquals(closed, height())
    }

    @Test
    fun toolTraceFormatsJsonAndKeepsPayloadsIndependentlyExpandableAndCopyable() {
        val detail = "Long detail ".repeat(25) + "final argument"
        val arguments = """{"scope":"room","details":"$detail","tail":"short sibling"}"""
        val result = "Output detail\n".repeat(20) + "final result"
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
            MaterialExpressiveTheme {
                CompositionLocalProvider(LocalClipboard provides testClipboard) {
                    Column(Modifier.verticalScroll(rememberScrollState())) {
                        StandaloneStep(TraceBlock("reason", reasoning = "Explanation in prose"))
                        StandaloneStep(TraceBlock("tool", tool = "fixture_tool", arguments = arguments, result = result))
                    }
                }
            }
        }
        compose.onNodeWithText("fixture tool").performClick()
        val argumentField = checkNotNull(formatTracePayload(arguments).json).single()
        val argsToggle = compose.onNodeWithTag("trace-json-field:${argumentField.start}")
        val resultToggle = compose.onNodeWithTag("trace-toggle:result")
        val argsStart = compose.onNode(
            hasAnyAncestor(hasTestTag("trace-json:arguments")) and hasText("\n  \"scope\": \"room\",", substring = true),
            useUnmergedTree = true,
        )
        val output = compose.onNodeWithTag("trace-payload:result", useUnmergedTree = true)
        compose.waitUntil(5_000) { argsToggle.isDisplayed() }
        argsStart.assertTextContains("\n  \"scope\": \"room\",", substring = true)
        compose.onNodeWithText("short sibling", substring = true).assertIsDisplayed()
        compose.onNodeWithText("final argument", substring = true).assertDoesNotExist()
        compose.onNodeWithText("final result", substring = true).assertDoesNotExist()
        val toolLayouts = mutableListOf<TextLayoutResult>()
        argsStart.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(toolLayouts) }
        val proseLayouts = mutableListOf<TextLayoutResult>()
        compose.onNodeWithText("Explanation in prose")
            .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(proseLayouts) }
        assertEquals(FontFamily.Monospace, toolLayouts.single().layoutInput.style.fontFamily)
        assertTrue(proseLayouts.single().layoutInput.style.fontFamily != FontFamily.Monospace)
        compose.onNodeWithTag("trace-copy:arguments").performClick()
        compose.runOnIdle { assertEquals(arguments, copied) }
        argsToggle.performClick()
        compose.onNodeWithText("final argument", substring = true).assertExists()
        compose.onNodeWithText("short sibling", substring = true).assertExists()
        compose.onNodeWithText("final result", substring = true).assertDoesNotExist()
        argsToggle.performClick()
        compose.waitUntil(5_000) {
            compose.onAllNodesWithText("final argument", substring = true).fetchSemanticsNodes().isEmpty()
        }
        resultToggle.performClick()
        output.assertTextContains("final result", substring = true)
        compose.onNodeWithText("final argument", substring = true).assertDoesNotExist()
        compose.onNodeWithTag("trace-copy:result").performClick()
        compose.runOnIdle { assertEquals(result, copied) }
    }

    @Test
    fun manyShortJsonFieldsStartCollapsedAndScrollInsideTheirCard() {
        val result = (0..90).joinToString(prefix = "{", postfix = "}") { index ->
            if (index == 90) "\"tail\":\"End of payload\"" else "\"field$index\":$index"
        }
        compose.setContent {
            MaterialExpressiveTheme {
                StandaloneStep(TraceBlock("large-json", tool = "fixture_tool", result = result))
            }
        }
        compose.onNodeWithText("fixture tool").performClick()
        val toggle = compose.onNodeWithTag("trace-toggle:result")
        val json = compose.onNodeWithTag("trace-json:result", useUnmergedTree = true)
        val tail = compose.onNodeWithText("End of payload", substring = true)
        compose.waitUntil(5_000) { toggle.isDisplayed() }
        json.assertDoesNotExist()
        tail.assertDoesNotExist()
        toggle.performClick()
        compose.waitUntil(5_000) { json.isDisplayed() }
        val body = compose.onNodeWithTag("trace-payload-body:result")
        assertTrue(body.fetchSemanticsNode().boundsInRoot.height <= with(compose.density) { 280.dp.toPx() } + 1)
        body.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, 20_000f) }
        compose.waitUntil(5_000) {
            val scroll = body.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
            scroll.maxValue() > 0f && scroll.value() >= scroll.maxValue()
        }
        tail.assertIsDisplayed()
        toggle.performClick()
        json.assertDoesNotExist()
    }

    @Test
    fun traceJsonFormattingPreservesNumbersAndDuplicateNamesAndLeavesInvalidTextAlone() {
        val raw = """{"n":123456789012345678901,"n":-0.40,"nested":[true,null,{},[]]}"""
        val formatted = formatTracePayload(raw)
        assertTrue(formatted.json != null)
        assertTrue(formatted.value.contains("\n  \"n\": 123456789012345678901,\n  \"n\": -0.40"))
        assertTrue(formatted.value.contains("\n    true,\n    null,\n    {},\n    []"))
        for (source in listOf("{notJson: true}", "{} trailing", "[1,]", "A plain result")) {
            val presentation = formatTracePayload(source)
            assertEquals(source, presentation.value)
            assertTrue(presentation.json == null)
        }
    }

    @Test
    fun subagentBadgeUsesOnSecondaryAndCapsCountsInBothThemes() {
        var count by mutableStateOf(0)
        var dark by mutableStateOf(false)
        var expectedColor = Color.Unspecified
        compose.setContent {
            MiniRPTheme(darkTheme = dark, seedColor = Color.Magenta) {
                val foreground = MaterialTheme.colorScheme.onSecondary
                SideEffect { expectedColor = foreground }
                CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Rtl) {
                    SubagentAction(count) {}
                }
            }
        }
        compose.onNodeWithTag("subagents-count", useUnmergedTree = true).assertDoesNotExist()
        for (darkTheme in listOf(false, true)) {
            compose.runOnIdle { dark = darkTheme }
            for ((actual, shown) in listOf(99 to "99", 100 to "99+", 1234 to "99+")) {
                compose.runOnIdle { count = actual }
                val layouts = mutableListOf<TextLayoutResult>()
                val badgeText = hasText(shown) and hasAnyAncestor(hasTestTag("subagents-count"))
                compose.onNode(badgeText, useUnmergedTree = true).assertIsDisplayed()
                    .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
                val layout = layouts.single()
                assertEquals(expectedColor, layout.layoutInput.style.color)
                val lineWidth = layout.getLineRight(0) - layout.getLineLeft(0)
                assertEquals(shown.length, layout.getLineEnd(0, visibleEnd = true))
                assertTrue("Badge $shown measures $lineWidth px within ${layout.size}", lineWidth <= layout.size.width + 1f)
            }
        }
    }

    @Test
    fun searchOwnsItsBrowserAndOnlyTheCurrentParentShowsTheBadge() {
        val blocks = listOf(
            TraceBlock("chat", reasoning = "Chat reasoning", content = "Chat reply"),
            TraceBlock("search", "SearchAgent", reasoning = "Search reasoning"),
            TraceBlock("fetch", "FetchAgent", content = "Nested browser detail", parentAgent = "SearchAgent"),
        )
        val state = ChatState(preset = "fixture", chatId = "room", expandThoughts = true, blocks = blocks)
        compose.setContent {
            var open by remember { mutableStateOf(false) }
            MaterialExpressiveTheme {
                if (open) AgentPanel(AgentRole.Chat, blocks, null, onClose = { open = false })
                else Column {
                    SubagentAction(subagentCount(AgentRole.Chat, blocks)) { open = true }
                    AgentConversation(state, AgentRole.Chat, Modifier.weight(1f), onCancel = {}, onSend = { false }, onModels = {})
                }
            }
        }
        compose.onNodeWithText("Chat reasoning").assertIsDisplayed()
        compose.onNodeWithText("Search reasoning").assertDoesNotExist()
        compose.onNodeWithText("Nested browser detail").assertDoesNotExist()
        val badgeText = hasText("1") and hasAnyAncestor(hasTestTag("subagents-count"))
        compose.onNode(badgeText, useUnmergedTree = true).assertIsDisplayed()
        compose.onNodeWithTag("subagents-action").performClick()
        compose.onNodeWithTag("plugin-agent:fetch").assertDoesNotExist()
        compose.onNodeWithTag("plugin-agent:search").performClick()
        compose.onNodeWithText("Search reasoning").assertIsDisplayed()
        compose.onNodeWithText("Nested browser detail").assertDoesNotExist()
        compose.onNode(badgeText, useUnmergedTree = true).assertIsDisplayed()
        compose.onNodeWithTag("subagents-action").performClick()
        compose.onNodeWithTag("plugin-agent:fetch").performClick()
        compose.onNodeWithText("Nested browser detail").assertIsDisplayed()
        compose.onNodeWithTag("subagents-count", useUnmergedTree = true).assertDoesNotExist()
        compose.onNodeWithContentDescription(label(R.string.back)).performClick()
        compose.onNodeWithContentDescription(label(R.string.back)).performClick()
        compose.onNodeWithText("Search reasoning").assertIsDisplayed()
    }

    @Test
    fun presetPluginAndBrowserRunsOnlyAppearOnTheirSubagentPages() {
        val state = ChatState(
            preset = "fixture",
            expandThoughts = true,
            blocks = listOf(
                TraceBlock("preset-thought", "PresetAgent", reasoning = "Delegating two projects"),
                TraceBlock("first", "PluginAgent", pluginRun = "first", pluginAgentName = "Writer", pluginStatus = "finished"),
                TraceBlock("first-tool", "PluginAgent", tool = "write_manifest", pluginRun = "first"),
                TraceBlock("browser", "PluginAgent", speaker = "BrowserAgent", content = "Browser fetch detail", pluginRun = "first"),
                TraceBlock("preset-result", "PresetAgent", content = "Both projects are done."),
                TraceBlock("first-reply", "PluginAgent", content = "Plugin published", pluginRun = "first"),
            ),
        )
        compose.setContent {
            MaterialExpressiveTheme {
                AgentPanel(
                    AgentRole.Preset, state.blocks, null, onClose = {},
                    conversation = { modifier ->
                        AgentConversation(state, AgentRole.Preset, modifier, onCancel = {}, onSend = { false }, onModels = {})
                    },
                )
            }
        }
        compose.onNodeWithText("Both projects are done.").assertIsDisplayed()
        compose.onNodeWithText("Plugin published").assertDoesNotExist()
        compose.onNodeWithText("Browser fetch detail").assertDoesNotExist()
        compose.onNodeWithTag("subagents-action").performClick()
        compose.onNodeWithTag("plugin-agent:fetch").assertDoesNotExist()
        compose.onNodeWithText("Writer").performClick()
        compose.onNodeWithText("write manifest").assertIsDisplayed()
        compose.onNodeWithText("Plugin published").assertIsDisplayed()
        compose.onNodeWithText("Browser fetch detail").assertDoesNotExist()
        compose.onNode(hasTestTag("subagents-action") and hasAnyAncestor(isDialog())).performClick()
        compose.onNodeWithTag("plugin-agent:fetch").performClick()
        compose.onNodeWithText("Browser fetch detail").assertIsDisplayed()
        compose.onNodeWithText("Plugin published").assertDoesNotExist()
    }

    @Test
    fun presetSubagentTraceAndListFollowTheBackGestureInOneSheet() = subagentBackGesture(AgentRole.Preset)

    @Test
    fun chatSubagentTraceAndItsListFollowTheBackGestureInTheSheetWindow() = subagentBackGesture(AgentRole.Chat)

    @Test
    fun systemEdgeSwipeReturnsFromThePresetSubagentTrace() = subagentBackGesture(AgentRole.Preset, systemGesture = true)

    @Test
    fun systemEdgeSwipeReturnsFromTheChatSubagentTrace() = subagentBackGesture(AgentRole.Chat, systemGesture = true)

    private fun subagentBackGesture(role: AgentRole, systemGesture: Boolean = false) {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val context = instrumentation.targetContext
        if (systemGesture) {
            assumeTrue(Build.VERSION.SDK_INT >= 34 && Settings.Secure.getInt(context.contentResolver, "navigation_mode", 0) == 2)
        }
        val standalone = role == AgentRole.Chat
        val block = if (standalone) TraceBlock("search", "SearchAgent", content = "Worker detail") else
            TraceBlock("plugin", "PluginAgent", content = "Worker detail", pluginRun = "fixture", pluginAgentName = "Writer")
        var panelVisible by mutableStateOf(true)
        lateinit var dispatcher: NavigationEventDispatcher
        compose.setContent {
            MaterialExpressiveTheme {
                if (panelVisible) AgentPanel(role, listOf(block), null, onClose = { panelVisible = false }, snackbarHost = {
                    val owner = checkNotNull(LocalNavigationEventDispatcherOwner.current)
                    SideEffect { dispatcher = owner.navigationEventDispatcher }
                }, conversation = if (standalone) null else { modifier ->
                    Text("Preset conversation", modifier.background(Color.Magenta))
                })
            }
        }
        if (!standalone) compose.onNodeWithTag("subagents-action").performClick()
        val dialog = compose.onNode(isDialog())
        val root = dialog.fetchSemanticsNode().root
        val incoming = compose.onNodeWithTag(if (standalone) "plugin-agent:search" else "plugin-agent:fixture")
        incoming.performClick()
        val outgoing = compose.onNodeWithText("Worker detail")
        val pages = compose.onNodeWithTag("subagent-sheet-pages")
        val viewport = pages.fetchSemanticsNode().boundsInRoot
        assertEquals(root, outgoing.fetchSemanticsNode().root)
        if (systemGesture) {
            outgoing.assertIsDisplayed()
            val screen = context.resources.displayMetrics
            val y = screen.heightPixels / 2
            val motion = instrumentation.uiAutomation.executeShellCommand("input swipe 1 $y ${screen.widthPixels / 2} $y 350")
            android.os.ParcelFileDescriptor.AutoCloseInputStream(motion).use { it.readBytes() }
            compose.waitUntil(5_000) { incoming.isDisplayed() && !outgoing.isDisplayed() }
        } else {
            val outgoingX = outgoing.fetchSemanticsNode().positionInRoot.x
            val input = DirectNavigationEventInput()
            val target = compose.runOnIdle { dispatcher.also { it.addInput(input) } }
            fun start() = compose.runOnIdle {
                input.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT))
                input.backProgressed(NavigationEvent(progress = 0.35f, swipeEdge = NavigationEvent.EDGE_LEFT))
            }
            try {
                repeat(2) {
                    start()
                    incoming.assertIsDisplayed()
                    assertTrue(outgoing.fetchSemanticsNode().positionInRoot.x > outgoingX)
                    assertEquals(viewport, pages.fetchSemanticsNode().boundsInRoot)
                    assertEquals(root, dialog.fetchSemanticsNode().root)
                    if (!standalone) {
                        val pixels = pages.captureToImage().toPixelMap()
                        val strideX = (pixels.width / 20).coerceAtLeast(1)
                        val strideY = (pixels.height / 20).coerceAtLeast(1)
                        for (y in strideY until pixels.height step strideY) {
                            for (x in strideX until pixels.width step strideX) {
                                val pixel = pixels[x, y]
                                assertTrue("The editor background leaked through the worker sheet",
                                    pixel.red - pixel.green < .25f || pixel.blue - pixel.green < .25f)
                            }
                        }
                        pages.captureBottomBar("preset-subagent-predictive-back")
                    }
                    compose.runOnIdle { input.backCancelled() }
                    incoming.assertDoesNotExist()
                    assertEquals(outgoingX, outgoing.fetchSemanticsNode().positionInRoot.x, 1f)
                }
                start()
                compose.runOnIdle { input.backCompleted() }
                incoming.assertIsDisplayed()
                outgoing.assertDoesNotExist()
            } finally {
                compose.runOnIdle { target.removeInput(input) }
            }
        }
        assertEquals(root, dialog.fetchSemanticsNode().root)
        instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        compose.waitUntil(5_000) { !dialog.isDisplayed() }
        compose.runOnIdle { assertEquals(!standalone, panelVisible) }
        if (!standalone) compose.onNodeWithText("Preset conversation").assertIsDisplayed()
    }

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
        compose.onNodeWithText("fixture tool").assertIsDisplayed()
        placeStepAt(target - margin)
        compose.waitUntil(5_000) { heading.isDisplayed() }
        val title = heading.fetchSemanticsNode().boundsInRoot
        assertTrue(title.top >= lead.fetchSemanticsNode().boundsInRoot.bottom - 1)
        compose.onAllNodesWithText("fixture tool").assertCountEquals(1)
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
