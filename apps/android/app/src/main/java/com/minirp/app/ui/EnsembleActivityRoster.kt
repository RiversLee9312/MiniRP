package com.minirp.app.ui

import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.geometry.isSpecified
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionOnScreen
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.util.lerp
import androidx.compose.ui.window.DialogProperties
import androidx.compose.ui.window.DialogWindowProvider
import androidx.navigationevent.compose.LocalNavigationEventDispatcherOwner
import androidx.navigationevent.findViewTreeNavigationEventDispatcherOwner
import com.minirp.app.R
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

@Composable
internal fun EnsembleActivityRoster(
    summary: List<EnsembleActivity>,
    participants: List<Choice>,
    chats: List<EnsembleChat>,
    activity: List<EnsembleActivity>,
    avatars: Map<String, String>,
    images: CharacterAvatars?,
    modifier: Modifier = Modifier,
    activePage: Boolean = true,
    debug: ((String) -> Unit)? = null,
) {
    var open by rememberSaveable { mutableStateOf(false) }
    var anchor by remember { mutableStateOf<Rect?>(null) }
    val expansion = remember { Animatable(if (open) 1f else 0f) }
    LaunchedEffect(activePage) {
        if (!activePage) {
            open = false
            expansion.snapTo(0f)
        }
    }
    EnsembleThinking(summary, avatars, images, modifier,
        onOpen = { if (activePage) open = true },
        capsuleModifier = Modifier.onGloballyPositioned { coordinates ->
            val screen = coordinates.positionOnScreen()
            if (screen.isSpecified) anchor = Rect(screen, Size(coordinates.size.width.toFloat(), coordinates.size.height.toFloat()))
        }.graphicsLayer { alpha = 1f - surfaceFade(expansion.value, 0f, .22f) })

    val source = anchor
    if (open && activePage && source != null) {
        ActivityRosterDialog(source, expansion, { open = false }) { close ->
            ActivityRosterContent(participants, chats, activity, avatars, images, close = { close(null) },
                debug = debug?.let { action -> { participant -> close { action(participant) } } })
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ActivityRosterDialog(
    source: Rect,
    expansion: Animatable<Float, *>,
    dismiss: () -> Unit,
    content: @Composable ((afterClose: (() -> Unit)?) -> Unit) -> Unit,
) {
    val scope = rememberCoroutineScope()
    var closing by remember { mutableStateOf(false) }
    var target by remember { mutableStateOf<Rect?>(null) }

    fun close(after: (() -> Unit)? = null) {
        if (closing) return
        closing = true
        scope.launch {
            expansion.animateTo(0f, surfaceTransform(enter = false, distance = expansion.value))
            dismiss()
            after?.invoke()
        }
    }

    BasicAlertDialog(
        onDismissRequest = { close() },
        properties = DialogProperties(dismissOnBackPress = false, dismissOnClickOutside = false,
            usePlatformDefaultWidth = false, decorFitsSystemWindows = false),
    ) {
        val view = LocalView.current
        SideEffect {
            (view.parent as? DialogWindowProvider)?.window?.let { window ->
                window.setDimAmount(0f)
                window.setWindowAnimations(0)
            }
        }
        LaunchedEffect(target != null) {
            if (target != null && !closing) expansion.animateTo(1f, surfaceTransform(enter = true))
        }
        val owner = checkNotNull(view.findViewTreeNavigationEventDispatcherOwner())
        CompositionLocalProvider(LocalNavigationEventDispatcherOwner provides owner) {
            PredictiveBackHandler(enabled = !closing) { events ->
                val start = expansion.value
                try {
                    events.collect { expansion.snapTo(start * (1f - it.progress.coerceIn(0f, 1f))) }
                    close()
                } catch (cancelled: CancellationException) {
                    if (!closing) scope.launch {
                        expansion.animateTo(1f, surfaceTransform(enter = true, distance = 1f - expansion.value))
                    }
                    throw cancelled
                }
            }
        }
        val colors = MaterialTheme.colorScheme
        Box(Modifier.fillMaxSize()) {
            Box(Modifier.matchParentSize().graphicsLayer {
                alpha = .32f * surfaceFade(expansion.value, 0f, .75f)
            }.background(colors.scrim).pointerInput(Unit) { detectTapGestures { close() } })
            Box(Modifier.fillMaxSize().safeDrawingPadding().padding(horizontal = 24.dp, vertical = 16.dp),
                contentAlignment = Alignment.Center) {
                Box(Modifier.widthIn(max = 560.dp).fillMaxWidth().onGloballyPositioned { coordinates ->
                    val screen = coordinates.positionOnScreen()
                    if (screen.isSpecified) target = Rect(screen, Size(coordinates.size.width.toFloat(), coordinates.size.height.toFloat()))
                }) {
                    Box(Modifier.fillMaxWidth().graphicsLayer {
                        val bounds = target
                        val t = expansion.value
                        alpha = if (bounds == null) 0f else surfaceFade(t, 0f, .25f)
                        if (bounds != null && size.width > 0f && size.height > 0f) {
                            translationX = (source.left - bounds.left) * (1f - t)
                            translationY = (source.top - bounds.top) * (1f - t)
                            shape = SurfaceOutline(lerp(source.width / size.width, 1f, t),
                                lerp(source.height / size.height, 1f, t), lerp(source.height / 2f, 28.dp.toPx(), t))
                            clip = true
                        }
                    }.background(colors.surfaceContainerHigh).testTag("room-character-dialog")
                        .pointerInput(Unit) { awaitPointerEventScope { while (true) awaitPointerEvent() } }) {
                        Box(Modifier.graphicsLayer {
                            compositingStrategy = CompositingStrategy.ModulateAlpha
                            alpha = surfaceFade(expansion.value, .20f, .80f)
                        }) { content(::close) }
                    }
                }
            }
        }
    }
}

@Composable
private fun ActivityRosterContent(
    participants: List<Choice>,
    chats: List<EnsembleChat>,
    activity: List<EnsembleActivity>,
    avatars: Map<String, String>,
    images: CharacterAvatars?,
    close: () -> Unit,
    debug: ((String) -> Unit)?,
) {
    val active = remember(activity) { activity.associateBy(EnsembleActivity::participant) }
    val direct = remember(chats) { chats.mapNotNull { it.privateParticipant.takeIf(String::isNotBlank) }.toSet() }
    val names = remember(chats) { chats.associate { it.id to it.name } }
    val scroll = rememberLazyListState()
    val colors = MaterialTheme.colorScheme
    Column(Modifier.fillMaxWidth().padding(top = 24.dp, bottom = 12.dp)) {
        Text(stringResource(R.string.room_character_activity),
            Modifier.padding(horizontal = 24.dp).padding(bottom = 12.dp).semantics { heading() },
            style = MaterialTheme.typography.headlineSmall, color = colors.onSurface)
        LazyColumn(Modifier.fillMaxWidth().weight(1f, fill = false).heightIn(max = 400.dp)
            .fadingScrollEdges(scroll).testTag("room-character-roster"), state = scroll,
            contentPadding = PaddingValues(horizontal = 8.dp, vertical = 4.dp)) {
            if (participants.isEmpty() && "EnvAgent" !in active) item(key = "empty", contentType = "empty") {
                Text(stringResource(R.string.ensemble_no_trace), Modifier.padding(horizontal = 16.dp))
            }
            if ("EnvAgent" in active) item(key = "EnvAgent", contentType = "member") {
                val name = stringResource(R.string.world)
                ActivityRosterRow("EnvAgent", name, stringResource(R.string.room_story_advancing),
                    null, null, true, null, Modifier.animateItem())
            }
            items(participants, key = Choice::id, contentType = { "member" }) { person ->
                val current = active[person.id]
                val scene = names[current?.conversation]
                ActivityRosterRow(person.id, person.name, if (current != null) scene ?: stringResource(R.string.running) else null,
                    avatars[person.id], images, current != null, debug.takeIf { person.id in direct })
            }
        }
        TextButton(onClick = close, modifier = Modifier.align(Alignment.End).padding(end = 16.dp)) {
            Text(stringResource(R.string.close))
        }
    }
}

@Composable
private fun ActivityRosterRow(id: String, name: String, detail: String?, avatar: String?, images: CharacterAvatars?,
    active: Boolean, debug: ((String) -> Unit)?, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    val motion = MaterialTheme.motionScheme
    ListItem(
        modifier = modifier.heightIn(min = 72.dp),
        content = { Text(name, maxLines = 2, overflow = TextOverflow.Ellipsis) },
        supportingContent = detail?.let { text -> { Text(text, maxLines = 1, overflow = TextOverflow.Ellipsis) } },
        leadingContent = { ThinkingAvatar(EnsembleActivity("", id, name), avatar, images, colors.surfaceContainerHigh, size = 36.dp) },
        trailingContent = {
            Row(verticalAlignment = Alignment.CenterVertically) {
                if (debug != null) IconButton(onClick = { debug(id) }, modifier = Modifier.testTag("room-debug:$id")) {
                    Symbol("build", stringResource(R.string.room_debug_character, name))
                }
                Box(Modifier.size(24.dp), contentAlignment = Alignment.Center) {
                    androidx.compose.animation.AnimatedVisibility(active,
                        enter = fadeIn(motion.fastEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = .65f),
                        exit = fadeOut(motion.fastEffectsSpec()) + scaleOut(motion.fastSpatialSpec(), targetScale = .65f),
                    ) {
                        CircularProgressIndicator(Modifier.size(16.dp).testTag("room-active:$id"), strokeWidth = 2.dp)
                    }
                }
            }
        },
        colors = ListItemDefaults.colors(containerColor = Color.Transparent),
    )
}
