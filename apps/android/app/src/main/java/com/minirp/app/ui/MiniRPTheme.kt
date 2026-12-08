package com.minirp.app.ui

import android.content.Context
import android.os.Build
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.FiniteAnimationSpec
import androidx.compose.animation.core.tween
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.MotionScheme
import androidx.compose.material3.DrawerState
import androidx.compose.material3.ModalNavigationDrawer
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.dynamicDarkColorScheme
import androidx.compose.material3.dynamicLightColorScheme
import androidx.compose.material3.expressiveLightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalContext
import com.materialkolor.rememberDynamicColorScheme

private val LocalMiniRPDarkTheme = staticCompositionLocalOf<Boolean?> { null }

private object MiniRPMotionScheme : MotionScheme by MotionScheme.expressive() {
    override fun <T> defaultSpatialSpec(): FiniteAnimationSpec<T> =
        tween(durationMillis = 390, easing = FastOutSlowInEasing)
}

private object DrawerMotionScheme : MotionScheme by MiniRPMotionScheme {
    override fun <T> defaultSpatialSpec(): FiniteAnimationSpec<T> =
        tween(durationMillis = 310, easing = SurfaceEnterEasing)

    override fun <T> fastEffectsSpec(): FiniteAnimationSpec<T> =
        tween(durationMillis = 230, easing = SurfaceExitEasing)
}

@Composable
internal fun MiniRPDrawer(
    drawerState: DrawerState,
    gesturesEnabled: Boolean,
    drawerContent: @Composable () -> Unit,
    modifier: Modifier = Modifier,
    content: @Composable () -> Unit,
) {
    val scheme = MaterialTheme.motionScheme
    MaterialExpressiveTheme(motionScheme = DrawerMotionScheme) {
        ModalNavigationDrawer(drawerContent, modifier, drawerState, gesturesEnabled) {
            MaterialExpressiveTheme(motionScheme = scheme, content = content)
        }
    }
}

@Composable
internal fun miniRPDarkTheme(): Boolean =
    LocalMiniRPDarkTheme.current
        ?: (MaterialTheme.colorScheme.surface.luminance() < MaterialTheme.colorScheme.onSurface.luminance())

@Composable
internal fun MiniRPTheme(
    darkTheme: Boolean = isSystemInDarkTheme(),
    seedColor: Color? = null,
    content: @Composable () -> Unit,
) {
    val context = LocalContext.current
    val configuration = androidx.compose.ui.platform.LocalConfiguration.current
    val colors = if (seedColor == null) androidx.compose.runtime.remember(context, configuration, darkTheme) {
        minirpColors(context, darkTheme)
    }
        else rememberDynamicColorScheme(seedColor = seedColor, isDark = darkTheme)
    CompositionLocalProvider(
        LocalMiniRPDarkTheme provides darkTheme,
        androidx.compose.foundation.LocalOverscrollFactory provides null,
    ) {
        MaterialExpressiveTheme(colorScheme = colors, motionScheme = MiniRPMotionScheme, content = content)
    }
}

internal fun minirpColors(context: Context, dark: Boolean) =
    when {
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.S ->
            if (dark) dynamicDarkColorScheme(context) else dynamicLightColorScheme(context)
        dark -> darkColorScheme()
        else -> expressiveLightColorScheme()
    }
