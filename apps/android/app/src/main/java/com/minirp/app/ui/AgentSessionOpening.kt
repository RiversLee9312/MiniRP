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
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.delay

private const val openingDelayMillis = 100L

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
            LaunchedEffect(Unit) { delay(openingDelayMillis); show = true }
            Box(Modifier.fillMaxSize().padding(horizontal = 24.dp), contentAlignment = Alignment.Center) {
                androidx.compose.animation.AnimatedVisibility(show, enter = fadeIn(motion.fastEffectsSpec()),
                    exit = fadeOut(motion.fastEffectsSpec())) {
                    ConversationSkeleton()
                }
            }
        }
    }
}

@Composable
private fun ConversationSkeleton() {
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

// Keep one live transcript. Start fading the cover in the same composition that
// installs the new content (or restores the previous editor after a failure).
@Composable
internal fun ChatOpeningTransition(opening: Boolean, content: @Composable () -> Unit) {
    val covered = if (opening) {
        val focus = LocalFocusManager.current
        var show by remember { mutableStateOf(false) }
        LaunchedEffect(Unit) {
            focus.clearFocus()
            delay(openingDelayMillis)
            show = true
        }
        show
    } else false
    val motion = MaterialTheme.motionScheme
    Box(Modifier.fillMaxSize()) {
        Box(if (opening) Modifier.clearAndSetSemantics {} else Modifier) { content() }
        if (opening) Spacer(Modifier.matchParentSize().pointerInput(Unit) {
            awaitPointerEventScope { while (true) awaitPointerEvent() }
        })
        androidx.compose.animation.AnimatedVisibility(covered, enter = fadeIn(motion.fastEffectsSpec()),
            exit = fadeOut(motion.defaultEffectsSpec())) {
            Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.surface)
                .windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Bottom))
                .padding(horizontal = 24.dp), contentAlignment = Alignment.Center) {
                ConversationSkeleton()
            }
        }
    }
}
