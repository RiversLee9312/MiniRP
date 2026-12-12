package com.minirp.app.core

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.util.Log
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import com.minirp.app.MainActivity
import com.minirp.app.MiniRPApplication
import com.minirp.app.R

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

    private val controller = RunController { protectingTurns || protection.startingService }

    override fun onBind(intent: Intent?): IBinder = controller

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        val requested = protection.serviceStarted(this)
        try {
            val strings = localizedAppContext()
            notifications.createNotificationChannel(
                NotificationChannel(
                    CHANNEL, strings.getString(R.string.background_turns), NotificationManager.IMPORTANCE_LOW
                )
            )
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

    private fun notification(active: Boolean): Notification {
        val strings = localizedAppContext()
        val status = strings.getString(R.string.background_turn_running)
        val openApp = PendingIntent.getActivity(
            this, 0,
            Intent(this, MainActivity::class.java)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP or Intent.FLAG_ACTIVITY_SINGLE_TOP),
            PendingIntent.FLAG_IMMUTABLE,
        )
        return NotificationCompat.Builder(this, CHANNEL)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(status)
            .setContentIntent(openApp)
            .setVisibility(NotificationCompat.VISIBILITY_PRIVATE)
            .setOngoing(true)
            .setShowWhen(false)
            .setOnlyAlertOnce(true)
            .apply {
                if (active) setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
                if (active && Build.VERSION.SDK_INT >= 36) {
                    setStyle(NotificationCompat.ProgressStyle().setProgressIndeterminate(true))
                    setShortCriticalText(status)
                    setRequestPromotedOngoing(true)
                }
            }
            .build()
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
