package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.EnsembleActivity
import com.minirp.app.ui.EnsembleThinking
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.ReadingSpeedSetting
import kotlin.math.abs
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class EnsembleActivityLayoutTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun readingPreviewKeepsItsPrefixWhileDraggingAndThenLoops() {
        compose.setContent { MiniRPTheme { ReadingSpeedSetting(16) {} } }
        val slider = compose.onNodeWithTag("reading-speed-slider")
        val preview = compose.onNodeWithTag("reading-speed-preview")
        val sample = compose.activity.getString(R.string.room_reading_sample)
        fun visible() = preview.fetchSemanticsNode().config[SemanticsProperties.Text].single().text
        compose.waitUntil(8_000) { visible().length in 5..(sample.length - 2) }
        val prefix = visible()
        slider.performTouchInput {
            down(Offset(width * .17f, centerY))
            moveTo(Offset(width * .56f, centerY))
            moveTo(Offset(width * .92f, centerY))
            up()
        }
        assertTrue(visible().startsWith(prefix))
        compose.waitUntil(8_000) { visible() == sample }
        compose.waitUntil(8_000) { visible().length < sample.length }
    }

    @Test
    fun activityStaysCenteredOnANarrowSurfaceWithLargeRtlText() {
        val env = EnsembleActivity("", "EnvAgent", "")
        val cast = (1..5).map { EnsembleActivity("lab", "actor-$it", "اسم شخصية طويل جدًا $it") }
        var activity by mutableStateOf(emptyList<EnsembleActivity>())
        var direction by mutableStateOf(LayoutDirection.Ltr)
        compose.setContent {
            val density = LocalDensity.current.density
            CompositionLocalProvider(LocalDensity provides Density(density, 2f), LocalLayoutDirection provides direction) {
                MiniRPTheme {
                    Box(Modifier.width(212.dp).testTag("indicator-parent")) {
                        EnsembleThinking(activity, emptyMap(), null, onOpen = {})
                    }
                }
            }
        }
        val container = compose.onNodeWithTag("indicator-parent")
        val bubble = compose.onNodeWithTag("ensemble-thinking")
        val label = compose.onNodeWithTag("ensemble-thinking-label", useUnmergedTree = true)
        val leading = compose.onNodeWithTag("ensemble-thinking-leading", useUnmergedTree = true)
        val arrow = compose.onNodeWithTag("ensemble-thinking-arrow", useUnmergedTree = true)
        for (layout in LayoutDirection.entries) {
            compose.runOnIdle { direction = layout }
            for (people in listOf(emptyList(), listOf(env), cast.take(1), cast.take(3), cast + env)) {
                compose.runOnIdle { activity = people }
                bubble.assertIsDisplayed()
                val available = container.fetchSemanticsNode().boundsInRoot
                val actual = bubble.fetchSemanticsNode().boundsInRoot
                assertTrue(abs(actual.center.x - available.center.x) <= 2f)
                assertTrue(available.left <= actual.left && actual.right <= available.right)
                val start = leading.fetchSemanticsNode().boundsInRoot
                val end = arrow.fetchSemanticsNode().boundsInRoot
                val textBounds = label.fetchSemanticsNode().boundsInRoot
                assertEquals(start.center.y, end.center.y, 1f)
                assertEquals(start.center.y, textBounds.center.y, 1f)
                val innerLeft = minOf(start.left, end.left) - actual.left
                val innerRight = actual.right - maxOf(start.right, end.right)
                assertEquals(innerLeft, innerRight, 1f)
                val text = mutableListOf<TextLayoutResult>()
                label.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(text) }
                assertEquals(1, text.single().lineCount)
                if (people == listOf(env)) compose.onNodeWithText(compose.activity.getString(R.string.room_story_advancing))
                    .assertIsDisplayed()
                if (people == cast + env) assertTrue(text.single().isLineEllipsized(0))
            }
        }
    }
}
