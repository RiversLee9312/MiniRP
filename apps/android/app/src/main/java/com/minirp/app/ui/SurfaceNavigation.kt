package com.minirp.app.ui

import androidx.compose.animation.core.animate
import androidx.compose.material3.DrawerState
import androidx.compose.material3.DrawerValue
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Outline
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.platform.LocalView
import androidx.navigationevent.NavigationEvent
import androidx.navigationevent.NavigationEventDispatcher
import androidx.navigationevent.NavigationEventHandler
import androidx.navigationevent.NavigationEventInfo
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import androidx.navigationevent.findViewTreeNavigationEventDispatcherOwner
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

// Retain ownership until the drawer finishes closing, even when its target is Closed.
internal val DrawerState.coversPage: Boolean
    get() = currentValue == DrawerValue.Open || targetValue == DrawerValue.Open

@Composable
internal fun WindowNavigation(content: @Composable () -> Unit) {
    val owner = checkNotNull(LocalView.current.findViewTreeNavigationEventDispatcherOwner())
    CompositionLocalProvider(LocalNavigationEventDispatcherOwner provides owner, content = content)
}

@Composable
internal fun SurfaceBackHandler(
    enabled: Boolean,
    onStart: () -> Unit = {},
    onProgress: (Float) -> Unit = {},
    onCancel: () -> Unit = {},
    onComplete: () -> Unit,
) {
    val dispatcher = checkNotNull(LocalNavigationEventDispatcherOwner.current).navigationEventDispatcher
    val start by rememberUpdatedState(onStart)
    val progress by rememberUpdatedState(onProgress)
    val cancel by rememberUpdatedState(onCancel)
    val complete by rememberUpdatedState(onComplete)
    val handler = remember(dispatcher) {
        object : NavigationEventHandler<NavigationEventInfo.None>(NavigationEventInfo.None, isBackEnabled = false) {
            override fun onBackStarted(event: NavigationEvent) {
                start()
                progress(event.progress.coerceIn(0f, 1f))
            }

            override fun onBackProgressed(event: NavigationEvent) = progress(event.progress.coerceIn(0f, 1f))
            override fun onBackCancelled() = cancel()
            override fun onBackCompleted() = complete()
        }
    }
    DisposableEffect(dispatcher, handler) {
        dispatcher.addHandler(handler)
        onDispose { handler.remove() }
    }
    SideEffect { handler.isBackEnabled = enabled }
}

// A focusable Popup handles Back once Android gives it focus. In the frame before
// that happens, the anchor window must close the menu instead of its own surface.
internal class PopupBackState(private val onBack: () -> Unit) {
    private var visible by mutableStateOf(false)
    var expanded: Boolean
        get() = visible
        set(value) {
            visible = value
            handler.isBackEnabled = value
        }

    internal val handler = object : NavigationEventHandler<NavigationEventInfo.None>(NavigationEventInfo.None, isBackEnabled = false) {
        override fun onBackCompleted() {
            expanded = false
            onBack()
        }
    }
}

@Composable
internal fun rememberPopupBackState(onBack: () -> Unit = {}): PopupBackState {
    val dispatcher = checkNotNull(LocalNavigationEventDispatcherOwner.current).navigationEventDispatcher
    val dismiss by rememberUpdatedState(onBack)
    val state = remember(dispatcher) { PopupBackState { dismiss() } }
    DisposableEffect(dispatcher, state) {
        dispatcher.addHandler(state.handler, NavigationEventDispatcher.PRIORITY_OVERLAY)
        onDispose { state.handler.remove() }
    }
    return state
}

@Composable
internal fun rememberSurfaceDismissal(initialProgress: Float = 0f): SurfaceDismissal {
    val scope = rememberCoroutineScope()
    return remember(scope) { SurfaceDismissal(scope, initialProgress) }
}

internal class SurfaceDismissal(private val scope: CoroutineScope, initialProgress: Float) {
    var progress by mutableFloatStateOf(initialProgress)
        private set
    var closing by mutableStateOf(false)
        private set
    private var dismissed = false
    private var gestureStart: Float? = null
    private var animation: Job? = null

    fun show(immediately: Boolean = false) {
        if (closing || gestureStart != null && !immediately) return
        dismissed = false
        if (immediately) {
            gestureStart = null
            animation?.cancel()
            progress = 1f
        } else animateTo(1f)
    }

    fun close(onClosed: () -> Unit) {
        if (closing || dismissed) return
        closing = true
        gestureStart = null
        animateTo(0f) {
            dismissed = true
            closing = false
            onClosed()
        }
    }

    @Composable
    fun HandleBack(enabled: Boolean, onClosed: () -> Unit) {
        SurfaceBackHandler(enabled = enabled, onStart = {
            if (!closing && !dismissed) {
                animation?.cancel()
                gestureStart = progress
            }
        }, onProgress = { fraction ->
            gestureStart?.let { progress = it * (1f - fraction) }
        }, onCancel = {
            if (gestureStart != null) {
                gestureStart = null
                show()
            }
        }, onComplete = { close(onClosed) })
    }

    private fun animateTo(target: Float, finished: () -> Unit = {}) {
        animation?.cancel()
        animation = scope.launch {
            val start = progress
            if (start != target) {
                val spec = if (target == 1f) surfaceTransform(true, 1f - start) else surfaceReturn(1f - start)
                animate(start, target, animationSpec = spec) { value, _ -> progress = value }
            }
            finished()
        }
    }
}

internal data class SurfaceOutline(val width: Float, val height: Float, val radius: Float) : Shape {
    override fun createOutline(size: Size, layoutDirection: LayoutDirection, density: Density): Outline {
        val bounds = Rect(0f, 0f, size.width * width, size.height * height)
        return if (radius == 0f) Outline.Rectangle(bounds) else Outline.Rounded(RoundRect(bounds, CornerRadius(radius)))
    }
}
