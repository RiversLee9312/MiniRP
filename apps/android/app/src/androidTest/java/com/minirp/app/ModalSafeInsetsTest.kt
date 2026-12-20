package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.AppModalSheet
import com.minirp.app.ui.LocalAppSafeInsetsOverride
import com.minirp.app.ui.MiniRPTheme
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class ModalSafeInsetsTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test fun explicitSheetInsetsStillProtectControls() {
        val left = 64
        val right = 72
        val bottom = 120
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(LocalAppSafeInsetsOverride provides WindowInsets(left, 24, right, bottom)) {
                    AppModalSheet(onDismiss = {}, contentWindowInsets = { WindowInsets(0, 0, 0, 0) }) {
                        Box(Modifier.fillMaxWidth().height(64.dp).testTag("modal-controls"))
                    }
                }
            }
        }
        val node = compose.onNodeWithTag("modal-controls", useUnmergedTree = true)
            .assertIsDisplayed().fetchSemanticsNode()
        val bounds = node.boundsInRoot
        val view = (node.root as ViewRootForTest).view
        assertTrue("Controls avoid left and right cutouts", bounds.left >= left && bounds.right <= view.width - right)
        assertTrue("Controls avoid keyboard and navigation", bounds.bottom <= view.height - bottom)
    }
}
