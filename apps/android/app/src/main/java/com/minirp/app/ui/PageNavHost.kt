package com.minirp.app.ui

import androidx.compose.animation.AnimatedContentScope
import androidx.compose.animation.EnterExitState
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.Easing
import androidx.compose.animation.core.EaseInCubic
import androidx.compose.animation.core.EaseOutCubic
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.unit.dp
import androidx.compose.material3.MaterialTheme
import androidx.navigation.NavController
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.toRoute
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.foundation.background
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Outline
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.unit.Density
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.FrameRateCategory
import androidx.compose.ui.preferredFrameRate
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.util.lerp
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavGraphBuilder
import androidx.navigation.NavHostController
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigationevent.NavigationEventTransitionState
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import kotlin.math.roundToInt
import kotlinx.coroutines.flow.collectLatest

private const val PageTransitionMillis = 360
private const val HomePresetEnterMillis = 410
private const val HomePresetExitMillis = 320
private val HomePresetEasing = CubicBezierEasing(0.42f, 0f, 0.58f, 1f)
private val BackTransitionMillis = (PageTransitionMillis / 1.7f).roundToInt()
private val LocalBackMotion = staticCompositionLocalOf<BackMotion> { error("PageNavHost is missing") }

private fun Easing.timeAtPosition(position: Float): Float {
    if (position <= 0f || position >= 1f) return position
    var low = 0f
    var high = 1f
    repeat(18) {
        val middle = (low + high) / 2f
        if (transform(middle) < position) low = middle else high = middle
    }
    return (low + high) / 2f
}

private class BackMotion {
    data class Pages(val outgoing: String, val incoming: String)

    var pages by mutableStateOf<Pages?>(null)
        private set
    var outgoing by mutableFloatStateOf(0f)
        private set
    var incoming by mutableFloatStateOf(0f)
        private set
    private var departing: String? = null
    private var disposed: String? = null
    private var settled = false

    var containerTransform by mutableStateOf(false)
        private set

    fun preview(from: String, to: String, progress: Float, container: Boolean) {
        val pair = Pages(from, to)
        if (pages == pair) return
        containerTransform = container
        pages = pair
        departing = null
        disposed = null
        settled = false
        track(progress)
    }

    fun track(progress: Float) {
        outgoing = progress.coerceIn(0f, 1f)
        incoming = outgoing
    }

    suspend fun settle(current: String?) {
        val pair = pages ?: return
        val commit = current == pair.incoming
        departing = if (commit) pair.outgoing else pair.incoming
        val start = outgoing
        if (commit && containerTransform) {
            val release = HomePresetEasing.timeAtPosition(start)
            animate(release, 1f, animationSpec = tween(((1f - release) * HomePresetExitMillis).roundToInt(), easing = LinearEasing)) { time, _ ->
                track(HomePresetEasing.transform(time))
            }
        } else if (commit) {
            // Drag progress is position. Resume each easing at the time it reached that position.
            val exitTime = EaseInCubic.timeAtPosition(start)
            val enterTime = EaseOutCubic.timeAtPosition(start)
            val duration = ((1f - exitTime) * BackTransitionMillis).roundToInt()
            animate(0f, 1f, animationSpec = tween(duration, easing = LinearEasing)) { progress, _ ->
                outgoing = EaseInCubic.transform(lerp(exitTime, 1f, progress))
                incoming = EaseOutCubic.transform(lerp(enterTime, 1f, progress))
            }
        } else {
            val duration = if (containerTransform) HomePresetExitMillis else BackTransitionMillis
            val easing = if (containerTransform) HomePresetEasing else EaseOutCubic
            animate(start, 0f, animationSpec = tween((start * duration).roundToInt(), easing = easing)) { progress, _ ->
                outgoing = progress
                incoming = progress
            }
        }
        settled = true
        clearIfFinished()
    }

    fun pageDisposed(id: String) {
        if (pages?.let { id == it.outgoing || id == it.incoming } != true) return
        disposed = id
        clearIfFinished()
    }

    private fun clearIfFinished() {
        if (settled && departing == disposed) pages = null
    }
}

internal val LocalHomePresetLaunch = staticCompositionLocalOf<(AppRoute.HomePreset) -> Unit> { {} }

