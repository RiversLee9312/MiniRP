package com.minirp.app.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedContentScope
import androidx.compose.animation.togetherWith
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
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.navigation.NavController
import androidx.navigation.NavDestination
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.toRoute
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.compositionLocalOf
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
import androidx.navigation.compose.currentBackStackEntryAsState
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
internal val LocalPageNavigationActive = compositionLocalOf { true }
private val LocalPageEntry = staticCompositionLocalOf<State<NavBackStackEntry?>> { error("PageNavHost is missing") }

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

internal fun surfaceReturn(progress: Float) =
    if (progress <= 0f || progress >= 1f) surfaceTransform(false, 1f - progress)
    else {
        val time = SurfaceExitEasing.timeAtPosition(progress)
        tween<Float>(((1f - time) * SurfaceExitMillis).roundToInt(), easing = Easing { fraction ->
            if (fraction == 0f || fraction == 1f) fraction
            else ((SurfaceExitEasing.transform(lerp(time, 1f, fraction)) - progress) / (1f - progress)).coerceIn(0f, 1f)
        })
    }

private class BackMotion {
    data class Pages(val outgoing: String, val incoming: String, val container: Boolean)

    var pages by mutableStateOf<Pages?>(null)
        private set
    var outgoing by mutableFloatStateOf(0f)
        private set
    var incoming by mutableFloatStateOf(0f)
        private set
    private var committed = false
    private var outgoingDisposed = false
    private var settled = false
    private var tracking = false
    private var release: Job? = null

    val containerTransform get() = pages?.container == true

