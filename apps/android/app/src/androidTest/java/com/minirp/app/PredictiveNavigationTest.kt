package com.minirp.app

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.AppRoute
import com.minirp.app.ui.HomePresetMotion
import com.minirp.app.ui.HomePresetSurface
import com.minirp.app.ui.MiniRPTheme
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class PredictiveNavigationTest : NavigationFixture() {
    @Test
    fun predictiveBackFinishesItsTransitionAfterReleaseAndRestoresOnCancel() {
        val recording = InstrumentationRegistry.getArguments().getString("recordPredictiveBack") == "true"
        fun hold(ms: Long = 350) {
            if (recording) android.os.SystemClock.sleep(ms)
        }
        val settings = compose.activity.getString(R.string.settings)
        val modelsAndProviders = compose.activity.getString(R.string.model_provider_settings)
        val gear = compose.onNodeWithContentDescription(settings)
        val composer = compose.onNodeWithTag("composer")
        compose.waitUntil(10_000) { composer.isDisplayed() }
        composer.performClick()
        composer.performTextInput("Predictive back draft")
        compose.assertComposerAboveIme(compose.activity, "predictive back")
        val chatX = gear.xInRoot()
        hold(500)
        gear.performClick()
        val toolbar = compose.onNodeWithText(settings)
        val original = toolbar.fetchSemanticsNode().boundsInRoot
        val input = DirectNavigationEventInput()
        compose.runOnIdle {
            compose.activity.navigationEventDispatcher.addInput(input)
        }
        fun drag(edge: Int, progress: Float) {
            compose.runOnIdle { input.backProgressed(NavigationEvent(progress = progress, swipeEdge = edge)) }
        }
        fun startGesture(edge: Int, progress: Float = 0.35f) {
            compose.runOnIdle {
                input.backStarted(NavigationEvent(swipeEdge = edge))
                input.backProgressed(NavigationEvent(progress = progress, swipeEdge = edge))
            }
        }
        try {
            hold(650)
            startGesture(NavigationEvent.EDGE_LEFT, 0.2f)
            compose.waitUntil(5_000) { gear.isDisplayed() }
            toolbar.assertIsDisplayed()
            assertTrue(toolbar.xInRoot() > original.left)
            assertTrue(gear.xInRoot() < chatX)
            hold()
            val outgoingWhileHeld = mutableListOf(toolbar.xInRoot())
            val incomingWhileHeld = mutableListOf(gear.xInRoot())
            for (progress in listOf(0.4f, 0.6f)) {
                drag(NavigationEvent.EDGE_LEFT, progress)
                outgoingWhileHeld += toolbar.xInRoot()
                incomingWhileHeld += gear.xInRoot()
                hold()
            }
            for (positions in listOf(outgoingWhileHeld, incomingWhileHeld)) {
                val travel = positions.zipWithNext { first, next -> next - first }
                assertTrue("Equal gesture increments should travel equal distances: $positions",
                    travel[0] > 0 && kotlin.math.abs(travel[1] - travel[0]) <= 2f)
            }
            compose.runOnIdle { input.backCancelled() }
            compose.onNodeWithText(modelsAndProviders).assertIsDisplayed()
            assertEquals(original, toolbar.fetchSemanticsNode().boundsInRoot)
            gear.assertDoesNotExist()
            hold(750)
            startGesture(NavigationEvent.EDGE_RIGHT, 0.2f)
            compose.waitUntil(5_000) { gear.isDisplayed() }
            toolbar.assertIsDisplayed()
            val outgoingAtRelease = toolbar.xInRoot()
            val incomingAtRelease = gear.xInRoot()
            hold(500)
            compose.mainClock.autoAdvance = false
            compose.runOnUiThread { input.backCompleted() }
            compose.mainClock.advanceTimeByFrame()
            compose.mainClock.advanceTimeByFrame()
            toolbar.assertIsDisplayed()
            gear.assertIsDisplayed()
            val outgoing = listOf(outgoingAtRelease, toolbar.xInRoot()).toMutableList()
            val incoming = listOf(incomingAtRelease, gear.xInRoot()).toMutableList()
            repeat(2) {
                compose.mainClock.advanceTimeByFrame()
                outgoing += toolbar.xInRoot()
                incoming += gear.xInRoot()
                hold(80)
            }
            val exitTravel = outgoing.zipWithNext { first, next -> next - first }
            val enterTravel = incoming.zipWithNext { first, next -> next - first }
            assertTrue("Outgoing page reversed after release: $outgoing", exitTravel.all { it >= 0 })
            assertTrue("Incoming page reversed after release: $incoming", enterTravel.all { it >= 0 })
            assertTrue("The release should already be moving on its first interval: $outgoing",
                exitTravel[1] > (outgoingAtRelease - original.left) * 0.15f)
            assertTrue("Outgoing page should speed up: $outgoing ($exitTravel)", exitTravel[2] > exitTravel[1])
            assertTrue("Incoming page should slow down: $enterTravel", enterTravel[1] > enterTravel[2] && enterTravel[2] > 0)
            compose.mainClock.advanceTimeBy(112)
            assertEquals(chatX, gear.xInRoot(), 1f)
            compose.mainClock.autoAdvance = true
            gear.assertIsDisplayed()
            toolbar.assertDoesNotExist()
            composer.assertTextContains("Predictive back draft")
            hold(750)
        } finally {
            compose.mainClock.autoAdvance = true
            compose.runOnIdle { compose.activity.navigationEventDispatcher.removeInput(input) }
        }
    }

    @Test
    fun openingSettingsSlidesBothPagesLeftWithOppositeEasing() {
        val settings = compose.activity.getString(R.string.settings)
        val gear = compose.onNodeWithContentDescription(settings)
        val toolbar = compose.onNodeWithText(settings)
        compose.waitUntil(10_000) { gear.isDisplayed() }
        val chatX = gear.xInRoot()
        compose.mainClock.autoAdvance = false
        try {
            gear.performClick()
            compose.mainClock.advanceTimeBy(48)
            val outgoing = mutableListOf(gear.xInRoot())
            val incoming = mutableListOf(toolbar.xInRoot())
            repeat(2) {
                compose.mainClock.advanceTimeBy(48)
                outgoing += gear.xInRoot()
                incoming += toolbar.xInRoot()
            }
            val exitTravel = outgoing.zipWithNext { first, next -> first - next }
            val enterTravel = incoming.zipWithNext { first, next -> first - next }
            assertTrue("Outgoing page should move left: $outgoing", outgoing.first() <= chatX && exitTravel.all { it > 0 })
            assertTrue("Outgoing page should speed up: $exitTravel", exitTravel[1] > exitTravel[0])
            assertTrue("Incoming page should move left and slow down: $enterTravel", enterTravel[0] > enterTravel[1] && enterTravel[1] > 0)
        } finally {
            compose.mainClock.autoAdvance = true
        }
        toolbar.assertIsDisplayed()
        gear.assertDoesNotExist()
    }

    private fun SemanticsNodeInteraction.xInRoot(): Float = fetchSemanticsNode().positionInRoot.x

    @Test
    fun homePresetContainerFadesIntoTheTitleWithoutAnOpaqueFlash() {
        val motion = HomePresetMotion()
        val anchor = AppRoute.HomePreset(.5f, .5f, .48f, .2f)
        compose.runOnIdle {
            settingsPreview = {
                MiniRPTheme(darkTheme = false) {
                    Box(Modifier.fillMaxSize().background(Color(0xFF4986BB)).testTag("preset-motion-surface")) {
                        HomePresetSurface(motion, "Fixture", active = false, locked = false,
                            openEditor = {}, onClose = { true }, onDismissed = motion::hide) {
                            Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.surface))
                        }
                    }
                }
            }
        }
        val surface = compose.onNodeWithTag("preset-motion-surface")
        fun sample(): Color {
            val pixels = surface.captureToImage().toPixelMap()
            return pixels[(pixels.width * .37f).toInt(), (pixels.height * .45f).toInt()]
        }
        fun difference(first: Color, second: Color) = maxOf(kotlin.math.abs(first.red - second.red),
            kotlin.math.abs(first.green - second.green), kotlin.math.abs(first.blue - second.blue))
        val home = sample()
        // Hold the first expansion frame even though the overlay is already presented.
        compose.runOnIdle { motion.show(anchor); motion.startBack() }
        assertEquals(home, sample())
        compose.runOnIdle { motion.cancelBack() }
        compose.waitUntil(5_000) { motion.progress == 1f && motion.transcriptReady }

        compose.runOnIdle { motion.startBack(); motion.trackBack(.5f) }
        val middle = sample()
        assertTrue("The expanding surface should still be visible halfway through the transition",
            difference(home, middle) > .08f)
        compose.runOnIdle { motion.trackBack(.95f) }
        val nearTitle = sample()
        assertTrue("The container must be almost transparent before reaching the title",
            difference(home, nearTitle) < .03f)
        // The last frame is still presented, so hiding the overlay cannot change its appearance.
        compose.runOnIdle { motion.trackBack(1f) }
        assertEquals(home, sample())
        compose.runOnIdle { motion.hide() }
    }

    @Test
    fun homePresetContainerFollowsBackAndRestoresOnCancel() {
        val heading = compose.onNode(SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading) and hasClickAction())
        val page = compose.onNodeWithTag("agent-page")
        val home = compose.onNodeWithTag("preset-home-heading")
        val homeNode = home.fetchSemanticsNode().id
        val source = heading.fetchSemanticsNode().boundsInRoot
        compose.mainClock.autoAdvance = false
        try {
            heading.performClick()
            compose.waitUntil(5_000) {
                compose.mainClock.advanceTimeByFrame()
                page.isDisplayed()
            }
            val start = page.fetchSemanticsNode().boundsInRoot
            assertTrue("The surface should expand from the title: $source -> $start",
                kotlin.math.abs(start.left - source.left) < source.width / 4 &&
                    kotlin.math.abs(start.top - source.top) < source.height)
            compose.mainClock.advanceTimeBy(96)
            val early = page.fetchSemanticsNode().boundsInRoot
            compose.onRoot().captureBottomBar("home-preset-expanding")
            compose.mainClock.advanceTimeBy(96)
            val late = page.fetchSemanticsNode().boundsInRoot
            assertTrue("Expected intermediate expansion: $start -> $early -> $late",
                start.width < early.width && early.width < late.width && early.top > late.top)
        } finally {
            compose.mainClock.autoAdvance = true
        }
        compose.waitForIdle()
        val full = page.fetchSemanticsNode().boundsInRoot
        val input = DirectNavigationEventInput()
        compose.runOnIdle { compose.activity.navigationEventDispatcher.addInput(input) }
        fun drag(progress: Float, start: Boolean = false) = compose.runOnIdle {
            val event = NavigationEvent(progress = progress, swipeEdge = NavigationEvent.EDGE_LEFT)
            if (start) input.backStarted(event)
            input.backProgressed(event)
        }
        try {
            drag(0.25f, start = true)
            compose.waitUntil(5_000) { heading.isDisplayed() && page.fetchSemanticsNode().boundsInRoot.width < full.width }
            assertEquals(homeNode, home.fetchSemanticsNode().id)
            val quarter = page.fetchSemanticsNode().boundsInRoot.width
            drag(0.45f)
            compose.waitUntil(5_000) { page.fetchSemanticsNode().boundsInRoot.width < quarter }
            val halfway = page.fetchSemanticsNode().boundsInRoot.width
            drag(0.65f)
            compose.waitUntil(5_000) { page.fetchSemanticsNode().boundsInRoot.width < halfway }
            val last = page.fetchSemanticsNode().boundsInRoot.width
            assertEquals("Equal drag increments must move the container equally", quarter - halfway, halfway - last, 3f)
            compose.runOnIdle { input.backCancelled() }
            compose.waitUntil(5_000) { page.fetchSemanticsNode().boundsInRoot == full }
            assertTrue(model.state.value.presetEditorOpen)
            drag(0.45f, start = true)
            compose.waitUntil(5_000) { heading.isDisplayed() }
            compose.runOnIdle { input.backCompleted() }
            compose.waitUntil(5_000) { !model.state.value.presetEditorOpen && !page.isDisplayed() && heading.isDisplayed() }
        } finally {
            compose.runOnIdle { compose.activity.navigationEventDispatcher.removeInput(input) }
        }
    }
}