internal fun NavGraphBuilder.chatHomePage(
    onLaunch: (AppRoute.HomePreset) -> Unit,
    content: @Composable AnimatedContentScope.(NavBackStackEntry) -> Unit,
) {
    composable<AppRoute.Chat>(
        exitTransition = { if (targetState.destination.hasRoute<AppRoute.HomePreset>()) fadeOut(tween(HomePresetEnterMillis), targetAlpha = 1f) else null },
        popEnterTransition = { if (initialState.destination.hasRoute<AppRoute.HomePreset>()) EnterTransition.None else null },
    ) { entry ->
        BackPage(entry.id) {
            CompositionLocalProvider(LocalHomePresetLaunch provides onLaunch) { content(entry) }
        }
    }
}

private data class PresetOutline(val width: Float, val height: Float, val radius: Float) : Shape {
    override fun createOutline(size: Size, layoutDirection: LayoutDirection, density: Density): Outline =
        Outline.Rounded(RoundRect(0f, 0f, size.width * width, size.height * height, CornerRadius(radius)))
}

// Transform the full page in window coordinates so both edges land on the title.
internal fun NavGraphBuilder.homePresetPage(controller: NavHostController, onReturnHome: () -> Unit, content: @Composable () -> Unit) {
    composable<AppRoute.HomePreset>(
        enterTransition = { EnterTransition.None },
        popExitTransition = { ExitTransition.None },
        popEnterTransition = { null },
    ) { entry ->
        val anchor = remember(entry) { entry.toRoute<AppRoute.HomePreset>() }
        var fromHome by androidx.compose.runtime.saveable.rememberSaveable { mutableStateOf(true) }
        DisposableEffect(controller, entry) {
            var previous = controller.currentDestination
            val listener = NavController.OnDestinationChangedListener { _, current, _ ->
                if (current != previous) {
                    if (current.hasRoute<AppRoute.Chat>() && previous?.hasRoute<AppRoute.HomePreset>() == true) onReturnHome()
                    fromHome = current.hasRoute<AppRoute.Chat>() || previous?.hasRoute<AppRoute.Chat>() == true
                    previous = current
                }
            }
            controller.addOnDestinationChangedListener(listener)
            onDispose { controller.removeOnDestinationChangedListener(listener) }
        }
        // A fresh composition on return from Settings uses the host's ordinary page transition.
        val amount = transition.animateFloat(
            transitionSpec = {
                tween(if (targetState == EnterExitState.Visible) HomePresetEnterMillis else HomePresetExitMillis, easing = HomePresetEasing)
            },
            label = "Home preset expansion",
        ) { if (it == EnterExitState.Visible) 1f else 0f }
        val motion = LocalBackMotion.current
        val progress = {
            when {
                motion.containerTransform && motion.pages?.outgoing == entry.id -> 1f - motion.outgoing
                fromHome -> amount.value
                else -> 1f
            }
        }
        val colors = MaterialTheme.colorScheme
        BackPage(entry.id) {
            Box(Modifier.fillMaxSize()) {
                Box(Modifier.fillMaxSize().graphicsLayer {
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                    val t = progress()
                    alpha = if (t < 1f) 0.24f * t else 0f
                }.background(colors.scrim))
                // The native outline clips in window pixels; the text layer needs only one uniform scale.
                Box(Modifier.fillMaxSize().graphicsLayer {
                    val t = progress()
                    translationX = size.width * (anchor.x - anchor.width / 2) * (1 - t)
                    translationY = size.height * (anchor.y - anchor.height / 2) * (1 - t)
                    clip = t < 1f
                    shape = if (clip) PresetOutline(lerp(anchor.width, 1f, t),
                        lerp(anchor.height, 1f, t), 24.dp.toPx() * (1 - t)) else RectangleShape
                }) {
                    // Each background is a single retained color fill. The render thread
                    // can update its opacity without recording the page's drawing again.
                    Box(Modifier.fillMaxSize().graphicsLayer {
                        compositingStrategy = CompositingStrategy.ModulateAlpha
                        val t = progress()
                        alpha = if (t < 1f) (t / 0.12f).coerceIn(0f, 1f) else 0f
                    }.background(colors.surfaceContainerHigh))
                    Box(Modifier.fillMaxSize().graphicsLayer {
                        compositingStrategy = CompositingStrategy.ModulateAlpha
                        alpha = progress()
                    }.background(colors.surface))
                    Box(Modifier.fillMaxSize().graphicsLayer {
                        val t = progress()
                        // Reuse the page texture while the container scales, including after its fade finishes.
                        compositingStrategy = if (t > 0f && t < 1f) CompositingStrategy.Offscreen else CompositingStrategy.Auto
                        transformOrigin = TransformOrigin(0f, 0f)
                        scaleX = lerp(anchor.width, 1f, t)
                        scaleY = scaleX
                        alpha = ((t - 0.15f) / 0.65f).coerceIn(0f, 1f)
                    }) { content() }
                }
            }
        }
    }
}

