package com.minirp.app.ui

import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.SheetValue
import androidx.compose.material3.rememberBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.unit.dp
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import androidx.navigationevent.findViewTreeNavigationEventDispatcherOwner
import kotlinx.coroutines.CancellationException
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
    val dismiss = rememberUpdatedState(onDismiss)
    val backProgress = remember { Animatable(0f) }
    suspend fun close() {
        state.hide()
        dismiss.value()
    }
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = state,
        properties = ModalBottomSheetProperties(shouldDismissOnBackPress = false),
        contentWindowInsets = contentWindowInsets,
        modifier = Modifier.graphicsLayer {
            val progress = backProgress.value
            transformOrigin = TransformOrigin(.5f, 1f)
            if (size.width > 0f) scaleX = 1f - progress * (48.dp.toPx() / size.width).coerceAtMost(1f)
            if (size.height > 0f) scaleY = 1f - progress * (24.dp.toPx() / size.height).coerceAtMost(1f)
        },
    ) {
        // The host composition can belong to another window or a NavHost. Register Back
        // inside this window so only the topmost modal gets the gesture.
        val owner = checkNotNull(LocalView.current.findViewTreeNavigationEventDispatcherOwner())
        CompositionLocalProvider(LocalNavigationEventDispatcherOwner provides owner) {
            PredictiveBackHandler(enabled = dismissOnBack && state.isVisible) { events ->
                try {
                    events.collect { backProgress.snapTo(it.progress) }
                    close()
                } catch (cancelled: CancellationException) {
                    scope.launch { backProgress.animateTo(0f, tween(180)) }
                    throw cancelled
                }
            }
            content { scope.launch { close() } }
        }
    }
}
