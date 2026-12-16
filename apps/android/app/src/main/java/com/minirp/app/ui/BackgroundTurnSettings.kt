package com.minirp.app.ui

import android.app.NotificationManager
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.compose.foundation.clickable
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.minirp.app.R
import com.minirp.app.core.TurnProtection

@Composable
internal fun BackgroundTurnsSettingsScreen(
    enabled: Boolean,
    onChange: ((Boolean) -> Unit)?,
    bubbles: ChatBubbleController? = null,
) {
    val context = LocalContext.current
    var notificationsEnabled by remember { mutableStateOf(true) }
    LifecycleResumeEffect(context) {
        notificationsEnabled = context.getSystemService(NotificationManager::class.java).areNotificationsEnabled()
        onPauseOrDispose { }
    }
    LazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = 16.dp, vertical = 16.dp)) {
        item("background-turns") {
            SettingsRow(
                content = { Text(stringResource(R.string.background_turns)) },
                leadingContent = { Symbol("schedule") },
                supportingContent = { Text(stringResource(R.string.background_turns_description)) },
                trailingContent = { Switch(enabled, onCheckedChange = null, enabled = onChange != null) },
                modifier = Modifier.toggleable(
                    value = enabled,
                    enabled = onChange != null,
                    role = Role.Switch,
                    onValueChange = { onChange?.invoke(it) },
                ),
            )
        }
        if (bubbles != null) {
            item("immersive") { ImmersiveSettings(bubbles) }
            item("overlay") { OverlaySettings(bubbles) }
        }
        if (enabled) item("background-system-settings") { BackgroundTurnSystemSettings() }
        if (!notificationsEnabled) item("background-notifications") {
            BackgroundTurnSettingLink(
                R.string.background_turn_notifications,
                R.string.background_turn_notifications_description,
                "notifications",
            ) {
                context.openTurnSettings(context.notificationSettings())
            }
        }
    }
}

@Composable
private fun BackgroundTurnSystemSettings() {
    val context = LocalContext.current
    var batteryExempt by remember { mutableStateOf(false) }
    var promoted by remember { mutableStateOf(false) }
    LifecycleResumeEffect(context) {
        batteryExempt = context.getSystemService(PowerManager::class.java)
            .isIgnoringBatteryOptimizations(context.packageName)
        promoted = Build.VERSION.SDK_INT >= 36 &&
            context.getSystemService(NotificationManager::class.java).canPostPromotedNotifications()
        onPauseOrDispose { }
    }
    BackgroundTurnSettingLink(
        R.string.background_turn_battery,
        if (batteryExempt) R.string.background_turn_battery_exempt else R.string.background_turn_battery_description,
        "battery_saver",
    ) {
        context.openTurnSettings(
            Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)
                .putExtra(Intent.EXTRA_PACKAGE_NAME, context.packageName),
        )
    }
    BackgroundTurnSettingLink(R.string.background_turn_app_info, R.string.background_turn_app_info_description, "info") {
        context.openTurnSettings(context.appDetails())
    }
    if (Build.VERSION.SDK_INT >= 36) {
        BackgroundTurnSettingLink(
            R.string.background_turn_live_updates,
            if (promoted) R.string.background_turn_live_updates_on else R.string.background_turn_live_updates_description,
            "notifications",
        ) {
            context.openTurnSettings(
                context.notificationSettings(Settings.ACTION_APP_NOTIFICATION_PROMOTION_SETTINGS),
                context.notificationSettings(),
            )
        }
    }
}

@Composable
private fun BackgroundTurnSettingLink(title: Int, description: Int, icon: String, onClick: () -> Unit) {
    SettingsRow(
        content = { Text(stringResource(title)) },
        leadingContent = { Symbol(icon) },
        supportingContent = { Text(stringResource(description)) },
        trailingContent = { Symbol("chevron_right") },
        modifier = Modifier.clickable(role = Role.Button, onClick = onClick),
    )
}

private fun Context.notificationSettings(action: String = Settings.ACTION_APP_NOTIFICATION_SETTINGS) =
    Intent(action).putExtra(Settings.EXTRA_APP_PACKAGE, packageName)

private fun Context.appDetails() =
    Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", packageName, null))

