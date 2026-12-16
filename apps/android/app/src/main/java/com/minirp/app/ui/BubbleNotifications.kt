package com.minirp.app.ui

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.res.Configuration
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Rect
import android.graphics.drawable.Icon
import androidx.compose.ui.graphics.toArgb
import com.minirp.app.MainActivity
import com.minirp.app.R
import com.minirp.app.core.localizedAppContext

internal const val BUBBLE_CHANNEL = "room_messages"
private const val MESSAGE_PREFIX = "minirp.bubble."
private const val MESSAGE_ID = 1

internal class BubbleNotifications(private val context: Context, recoverPrevious: Boolean = false) {
    private val icons = android.util.LruCache<Pair<String, Boolean>, Icon>(24)
    private fun conversationIcon(title: String, pilot: Boolean): Icon {
        // The system supplies the mask and badge. Match the character and chat
        // fallback inside that mask, including supplementary Unicode characters.
        val glyph = if (pilot) "explore" else avatarInitial(title)
        val dark = context.resources.configuration.uiMode and Configuration.UI_MODE_NIGHT_MASK ==
            Configuration.UI_MODE_NIGHT_YES
        val key = glyph to dark
        icons.get(key)?.let { return it }
        val colors = minirpColors(context, dark)
        val bitmap = Bitmap.createBitmap(144, 144, Bitmap.Config.ARGB_8888)
        val canvas = Canvas(bitmap)
        val ink = Paint(Paint.ANTI_ALIAS_FLAG).apply {
            if (pilot) typeface = context.resources.getFont(R.font.material_symbols_rounded)
            color = colors.onSecondaryContainer.toArgb()
            textSize = 58f
            textAlign = Paint.Align.CENTER
            val width = measureText(glyph)
            if (width > 76f) textSize *= 76f / width
        }
        canvas.drawColor(colors.secondaryContainer.toArgb())
        canvas.drawText(glyph, 72f, 72f - (ink.ascent() + ink.descent()) / 2, ink)
        return Icon.createWithAdaptiveBitmap(bitmap).also { icons.put(key, it) }
    }

    private fun imageIcon(source: Bitmap): Icon {
        val side = minOf(source.width, source.height)
        val left = (source.width - side) / 2
        val top = (source.height - side) / 2
        val bitmap = Bitmap.createBitmap(144, 144, Bitmap.Config.ARGB_8888)
        Canvas(bitmap).drawBitmap(source, Rect(left, top, left + side, top + side),
            Rect(0, 0, 144, 144), Paint(Paint.FILTER_BITMAP_FLAG))
        return Icon.createWithAdaptiveBitmap(bitmap)
    }

    private val manager = context.getSystemService(NotificationManager::class.java)
    private val openApp by lazy {
        val intent = Intent(context, MainActivity::class.java)
            .addFlags(Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP)
        PendingIntent.getActivity(context, 0, intent, PendingIntent.FLAG_IMMUTABLE)
    }
    private data class Preview(val id: String, val title: String, val text: String, val avatar: String = "")
    private val posted = mutableMapOf<String, Preview?>()
    // Only the owning workspace may withdraw notifications left by a previous process.
    private var reconciled = !recoverPrevious

    private fun preview(chat: EnsembleChat, strings: Context): Preview {
        val message = chat.recentMessages.lastOrNull()
        return Preview(message?.id.orEmpty(), chat.name.ifBlank { strings.getString(R.string.chat_bubbles) },
            message?.content ?: strings.getString(R.string.bubble_no_messages), chat.avatar)
    }

    @Synchronized
    fun needsAvatar(feed: BubbleFeed, chat: EnsembleChat): Boolean =
        feed.copilot == null && chat.canPreview && chat.avatar.isNotBlank() &&
            posted[feed.target(chat.id).tag] != preview(chat, context.localizedAppContext())

    @Synchronized
    fun retireMissing(feed: BubbleFeed?): Boolean {
        if (!reconciled) {
            manager.activeNotifications.forEach { item ->
                val tag = item.tag
                if (item.id == MESSAGE_ID && tag != null && tag.startsWith(MESSAGE_PREFIX)) posted[tag] = null
            }
            reconciled = true
        }
        val targets = when {
            feed == null || !manager.areNotificationsEnabled() -> emptySet()
            feed.copilot != null -> setOf(feed.target("").tag)
            else -> feed.chats.mapNotNullTo(mutableSetOf()) { if (it.canPreview) feed.target(it.id).tag else null }
        }
        posted.keys.filterNot { it in targets }.forEach {
            manager.cancel(it, MESSAGE_ID)
            posted.remove(it)
        }
        return targets.isNotEmpty()
    }

    @Synchronized
    fun sync(feed: BubbleFeed?, images: Map<String, Bitmap> = emptyMap(), current: () -> Boolean = { true }): Boolean {
        if (!current() || !retireMissing(feed) || feed == null) return false
        val strings = context.localizedAppContext()
        manager.createNotificationChannel(NotificationChannel(BUBBLE_CHANNEL,
            strings.getString(R.string.immersive_notifications), NotificationManager.IMPORTANCE_HIGH))
        if (manager.getNotificationChannel(BUBBLE_CHANNEL)?.importance == NotificationManager.IMPORTANCE_NONE) return false

        fun post(scene: String, next: Preview, incoming: Boolean) {
            val tag = feed.target(scene).tag
            val previous = posted[tag]
            if (previous == next) return
            val alert = incoming && previous != null && previous.id != next.id
            val icon = images[scene]?.let(::imageIcon) ?: conversationIcon(next.title, scene.isEmpty())
            val builder = Notification.Builder(context, BUBBLE_CHANNEL)
                .setSmallIcon(R.drawable.ic_notification).setLargeIcon(icon)
                .setContentIntent(openApp).setAutoCancel(true)
                .setCategory(Notification.CATEGORY_MESSAGE).setVisibility(Notification.VISIBILITY_PRIVATE)
                .setContentTitle(next.title).setContentText(next.text).setOnlyAlertOnce(!alert)
            if (!alert) builder.setGroupAlertBehavior(Notification.GROUP_ALERT_SUMMARY).setGroup(tag)
            if (!current()) return
            runCatching { manager.notify(tag, MESSAGE_ID, builder.build()) }
                .onSuccess { posted[tag] = next }
        }
        if (feed.copilot != null) {
            val question = feed.copilot.question
            post("", Preview(question?.id ?: feed.copilot.status, strings.getString(R.string.copilot),
                question?.text ?: feed.copilot.status), question != null)
        } else {
            for (chat in feed.chats) {
                if (chat.canPreview) post(chat.id, preview(chat, strings), chat.recentMessages.lastOrNull()?.mine == false)
            }
        }
        return true
    }
}
