package com.minirp.app.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.VectorConverter
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.layout.boundsInRoot
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.hideFromAccessibility
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlin.math.roundToInt
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun CopilotWindow(
    room: String, info: CopilotState, visible: Boolean, covered: Boolean, open: () -> Unit, bottomClearance: Dp,
    onBounds: (Rect) -> Unit,
) {
    val rtl = LocalLayoutDirection.current == LayoutDirection.Rtl
    var right by rememberSaveable(room) { mutableStateOf(rtl) }
    var bottom by rememberSaveable(room) { mutableStateOf(true) }
    var size by remember { mutableStateOf(IntSize.Zero) }
    var dragged by remember { mutableStateOf<Offset?>(null) }
    val scope = rememberCoroutineScope()
    val animation = remember(room) { Animatable(Offset.Zero, Offset.VectorConverter) }
    var positioned by remember(room) { mutableStateOf(false) }
    var released by remember(room) { mutableStateOf(0) }
    val motion = MaterialTheme.motionScheme
    val opacity by animateFloatAsState(if (visible) 1f else 0f, motion.fastEffectsSpec(), label = "Copilot window")
    BoxWithConstraints(
        Modifier.fillMaxSize().windowInsetsPadding(WindowInsets.safeDrawing)
            .padding(start = 16.dp, end = 16.dp, top = 76.dp, bottom = 16.dp + bottomClearance),
    ) {
        val density = LocalDensity.current
        val windowWidth = minOf(maxWidth * 0.74f, 248.dp)
        val horizontalTravel = with(density) { (maxWidth.toPx() - size.width).coerceAtLeast(0f) }
        val verticalTravel = with(density) { (maxHeight.toPx() - size.height).coerceAtLeast(0f) }
        val anchor = Offset(if (right) horizontalTravel else 0f, if (bottom) verticalTravel else 0f)
        val snap = motion.fastSpatialSpec<Offset>()
        LaunchedEffect(anchor, released, size) {
            if (!positioned) {
                animation.snapTo(anchor)
                positioned = size != IntSize.Zero
            } else animation.animateTo(anchor, snap)
        }
        val position = dragged ?: if (positioned) animation.value else anchor
        Box(Modifier.absoluteOffset { IntOffset(position.x.roundToInt(), position.y.roundToInt()) }
            .onGloballyPositioned { onBounds(it.boundsInRoot()) }
            .graphicsLayer { alpha = if (covered) 0f else opacity }) {
            val shape = MaterialTheme.shapes.large
            Box(
                modifier = Modifier.widthIn(max = windowWidth)
                    .onSizeChanged { size = it }
                    .shadow(6.dp, shape).clip(shape).background(MaterialTheme.colorScheme.surfaceContainerHigh)
                    .then(if (visible) Modifier.testTag("copilot-window").clickable(role = Role.Button, onClick = open)
                        .pointerInput(horizontalTravel, verticalTravel, room) {
                        detectDragGestures(
                            onDragStart = { dragged = animation.value },
                            onDragCancel = { dragged = null },
                            onDragEnd = {
                                val end = dragged
                                if (end != null) scope.launch {
                                    animation.snapTo(end)
                                    right = end.x > horizontalTravel / 2
                                    bottom = end.y > verticalTravel / 2
                                    dragged = null
                                    released++
                                }
                            },
                        ) { change, by ->
                            change.consume()
                            val next = (dragged ?: animation.value) + by
                            dragged = Offset(next.x.coerceIn(0f, horizontalTravel), next.y.coerceIn(0f, verticalTravel))
                        }
                    } else Modifier.clearAndSetSemantics { hideFromAccessibility() }),
            ) {
                Column(Modifier.padding(horizontal = 14.dp, vertical = 10.dp), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                        Symbol("smart_toy", size = 16)
                        Text(stringResource(R.string.copilot), style = MaterialTheme.typography.labelLarge)
                        AnimatedContent((info.showingWork || info.replying) && info.question == null && !info.waitingForHandoff,
                            label = "Copilot preview activity") { working ->
                            if (working) CircularProgressIndicator(Modifier.size(12.dp), strokeWidth = 1.5.dp)
                        }
                    }
                    CopilotTextTransition(info.sceneName, label = "Copilot preview scene") { scene ->
                        if (scene.isNotBlank()) Text(scene, style = MaterialTheme.typography.titleSmall,
                            maxLines = 1, overflow = TextOverflow.Ellipsis)
                    }
                    val status = when {
                        info.question != null -> info.question.text
                        (if (info.awaitingStatus) info.responseAcknowledged else info.working) && info.update?.full == false -> info.status
                        info.replying -> stringResource(R.string.copilot_replying)
                        info.preview.isNotBlank() -> info.preview
                        info.status.isNotBlank() -> info.status
                        info.waitingForHandoff -> stringResource(R.string.copilot_waiting_for_characters)
                        info.showingWork && info.sceneName.isBlank() -> stringResource(R.string.copilot_selecting_chat)
                        info.showingWork -> stringResource(R.string.running)
                        else -> stringResource(R.string.copilot_idle)
                    }
                    CopilotTextTransition(status, label = "Copilot preview") { text ->
                        val question = info.question?.takeIf { it.text == text }
                        val update = (if (text == info.preview) info.previewUpdate else info.update)?.takeIf { it.text == text }
                        ReadAtPace(text, question?.revealMs ?: update?.revealMs ?: 0,
                            question?.startedAt ?: update?.startedAt ?: 0,
                            style = MaterialTheme.typography.bodySmall, maxLines = 2)
                    }
                }
            }
        }
    }
}
