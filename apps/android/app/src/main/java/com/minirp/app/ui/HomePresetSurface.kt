package com.minirp.app.ui

import android.os.Build
import android.os.Trace
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.text.BasicText
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.FrameRateCategory
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.lerp as lerpColor
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.preferredFrameRate
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.util.lerp

internal val LocalHomePresetLaunch = staticCompositionLocalOf<(AppRoute.HomePreset) -> Boolean> { { false } }
internal val LocalHomePresetAnchor = staticCompositionLocalOf<(AppRoute.HomePreset) -> Unit> { {} }
internal val LocalHomePresetTitleAlpha = staticCompositionLocalOf<() -> Float> { { 1f } }
internal val LocalHomePresetTitleStyle = staticCompositionLocalOf<(TextStyle) -> Unit> { {} }

/**
 * The routes above the home screen can leave and return to this surface. The home
 * and editor are siblings so a return gesture never has to build a destination.
 */
internal class HomePresetMotion {
    var anchor by mutableStateOf<AppRoute.HomePreset?>(null)
        private set
    var titleStyle by mutableStateOf<TextStyle?>(null)
        private set
    var presented by mutableStateOf(false)
        private set
    var progress by mutableFloatStateOf(0f)
        private set
    var dragging by mutableStateOf(false)
        private set
    var settleRequest by mutableIntStateOf(0)
        private set
    private var gestureStart = 0f
    private val editorVisibility = Animatable(0f)
    private var traceSequence = 0
    private var editorRequested = false
    var mounted by mutableStateOf(false)
        private set
    var failedOpen by mutableStateOf(false)
        private set
    var closing by mutableStateOf(false)
        private set
    var composerMounted by mutableStateOf(false)
        private set
    var transcriptReady by mutableStateOf(false)
        private set

    fun show(anchor: AppRoute.HomePreset) {
        this.anchor = anchor
        presented = true
    }

    fun updateAnchor(anchor: AppRoute.HomePreset) {
        if (!presented || progress == 1f && !closing) this.anchor = anchor
    }

    fun updateTitleStyle(style: TextStyle) { titleStyle = style }

    fun showOpenedEditor(anchor: AppRoute.HomePreset) {
        editorRequested = true
        show(anchor)
    }

    fun hide() {
        presented = false
        progress = 0f
        dragging = false
        failedOpen = false
        closing = false
        transcriptReady = false
        editorRequested = false
    }

    fun requestClose(): Boolean {
        closing = true
        dragging = false
        return true
    }

    fun abandon() {
        failedOpen = true
        requestClose()
    }

    fun reopen() { closing = false }

    fun startBack() {
        if (closing) return
        gestureStart = progress
        dragging = true
    }

    fun trackBack(fraction: Float) {
        if (dragging) progress = gestureStart * (1f - fraction)
    }

    fun cancelBack() {
        if (!dragging) return
        dragging = false
        settleRequest++
    }

    fun editorAlpha() = editorVisibility.value * surfaceFade(progress, .5f, .95f)

    fun homeAlpha() = 1f - surfaceFade(progress, .66f, .84f)

    fun containerAlpha(): Float {
        return progress * progress * (3f - 2f * progress)
    }

    private fun titleBlend() = surfaceFade(progress, 0f, .25f)

    fun homeTitleAlpha() = 1f - titleBlend()

    fun transitionTitleAlpha() = titleBlend() * (1f - editorAlpha())

    fun titleInkBlend() = surfaceFade(progress, .4f, .85f)

    fun requestEditor(openEditor: () -> Unit) {
        if (editorRequested) return
        editorRequested = true
        openEditor()
    }

    suspend fun finish(open: Boolean) {
        val remaining = if (open) 1f - progress else progress
        val traceLabel = if (open) "MiniRP preset expand" else "MiniRP preset collapse"
        val cookie = ++traceSequence
        val tracing = Build.VERSION.SDK_INT >= 29 && Trace.isEnabled()
        if (tracing && Build.VERSION.SDK_INT >= 29) Trace.beginAsyncSection(traceLabel, cookie)
        try {
            if (remaining > 0f) animate(progress, if (open) 1f else 0f,
                animationSpec = if (open) surfaceTransform(true, remaining) else surfaceReturn(1f - remaining),
            ) { value, _ ->
                if (presented && !dragging) progress = value
            }
        } finally {
            if (tracing && Build.VERSION.SDK_INT >= 29) Trace.endAsyncSection(traceLabel, cookie)
        }
        if (dragging || !presented) return
        if (!mounted && open) {
            // Submit the last expansion frame before laying out the editor for the first time.
            withFrameNanos {}
            mounted = true
        }
        if (open && !composerMounted) {
            withFrameNanos {}
            composerMounted = true
        }
        if (open) {
            transcriptReady = true
            if (editorVisibility.value < 1f) editorVisibility.animateTo(1f, tween(100))
        }
    }
}

