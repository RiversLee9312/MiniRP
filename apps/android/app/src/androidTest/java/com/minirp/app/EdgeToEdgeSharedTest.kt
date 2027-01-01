package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.*
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class EdgeToEdgeSharedTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test fun toolbarAndPageRespectAsymmetricCutoutAndNavigationInsets() {
        var direction by mutableStateOf(LayoutDirection.Ltr)
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(
                    LocalDensity provides Density(1f),
                    LocalLayoutDirection provides direction,
                    LocalAppSafeInsetsOverride provides safeInsets(
                        WindowInsets(left = 38, top = 24, right = 52, bottom = 8),
                        WindowInsets(bottom = 28),
                    ),
                ) {
                    Box(Modifier.size(300.dp, 220.dp).testTag("frame")) {
                        PageScaffold(
                            topBar = { ChatToolbar(ChatState(), onMenu = {}, onSettings = {}, onPanel = {}) },
                            snackbarHost = {},
                        ) {
                            Box(Modifier.fillMaxSize().testTag("content"))
                        }
                    }
                }
            }
        }
        fun bounds(tag: String): Rect = compose.onNodeWithTag(tag, useUnmergedTree = true)
            .fetchSemanticsNode().boundsInRoot
        for (layoutDirection in LayoutDirection.entries) {
            compose.runOnIdle { direction = layoutDirection }
            val frame = bounds("frame")
            val content = bounds("content")
            assertEquals(frame.left + 38, content.left, 1f)
            assertEquals(frame.right - 52, content.right, 1f)
            assertEquals(frame.top + 24 + 64, content.top, 1f)
            assertEquals(frame.bottom - 28, content.bottom, 1f)
            val icon = compose.onNodeWithContentDescription(compose.activity.getString(R.string.open_menu))
                .fetchSemanticsNode()
            assertTrue(icon.touchBoundsInRoot.width >= 47f && icon.touchBoundsInRoot.height >= 47f)
            assertEquals(frame.top + 24 + 32, icon.boundsInRoot.center.y, 1f)
            if (layoutDirection == LayoutDirection.Ltr) assertEquals(frame.left + 38 + 28, icon.boundsInRoot.center.x, 1f)
            else assertEquals(frame.right - 52 - 28, icon.boundsInRoot.center.x, 1f)
        }
    }

    @Test fun sheetHeadingUsesAppBarHeightInsideTheConsumedInsets() {
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(
                    LocalDensity provides Density(1f),
                    LocalLayoutDirection provides LayoutDirection.Ltr,
                    LocalAppSafeInsetsOverride provides WindowInsets(left = 30, top = 40, right = 20, bottom = 24),
                ) {
                    Box(Modifier.size(300.dp, 220.dp).testTag("frame")) {
                        Column(Modifier.windowInsetsPadding(appSafeInsets)) {
                            SheetHeading("Settings", onBack = null, actions = {}, close = {})
                            Box(Modifier.fillMaxWidth().height(1.dp).testTag("content"))
                        }
                    }
                }
            }
        }
        val frame = compose.onNodeWithTag("frame").fetchSemanticsNode().boundsInRoot
        val content = compose.onNodeWithTag("content").fetchSemanticsNode().boundsInRoot
        val close = compose.onNodeWithContentDescription(compose.activity.getString(R.string.close))
            .fetchSemanticsNode().boundsInRoot
        assertEquals(frame.top + 40 + 64, content.top, 1f)
        assertEquals(frame.right - 20 - 28, close.center.x, 1f)
        assertEquals(frame.top + 40 + 32, close.center.y, 1f)
    }
}
