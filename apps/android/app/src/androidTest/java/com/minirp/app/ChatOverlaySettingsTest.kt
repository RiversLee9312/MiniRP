package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import com.minirp.app.data.Preferences
import com.minirp.app.ui.BackgroundTurnsSettingsScreen
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.OverlaySettingsRows
import kotlinx.coroutines.*
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class ChatOverlaySettingsTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test fun notificationAndOverlayPreferencesDefaultOffAndPersistIndependently() = runBlocking {
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        try {
            val file = temporary.newFolder().resolve("settings.preferences_pb")
            val store = PreferenceDataStoreFactory.create(scope = scope) { file }
            val prefs = Preferences(store)
            assertFalse(prefs.immersiveEnabled())
            assertFalse(prefs.overlayEnabled())
            prefs.setImmersive(true)
            assertFalse(Preferences(store).overlayEnabled())
            prefs.setOverlay(true)
            assertTrue(prefs.immersiveEnabled())
            prefs.setImmersive(false)
            assertTrue(Preferences(store).overlayEnabled())
            prefs.setOverlay(false)
            assertFalse(prefs.immersiveEnabled())
            assertFalse(Preferences(store).overlayEnabled())
        } finally { scope.coroutineContext.job.cancelAndJoin() }
    }

    @Test fun permissionLinkAppearsOnlyAfterOptInAndDoesNotToggleNotifications() {
        val enabled = mutableStateOf(false)
        val granted = mutableStateOf(false)
        var requests = 0
        compose.setContent {
            MiniRPTheme {
                Column(Modifier.verticalScroll(rememberScrollState())) {
                    OverlaySettingsRows(enabled.value, granted.value, { enabled.value = it }) { requests++ }
                }
            }
        }
        val toggle = compose.onNodeWithText(compose.activity.getString(R.string.chat_overlay))
        val link = compose.onNodeWithText(compose.activity.getString(R.string.bubble_overlay_permission))
        toggle.assertIsOff().performClick()
        toggle.assertIsOn()
        compose.runOnIdle { assertEquals(0, requests) }
        link.performScrollTo().assertIsDisplayed().performClick()
        compose.runOnIdle {
            assertEquals(1, requests)
            granted.value = true
        }
        link.assertDoesNotExist()
        compose.runOnIdle { granted.value = false }
        link.assertExists()
        toggle.performScrollTo().performClick()
        link.assertDoesNotExist()
        toggle.assertIsOff()
    }

    @Test fun backgroundSettingsUseOuterCornersOnlyAtTheEndsOfTheGroup() {
        compose.setContent {
            MiniRPTheme {
                Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background).testTag("background-settings")) {
                    BackgroundTurnsSettingsScreen(enabled = true, onChange = {})
                }
            }
        }
        val background = compose.onNodeWithTag("background-settings")
        val first = compose.onNodeWithText(compose.activity.getString(R.string.background_turns)).assertIsDisplayed()
        val second = compose.onNodeWithText(compose.activity.getString(R.string.background_turn_battery)).assertIsDisplayed()
        val frame = background.fetchSemanticsNode().boundsInRoot
        val pixels = background.captureToImage().toPixelMap()
        fun cornerColor(row: SemanticsNodeInteraction, fromLeft: Int): Int {
            val bounds = row.fetchSemanticsNode().boundsInRoot
            val (x, y) = with(compose.density) { fromLeft.dp.roundToPx() to 3.dp.roundToPx() }
            return pixels[(bounds.left - frame.left).toInt() + x, (bounds.top - frame.top).toInt() + y].toArgb()
        }
        assertEquals(pixels[0, 0].toArgb(), cornerColor(first, fromLeft = 3))
        assertEquals(cornerColor(second, fromLeft = 24), cornerColor(second, fromLeft = 3))
        background.captureBottomBar("background-settings-connected")
    }
}
