package com.minirp.app

import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.Role
import androidx.compose.foundation.selection.toggleable
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.createComposeRule
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.SettingsRow
import org.junit.Rule
import org.junit.Test

class SettingsContainerTest {
    @get:Rule val compose = createComposeRule()

    @Test fun groupedSwitchesRemainOperableInBothThemes() {
        val checked = mutableStateOf(false)
        val dark = mutableStateOf(false)
        compose.setContent {
            MiniRPTheme(darkTheme = dark.value) {
                Column {
                    repeat(2) { index ->
                        SettingsRow(
                            content = { Text("Option $index") },
                            modifier = Modifier.fillMaxWidth().testTag("option-$index")
                                .toggleable(checked.value, role = Role.Switch) { checked.value = it },
                            trailingContent = { Switch(checked.value, onCheckedChange = null) },
                            index = index, count = 2,
                        )
                    }
                }
            }
        }
        repeat(2) {
            compose.onNodeWithTag("option-0").assertIsOff().performClick().assertIsOn()
            compose.onNodeWithTag("option-1").assertIsOn().performClick().assertIsOff()
            compose.runOnIdle { dark.value = true }
        }
    }
}