private fun Context.openTurnSettings(vararg routes: Intent) {
    for (intent in routes.toList() + appDetails() + Intent(Settings.ACTION_SETTINGS)) {
        try {
            startActivity(intent)
            return
        } catch (_: ActivityNotFoundException) {
            // Some OEMs omit the dedicated system settings activity.
        } catch (_: SecurityException) {
            // Others expose it only to privileged callers.
        }
    }
}

@Composable
internal fun BackgroundTurnsPrompt(prompt: TurnProtection.Prompt, onChoice: (Boolean) -> Unit) {
    AlertDialog(
        onDismissRequest = { onChoice(false) },
        title = { Text(stringResource(R.string.background_turns_prompt_title)) },
        text = {
            Text(
                stringResource(
                    if (prompt == TurnProtection.Prompt.Interrupted) R.string.background_turns_interrupted
                    else R.string.background_turns_description
                )
            )
        },
        dismissButton = {
            TextButton(onClick = { onChoice(false) }) { Text(stringResource(R.string.background_turns_later)) }
        },
        confirmButton = {
            Button(onClick = { onChoice(true) }) { Text(stringResource(R.string.background_turns_enable)) }
        },
    )
}

@Composable
private fun ImmersiveSettings(controller: ChatBubbleController) {
    val context = LocalContext.current
    val manager = context.getSystemService(NotificationManager::class.java)
    val enabled by controller.immersive.collectAsState()
    var allowed by remember { mutableStateOf(manager.areNotificationsEnabled()) }
    var blocked by remember { mutableStateOf(false) }
    LifecycleResumeEffect(context, enabled) {
        allowed = manager.areNotificationsEnabled()
        blocked = manager.getNotificationChannel(BUBBLE_CHANNEL)?.importance == NotificationManager.IMPORTANCE_NONE
        onPauseOrDispose { }
    }
    val request = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        allowed = it
        controller.enable(it)
        if (!it) context.openTurnSettings(context.notificationSettings())
    }
    SettingsRow(
        content = { Text(stringResource(R.string.immersive_notifications)) },
        leadingContent = { Symbol("notifications_active") },
        supportingContent = { Text(stringResource(R.string.immersive_notifications_description)) },
        trailingContent = { Switch(enabled && allowed, onCheckedChange = null) },
        modifier = Modifier.toggleable(enabled && allowed, role = Role.Switch) { value ->
            when {
                !value || manager.areNotificationsEnabled() -> controller.enable(value)
                Build.VERSION.SDK_INT >= 33 -> request.launch(android.Manifest.permission.POST_NOTIFICATIONS)
                else -> context.openTurnSettings(context.notificationSettings())
            }
        },
    )
    if (enabled && allowed && blocked) {
        BackgroundTurnSettingLink(R.string.background_turn_notifications, R.string.immersive_notifications, "notifications") {
            context.openTurnSettings(
                context.notificationSettings(Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS)
                    .putExtra(Settings.EXTRA_CHANNEL_ID, BUBBLE_CHANNEL),
                context.notificationSettings(),
            )
        }
    }
}

@Composable
private fun OverlaySettings(controller: ChatBubbleController) {
    val context = LocalContext.current
    val enabled by controller.overlayEnabled.collectAsState()
    var granted by remember { mutableStateOf(Settings.canDrawOverlays(context)) }
    LifecycleResumeEffect(context) {
        granted = Settings.canDrawOverlays(context)
        onPauseOrDispose { }
    }
    OverlaySettingsRows(enabled, granted, controller::enableOverlay) {
        context.openTurnSettings(Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:" + context.packageName)))
    }
}

@Composable
internal fun OverlaySettingsRows(enabled: Boolean, granted: Boolean, toggle: (Boolean) -> Unit, request: () -> Unit) {
    SettingsRow(
        content = { Text(stringResource(R.string.chat_overlay)) },
        leadingContent = { Symbol("forum") },
        supportingContent = { Text(stringResource(R.string.chat_overlay_description)) },
        trailingContent = { Switch(enabled, onCheckedChange = null) },
        modifier = Modifier.toggleable(enabled, role = Role.Switch, onValueChange = toggle),
    )
    if (enabled && !granted) {
        BackgroundTurnSettingLink(R.string.bubble_overlay_permission, R.string.bubble_overlay_description, "open_in_full", request)
    }
}
