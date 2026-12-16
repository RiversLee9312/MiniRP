package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import com.minirp.app.data.Preferences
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
}
