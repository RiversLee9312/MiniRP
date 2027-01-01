package com.minirp.app.ui

import android.os.Build
import android.view.Window
import android.view.WindowManager.LayoutParams
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.mandatorySystemGestures
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.union
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.compositionLocalOf
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogWindowProvider
import androidx.core.view.WindowCompat

// A dialog owns another Android window. A composition-local override lets layout
// tests apply the same synthetic cutout and keyboard to both windows.
internal val LocalAppSafeInsetsOverride = compositionLocalOf<WindowInsets?> { null }

// Compose consumes the per-side maximum once, including the animated IME.
internal val appSafeInsets: WindowInsets
    @Composable get() = LocalAppSafeInsetsOverride.current
        ?: safeInsets(WindowInsets.safeDrawing, WindowInsets.mandatorySystemGestures)

internal fun safeInsets(drawing: WindowInsets, gestures: WindowInsets) = drawing.union(gestures)

@Composable
internal fun hideConversationToolbarForKeyboard(): Boolean {
    val window = LocalWindowInfo.current.containerSize
    val density = LocalDensity.current
    val keyboard = WindowInsets.ime
    val safe = appSafeInsets
    if (window.width <= window.height || keyboard.getBottom(density) == 0) return false
    val availableHeight = window.height - safe.getTop(density) - safe.getBottom(density)
    // A short docked keyboard viewport needs room for the 64 dp app bar and composer controls.
    return availableHeight < with(density) { (64.dp + 96.dp).roundToPx() }
}

@Suppress("DEPRECATION")
internal fun Window.configureEdgeToEdgeBars() {
    if (Build.VERSION.SDK_INT >= 28) {
        attributes = attributes.apply {
            layoutInDisplayCutoutMode = if (Build.VERSION.SDK_INT >= 30)
                LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
            else LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES
        }
    }
    if (Build.VERSION.SDK_INT >= 29) {
        isNavigationBarContrastEnforced = false
    }
    if (Build.VERSION.SDK_INT < 35) {
        statusBarColor = android.graphics.Color.TRANSPARENT
        navigationBarColor = android.graphics.Color.TRANSPARENT
    }
}

@Suppress("DEPRECATION")
@Composable
internal fun EdgeToEdgeDialogWindow(dark: Boolean = miniRPDarkTheme()) {
    val view = LocalView.current
    DisposableEffect(view, dark) {
        (view.parent as? DialogWindowProvider)?.window?.let { window ->
            WindowCompat.setDecorFitsSystemWindows(window, false)
            window.setWindowAnimations(0)
            window.setDimAmount(0f)
            window.setSoftInputMode(LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
            window.configureEdgeToEdgeBars()
            if (Build.VERSION.SDK_INT >= 29) {
                window.decorView.isForceDarkAllowed = false
            }
            WindowCompat.getInsetsController(window, view).apply {
                isAppearanceLightStatusBars = !dark
                isAppearanceLightNavigationBars = !dark
            }
        }
        onDispose {}
    }
}
