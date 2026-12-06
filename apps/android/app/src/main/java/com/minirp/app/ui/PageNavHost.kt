package com.minirp.app.ui

import androidx.compose.animation.AnimatedContentScope
import androidx.compose.animation.EnterExitState
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.Easing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.material3.Text
import androidx.compose.ui.Alignment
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
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Outline
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.unit.Density
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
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
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.lerp as lerpColor
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.util.lerp
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavGraphBuilder
import androidx.navigation.NavHostController
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigationevent.NavigationEventDispatcher
import androidx.navigationevent.NavigationEventDispatcherOwner
import androidx.navigationevent.NavigationEventTransitionState
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import kotlin.math.roundToInt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

private const val PageTransitionMillis = 280
private const val SurfaceEnterMillis = 320
private const val SurfaceExitMillis = 250
private const val BackTransitionMillis = 240
internal val SurfaceEnterEasing = CubicBezierEasing(0.12f, 0.72f, 0.22f, 1f)
internal val SurfaceExitEasing = CubicBezierEasing(0.32f, 0f, 0.28f, 1f)
private val PageExitEasing = CubicBezierEasing(0.46f, 0.05f, 0.66f, 0.28f)
private val SurfaceFadeEasing = CubicBezierEasing(0.2f, 0f, 0f, 1f)
private val LocalBackMotion = staticCompositionLocalOf<BackMotion> { error("PageNavHost is missing") }

internal fun surfaceFade(progress: Float, start: Float, end: Float) =
    SurfaceFadeEasing.transform(((progress - start) / (end - start)).coerceIn(0f, 1f))

internal fun surfaceTransform(enter: Boolean, distance: Float = 1f) =
    if (enter) tween<Float>((SurfaceEnterMillis * distance).roundToInt(), easing = SurfaceEnterEasing)
    else tween<Float>((SurfaceExitMillis * distance).roundToInt(), easing = SurfaceExitEasing)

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
    private val disposed = mutableSetOf<String>()
    private var settled = false
    private var tracking = false
    private var release: Job? = null

    var containerTransform by mutableStateOf(false)
        private set

    fun preview(from: String, to: String, progress: Float, container: Boolean) {
        val pair = Pages(from, to)
        if (tracking && pages == pair) return
        release?.cancel()
        tracking = true
        containerTransform = container
        pages = pair
        departing = null
        disposed.clear()
        settled = false
        track(progress)
    }

    fun track(progress: Float) {
        if (!tracking) return
        outgoing = progress.coerceIn(0f, 1f)
        incoming = outgoing
    }

    fun finish(current: () -> String?, scope: CoroutineScope) {
        if (!tracking) return
        tracking = false
        release = scope.launch {
            kotlinx.coroutines.yield()
            settle(current())
        }
    }

    private suspend fun settle(current: String?) {
        val pair = checkNotNull(pages)
        val commit = current == pair.incoming
        departing = if (commit) pair.outgoing else pair.incoming
        val start = outgoing
        val duration = if (containerTransform) SurfaceExitMillis else BackTransitionMillis
        if (commit) {
            val exit = if (containerTransform) SurfaceExitEasing else PageExitEasing
            val enter = if (containerTransform) exit else SurfaceEnterEasing
            val exitTime = exit.timeAtPosition(start)
            val enterTime = enter.timeAtPosition(start)
            animate(0f, 1f, animationSpec = tween(((1f - exitTime) * duration).roundToInt(), easing = LinearEasing)) { t, _ ->
                outgoing = exit.transform(lerp(exitTime, 1f, t))
                incoming = enter.transform(lerp(enterTime, 1f, t))
            }
        } else {
            animate(start, 0f, animationSpec = tween((start * duration).roundToInt(), easing = SurfaceEnterEasing)) { progress, _ ->
                outgoing = progress
                incoming = progress
            }
        }
        settled = true
        clearIfFinished()
    }

    fun pageDisposed(id: String) {
        if (pages?.let { id == it.outgoing || id == it.incoming } != true) return
        disposed.add(id)
        clearIfFinished()
    }

    private fun clearIfFinished() {
        if (settled && (departing?.let(disposed::contains) == true || departing == pages?.incoming)) pages = null
    }
}

internal val LocalHomePresetLaunch = staticCompositionLocalOf<(AppRoute.HomePreset) -> Unit> { {} }

internal fun NavController.popPage(entry: NavBackStackEntry): Boolean =
    currentBackStackEntry == entry && popBackStack()

internal fun NavGraphBuilder.chatHomePage(
    onLaunch: (AppRoute.HomePreset) -> Unit,
    content: @Composable AnimatedContentScope.(NavBackStackEntry) -> Unit,
) {
    composable<AppRoute.Chat>(
        exitTransition = { if (targetState.destination.hasRoute<AppRoute.HomePreset>()) fadeOut(tween(SurfaceEnterMillis), targetAlpha = 1f) else null },
        popEnterTransition = { if (initialState.destination.hasRoute<AppRoute.HomePreset>()) EnterTransition.None else null },
    ) { entry ->
        BackPage(entry.id) {
            CompositionLocalProvider(LocalHomePresetLaunch provides onLaunch) { content(entry) }
        }
    }
}

