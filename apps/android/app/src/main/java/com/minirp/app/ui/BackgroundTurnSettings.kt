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
import androidx.compose.foundation.lazy.itemsIndexed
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
    val notificationRows = if (bubbles != null) immersiveSettings(bubbles) else emptyList()
    val overlayRows = if (bubbles != null) overlaySettings(bubbles) else emptyList()
    val systemRows = if (enabled) backgroundTurnSystemSettings() else emptyList()
    val rows = buildList {
        add(backgroundSettingToggle("background-turns", R.string.background_turns, R.string.background_turns_description,
            "schedule", enabled, onChange))
        addAll(notificationRows)
        addAll(overlayRows)
        addAll(systemRows)
        if (!notificationsEnabled) add(backgroundSettingLink("app-notifications", R.string.background_turn_notifications,
            R.string.background_turn_notifications_description, "notifications") {
            context.openTurnSettings(context.notificationSettings())
        })
    }
    FadingLazyColumn(Modifier.fillMaxSize(), contentPadding = PaddingValues(horizontal = 16.dp, vertical = 16.dp)) {
        itemsIndexed(rows, key = { _, row -> row.key }) { index, row ->
            BackgroundSettingRow(row, index, rows.size)
        }
    }
}

@Composable
private fun backgroundTurnSystemSettings(): List<BackgroundSetting> {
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
    return buildList {
        add(backgroundSettingLink("battery", R.string.background_turn_battery,
            if (batteryExempt) R.string.background_turn_battery_exempt else R.string.background_turn_battery_description,
            "battery_saver") {
            context.openTurnSettings(
                Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS)
                    .putExtra(Intent.EXTRA_PACKAGE_NAME, context.packageName),
            )
        })
        add(backgroundSettingLink("app-info", R.string.background_turn_app_info, R.string.background_turn_app_info_description,
            "info") { context.openTurnSettings(context.appDetails()) })
        if (Build.VERSION.SDK_INT >= 36) add(backgroundSettingLink("live-updates", R.string.background_turn_live_updates,
            if (promoted) R.string.background_turn_live_updates_on else R.string.background_turn_live_updates_description,
            "notifications") {
            context.openTurnSettings(
                context.notificationSettings(Settings.ACTION_APP_NOTIFICATION_PROMOTION_SETTINGS), context.notificationSettings(),
            )
        })
    }
}

private data class BackgroundSetting(
    val key: String,
    val title: Int,
    val description: Int,
    val icon: String,
    val modifier: Modifier,
    val action: @Composable () -> Unit,
)

@Composable
private fun BackgroundSettingRow(setting: BackgroundSetting, index: Int, count: Int) {
    SettingsRow(
        content = { Text(stringResource(setting.title)) },
        leadingContent = { Symbol(setting.icon) },
        supportingContent = { Text(stringResource(setting.description)) },
        trailingContent = setting.action,
        modifier = setting.modifier,
        index = index,
        count = count,
    )
}

private fun backgroundSettingLink(key: String, title: Int, description: Int, icon: String, onClick: () -> Unit) =
    BackgroundSetting(key, title, description, icon, Modifier.clickable(role = Role.Button, onClick = onClick)) {
        Symbol("chevron_right")
    }

private fun backgroundSettingToggle(
    key: String, title: Int, description: Int, icon: String, checked: Boolean, onChange: ((Boolean) -> Unit)?,
) = BackgroundSetting(key, title, description, icon,
    Modifier.toggleable(checked, enabled = onChange != null, role = Role.Switch, onValueChange = { onChange?.invoke(it) }),
) { Switch(checked, onCheckedChange = null, enabled = onChange != null) }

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
private fun immersiveSettings(controller: ChatBubbleController): List<BackgroundSetting> {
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
    return buildList {
        add(backgroundSettingToggle("immersive", R.string.immersive_notifications, R.string.immersive_notifications_description,
            "notifications_active", enabled && allowed) { value ->
            when {
                !value || manager.areNotificationsEnabled() -> controller.enable(value)
                Build.VERSION.SDK_INT >= 33 -> request.launch(android.Manifest.permission.POST_NOTIFICATIONS)
                else -> context.openTurnSettings(context.notificationSettings())
            }
        })
        if (enabled && allowed && blocked) add(backgroundSettingLink("channel-notifications", R.string.background_turn_notifications,
            R.string.immersive_notifications, "notifications") {
            context.openTurnSettings(
                context.notificationSettings(Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS)
                    .putExtra(Settings.EXTRA_CHANNEL_ID, BUBBLE_CHANNEL),
                context.notificationSettings(),
            )
        })
    }
}

@Composable
private fun overlaySettings(controller: ChatBubbleController): List<BackgroundSetting> {
    val context = LocalContext.current
    val enabled by controller.overlayEnabled.collectAsState()
    var granted by remember { mutableStateOf(Settings.canDrawOverlays(context)) }
    LifecycleResumeEffect(context) {
        granted = Settings.canDrawOverlays(context)
        onPauseOrDispose { }
    }
    return overlayRows(enabled, granted, controller::enableOverlay) {
        context.openTurnSettings(Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, Uri.parse("package:" + context.packageName)))
    }
}

@Composable
internal fun OverlaySettingsRows(enabled: Boolean, granted: Boolean, toggle: (Boolean) -> Unit, request: () -> Unit) {
    val rows = overlayRows(enabled, granted, toggle, request)
    rows.forEachIndexed { index, row -> BackgroundSettingRow(row, index, rows.size) }
}

private fun overlayRows(enabled: Boolean, granted: Boolean, toggle: (Boolean) -> Unit, request: () -> Unit) = buildList {
    add(backgroundSettingToggle("overlay", R.string.chat_overlay, R.string.chat_overlay_description, "forum", enabled, toggle))
    if (enabled && !granted) add(backgroundSettingLink("overlay-permission", R.string.bubble_overlay_permission,
        R.string.bubble_overlay_description, "open_in_full", request))
}
