package com.minirp.app.ui

import androidx.compose.animation.AnimatedContentScope
import androidx.compose.animation.EnterExitState
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.RectangleShape
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.unit.dp
import androidx.compose.ui.util.lerp
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavGraphBuilder
import androidx.navigation.compose.composable

internal fun NavGraphBuilder.copilotPage(
    anchor: () -> Rect?,
    content: @Composable AnimatedContentScope.(NavBackStackEntry, Boolean) -> Unit,
) {
    composable<AppRoute.Copilot>(
        enterTransition = { EnterTransition.None },
        popExitTransition = { ExitTransition.None },
    ) { entry ->
        val progress = containerExpansion(entry.id)
        var origin by remember { mutableStateOf(Offset.Zero) }
        val colors = MaterialTheme.colorScheme
        BackPage(entry.id) {
            Box(Modifier.fillMaxSize()) {
                Box(Modifier.fillMaxSize().graphicsLayer {
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                    val t = progress()
                    alpha = if (t < 1f) .20f * surfaceFade(t, 0f, .7f) else 0f
                }.background(colors.scrim))
                Box(Modifier.fillMaxSize()
                    .onGloballyPositioned { origin = it.positionInRoot() }
                    .graphicsLayer {
                        val t = progress()
                        compositingStrategy = CompositingStrategy.ModulateAlpha
                        val bounds = anchor()
                        val width = bounds?.width ?: minOf(220.dp.toPx(), size.width)
                        val height = bounds?.height ?: 88.dp.toPx()
                        translationX = lerp((bounds?.left ?: (origin.x + 16.dp.toPx())) - origin.x, 0f, t)
                        translationY = lerp((bounds?.top ?: (origin.y + size.height - height - 32.dp.toPx())) - origin.y, 0f, t)
                        clip = t < 1f
                        alpha = lerp(.86f, 1f, surfaceFade(t, 0f, .55f))
                        shape = if (clip && size.width > 0f && size.height > 0f) SurfaceOutline(lerp(width / size.width, 1f, t),
                            lerp(height / size.height, 1f, t), lerp(24.dp.toPx(), 0f, t)) else RectangleShape
                    }.background(colors.surfaceContainerHigh),
                ) {
                    Box(Modifier.fillMaxSize().graphicsLayer {
                        val t = progress()
                        val width = anchor()?.width ?: minOf(220.dp.toPx(), size.width)
                        compositingStrategy = CompositingStrategy.ModulateAlpha
                        transformOrigin = TransformOrigin(0f, 0f)
                        scaleX = if (size.width > 0f) lerp(width / size.width, 1f, t) else 1f
                        scaleY = scaleX
                        alpha = surfaceFade(t, .16f, .74f)
                    }) { content(entry, transition.currentState == EnterExitState.Visible) }
                }
            }
        }
    }
}
