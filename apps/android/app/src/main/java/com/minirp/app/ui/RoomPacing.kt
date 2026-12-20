package com.minirp.app.ui

import android.icu.text.BreakIterator
import android.os.SystemClock
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsDraggedAsState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import androidx.compose.animation.Crossfade
import kotlinx.coroutines.delay
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.math.roundToInt

internal val LocalReadingAnimationSince = compositionLocalOf<Long?> { 0L }

@Composable
internal fun NarrationCard(block: TraceBlock, revealed: () -> Unit) {
    val colors = MaterialTheme.colorScheme
    Box(Modifier.fillMaxWidth().padding(horizontal = 8.dp, vertical = 4.dp), contentAlignment = Alignment.Center) {
        Card(Modifier.widthIn(max = 480.dp).testTag("room-narration"), shape = MaterialTheme.shapes.large,
            colors = CardDefaults.cardColors(containerColor = colors.surfaceContainerHigh, contentColor = colors.onSurface)) {
            Column(Modifier.padding(horizontal = 16.dp, vertical = 12.dp), horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(4.dp)) {
                Text(block.speaker, style = MaterialTheme.typography.labelLarge, color = colors.onSurfaceVariant)
                ReadAtPace(block.content, block.revealMs, block.revealedFrom,
                    style = MaterialTheme.typography.bodyMedium.copy(textAlign = androidx.compose.ui.text.style.TextAlign.Center),
                    onFinished = { if (block.revealMs > 0) revealed() })
            }
        }
    }
}

@Composable
internal fun RoomPauseAction(paused: Boolean, toggle: suspend (Boolean) -> Unit) {
    var updating by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    IconButton(onClick = {
        updating = true
        scope.launch {
            try { toggle(!paused) }
            finally { updating = false }
        }
    }, enabled = !updating, modifier = Modifier.testTag("room-pause-toggle")) {
        val description = stringResource(if (paused) R.string.room_resume else R.string.room_pause)
        Crossfade(paused, Modifier.semantics { contentDescription = description }, label = "Room pause") {
            Symbol(if (it) "play_arrow" else "pause")
        }
    }
}

@Composable
internal fun ReadingSpeedSetting(speed: Int, change: (Int) -> Unit) {
    var value by remember(speed) { mutableFloatStateOf(speed.toFloat()) }
    val label = stringResource(R.string.room_reading_speed)
    val sampleText = stringResource(R.string.room_reading_sample)
    val interaction = remember { MutableInteractionSource() }
    val dragging by interaction.collectIsDraggedAsState()
    Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)) {
        Text(label, style = MaterialTheme.typography.titleSmall)
        ReadingSpeedPreview(sampleText, value, dragging)
        Slider(value, { value = it }, Modifier.testTag("reading-speed-slider").semantics { contentDescription = label },
            valueRange = 4f..80f, interactionSource = interaction,
            onValueChangeFinished = { change(value.roundToInt()) })
    }
}

@Composable
private fun ReadingSpeedPreview(text: String, charactersPerSecond: Float, dragging: Boolean) {
    val rate = rememberUpdatedState(charactersPerSecond)
    val draggingState = rememberUpdatedState(dragging)
    val reducedMotion = rememberCoroutineScope().coroutineContext[MotionDurationScale]?.scaleFactor == 0f
    val visible by produceState(if (reducedMotion) text else "", text, reducedMotion) {
        if (reducedMotion || text.isEmpty()) {
            value = text
            return@produceState
        }
        val boundaries = graphemeBoundaries(text)
        val count = boundaries.lastIndex
        while (true) {
            value = ""
            var progress = 0f
            var last = SystemClock.elapsedRealtime()
            while (progress < count) {
                delay(32)
                val now = SystemClock.elapsedRealtime()
                progress += (now - last) * rate.value / 1000f
                last = now
                value = text.take(boundaries[progress.toInt().coerceAtMost(count)])
            }
            // Give the reader time to see the complete sentence before starting another pass.
            snapshotFlow { draggingState.value }.first { !it }
            delay(1000)
            snapshotFlow { draggingState.value }.first { !it }
        }
    }
    val style = MaterialTheme.typography.bodyMedium
    Box {
        Text(text, Modifier.alpha(0f).clearAndSetSemantics {}, style = style)
        Text(visible, Modifier.testTag("reading-speed-preview"), style = style)
    }
}

private suspend fun graphemeBoundaries(text: String) = withContext(Dispatchers.Default) {
    val iterator = BreakIterator.getCharacterInstance().apply { setText(text) }
    buildList {
        add(iterator.first())
        while (true) {
            val position = iterator.next()
            if (position == BreakIterator.DONE) break
            add(position)
        }
    }
}

@Composable
internal fun ReadAtPace(text: String, duration: Int, startedAt: Long,
    style: TextStyle = MaterialTheme.typography.bodyMedium, modifier: Modifier = Modifier,
    maxLines: Int = Int.MAX_VALUE, reserveSpace: Boolean = false, onFinished: () -> Unit = {},
) {
    val visible = rememberPacedText(text, duration, startedAt, onFinished)
    if (reserveSpace && visible != text) {
        Box(modifier) {
            Text(text, Modifier.alpha(0f).clearAndSetSemantics {}, style = style, maxLines = maxLines,
                overflow = TextOverflow.Ellipsis)
            Text(visible, style = style, maxLines = maxLines, overflow = TextOverflow.Ellipsis)
        }
    } else Text(visible, modifier, style = style, maxLines = maxLines, overflow = TextOverflow.Ellipsis)
}

@Composable
internal fun rememberPacedText(text: String, duration: Int, startedAt: Long, onFinished: () -> Unit): String {
    val scale = rememberCoroutineScope().coroutineContext[MotionDurationScale]?.scaleFactor
    val finish by rememberUpdatedState(onFinished)
    val since = LocalReadingAnimationSince.current
    val enabled = since != null && (startedAt <= 0 || startedAt >= since)
    val finished = !enabled || duration <= 0 || startedAt > 0 && SystemClock.elapsedRealtime() - startedAt >= duration || scale == 0f
    val visible by produceState(if (finished) text else "", text, duration, startedAt, scale, enabled) {
        val start = startedAt.takeIf { it > 0 } ?: SystemClock.elapsedRealtime()
        if (enabled && scale != 0f && duration > 0 && SystemClock.elapsedRealtime() - start < duration) {
            val boundaries = graphemeBoundaries(text)
            while (true) {
                val elapsed = SystemClock.elapsedRealtime() - start
                if (elapsed >= duration) break
                val count = ((boundaries.size - 1) * elapsed / duration).toInt().coerceIn(0, boundaries.lastIndex)
                value = text.take(boundaries[count])
                delay(40)
            }
        }
        value = text
        finish()
    }
    return if (enabled) visible else text
}
