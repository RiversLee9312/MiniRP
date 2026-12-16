package com.minirp.app

import android.app.Notification
import android.app.NotificationManager
import android.content.Context
import android.os.SystemClock
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.core.localizedAppContext
import com.minirp.app.ui.*
import org.junit.Assert.*
import org.junit.Assume.assumeTrue
import org.junit.Test
import java.util.UUID

class BubbleNotificationTest {
    @Test fun backgroundOnlyShowsEligibleChatsOrCopilotAndRetractsOnExit() {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val manager = app.getSystemService(NotificationManager::class.java)
        assumeTrue(manager.areNotificationsEnabled())
        val room = UUID.randomUUID().toString()
        val first = EnsembleChat("a", "Fixture A", emptyList(), bubbleEligible = true)
        val other = first.copy(id = "b", name = "Fixture B")
        val feed = ChatState(chatId = room, preset = "fixture", ensembleChats = listOf(first, other,
            first.copy(id = "gone", playerJoined = false), first.copy(id = "hidden", privateParticipant = "peer")))
            .bubbleFeed()!!
        val notifications = BubbleNotifications(app)
        fun active() = manager.activeNotifications.filter { it.tag?.startsWith("minirp.bubble.fixture.$room.") == true }
        fun expect(vararg scenes: String) {
            val tags = scenes.map { feed.target(it).tag }.toSet()
            val start = SystemClock.elapsedRealtime()
            while (SystemClock.elapsedRealtime() - start < 5000 && active().map { it.tag }.toSet() != tags)
                SystemClock.sleep(60)
            assertEquals(tags, active().map { it.tag }.toSet())
        }
        try {
            expect()
            assertTrue(notifications.sync(feed))
            expect("a", "b")
            val strings = app.localizedAppContext()
            assertEquals(strings.getString(R.string.immersive_notifications), manager.getNotificationChannel(BUBBLE_CHANNEL).name.toString())
            active().forEach {
                assertNotNull(it.notification.contentIntent)
                assertEquals(Notification.CATEGORY_MESSAGE, it.notification.category)
                assertEquals(Notification.VISIBILITY_PRIVATE, it.notification.visibility)
                assertEquals(BUBBLE_CHANNEL, it.notification.channelId)
                assertNotNull(it.notification.getLargeIcon())
                assertEquals(strings.getString(R.string.bubble_no_messages), it.notification.extras.getCharSequence(Notification.EXTRA_TEXT)?.toString())
            }
            val picture = android.graphics.Bitmap.createBitmap(80, 48, android.graphics.Bitmap.Config.ARGB_8888)
            picture.eraseColor(android.graphics.Color.MAGENTA)
            val changed = other.copy(avatar = "fixture-avatar")
            val pictured = feed.copy(chats = listOf(first, changed))
            assertTrue(notifications.needsAvatar(pictured, changed))
            notifications.sync(pictured, mapOf(changed.id to picture))
            assertFalse(notifications.needsAvatar(pictured, changed))
            fun customIcon(): Boolean {
                val icon = active().firstOrNull { it.tag == feed.target("b").tag }
                    ?.notification?.getLargeIcon() ?: return false
                val drawable = icon.loadDrawable(app) ?: return false
                val pixels = android.graphics.Bitmap.createBitmap(32, 32, android.graphics.Bitmap.Config.ARGB_8888)
                drawable.setBounds(0, 0, 32, 32)
                drawable.draw(android.graphics.Canvas(pixels))
                return pixels.getPixel(16, 16) == android.graphics.Color.MAGENTA
            }
            val since = SystemClock.elapsedRealtime()
            while (!customIcon() &&
                SystemClock.elapsedRealtime() - since < 5000) SystemClock.sleep(60)
            assertTrue("Notification icon must reflect an avatar-only update", customIcon())
            val renamed = other.copy(name = "Renamed fixture")
            notifications.sync(feed.copy(chats = listOf(first.copy(playerJoined = false), renamed)))
            expect("b")
            val renamedAt = SystemClock.elapsedRealtime()
            fun title() = active().singleOrNull()?.notification?.extras?.getCharSequence(Notification.EXTRA_TITLE)?.toString()
            while (title() != renamed.name && SystemClock.elapsedRealtime() - renamedAt < 5000) SystemClock.sleep(60)
            assertEquals(renamed.name, title())
            val update = other.copy(recentMessages = listOf(BubbleMessage("event", "Speaker", "Update", false)))
            notifications.sync(feed.copy(chats = listOf(update)))
            expect("b")
            val started = SystemClock.elapsedRealtime()
            fun latest() = active().singleOrNull()?.notification?.extras?.getCharSequence(Notification.EXTRA_TEXT)?.toString()
            while (latest() != "Update" && SystemClock.elapsedRealtime() - started < 5000) SystemClock.sleep(60)
            assertEquals("Update", latest())
            val edited = update.copy(recentMessages = listOf(update.recentMessages.single().copy(content = "Edited")))
            notifications.sync(feed.copy(chats = listOf(edited)))
            val editedAt = SystemClock.elapsedRealtime()
            while (latest() != "Edited" && SystemClock.elapsedRealtime() - editedAt < 5000) SystemClock.sleep(60)
            assertEquals("Edited", latest())
            notifications.sync(feed.copy(copilot = CopilotState(enabled = true, status = "Fixture")))
            expect("")
            assertFalse(notifications.needsAvatar(pictured.copy(copilot = CopilotState(enabled = true)), changed))
        } finally {
            assertFalse(notifications.sync(null))
            expect()
        }
    }
}
