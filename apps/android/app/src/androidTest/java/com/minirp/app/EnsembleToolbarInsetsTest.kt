package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.*
import org.junit.Assert.assertTrue
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class EnsembleToolbarInsetsTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test fun drawerInsetsOnlyRemoveSpaceOutsideTheDrawer() {
        val density = Density(1f)
        val safe = WindowInsets(left = 42, top = 25, right = 54, bottom = 20)
        for (direction in LayoutDirection.entries) {
            val wide = safe.exclude(drawerOutsideInsets(240, direction))
            val narrow = safe.exclude(drawerOutsideInsets(20, direction))
            assertEquals(if (direction == LayoutDirection.Ltr) 42 else 0, wide.getLeft(density, direction))
            assertEquals(if (direction == LayoutDirection.Ltr) 0 else 54, wide.getRight(density, direction))
            assertEquals(if (direction == LayoutDirection.Ltr) 42 else 22, narrow.getLeft(density, direction))
            assertEquals(if (direction == LayoutDirection.Ltr) 34 else 54, narrow.getRight(density, direction))
            assertEquals(25, narrow.getTop(density))
            assertEquals(20, narrow.getBottom(density))
        }
    }

    @Test fun memberToolbarKeepsBackActionClearOfCutoutInBothDirections() {
        var direction by mutableStateOf(LayoutDirection.Ltr)
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(
                    LocalDensity provides Density(1f),
                    LocalLayoutDirection provides direction,
                    LocalAppSafeInsetsOverride provides WindowInsets(left = 42, top = 25, right = 54, bottom = 20),
                ) {
                    Box(Modifier.size(300.dp, 160.dp).testTag("frame")) {
                        EnsembleMemberToolbar(title = "Member", back = {})
                    }
                }
            }
        }
        for (layoutDirection in LayoutDirection.entries) {
            compose.runOnIdle { direction = layoutDirection }
            val frame = compose.onNodeWithTag("frame").fetchSemanticsNode().boundsInRoot
            val back = compose.onNodeWithContentDescription(compose.activity.getString(R.string.back))
                .fetchSemanticsNode().boundsInRoot
            assertTrue(back.left >= frame.left + 42)
            assertTrue(back.right <= frame.right - 54)
            assertTrue(back.top >= frame.top + 25)
        }
    }
}
