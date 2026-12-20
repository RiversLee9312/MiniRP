package com.minirp.app.ui

import androidx.compose.ui.layout.layout
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.findRootCoordinates
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.delay

@Composable
internal fun HomeGreeting(
    presetName: String,
    modifier: Modifier,
    onPresetAction: (() -> Unit)?,
    enabled: Boolean,
    contrast: HomeWallpaperContrast? = null,
    onHintSeen: (() -> Unit)? = null,
) {
    val hasPreset = presetName.isNotBlank()
    val recordLaunch = LocalHomePresetLaunch.current
    val recordAnchor = LocalHomePresetAnchor.current
    val titleAlpha = LocalHomePresetTitleAlpha.current
    val titleStyle = LocalHomePresetTitleStyle.current
    var titleAnchor by remember { mutableStateOf<AppRoute.HomePreset?>(null) }
    var showHint by remember(presetName) { mutableStateOf(false) }
    var dismissed by remember(presetName) { mutableStateOf(false) }
    val seen by rememberUpdatedState(onHintSeen)
    LaunchedEffect(presetName, dismissed, onHintSeen != null) {
        if (dismissed || onHintSeen == null) return@LaunchedEffect
        delay(400)
        showHint = true
        try {
            delay(6_000)
            seen?.invoke()
        } finally {
            showHint = false
        }
    }
    Box(modifier.padding(horizontal = 24.dp), contentAlignment = Alignment.Center) {
        Column(Modifier.testTag("preset-home-heading"), horizontalAlignment = Alignment.CenterHorizontally) {
            HomeWallpaperText(
                stringResource(
                    if (hasPreset) R.string.welcome_to_preset else R.string.no_presets_yet
                ),
                contrast = contrast,
                style = MaterialTheme.typography.bodyLarge.copy(fontWeight = FontWeight.Normal, textAlign = TextAlign.Center),
            )
            HomePresetHint(showHint && !dismissed) {
                HomeWallpaperText(
                    if (hasPreset) presetName else stringResource(R.string.create_preset),
                    contrast = contrast,
                    name = true,
                    modifier =
                        Modifier.semantics { heading() }
                            .graphicsLayer { alpha = if (hasPreset) titleAlpha() else 1f }
                            .then(
                                if (onPresetAction == null) Modifier
                                else
                                    Modifier.clickable(
                                            enabled = enabled,
                                            onClickLabel =
                                                if (hasPreset) stringResource(R.string.edit_preset)
                                                else null,
                                            role = Role.Button,
                                        ) {
                                            dismissed = true
                                            showHint = false
                                            if (hasPreset && titleAnchor?.let(recordLaunch) == true) return@clickable
                                            onHintSeen?.invoke()
                                            onPresetAction()
                                        }
                                        .heightIn(min = 48.dp)
                                        .wrapContentHeight(Alignment.CenterVertically)
                                        .onGloballyPositioned { coordinates ->
                                            val bounds = coordinates.boundsInRoot()
                                            val root = coordinates.findRootCoordinates().size
                                            if (!bounds.isEmpty && root.width > 0 && root.height > 0) {
                                                val anchor = AppRoute.HomePreset(bounds.center.x / root.width, bounds.center.y / root.height,
                                                    bounds.width / root.width, bounds.height / root.height)
                                                titleAnchor = anchor
                                                if (hasPreset) recordAnchor(anchor)
                                            }
                                        }
                            ),
                    style = MaterialTheme.typography.headlineMedium.copy(
                        textAlign = TextAlign.Center, textDecoration = TextDecoration.Underline,
                    ),
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                    reportStyle = titleStyle.takeIf { hasPreset },
                )
            }
        }
    }
}

@Composable
private fun HomePresetHint(visible: Boolean, anchor: @Composable () -> Unit) {
    // Keep the title's hit bounds fixed while drawing the hint below it in this window.
    Layout(content = {
        anchor()
        if (visible) {
            Surface(color = MaterialTheme.colorScheme.inverseSurface, shape = MaterialTheme.shapes.extraSmall) {
                Text(stringResource(R.string.preset_home_hint), Modifier.padding(horizontal = 12.dp, vertical = 6.dp),
                    color = MaterialTheme.colorScheme.inverseOnSurface, style = MaterialTheme.typography.bodySmall)
            }
        }
    }) { children, constraints ->
        val title = children.first().measure(constraints)
        val hint = children.getOrNull(1)?.measure(constraints.copy(minWidth = 0, minHeight = 0))
        layout(title.width, title.height) {
            title.placeRelative(0, 0)
            hint?.placeRelative((title.width - hint.width) / 2, title.height + 4.dp.roundToPx())
        }
    }
}
