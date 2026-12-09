package com.minirp.app.ui

import android.content.ComponentName
import android.content.Intent
import android.content.ServiceConnection
import android.os.IBinder
import com.minirp.app.core.TurnForegroundService
import android.Manifest
import android.content.pm.PackageManager
import android.widget.FrameLayout
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.core.content.ContextCompat
import com.minirp.app.R
import kotlinx.coroutines.launch

@Composable
internal fun BindTurnForegroundService(model: ChatViewModel) {
    val serviceContext = LocalContext.current.applicationContext
    androidx.lifecycle.compose.LifecycleStartEffect(model, serviceContext) {
        var started = true
        var controller: TurnForegroundService.RunController? = null
        val connection = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName, binder: IBinder) {
                if (!started) return
                controller = binder as TurnForegroundService.RunController
                controller?.attach(this, model::setAgentForeground)
            }
            override fun onServiceDisconnected(name: ComponentName) {
                controller?.detach(this)
                controller = null
            }
        }
        val bound = serviceContext.bindService(
            Intent(serviceContext, TurnForegroundService::class.java), connection, android.content.Context.BIND_AUTO_CREATE,
        )
        onStopOrDispose {
            started = false
            controller?.detach(connection)
            if (bound) serviceContext.unbindService(connection)
        }
    }
}

@Composable
internal fun rememberBackgroundTurnsAuthorization(model: ChatViewModel): Pair<State<Boolean>, (Boolean) -> Unit> {
    val permissionContext = LocalContext.current
    val requestingNotifications = rememberSaveable { mutableStateOf(false) }
    val requestNotifications = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        requestingNotifications.value = false
        model.authorizeBackgroundTurns(it)
    }
    val authorizeBackgroundTurns: (Boolean) -> Unit = { enabled ->
        if (enabled && Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(permissionContext, Manifest.permission.POST_NOTIFICATIONS) !=
                PackageManager.PERMISSION_GRANTED
        ) {
            requestingNotifications.value = true
            requestNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else {
            model.authorizeBackgroundTurns(enabled)
        }
    }
    return requestingNotifications to authorizeBackgroundTurns
}

@Composable
internal fun BindWorkspacePreviewWindow(model: ChatViewModel) {
    val view = LocalView.current
    DisposableEffect(model, view) {
        model.setPreviewWindow(view.rootView.findViewById<FrameLayout>(android.R.id.content))
        onDispose { model.setPreviewWindow(null) }
    }
}
