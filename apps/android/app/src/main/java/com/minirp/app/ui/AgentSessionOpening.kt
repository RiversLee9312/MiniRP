package com.minirp.app.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.delay

@Composable
internal fun AgentSessionOpening(
    loaded: Boolean,
    background: PresetBackground?,
    blurBackground: Boolean,
    content: @Composable () -> Unit,
) {
    PresetBackdropLayout(background, Modifier.fillMaxSize(), home = false, blur = blurBackground) {
        AgentSessionContent(loaded, content)
    }
}

@Composable
private fun AgentSessionContent(loaded: Boolean, content: @Composable () -> Unit) {
    val motion = MaterialTheme.motionScheme
    AnimatedContent(loaded, modifier = Modifier.fillMaxSize(), label = "Agent session",
        transitionSpec = {
            (fadeIn(motion.fastEffectsSpec()) + slideInVertically(motion.fastSpatialSpec()) { it / 140 }) togetherWith
                fadeOut(motion.fastEffectsSpec())
        }) { ready ->
        if (ready) content()
        else {
            var show by remember { mutableStateOf(false) }
            LaunchedEffect(Unit) { delay(120); show = true }
            Box(Modifier.fillMaxSize().padding(horizontal = 24.dp), contentAlignment = Alignment.Center) {
                androidx.compose.animation.AnimatedVisibility(show, enter = fadeIn(motion.fastEffectsSpec()),
                    exit = fadeOut(motion.fastEffectsSpec())) {
                    val shape = MaterialTheme.shapes.medium
                    Column(Modifier.widthIn(max = 300.dp).testTag("agent-session-opening"),
                        verticalArrangement = Arrangement.spacedBy(10.dp)) {
                        LoadingHighlight(Modifier.fillMaxWidth(.82f).height(14.dp).clip(shape)
                            .background(MaterialTheme.colorScheme.surfaceContainerHigh))
                        LoadingHighlight(Modifier.fillMaxWidth(.56f).height(14.dp).clip(shape)
                            .background(MaterialTheme.colorScheme.surfaceContainerHigh))
                        Text(stringResource(R.string.agent_session_loading),
                            Modifier.padding(top = 4.dp).semantics { liveRegion = LiveRegionMode.Polite },
                            style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                }
            }
        }
    }
}
