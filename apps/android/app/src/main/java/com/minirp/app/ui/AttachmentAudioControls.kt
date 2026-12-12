package com.minirp.app.ui

import androidx.annotation.OptIn
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.ui.compose.state.rememberPlayPauseButtonState
import androidx.media3.ui.compose.state.rememberProgressStateWithTickCount
import com.minirp.app.R

@OptIn(UnstableApi::class)
@Composable
internal fun AttachmentAudioControls(player: Player) {
    val play = rememberPlayPauseButtonState(player)
    val progress = rememberProgressStateWithTickCount(player, totalTickCount = 320)
    var scrub by remember(player) { mutableStateOf<Float?>(null) }
    val fraction = scrub ?: progress.currentPositionProgress
    val elapsed = playbackTime(progress.progressToPosition(fraction))
    val duration = progress.durationMs.takeIf { it > 0 }?.let(::playbackTime) ?: "–:–"
    val playLabel = stringResource(if (play.showPlay) R.string.audio_play else R.string.audio_pause)
    val seekLabel = stringResource(R.string.audio_position)

    val corner by animateDpAsState(
        if (play.showPlay) 80.dp else 40.dp, animationSpec = MaterialTheme.motionScheme.fastSpatialSpec(),
        label = "Playback button corners",
    )
    BoxWithConstraints(Modifier.widthIn(max = 480.dp).fillMaxWidth(), contentAlignment = Alignment.Center) {
        val playSize = (maxHeight * .34f).coerceIn(72.dp, 160.dp)
        Column(
            Modifier.fillMaxWidth().verticalScroll(rememberScrollState())
                .padding(horizontal = 24.dp, vertical = 12.dp).testTag("attachment-audio"),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy((maxHeight * .065f).coerceIn(12.dp, 40.dp)),
        ) {
            FilledIconButton(
                onClick = play::onClick,
                enabled = play.isEnabled,
                shape = RoundedCornerShape(corner.coerceAtMost(playSize / 2)),
                modifier = Modifier.size(playSize).semantics { contentDescription = playLabel },
            ) {
                Symbol(if (play.showPlay) "play_arrow" else "pause", size = (playSize.value * .55f).toInt())
            }
            CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr) {
                Column {
                    val slider = rememberSliderState(fraction)
                    slider.value = fraction
                    Slider(
                        state = slider,
                        onValueChange = { scrub = it },
                        onValueChangeFinished = {
                            scrub?.let(progress::updateCurrentPositionProgress)
                            scrub = null
                        },
                        enabled = progress.changingProgressEnabled,
                        modifier = Modifier.fillMaxWidth().semantics {
                            contentDescription = seekLabel
                            stateDescription = elapsed
                        },
                    )
                    val style = MaterialTheme.typography.titleMedium.copy(fontFeatureSettings = "tnum")
                    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                        Text(elapsed, style = style, color = MaterialTheme.colorScheme.primary)
                        Text(duration, style = style, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
            }
        }
    }
}

private fun playbackTime(milliseconds: Long): String {
    val total = milliseconds.coerceAtLeast(0) / 1000
    val hours = total / 3600
    val minutes = total / 60 % 60
    val seconds = (total % 60).toString().padStart(2, '0')
    return if (hours > 0) "$hours:" + minutes.toString().padStart(2, '0') + ":$seconds" else "$minutes:$seconds"
}
