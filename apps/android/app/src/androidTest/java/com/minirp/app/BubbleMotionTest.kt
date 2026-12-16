package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.size
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.SideEffect
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.click
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.BubbleExpansion
import com.minirp.app.ui.MiniRPTheme
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class BubbleMotionTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test fun externalPanelStaysCenteredButIsInertWhileClosing() {
        val expanded = mutableStateOf(true)
        var centered = false
        var clicked = false
        compose.setContent {
            MiniRPTheme {
                Box(Modifier.size(120.dp).testTag("window"), contentAlignment = Alignment.Center) {
                    BubbleExpansion(expanded.value, "test", TransformOrigin.Center,
                        placeWindow = { panel -> SideEffect { centered = panel } },
                        button = { Box(it.size(56.dp).testTag("dock")) }) {
                        Box(Modifier.size(100.dp).testTag("action").clickable { clicked = true })
                    }
                }
            }
        }
        val window = compose.onNodeWithTag("window")
        window.performTouchInput { click() }
        compose.runOnIdle { assertTrue(centered && clicked); clicked = false }
        compose.mainClock.autoAdvance = false
        try {
            compose.runOnUiThread { expanded.value = false }
            repeat(2) { compose.mainClock.advanceTimeByFrame() }
            compose.onNodeWithTag("action").assertDoesNotExist()
            compose.onNodeWithTag("dock").assertDoesNotExist()
            window.performTouchInput { click() }
            compose.runOnIdle { assertTrue(centered && !clicked) }
            compose.mainClock.advanceTimeBy(1000)
            compose.onNodeWithTag("dock").assertExists()
            compose.runOnIdle { assertTrue(!centered) }
        } finally { compose.mainClock.autoAdvance = true }
    }

    @Test fun interruptedExpansionKeepsOneVisibleSurfaceThroughoutReversal() {
        val expanded = mutableStateOf(false)
        compose.setContent {
            MiniRPTheme {
                // Separate, opaque reference patches isolate the two alphas from
                // the system palette, rounded corners, text and shadows.
                Box(Modifier.size(160.dp, 80.dp).background(Color.Black).testTag("motion")) {
                    BubbleExpansion(expanded.value, "test", TransformOrigin.Center, Modifier.align(Alignment.CenterEnd),
                        button = { fade -> Box(Modifier.align(Alignment.CenterStart).then(fade).size(80.dp).background(Color.White)) }) {
                        Box(Modifier.size(80.dp).background(Color.White))
                    }
                }
            }
        }
        compose.waitForIdle()
        compose.mainClock.autoAdvance = false
        try {
            val frame = compose.onNodeWithTag("motion")
            fun sample() {
                val pixels = frame.captureToImage().toPixelMap()
                val x = pixels.width / 4
                val y = pixels.height / 2
                val button = pixels[x, y].red
                val panel = pixels[x * 3, y].red
                assertTrue("Lost both surfaces at button=$button panel=$panel", maxOf(button, panel) >= .46f)
            }
            for ((open, frames) in listOf(true to 7, false to 4, true to 5, false to 12)) {
                compose.runOnUiThread { expanded.value = open }
                repeat(frames) {
                    compose.mainClock.advanceTimeByFrame()
                    sample()
                }
            }
        } finally { compose.mainClock.autoAdvance = true }
    }
}