internal inline fun <reified Route : Any> NavGraphBuilder.page(
    noinline content: @Composable AnimatedContentScope.(NavBackStackEntry) -> Unit,
) {
    composable<Route> { entry -> BackPage(entry.id) { content(entry) } }
}

@Composable
internal fun AnimatedContentScope.BackPage(id: String, content: @Composable () -> Unit) {
    val motion = LocalBackMotion.current
    val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1 else 1
    DisposableEffect(motion, id) { onDispose { motion.pageDisposed(id) } }
    if (motion.pages?.let { id == it.outgoing || id == it.incoming } == true) {
        // Keep the two destinations composed through the handoff to the release animation.
        transition.animateFloat(
            transitionSpec = { tween(if (motion.containerTransform) HomePresetExitMillis else BackTransitionMillis, easing = LinearEasing) },
            label = "Predictive back page lifetime",
        ) { if (it == EnterExitState.Visible) 1f else 0f }
    }
    val moving = transition.currentState != transition.targetState ||
        motion.pages?.let { it.outgoing == id || it.incoming == id } == true
    val frameRate = if (moving) Modifier.preferredFrameRate(FrameRateCategory.High) else Modifier
    Box(
        Modifier.fillMaxSize().then(frameRate).graphicsLayer {
            val pages = motion.pages.takeUnless { motion.containerTransform }
            translationX = direction * when (id) {
                pages?.outgoing -> size.width * motion.outgoing
                pages?.incoming -> -size.width * (1f - motion.incoming) / 4
                else -> 0f
            }
            alpha = if (id == pages?.incoming) motion.incoming else 1f
        },
        propagateMinConstraints = true,
    ) { content() }
}

@Composable
internal fun PageNavHost(
    navController: NavHostController,
    startDestination: Any,
    modifier: Modifier = Modifier,
    builder: NavGraphBuilder.() -> Unit,
) {
    val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1 else 1
    val gesture = LocalNavigationEventDispatcherOwner.current?.navigationEventDispatcher?.transitionState
    val motion = remember(navController) { BackMotion() }
    LaunchedEffect(gesture, navController) {
        gesture?.collectLatest { state ->
            when (state) {
                is NavigationEventTransitionState.InProgress -> motion.track(state.latestEvent.progress)
                NavigationEventTransitionState.Idle -> motion.settle(navController.currentBackStackEntry?.id)
            }
        }
    }
    CompositionLocalProvider(LocalBackMotion provides motion) {
        NavHost(
            navController = navController,
            startDestination = startDestination,
            modifier = modifier.clipToBounds(),
            enterTransition = {
                slideInHorizontally(tween(PageTransitionMillis, easing = EaseOutCubic)) { width -> direction * width }
            },
            exitTransition = {
                slideOutHorizontally(tween(PageTransitionMillis, easing = EaseInCubic)) { width -> -direction * width / 4 } +
                    fadeOut(tween(PageTransitionMillis, easing = EaseInCubic))
            },
            popEnterTransition = {
                if (motion.pages == BackMotion.Pages(initialState.id, targetState.id)) EnterTransition.None
                else slideInHorizontally(tween(BackTransitionMillis, easing = EaseOutCubic)) { width -> -direction * width / 4 } +
                    fadeIn(tween(BackTransitionMillis, easing = EaseOutCubic))
            },
            popExitTransition = {
                if (motion.pages == BackMotion.Pages(initialState.id, targetState.id)) ExitTransition.None
                else slideOutHorizontally(tween(BackTransitionMillis, easing = EaseInCubic)) { width -> direction * width }
            },
            predictivePopEnterTransition = { _ ->
                val progress = (gesture?.value as? NavigationEventTransitionState.InProgress)?.latestEvent?.progress ?: 0f
                motion.preview(initialState.id, targetState.id, progress,
                    initialState.destination.hasRoute<AppRoute.HomePreset>() && targetState.destination.hasRoute<AppRoute.Chat>())
                EnterTransition.None
            },
            predictivePopExitTransition = { _ -> ExitTransition.None },
            builder = builder,
        )
    }
}
