package com.minirp.app.ui

import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import java.text.NumberFormat

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun LoadingStatus(
    title: String,
    modifier: Modifier = Modifier,
    progress: Float? = null,
    compact: Boolean = false,
    indicatorModifier: Modifier = Modifier,
    subtitle: (@Composable () -> Unit)? = null,
    showTitle: Boolean = true,
) {
    val confirmed = progress?.takeIf { it.isFinite() }?.coerceIn(0f, 1f)
    val size = if (compact) 64.dp else 96.dp
    Column(
        modifier.fillMaxWidth(),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(if (compact) 8.dp else 16.dp),
    ) {
        Box(Modifier.clearAndSetSemantics {
            contentDescription = title
            progressBarRangeInfo = confirmed?.let { ProgressBarRangeInfo(it, 0f..1f) }
                ?: ProgressBarRangeInfo.Indeterminate
        }) {
            if (confirmed == null) {
                LoadingGlyph(indicatorModifier.size(size))
            } else {
                val animated = animateFloatAsState(confirmed, tween(240), label = "Loading progress")
                CircularProgressIndicator(
                    progress = { animated.value },
                    modifier = indicatorModifier.size(size),
                    strokeWidth = if (compact) 6.dp else 8.dp,
                    strokeCap = StrokeCap.Round,
                    gapSize = 4.dp,
                    trackColor = MaterialTheme.colorScheme.secondaryContainer,
                )
            }
        }
        if (showTitle || confirmed != null || subtitle != null) {
            Column(Modifier.widthIn(max = 440.dp).fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(if (compact) 4.dp else 8.dp)) {
                if (showTitle) Text(
                    title,
                    Modifier.fillMaxWidth().semantics { liveRegion = LiveRegionMode.Polite; if (!compact) heading() },
                    style = if (compact) MaterialTheme.typography.bodyMedium else MaterialTheme.typography.titleLarge,
                    color = MaterialTheme.colorScheme.onSurface,
                    textAlign = TextAlign.Center,
                )
                if (confirmed != null || subtitle != null) {
                    CompositionLocalProvider(
                        LocalContentColor provides MaterialTheme.colorScheme.onSurfaceVariant,
                        LocalTextStyle provides MaterialTheme.typography.bodyMedium,
                    ) {
                        if (subtitle != null) {
                            subtitle()
                        } else if (confirmed != null) {
                            val locale = LocalConfiguration.current.locales[0]
                            Text(NumberFormat.getPercentInstance(locale).format(confirmed), textAlign = TextAlign.Center)
                        }
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun LoadingDialog(
    actionLabel: String,
    onAction: () -> Unit,
    dismissOnClickOutside: Boolean = false,
    content: @Composable () -> Unit,
) {
    BasicAlertDialog(
        onDismissRequest = onAction,
        properties = DialogProperties(dismissOnClickOutside = dismissOnClickOutside),
    ) {
        Surface(Modifier.widthIn(max = 400.dp).fillMaxWidth(), shape = MaterialTheme.shapes.extraLarge,
            color = MaterialTheme.colorScheme.surfaceContainerHigh) {
            Column(Modifier.fillMaxWidth().padding(24.dp),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(24.dp)) {
                Column(Modifier.weight(1f, fill = false).fillMaxWidth().fadingVerticalScroll(rememberScrollState())) {
                    content()
                }
                Button(onClick = onAction, modifier = Modifier.widthIn(min = 112.dp).heightIn(min = 48.dp),
                    contentPadding = PaddingValues(horizontal = 24.dp, vertical = 12.dp)) {
                    Text(actionLabel, textAlign = TextAlign.Center)
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun LoadingGlyph(modifier: Modifier = Modifier, color: Color = LoadingIndicatorDefaults.indicatorColor) {
    LoadingIndicator(modifier, color = color)
}