    fun preview(from: String, to: String, progress: Float, container: Boolean) {
        val pair = Pages(from, to, container)
        if (tracking && pages == pair) return
        release?.cancel()
        tracking = true
        pages = pair
        committed = false
        outgoingDisposed = false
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

    fun destinationChanged(id: String?) {
        val pair = pages ?: return
        if (id == pair.outgoing || id == pair.incoming) return
        release?.cancel()
        tracking = false
        pages = null
    }

    private suspend fun settle(current: String?) {
        val pair = pages ?: return
        committed = current == pair.incoming
        val start = outgoing
        val duration = if (pair.container) SurfaceExitMillis else BackTransitionMillis
        if (committed) {
            val exit = if (pair.container) SurfaceExitEasing else PageExitEasing
            val enter = if (pair.container) exit else SurfaceEnterEasing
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
        if (pages?.outgoing != id) return
        outgoingDisposed = true
        clearIfFinished()
    }

    private fun clearIfFinished() {
        if (settled && (!committed || outgoingDisposed)) pages = null
    }

    fun animates(from: String, to: String) = pages?.let { it.outgoing == from && it.incoming == to } == true
}

internal fun NavController.popPage(entry: NavBackStackEntry): Boolean =
    currentBackStackEntry == entry && popBackStack()

internal fun NavController.pushPage(route: Any, from: NavBackStackEntry? = null): Boolean {
    val current = currentBackStackEntry
    if (from != null && current != from) return false
    if (current?.destination?.hasRoute(route::class) == true && current.toRoute<Any>(route::class) == route) return false
    navigate(route)
    return true
}

internal inline fun <reified Route : Any> NavGraphBuilder.page(
    noinline content: @Composable AnimatedContentScope.(NavBackStackEntry) -> Unit,
) {
    composable<Route> { entry -> BackPage(entry.id) { content(entry) } }
}

@Composable
internal fun AnimatedContentScope.containerExpansion(id: String): () -> Float {
    val expanded = transition.animateFloat(
        transitionSpec = { surfaceTransform(targetState == EnterExitState.Visible) },
        label = "Container expansion",
    ) { if (it == EnterExitState.Visible) 1f else 0f }
    val motion = LocalBackMotion.current
    return {
        if (motion.containerTransform && motion.pages?.outgoing == id) 1f - motion.outgoing
        else expanded.value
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
    ) {
        val active = LocalPageNavigationActive.current && LocalPageEntry.current.value?.id == id
        CompositionLocalProvider(LocalPageNavigationActive provides active, content = content)
    }
}

@Composable
internal fun PageNavHost(
    navController: NavHostController,
    startDestination: Any,
    modifier: Modifier = Modifier,
    backEnabled: Boolean = true,
    isContainer: (NavDestination) -> Boolean = { false },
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
    val parentActive = LocalPageNavigationActive.current
    SideEffect { dispatcher.isEnabled = backEnabled && parentActive }
    DisposableEffect(dispatcher) { onDispose { dispatcher.dispose() } }
    val gesture = dispatcher.transitionState
    val motion = remember(navController) { BackMotion() }
    val current = navController.currentBackStackEntryAsState()
    DisposableEffect(navController, motion) {
        val listener = NavController.OnDestinationChangedListener { controller, _, _ ->
            motion.destinationChanged(controller.currentBackStackEntry?.id)
        }
        navController.addOnDestinationChangedListener(listener)
        onDispose { navController.removeOnDestinationChangedListener(listener) }
    }
    LaunchedEffect(gesture, navController) {
        gesture.collect { state ->
            when (state) {
                is NavigationEventTransitionState.InProgress -> motion.track(state.latestEvent.progress)
                NavigationEventTransitionState.Idle -> motion.finish({ navController.currentBackStackEntry?.id }, this)
            }
        }
    }
    CompositionLocalProvider(LocalBackMotion provides motion, LocalPageEntry provides current,
        LocalNavigationEventDispatcherOwner provides owner) {
        NavHost(
            navController = navController,
            startDestination = startDestination,
            modifier = modifier.clipToBounds(),
            enterTransition = {
                slideInHorizontally(tween(PageTransitionMillis, easing = SurfaceEnterEasing)) { width -> direction * width }
            },
            exitTransition = {
                if (isContainer(targetState.destination)) fadeOut(tween(SurfaceEnterMillis), targetAlpha = 1f)
                else slideOutHorizontally(tween(PageTransitionMillis, easing = SurfaceExitEasing)) { width -> -direction * width / 4 } +
                    fadeOut(tween(PageTransitionMillis, easing = SurfaceFadeEasing))
            },
            popEnterTransition = {
                if (isContainer(initialState.destination) ||
                    motion.animates(initialState.id, targetState.id)) EnterTransition.None
                else slideInHorizontally(tween(BackTransitionMillis, easing = SurfaceEnterEasing)) { width -> -direction * width / 4 } +
                    fadeIn(tween(BackTransitionMillis, easing = SurfaceFadeEasing))
            },
            popExitTransition = {
                if (motion.animates(initialState.id, targetState.id)) ExitTransition.None
                else slideOutHorizontally(tween(BackTransitionMillis, easing = PageExitEasing)) { width -> direction * width }
            },
            predictivePopEnterTransition = { _ ->
                val progress = gesture.value as? NavigationEventTransitionState.InProgress
                if (progress != null) motion.preview(initialState.id, targetState.id, progress.latestEvent.progress,
                    isContainer(initialState.destination))
                EnterTransition.None
            },
            predictivePopExitTransition = { _ -> ExitTransition.None },
            builder = builder,
        )
    }
}

@Composable
internal fun WorkspaceEntry(
    showOnboarding: Boolean,
    darkTheme: Boolean,
    seedColor: Color?,
    content: @Composable (Boolean) -> Unit,
) {
    val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1 else 1
    MiniRPTheme(darkTheme = darkTheme, seedColor = seedColor) {
        AnimatedContent(
            targetState = showOnboarding,
            modifier = Modifier.fillMaxSize().clipToBounds(),
            transitionSpec = {
                val forward = if (targetState) -direction else direction
                slideInHorizontally(tween(PageTransitionMillis, easing = SurfaceEnterEasing)) { it * forward } togetherWith
                    (slideOutHorizontally(tween(PageTransitionMillis, easing = SurfaceExitEasing)) { -it * forward / 4 } +
                        fadeOut(tween(PageTransitionMillis, easing = SurfaceFadeEasing)))
            },
            label = "Workspace entry",
        ) { onboarding ->
            CompositionLocalProvider(LocalPageNavigationActive provides (onboarding == showOnboarding)) { content(onboarding) }
        }
    }
}
