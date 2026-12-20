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
            assertEquals(frame.bottom - 28, content.bottom, 1f)
            val icon = compose.onNodeWithContentDescription(compose.activity.getString(R.string.open_menu))
                .fetchSemanticsNode().boundsInRoot
            assertTrue(icon.left >= frame.left + 38 && icon.right <= frame.right - 52)
            assertTrue(icon.top >= frame.top + 24)
        }
    }
}
