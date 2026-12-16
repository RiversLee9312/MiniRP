package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.StorageMigration
import com.minirp.app.ui.StorageMigrationScreen
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class StorageMigrationScreenTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test fun backCannotSkipMigrationAndOnlyFailureOffersRetry() {
        val status = mutableStateOf(StorageMigration(1, 4, 0))
        var retries = 0
        compose.setContent {
            MiniRPTheme { StorageMigrationScreen(status.value, null) { retries++ } }
        }
        val retry = compose.onNodeWithText(compose.activity.getString(R.string.retry))
        val screen = compose.onNodeWithTag("storage-migration")
        screen.assertIsDisplayed()
        retry.assertDoesNotExist()
        compose.runOnIdle { compose.activity.onBackPressedDispatcher.onBackPressed() }
        screen.assertIsDisplayed()
        compose.runOnIdle { status.value = StorageMigration(4, 4, 1) }
        retry.assertIsDisplayed().performClick()
        compose.runOnIdle {
            assertEquals(1, retries)
            status.value = StorageMigration(4, 4, 0)
        }
        retry.assertDoesNotExist()
        screen.assertIsDisplayed()
    }
}
