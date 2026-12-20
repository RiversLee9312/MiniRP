package com.minirp.app.ui

import android.icu.text.BreakIterator
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Constraints
import com.minirp.app.R
import kotlinx.coroutines.delay

private const val CaptionInterval = 3_000L

@Composable
internal fun RoomLoadingScreen(loading: RoomLoading, stop: () -> Unit) {
    val motionScale = rememberCoroutineScope().coroutineContext[MotionDurationScale]
    val animate = (motionScale?.scaleFactor ?: 1f) > 0f
    LoadingDialog(actionLabel = stringResource(R.string.stop), onAction = stop) {
        key(loading.id) {
            LoadingStatus(
                stringResource(if (loading.creating) R.string.creating_room else R.string.opening_room),
                progress = loading.progress,
                indicatorModifier = Modifier.testTag("room-loading-track"),
                subtitle = if (loading.messages.isEmpty()) null else ({
                    RoomLoadingCaption(loading.messages, animate)
                }),
            )
        }
    }
}

@Composable
private fun RoomLoadingCaption(messages: List<String>, animate: Boolean) {
    val locale = LocalConfiguration.current.locales[0]
    val boundaries = remember(messages, locale) {
        val iterator = BreakIterator.getCharacterInstance(locale)
        messages.map { message ->
            iterator.setText(message)
            generateSequence(iterator.next().takeUnless { it == BreakIterator.DONE }) {
                iterator.next().takeUnless { it == BreakIterator.DONE }
            }.toList()
        }
    }
    var index by remember(messages) { mutableIntStateOf(0) }
    var visibleEnd by remember(messages) { mutableIntStateOf(boundaries.first().firstOrNull() ?: 0) }
    LaunchedEffect(messages, boundaries, animate) {
        while (true) {
            val ends = boundaries[index]
            val step = if (animate && ends.isNotEmpty()) {
                (ends.size * 31L).coerceIn(280L, 1_280L) / ends.size
            } else 0L
            if (step > 0L) {
                for (end in ends) {
                    visibleEnd = end
                    delay(step)
                }
            }
            if (messages.size == 1) break
            delay(CaptionInterval - step * ends.size)
            index = (index + 1) % messages.size
        }
    }
    val caption = messages[index]
    BoxWithConstraints(Modifier.fillMaxWidth().clearAndSetSemantics {
        contentDescription = caption
        liveRegion = LiveRegionMode.Polite
    }) {
        val style = MaterialTheme.typography.bodyMedium.copy(textAlign = TextAlign.Center)
        val measurer = rememberTextMeasurer(cacheSize = messages.size)
        val height = messages.maxOf { message ->
            measurer.measure(message, style = style, constraints = Constraints(maxWidth = constraints.maxWidth)).size.height
        }
        // Reserve the tallest actual caption to keep the dialog stable between messages.
        Text(
            buildAnnotatedString {
                append(caption)
                if (animate && visibleEnd < caption.length) {
                    addStyle(SpanStyle(color = Color.Transparent), visibleEnd, caption.length)
                }
            },
            modifier = Modifier.fillMaxWidth().heightIn(min = with(LocalDensity.current) { height.toDp() }),
            style = style,
        )
    }
}
