package com.minirp.app

import android.os.Build
import android.provider.Settings
import android.view.KeyEvent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.size
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.swipe
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.LayoutDirection
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.navigationevent.NavigationEventDispatcher
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentPanel
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.SubagentAction
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.subagentCount
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test

class SubagentTraceNavigationTest : TraceComposeFixture() {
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
}