@Composable
internal fun HomePresetSurface(
    motion: HomePresetMotion,
    title: String,
    active: Boolean,
    locked: Boolean,
    openEditor: () -> Unit,
    onClose: () -> Boolean,
    onDismissed: () -> Unit,
    editor: @Composable () -> Unit,
) {
    LaunchedEffect(motion, motion.presented, motion.closing, motion.dragging, motion.settleRequest) {
        if (!motion.presented || motion.dragging) return@LaunchedEffect
        val closing = motion.closing
        if (!closing) motion.requestEditor(openEditor)
        motion.finish(!closing)
        if (closing && (motion.failedOpen || onClose())) onDismissed()
        else if (closing) motion.reopen()
    }
    SurfaceBackHandler(enabled = active && motion.presented,
        onStart = { if (!locked) motion.startBack() },
        onProgress = motion::trackBack, onCancel = motion::cancelBack,
    ) {
        if (active && !locked && !motion.closing) motion.requestClose()
        else motion.cancelBack()
    }
    val moving by remember(motion) { derivedStateOf { motion.progress.let { it > 0f && it < 1f } } }
    val anchor = motion.anchor ?: AppRoute.HomePreset(.5f, .5f, 1f, 1f)
    val colors = MaterialTheme.colorScheme
    val titleStyle = motion.titleStyle ?: MaterialTheme.typography.headlineMedium.copy(
        color = colors.onSurface, textAlign = TextAlign.Center, textDecoration = TextDecoration.Underline,
    )
    // The editor stays in a retained layer; only the shell and layer properties change during a gesture.
    val interaction = if (motion.presented) Modifier.pointerInput(Unit) {
        awaitPointerEventScope { while (true) awaitPointerEvent() }
    } else Modifier.clearAndSetSemantics {}
    Box(Modifier.fillMaxSize()
        .then(if (moving) Modifier.preferredFrameRate(FrameRateCategory.High) else Modifier)
        .graphicsLayer {
            alpha = if (motion.presented) 1f else 0f
            translationX = if (motion.presented) 0f else 2f * size.width
        }
        .then(interaction)) {
        Box(Modifier.fillMaxSize().graphicsLayer().drawBehind {
            val t = motion.progress
            if (t >= 1f && motion.editorAlpha() >= 1f) return@drawBehind
            val alpha = motion.containerAlpha()
            drawRect(colors.scrim, alpha = .20f * alpha)
            drawRoundRect(
                color = lerpColor(colors.surfaceContainerHigh, colors.surface, t),
                alpha = alpha,
                topLeft = Offset(size.width * (anchor.x - anchor.width / 2) * (1 - t),
                    size.height * (anchor.y - anchor.height / 2) * (1 - t)),
                size = Size(size.width * lerp(anchor.width, 1f, t), size.height * lerp(anchor.height, 1f, t)),
                cornerRadius = CornerRadius(24.dp.toPx() * (1 - t)),
            )
        })
        Box(Modifier.fillMaxSize().graphicsLayer {
            val t = motion.progress
            translationX = size.width * (anchor.x - anchor.width / 2) * (1 - t)
            translationY = size.height * (anchor.y - anchor.height / 2) * (1 - t)
            clip = t < 1f
            shape = if (clip) SurfaceOutline(lerp(anchor.width, 1f, t), lerp(anchor.height, 1f, t), 0f) else RectangleShape
        }) {
            if (motion.mounted) {
                Box(Modifier.fillMaxSize().onSizeChanged { presetTrace("Preset editor frame laid out") {} }.graphicsLayer {
                    val t = motion.progress
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                    transformOrigin = TransformOrigin(0f, 0f)
                    scaleX = lerp(anchor.width, 1f, t)
                    scaleY = scaleX
                    alpha = motion.editorAlpha()
                }) { editor() }
            } else {
                Box(Modifier.fillMaxSize().testTag("agent-page"))
            }
            Box(Modifier.fillMaxSize().clearAndSetSemantics {}.graphicsLayer {
                val t = motion.progress
                translationX = (anchor.width - 1f) * (1 - t) * size.width / 2f
                translationY = (anchor.height - 1f) * (1 - t) * size.height / 2f
                alpha = motion.transitionTitleAlpha()
            }, contentAlignment = Alignment.Center) {
                BasicText(title, Modifier.fillMaxWidth(anchor.width.coerceIn(0f, 1f)), style = titleStyle,
                    maxLines = 1, overflow = TextOverflow.Ellipsis,
                    color = { lerpColor(titleStyle.color, colors.onSurface, motion.titleInkBlend()) })
            }
        }
    }
}
