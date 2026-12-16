package com.minirp.app

import android.app.Notification
import android.app.NotificationManager
import android.os.Build
import androidx.activity.ComponentActivity
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.core.app.NotificationCompat
import com.minirp.app.core.appLocale
import com.minirp.app.ui.ExportProgressDialog
import com.minirp.app.ui.MiniRPTheme
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import java.text.NumberFormat

class ExportProgressTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test fun dismissingDialogKeepsLiveProgressUntilLastExportFinishes() {
        val app = compose.activity.application as MiniRPApplication
        val notifications = app.getSystemService(NotificationManager::class.java)
        assumeTrue(notifications.areNotificationsEnabled())
        val controller = app.turnProtection
        val owner = Any()
        val other = Any()
        val progress = mutableStateOf<Int?>(null)
        compose.setContent { MiniRPTheme { ExportProgressDialog(progress.value) } }
        fun posted() = notifications.activeNotifications.firstOrNull {
            it.notification.channelId == "background_turns"
        }?.notification
        fun update(percent: Int?) = compose.runOnIdle {
            progress.value = percent
            controller.exportChanged(owner, percent)
        }
        val title = compose.activity.getString(R.string.export_archive)
        try {
            update(-1)
            compose.waitUntil(10_000) { posted() != null && compose.onNodeWithText(title).isDisplayed() }
            update(41)
            compose.onNodeWithText(NumberFormat.getPercentInstance().format(.41)).assertIsDisplayed()
            compose.onNode(isDialog()).captureBottomBar("export-dialog")
            compose.onNodeWithText(compose.activity.getString(R.string.close)).performClick()
            compose.onNodeWithText(title).assertDoesNotExist()
            update(78)
            compose.waitUntil(10_000) { posted()?.extras?.getInt(Notification.EXTRA_PROGRESS) == 78 }
            val notification = checkNotNull(posted())
            assertEquals(title, notification.extras.getCharSequence(Notification.EXTRA_TITLE)?.toString())
            assertEquals(NumberFormat.getPercentInstance(app.appLocale()).format(.78),
                notification.extras.getCharSequence(Notification.EXTRA_TEXT)?.toString())
            if (Build.VERSION.SDK_INT >= 36) {
                assertTrue(NotificationCompat.isRequestPromotedOngoing(notification))
                assertTrue(notification.hasPromotableCharacteristics())
            }
            compose.runOnIdle {
                assertFalse(controller.protectReplies)
                controller.exportChanged(other, 25)
            }
            update(null)
            compose.waitUntil(10_000) { posted()?.extras?.getInt(Notification.EXTRA_PROGRESS) == 25 }
        } finally {
            compose.runOnIdle {
                controller.exportChanged(owner, null)
                controller.exportChanged(other, null)
            }
            compose.waitUntil(10_000) { posted() == null }
        }
    }
}
