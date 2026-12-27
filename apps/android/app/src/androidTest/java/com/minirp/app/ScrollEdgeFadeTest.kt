package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.performScrollToIndex
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.FadingLazyColumn
import com.minirp.app.ui.fadingVerticalScroll
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import org.junit.Rule
import org.junit.Test

class ScrollEdgeFadeTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test fun scrollViewportFadesOnlyTowardHiddenContentAndNeverFadesFixedControls() {
        val scroll = ScrollState(0)
        val contentHeight = mutableIntStateOf(80)
        lateinit var scope: CoroutineScope
        compose.setContent {
            scope = rememberCoroutineScope()
            Column(Modifier.size(240.dp, 120.dp).background(Color.White).testTag("frame")) {
                Box(Modifier.fillMaxWidth().height(20.dp).background(Color.Black))
                Column(Modifier.fillMaxWidth().height(80.dp).testTag("scroll").fadingVerticalScroll(scroll)) {
                    Box(Modifier.fillMaxWidth().height(contentHeight.intValue.dp).background(Color.Black))
                }
                Box(Modifier.fillMaxWidth().height(20.dp).background(Color.Black))
            }
        }
        assertEdges(top = false, bottom = false)
        compose.runOnIdle { contentHeight.intValue = 280 }
        assertEdges(top = false, bottom = true)
        compose.runOnIdle { scope.launch { scroll.scrollTo(scroll.maxValue / 2) } }
        assertEdges(top = true, bottom = true)
        compose.runOnIdle { scope.launch { scroll.scrollTo(scroll.maxValue) } }
        assertEdges(top = true, bottom = false)

        val pixels = compose.onNodeWithTag("frame").captureToImage().toPixelMap()
        val x = pixels.width / 2
        check(pixels[x, pixels.height / 12].red < .2f)
        check(pixels[x, pixels.height - 1 - pixels.height / 12].red < .2f)
    }

    @Test fun paddedLazyListUsesTheActualEdgesInAWideRtlViewport() {
        compose.setContent {
            CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Rtl) {
                val scroll = rememberLazyListState()
                Box(Modifier.size(280.dp, 96.dp).background(Color.White)) {
                    FadingLazyColumn(
                        Modifier.matchParentSize().testTag("scroll"),
                        state = scroll,
                        contentPadding = PaddingValues(top = 4.dp, bottom = 4.dp),
                    ) {
                        items(9) { Box(Modifier.fillMaxWidth().height(32.dp).background(Color.Black)) }
                    }
                }
            }
        }
        assertEdges(top = false, bottom = true, sample = .075f)
        compose.onNodeWithTag("scroll").performScrollToIndex(3)
        assertEdges(top = true, bottom = true, sample = .075f)
        compose.onNodeWithTag("scroll").performScrollToIndex(8)
        assertEdges(top = true, bottom = false, sample = .075f)
    }

    @Test fun transcriptFadeFollowsTheFullBottomBarWithoutCountingTheSafeInsetAsBarHeight() {
        val barHeight = mutableIntStateOf(56)
        val inset = mutableIntStateOf(20)
        compose.setContent {
            Box(Modifier.size(240.dp, 180.dp).background(Color.White)) {
                FadingLazyColumn(
                    Modifier.matchParentSize().testTag("scroll"),
                    bottomBarHeight = barHeight.intValue.dp,
                    bottomBarInset = inset.intValue.dp,
                ) {
                    items(20) { Box(Modifier.fillMaxWidth().height(30.dp).background(Color.Black)) }
                }
            }
        }
        fun assertBar(height: Int, bottomInset: Int) {
            val pixels = compose.onNodeWithTag("scroll").captureToImage().toPixelMap()
            fun red(y: Int) = pixels[pixels.width / 2, y * pixels.height / 180].red
            val bottom = 180 - bottomInset
            check(red(bottom - height - 4) < .15f) { "Content above the bar must stay clear" }
            check(red(bottom - height / 2) in 0.35f..0.65f) { "Fade must span the middle of the bar" }
            check(red(bottom - 2) > .9f) { "The fade must reach the bottom of the bar" }
            check(red(bottom + 2) > .95f) { "The safe inset must not stretch the fade" }
        }
        assertBar(height = 56, bottomInset = 20)
        compose.runOnIdle {
            barHeight.intValue = 88
            inset.intValue = 28
        }
        assertBar(height = 88, bottomInset = 28)
    }

    private fun assertEdges(top: Boolean, bottom: Boolean, sample: Float = .025f) {
        val pixels = compose.onNodeWithTag("scroll").captureToImage().toPixelMap()
        val x = pixels.width / 2
        val y = (pixels.height * sample).toInt()
        check(pixels[x, y].red.let { if (top) it > .45f else it < .15f }) { "Unexpected top fade: $top" }
        check(pixels[x, pixels.height - 1 - y].red.let { if (bottom) it > .45f else it < .15f }) {
            "Unexpected bottom fade: $bottom"
        }
        check(pixels[x, pixels.height / 2].red < .15f) { "Center of the viewport must be unmasked" }
    }
}