internal data class SurfaceOutline(val width: Float, val height: Float, val radius: Float) : Shape {
    override fun createOutline(size: Size, layoutDirection: LayoutDirection, density: Density): Outline =
        Outline.Rounded(RoundRect(0f, 0f, size.width * width, size.height * height, CornerRadius(radius)))
}

// Transform the full page in window coordinates so both edges land on the title.
internal fun NavGraphBuilder.homePresetPage(
    controller: NavHostController,
    title: () -> String,
    content: @Composable (NavBackStackEntry, Boolean) -> Unit,
) {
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
                surfaceTransform(targetState == EnterExitState.Visible)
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
                    alpha = if (t < 1f) 0.2f * surfaceFade(t, 0f, .7f) else 0f
                }.background(colors.scrim))
                // The native outline clips in window pixels; the text layer needs only one uniform scale.
                Box(Modifier.fillMaxSize().graphicsLayer {
                    val t = progress()
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                    translationX = size.width * (anchor.x - anchor.width / 2) * (1 - t)
                    translationY = size.height * (anchor.y - anchor.height / 2) * (1 - t)
                    clip = t < 1f
                    alpha = lerp(0.86f, 1f, surfaceFade(t, 0f, .55f))
                    shape = if (clip) SurfaceOutline(lerp(anchor.width, 1f, t),
                        lerp(anchor.height, 1f, t), 24.dp.toPx() * (1 - t)) else RectangleShape
                }) {
                    Box(Modifier.fillMaxSize().graphicsLayer {
                        compositingStrategy = CompositingStrategy.ModulateAlpha
                        alpha = surfaceFade(progress(), .16f, .58f)
                    }.drawBehind { drawRect(lerpColor(colors.surfaceContainerHigh, colors.surface, progress())) })
                    Box(Modifier.fillMaxSize().graphicsLayer {
                        val t = progress()
                        compositingStrategy = CompositingStrategy.ModulateAlpha
                        transformOrigin = TransformOrigin(0f, 0f)
                        scaleX = lerp(anchor.width, 1f, t)
                        scaleY = scaleX
                        alpha = surfaceFade(t, .17f, .78f)
                    }) { content(entry, transition.currentState == EnterExitState.Visible || !fromHome) }
                    if (fromHome && (transition.currentState != transition.targetState ||
                        motion.containerTransform && motion.pages?.outgoing == entry.id)) {
                        Box(Modifier.fillMaxSize().clearAndSetSemantics {}.graphicsLayer {
                            val t = progress()
                            translationX = (anchor.width - 1f) * (1f - t) * size.width / 2f
                            translationY = (anchor.height - 1f) * (1f - t) * size.height / 2f
                            alpha = surfaceFade(t, .12f, .24f) * (1f - surfaceFade(t, .28f, .58f))
                            compositingStrategy = CompositingStrategy.ModulateAlpha
                        }, contentAlignment = Alignment.Center) {
                            Text(title(), style = MaterialTheme.typography.headlineMedium.copy(textDecoration = TextDecoration.Underline),
                                textAlign = TextAlign.Center, color = colors.onSurface, maxLines = 1, overflow = TextOverflow.Ellipsis)
                        }
                    }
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

internal fun NavGraphBuilder.copilotPage(
    anchor: () -> Rect?,
    content: @Composable AnimatedContentScope.(NavBackStackEntry, Boolean) -> Unit,
) {
    composable<AppRoute.Copilot>(
        enterTransition = { EnterTransition.None },
        popExitTransition = { ExitTransition.None },
    ) { entry ->
        val amount = transition.animateFloat(
            transitionSpec = { surfaceTransform(targetState == EnterExitState.Visible) },
            label = "Copilot window expansion",
        ) { if (it == EnterExitState.Visible) 1f else 0f }
        val motion = LocalBackMotion.current
        var origin by remember { mutableStateOf(Offset.Zero) }
        val progress = {
            if (motion.containerTransform && motion.pages?.outgoing == entry.id) 1f - motion.outgoing
            else amount.value
        }
        val colors = MaterialTheme.colorScheme
        BackPage(entry.id) {
            Box(Modifier.fillMaxSize()) {
                Box(Modifier.fillMaxSize().graphicsLayer {
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                    val t = progress()
                    alpha = if (t < 1f) .20f * surfaceFade(t, 0f, .7f) else 0f
                }.background(colors.scrim))
                Box(Modifier.fillMaxSize().onGloballyPositioned { origin = it.positionInRoot() }.graphicsLayer {
                    val t = progress()
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                    val bounds = anchor()
                    val width = bounds?.width ?: minOf(220.dp.toPx(), size.width)
                    val height = bounds?.height ?: 88.dp.toPx()
                    translationX = lerp((bounds?.left ?: (origin.x + 16.dp.toPx())) - origin.x, 0f, t)
                    translationY = lerp((bounds?.top ?: (origin.y + size.height - height - 32.dp.toPx())) - origin.y, 0f, t)
                    clip = t < 1f
                    alpha = lerp(.86f, 1f, surfaceFade(t, 0f, .55f))
                    shape = if (clip) SurfaceOutline(lerp(width / size.width, 1f, t),
                        lerp(height / size.height, 1f, t), lerp(24.dp.toPx(), 0f, t)) else RectangleShape
            }.background(colors.surfaceContainerHigh)) {
                Box(Modifier.fillMaxSize().graphicsLayer {
                        val t = progress()
                        val width = anchor()?.width ?: minOf(220.dp.toPx(), size.width)
                        compositingStrategy = CompositingStrategy.ModulateAlpha
                        transformOrigin = TransformOrigin(0f, 0f)
                        scaleX = lerp(width / size.width, 1f, t)
                        scaleY = scaleX
                        alpha = surfaceFade(t, .16f, .74f)
                }) { content(entry, transition.currentState == EnterExitState.Visible) }
                }
            }
        }
    }
}

@Composable
internal fun AnimatedContentScope.BackPage(id: String, content: @Composable () -> Unit) {
    val motion = LocalBackMotion.current
    val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1 else 1
    DisposableEffect(motion, id) { onDispose { motion.pageDisposed(id) } }
    if (motion.pages?.let { id == it.outgoing || id == it.incoming } == true) {
        // Keep the two destinations composed through the handoff to the release animation.
        transition.animateFloat(
            transitionSpec = { tween(if (motion.containerTransform) SurfaceExitMillis else BackTransitionMillis, easing = LinearEasing) },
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
    backEnabled: Boolean = true,
    builder: NavGraphBuilder.() -> Unit,
) {
    val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1 else 1
    val parent = checkNotNull(LocalNavigationEventDispatcherOwner.current).navigationEventDispatcher
    val owner = remember(parent) {
        object : NavigationEventDispatcherOwner {
            override val navigationEventDispatcher = NavigationEventDispatcher(parent)
        }
    }
    val dispatcher = owner.navigationEventDispatcher
    SideEffect { dispatcher.isEnabled = backEnabled }
    DisposableEffect(dispatcher) { onDispose { dispatcher.dispose() } }
    val gesture = dispatcher.transitionState
    val motion = remember(navController) { BackMotion() }
    LaunchedEffect(gesture, navController) {
        gesture.collect { state ->
            when (state) {
                is NavigationEventTransitionState.InProgress -> motion.track(state.latestEvent.progress)
                NavigationEventTransitionState.Idle -> motion.finish({ navController.currentBackStackEntry?.id }, this)
            }
        }
    }
    CompositionLocalProvider(LocalBackMotion provides motion, LocalNavigationEventDispatcherOwner provides owner) {
        NavHost(
            navController = navController,
            startDestination = startDestination,
            modifier = modifier.clipToBounds(),
            enterTransition = {
                slideInHorizontally(tween(PageTransitionMillis, easing = SurfaceEnterEasing)) { width -> direction * width }
            },
            exitTransition = {
                if (targetState.destination.hasRoute<AppRoute.Copilot>()) fadeOut(tween(SurfaceEnterMillis), targetAlpha = 1f)
                else slideOutHorizontally(tween(PageTransitionMillis, easing = SurfaceExitEasing)) { width -> -direction * width / 4 } +
                    fadeOut(tween(PageTransitionMillis, easing = SurfaceFadeEasing))
            },
            popEnterTransition = {
                if (initialState.destination.hasRoute<AppRoute.Copilot>() ||
                    motion.pages == BackMotion.Pages(initialState.id, targetState.id)) EnterTransition.None
                else slideInHorizontally(tween(BackTransitionMillis, easing = SurfaceEnterEasing)) { width -> -direction * width / 4 } +
                    fadeIn(tween(BackTransitionMillis, easing = SurfaceFadeEasing))
            },
            popExitTransition = {
                if (motion.pages == BackMotion.Pages(initialState.id, targetState.id)) ExitTransition.None
                else slideOutHorizontally(tween(BackTransitionMillis, easing = PageExitEasing)) { width -> direction * width }
            },
            predictivePopEnterTransition = { _ ->
                val progress = gesture.value as? NavigationEventTransitionState.InProgress
                if (progress != null) motion.preview(initialState.id, targetState.id, progress.latestEvent.progress,
                    initialState.destination.hasRoute<AppRoute.Copilot>() ||
                        (initialState.destination.hasRoute<AppRoute.HomePreset>() && targetState.destination.hasRoute<AppRoute.Chat>()))
                EnterTransition.None
            },
            predictivePopExitTransition = { _ -> ExitTransition.None },
            builder = builder,
        )
    }
}
