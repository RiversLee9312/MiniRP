package com.minirp.app.ui

import androidx.compose.animation.core.animate
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.exclude
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.union
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.SheetValue
import androidx.compose.material3.rememberBottomSheetState
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogWindowProvider
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun AppModalSheet(
    onDismiss: () -> Unit,
    dismissOnBack: Boolean = true,
    contentWindowInsets: @Composable () -> WindowInsets = { BottomSheetDefaults.modalWindowInsets },
    content: @Composable ColumnScope.(() -> Unit) -> Unit,
) {
    val state = rememberBottomSheetState(
        initialValue = SheetValue.Hidden,
        enabledValues = setOf(SheetValue.Hidden, SheetValue.Expanded),
    )
    val scope = rememberCoroutineScope()
    val onClosed by rememberUpdatedState(onDismiss)
    var closing by remember { mutableStateOf(false) }
    var dismissed by remember { mutableStateOf(false) }
    var backProgress by remember { mutableFloatStateOf(0f) }
    var returnMotion by remember { mutableStateOf<Job?>(null) }
    fun dismiss() {
        if (dismissed) return
        dismissed = true
        onClosed()
    }
    fun restore() {
        returnMotion?.cancel()
        returnMotion = scope.launch {
            animate(backProgress, 0f, animationSpec = tween(180)) { value, _ -> backProgress = value }
        }
    }
    fun close() {
        if (closing || dismissed) return
        closing = true
        returnMotion?.cancel()
        scope.launch {
            try {
                state.hide()
                dismiss()
            } finally {
                if (!dismissed) {
                    closing = false
                    restore()
                }
            }
        }
    }
    ModalBottomSheet(
        onDismissRequest = ::dismiss,
        sheetState = state,
        sheetGesturesEnabled = !closing,
        properties = ModalBottomSheetProperties(shouldDismissOnBackPress = false),
        contentWindowInsets = {
            // A centered, width-limited sheet may already be entirely clear of a side cutout.
            val windowWidth = LocalWindowInfo.current.containerSize.width
            val sheetWidth = with(LocalDensity.current) { BottomSheetDefaults.SheetMaxWidth.roundToPx() }
            val outside = ((windowWidth - sheetWidth) / 2).coerceAtLeast(0)
            contentWindowInsets().union(appSafeInsets).union(WindowInsets.ime.only(WindowInsetsSides.Bottom))
                .exclude(WindowInsets(left = outside, right = outside))
        },
        modifier = Modifier.graphicsLayer {
            val progress = backProgress
            transformOrigin = TransformOrigin(.5f, 1f)
            if (size.width > 0f) scaleX = 1f - progress * (48.dp.toPx() / size.width).coerceAtMost(1f)
            if (size.height > 0f) scaleY = 1f - progress * (24.dp.toPx() / size.height).coerceAtMost(1f)
        },
    ) {
        // Material3 owns a separate dialog window. Keep its IME and gesture handling,
        // but apply the same transparent bars and display-cutout mode as the activity.
        val view = LocalView.current
        DisposableEffect(view) {
            (view.parent as? DialogWindowProvider)?.window?.configureEdgeToEdgeBars()
            onDispose {}
        }
        // The host composition can belong to another window or a NavHost. Register Back
        // inside this window so only the topmost modal gets the gesture.
        WindowNavigation {
            SurfaceBackHandler(enabled = closing || dismissOnBack, onStart = { returnMotion?.cancel() },
                onProgress = { if (!closing) backProgress = it },
                onCancel = { if (!closing) restore() }, onComplete = ::close)
            CompositionLocalProvider(LocalPageNavigationActive provides (!closing && LocalPageNavigationActive.current)) {
                content(::close)
            }
        }
    }
}
