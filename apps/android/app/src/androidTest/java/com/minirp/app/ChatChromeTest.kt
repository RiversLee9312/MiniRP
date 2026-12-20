package com.minirp.app

import android.view.KeyEvent
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.Scaffold
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertHeightIsEqualTo
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertWidthIsEqualTo
import androidx.compose.ui.test.click
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.ChatToolbar
import com.minirp.app.ui.AgentPanel
import com.minirp.app.ui.RoomLoading
import com.minirp.app.ui.RoomLoadingScreen
import com.minirp.app.ui.ToolbarAction
import com.minirp.app.ui.ToolbarActions
import java.text.NumberFormat
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class ChatChromeTest {
    private val motionScale = object : MotionDurationScale {
        override var scaleFactor = 1f
    }
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>(effectContext = motionScale)

    @Test
    fun overflowCountsAsTheThirdToolbarButton() {
        val showShare = mutableStateOf(false)
        var opened = false
        compose.setContent {
            MaterialExpressiveTheme {
                ToolbarActions(listOf(
                    ToolbarAction(R.string.copilot_history, "schedule", {}, primary = true),
                    ToolbarAction(R.string.copilot_trace, "visibility", { opened = true }),
                ), overflow = if (showShare.value) listOf(ToolbarAction(R.string.share_room, "share", {})) else emptyList())
            }
        }
        fun label(id: Int) = compose.activity.getString(id)
        val history = compose.onNodeWithContentDescription(label(R.string.copilot_history))
        val trace = compose.onNodeWithContentDescription(label(R.string.copilot_trace))
        val more = compose.onNodeWithContentDescription(label(R.string.more_options))
        history.assertIsDisplayed()
        trace.assertIsDisplayed()
        more.assertDoesNotExist()
        compose.runOnIdle { showShare.value = true }
        history.assertIsDisplayed()
        trace.assertDoesNotExist()
        more.performClick()
        compose.onNodeWithText(label(R.string.share_room)).assertIsDisplayed()
        compose.onNodeWithText(label(R.string.copilot_trace)).performClick()
        compose.runOnIdle { assertTrue(opened) }
    }

    @Test
    fun greetingAndChatTitleFitOneLineAndTheGearPrecedesTheChatMenu() {
        val preset = "A preset with a long title ".repeat(5).trimEnd()
        val title = "A conversation with a long title ".repeat(5).trimEnd()
        val state = mutableStateOf(ChatState(preset = "fixture", presetName = preset))
        compose.setContent {
            MaterialExpressiveTheme {
                Scaffold(topBar = { ChatToolbar(state.value, {}, {}, {}) }) { padding ->
                    AgentConversation(
                        state.value,
                        AgentRole.Chat,
                        Modifier.fillMaxSize().padding(padding),
                        {},
                        { false },
                        {},
                    )
                }
            }
        }
        fun label(id: Int) = compose.activity.getString(id)
        val gear = compose.onNodeWithContentDescription(label(R.string.settings))
        val menu = compose.onNodeWithContentDescription(label(R.string.more_options))
        val greeting = compose.onNodeWithText(label(R.string.welcome_to_preset))
        gear.assertIsDisplayed()
        menu.assertDoesNotExist()
        compose.onNodeWithText(label(R.string.new_chat)).assertDoesNotExist()
        greeting.assertIsDisplayed()
        val greetingLayouts = mutableListOf<TextLayoutResult>()
        greeting.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(greetingLayouts) }
        assertEquals(FontWeight.Normal, greetingLayouts.single().layoutInput.style.fontWeight)
        assertEquals(16.sp, greetingLayouts.single().layoutInput.style.fontSize)
        assertEllipsized(preset)
        compose.runOnIdle { state.value = state.value.copy(chatId = "fixture", chatName = title) }
        greeting.assertDoesNotExist()
        menu.assertIsDisplayed()
        assertTrue(
            gear.fetchSemanticsNode().boundsInRoot.left <
                menu.fetchSemanticsNode().boundsInRoot.left
        )
        assertEllipsized(title)
        compose.runOnIdle { state.value = state.value.copy(chatId = "") }
        greeting.assertIsDisplayed()
        menu.assertDoesNotExist()
    }

    @Test
    fun worldAndPresetComposersRecoverTheirBottomSpaceAfterImeCloses() {
        val role = mutableStateOf(AgentRole.World)
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        val decor = compose.activity.window.decorView
        compose.setContent {
            MaterialExpressiveTheme {
                androidx.compose.runtime.key(role.value) {
                    AgentPanel(role.value, emptyList(), null, {}, conversation = { modifier ->
                        AgentConversation(ChatState(chatId = "fixture"), role.value, modifier, {}, { false }, {})
                    })
                }
            }
        }
        val input = compose.onNodeWithTag("composer")
        val card = compose.onNodeWithTag("composer-card")
        val ime = WindowInsetsCompat.Type.ime()
        for (agent in listOf(AgentRole.World, AgentRole.Preset)) {
            compose.runOnIdle { role.value = agent }
            input.assertIsDisplayed()
            val baseline = card.fetchSemanticsNode().boundsInWindow.bottom
            input.performTouchInput { click() }
            compose.assertComposerAboveIme(compose.activity, agent.id)
            input.assertIsFocused()
            input.performTextInput("Draft")
            if (agent == AgentRole.World) {
                InstrumentationRegistry.getInstrumentation()
                    .sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
            } else {
                compose.runOnIdle {
                    WindowInsetsControllerCompat(compose.activity.window, decor).hide(ime)
                }
            }
            compose.waitUntil(8_000) {
                ViewCompat.getRootWindowInsets(decor)?.isVisible(ime) == false &&
                    kotlin.math.abs(card.fetchSemanticsNode().boundsInWindow.bottom - baseline) <=
                        2f
            }
            input.assertTextContains("Draft")
        }
    }

    @Test
    fun roomPreparationShowsProgressRotatesWorldCopyAndCanBeStopped() {
        val firstGrapheme = "👩🏽‍🚀"
        val first = "$firstGrapheme Navigation lights drift past the window."
        val second = "The next shift checks the gate."
        val loading = mutableStateOf(RoomLoading("fixture", ready = 0, total = 2, progress = 0.25f, messages = listOf(first, second), creating = true))
        var cancellations = 0
        compose.mainClock.autoAdvance = false
        compose.setContent {
            MaterialExpressiveTheme {
                RoomLoadingScreen(loading.value) { cancellations++ }
            }
        }
        compose.mainClock.advanceTimeByFrame()
        compose.onNodeWithText(compose.activity.getString(R.string.creating_room)).assertIsDisplayed()
        compose.onNodeWithContentDescription(first).assertIsDisplayed()
        assertEquals(firstGrapheme.length, hiddenCaptionStart(first))
        compose.onNodeWithText("0/2").assertDoesNotExist()
        assertRoomProgressForTalkBack(0.25f)
        val initial = displayedRoomProgress()
        compose.mainClock.advanceTimeBy(1_600)
        assertEquals(initial, displayedRoomProgress(), 0.0001f)
        assertEquals(null, hiddenCaptionStart(first))
        compose.mainClock.advanceTimeBy(1_600)
        assertEquals(initial, displayedRoomProgress(), 0.0001f)
        compose.onNodeWithContentDescription(first).assertDoesNotExist()
        compose.onNodeWithContentDescription(second).assertIsDisplayed()
        assertRoomProgressForTalkBack(0.25f)
        compose.runOnIdle { loading.value = loading.value.copy(ready = 1, progress = 0.98f) }
        compose.mainClock.advanceTimeBy(350)
        assertRoomProgressForTalkBack(0.98f)
        assertEquals(0.98f, displayedRoomProgress(), 0.0001f)
        compose.onNodeWithText("1/2").assertDoesNotExist()
        compose.runOnIdle { loading.value = loading.value.copy(ready = 2, progress = 1f) }
        compose.mainClock.advanceTimeBy(350)
        assertRoomProgressForTalkBack(1f)
        assertEquals(1f, displayedRoomProgress(), 0.0001f)
        compose.onNodeWithText(compose.activity.getString(R.string.stop)).performClick()
        compose.runOnIdle { assertEquals(1, cancellations) }
    }

    @Test
    fun roomPreparationUsesConfirmedProgressAndWholeCaptionsWithAnimationsDisabled() {
        val caption = "The next shift checks the gate."
        val loading = mutableStateOf(RoomLoading("fixture", ready = 1, total = 2, progress = 0.65f, messages = listOf(caption)))
        val percent = NumberFormat.getPercentInstance(compose.activity.resources.configuration.locales[0]).format(0.65f)
        motionScale.scaleFactor = 0f
        compose.setContent {
            MaterialExpressiveTheme {
                RoomLoadingScreen(loading.value) {}
            }
        }
        compose.onNodeWithContentDescription(caption).assertIsDisplayed()
        compose.onNodeWithText(percent).assertDoesNotExist()
        compose.onNodeWithTag("room-loading-track", useUnmergedTree = true)
            .assertWidthIsEqualTo(96.dp).assertHeightIsEqualTo(96.dp)
        val titleBounds = compose.onNodeWithText(compose.activity.getString(R.string.opening_room)).fetchSemanticsNode().boundsInRoot
        val captionBounds = compose.onNodeWithContentDescription(caption).fetchSemanticsNode().boundsInRoot
        val actionBounds = compose.onNodeWithText(compose.activity.getString(R.string.stop)).fetchSemanticsNode().boundsInRoot
        assertEquals(titleBounds.center.x, actionBounds.center.x, 2f)
        assertEquals(with(compose.density) { 8.dp.toPx() }, captionBounds.top - titleBounds.bottom, 2f)
        assertTrue(actionBounds.height >= with(compose.density) { 48.dp.toPx() } - 1f)
        assertTrue(actionBounds.width >= with(compose.density) { 112.dp.toPx() } - 1f)
        assertEquals(null, hiddenCaptionStart(caption))
        compose.mainClock.advanceTimeBy(5_000)
        assertRoomProgressForTalkBack(0.65f)
        assertEquals(0.65f, displayedRoomProgress(), 0.0001f)
        compose.runOnIdle { loading.value = loading.value.copy(messages = emptyList()) }
        compose.onNodeWithContentDescription(caption).assertDoesNotExist()
        compose.onNodeWithText(percent).assertIsDisplayed()
        assertRoomProgressForTalkBack(0.65f)
    }

    private fun assertRoomProgressForTalkBack(progress: Float) {
        compose.onNode(
            SemanticsMatcher.expectValue(SemanticsProperties.ProgressBarRangeInfo, ProgressBarRangeInfo(progress, 0f..1f))
        ).assertIsDisplayed()
    }

    private fun displayedRoomProgress(): Float =
        compose.onNodeWithTag("room-loading-track", useUnmergedTree = true)
            .fetchSemanticsNode().config[SemanticsProperties.ProgressBarRangeInfo].current

    private fun hiddenCaptionStart(caption: String): Int? {
        val layouts = mutableListOf<TextLayoutResult>()
        compose.onNodeWithText(caption, useUnmergedTree = true)
            .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
        return layouts.single().layoutInput.text.spanStyles.singleOrNull()?.start
    }

    private fun assertEllipsized(text: String) {
        val layout = mutableListOf<TextLayoutResult>()
        compose.onNodeWithText(text).performSemanticsAction(SemanticsActions.GetTextLayoutResult) {
            it(layout)
        }
        assertTrue(layout.single().lineCount == 1 && layout.single().isLineEllipsized(0))
    }
}
