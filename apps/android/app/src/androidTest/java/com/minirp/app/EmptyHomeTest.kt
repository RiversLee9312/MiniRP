package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class EmptyHomeTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun emptyHomeOnlyOffersToCreateAPresetInItsContent() {
        var created = false
        compose.setContent {
            MaterialExpressiveTheme {
                AgentConversation(
                    state = ChatState(ready = true),
                    agent = AgentRole.Chat,
                    modifier = Modifier.fillMaxSize(),
                    onCancel = {},
                    onSend = { error("An empty home must not send a message") },
                    onModels = {},
                    onCreatePreset = { created = true },
                )
            }
        }
        compose
            .onNodeWithText(compose.activity.getString(R.string.no_presets_yet))
            .assertIsDisplayed()
        compose.onNodeWithTag("composer").assertDoesNotExist()
        compose.onNodeWithText(compose.activity.getString(R.string.create_preset)).performClick()
        compose.runOnIdle { assertEquals(true, created) }
    }
}
