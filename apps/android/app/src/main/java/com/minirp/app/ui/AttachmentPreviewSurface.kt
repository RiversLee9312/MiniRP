package com.minirp.app.ui

import android.os.Build
import androidx.activity.compose.LocalActivity
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.isSpecified
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionOnScreen
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.dp
import androidx.compose.ui.util.lerp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.DialogWindowProvider
import androidx.core.view.WindowCompat

@Composable
internal fun AttachmentPreviewSurface(
    origin: AttachmentOrigin?,
    close: () -> Unit,
    content: @Composable ColumnScope.(dismiss: () -> Unit) -> Unit,
) {
    val density = LocalDensity.current
    val dark = miniRPDarkTheme()
    val parent = (LocalView.current.parent as? DialogWindowProvider)?.window ?: LocalActivity.current?.window
    val windowSize = LocalWindowInfo.current.containerSize
    val glass by produceState<ImageBitmap?>(null, parent, windowSize, dark) {
        value = parent?.let { windowBackdropGlass(it, dark, with(density) { 30.dp.toPx() }) }
    }
    val motion = rememberSurfaceDismissal()
    val onClose by rememberUpdatedState(close)
    fun dismiss() = motion.close { onClose() }

    // Freeze the chip once per transition. Its position can change when the IME moves.
    val settled by remember { derivedStateOf { motion.progress == 1f } }
    val source = remember(origin, settled) { origin?.visibleBounds() }
    Dialog(onDismissRequest = ::dismiss,
        properties = DialogProperties(usePlatformDefaultWidth = false, dismissOnBackPress = false, decorFitsSystemWindows = false)) {
        PreviewWindow(dark)
        WindowNavigation { motion.HandleBack(enabled = true) { onClose() } }
        CompositionLocalProvider(LocalDensity provides density, LocalContentColor provides MaterialTheme.colorScheme.onSurface) {
            PreviewContainer(source, motion, glass) { content(::dismiss) }
        }
    }
}

@Suppress("DEPRECATION") // Before Android 15 a dialog can still add opaque system bar colors.
@Composable
private fun PreviewWindow(dark: Boolean) {
    val view = LocalView.current
    DisposableEffect(view, dark) {
        (view.parent as? DialogWindowProvider)?.window?.let { window ->
            window.setWindowAnimations(0)
            window.setDimAmount(0f)
            // Match Theme.MiniRP. Android force-dark can invert text but leave the sampled glass unchanged.
            if (Build.VERSION.SDK_INT >= 29) window.decorView.isForceDarkAllowed = false
            if (Build.VERSION.SDK_INT < 35) {
                window.statusBarColor = android.graphics.Color.TRANSPARENT
                window.navigationBarColor = android.graphics.Color.TRANSPARENT
            }
            WindowCompat.getInsetsController(window, view).apply {
                isAppearanceLightStatusBars = !dark
                isAppearanceLightNavigationBars = !dark
            }
        }
        onDispose {}
    }
}

@Composable
private fun PreviewContainer(
    source: Rect?,
    motion: SurfaceDismissal,
    glass: ImageBitmap?,
    content: @Composable ColumnScope.() -> Unit,
) {
    var target by remember { mutableStateOf<Offset?>(null) }
    val ready = target != null
    LaunchedEffect(ready) { if (ready) motion.show() }
    val start = target?.let { offset -> source?.translate(-offset) }
    val glassAlpha by animateFloatAsState(if (glass == null) 0f else 1f,
        animationSpec = MaterialTheme.motionScheme.fastEffectsSpec(), label = "Preview glass")
    Box(Modifier.fillMaxSize().onGloballyPositioned {
        target = it.positionOnScreen().takeIf { position -> position.isSpecified } ?: Offset.Zero
    }) {
        Box(Modifier.fillMaxSize().graphicsLayer {
            val t = motion.progress
            translationX = (start?.left ?: size.width * .04f) * (1f - t)
            translationY = (start?.top ?: size.height * .04f) * (1f - t)
            clip = t < 1f
            if (clip) shape = SurfaceOutline(
                lerp(start?.width?.div(size.width.coerceAtLeast(1f)) ?: .92f, 1f, t),
                lerp(start?.height?.div(size.height.coerceAtLeast(1f)) ?: .92f, 1f, t),
                lerp(16.dp.toPx(), 0f, t),
            )
            alpha = surfaceFade(t, 0f, if (start == null) 1f else .42f)
        }.testTag("attachment-preview")) {
            Box(Modifier.matchParentSize().background(MaterialTheme.colorScheme.surface.copy(alpha = .93f)))
            if (glass != null) {
                // Keep the conversation stationary behind the expanding pane.
                Image(glass, null, Modifier.matchParentSize().graphicsLayer {
                    val remaining = 1f - motion.progress
                    translationX = -(start?.left ?: size.width * .04f) * remaining
                    translationY = -(start?.top ?: size.height * .04f) * remaining
                    alpha = glassAlpha
                }.testTag("attachment-glass"), contentScale = ContentScale.FillBounds)
            }
            Column(Modifier.fillMaxSize().graphicsLayer {
                val t = motion.progress
                transformOrigin = TransformOrigin(0f, 0f)
                scaleX = lerp(start?.width?.div(size.width.coerceAtLeast(1f)) ?: .92f, 1f, t)
                scaleY = scaleX
                alpha = surfaceFade(t, .15f, .90f)
            }.safeDrawingPadding(), content = content)
        }
    }
}
