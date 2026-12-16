package com.minirp.app.core

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.content.res.Configuration
import android.os.Build
import android.os.IBinder
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.minirp.app.MainActivity
import com.minirp.app.MiniRPApplication
import com.minirp.app.R
import java.text.NumberFormat

class TurnForegroundService : Service() {
    private val protection get() = (application as MiniRPApplication).turnProtection
    private val notifications get() = getSystemService(NotificationManager::class.java)
    private var protectingTurns = false

    internal class RunController(private val protectingTurns: () -> Boolean) : android.os.Binder() {
        private val visible = mutableMapOf<Any, (Boolean, Boolean) -> Unit>()
        private val detached = mutableSetOf<(Boolean, Boolean) -> Unit>()

        fun attach(owner: Any, notify: (Boolean, Boolean) -> Unit) {
            visible[owner] = notify
            detached.remove(notify)
            notify(true, false)
        }

        fun detach(owner: Any) {
            val notify = visible.remove(owner) ?: return
            if (notify in visible.values) return
            val keepRunning = protectingTurns()
            if (keepRunning) detached.add(notify)
            notify(false, keepRunning)
        }

        fun stopProtection() {
            val callbacks = detached.toList()
            detached.clear()
            callbacks.forEach { it(false, false) }
        }

        fun close() {
            val callbacks = visible.values.toSet()
            visible.clear()
            callbacks.forEach { it(false, false) }
            stopProtection()
        }
    }

    private val controller = RunController { protection.protectReplies && (protectingTurns || protection.startingService) }

    override fun onBind(intent: Intent?): IBinder = controller

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val requested = protection.serviceStarted(this)
        try {
            updateChannel()
            // A turn may have ended while Android was creating the service. Satisfy the promotion
            // deadline before stopping the service in that case.
            ServiceCompat.startForeground(
                this, NOTIFICATION, notification(active = requested), ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC,
            )
            protectingTurns = requested
            if (!requested) finish()
        } catch (error: IllegalStateException) {
            Log.d(TAG, "Background turn service could not enter the foreground", error)
            finish()
        } catch (error: SecurityException) {
            Log.w(TAG, "Background turn service permission unavailable", error)
            finish()
        }
        return START_NOT_STICKY
    }

    internal fun releaseReplies() = controller.stopProtection()

    internal fun refresh() {
        if (!protectingTurns) return
        try {
            notifications.notify(NOTIFICATION, notification(active = true))
        } catch (error: SecurityException) {
            Log.d(TAG, "Notification permission unavailable", error)
        }
    }

    private fun notification(active: Boolean): Notification {
        val strings = localizedAppContext()
        val progress = protection.exportProgress
        val status = strings.getString(if (progress == null) R.string.background_turn_running else R.string.export_archive)
        val percent = progress?.takeIf { it >= 0 }?.let {
            NumberFormat.getPercentInstance(strings.resources.configuration.locales[0]).format(it / 100.0)
        }
        val openApp = PendingIntent.getActivity(
            this, 0,
            Intent(this, MainActivity::class.java)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        return NotificationCompat.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(status)
            .setContentText(percent)
            .setContentIntent(openApp)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setOngoing(true)
            .setShowWhen(false)
            .setOnlyAlertOnce(true)
            .apply {
                if (active) setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
                if (progress != null) setProgress(100, progress.coerceAtLeast(0), progress < 0)
                if (active && Build.VERSION.SDK_INT >= 36) {
                    val style = NotificationCompat.ProgressStyle()
                    if (progress == null || progress < 0) style.setProgressIndeterminate(true)
                    else style.addProgressSegment(NotificationCompat.ProgressStyle.Segment(100)).setProgress(progress)
                    setStyle(style)
                    setShortCriticalText(percent ?: status)
                    setRequestPromotedOngoing(true)
                }
            }
            .build()
    }

    override fun onConfigurationChanged(newConfig: Configuration) {
        super.onConfigurationChanged(newConfig)
        if (!protectingTurns) return
        updateChannel()
        refresh()
    }

    private fun updateChannel() {
        notifications.createNotificationChannel(NotificationChannel(
            CHANNEL, localizedAppContext().getString(R.string.background_turns), NotificationManager.IMPORTANCE_LOW,
        ))
    }

    override fun onTimeout(startId: Int, fgsType: Int) = finish()

    internal fun finish() {
        protectingTurns = false
        controller.stopProtection()
        protection.serviceStopped(this)
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    override fun onDestroy() {
        controller.close()
        protection.serviceStopped(this)
        super.onDestroy()
    }

    private companion object {
        const val TAG = "TurnForegroundService"
        const val CHANNEL = "background_turns"
        const val NOTIFICATION = 1
    }
}
