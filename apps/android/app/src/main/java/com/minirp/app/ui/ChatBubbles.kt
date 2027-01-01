@file:OptIn(androidx.compose.material3.ExperimentalMaterial3ExpressiveApi::class)

package com.minirp.app.ui

import androidx.activity.compose.BackHandler
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.Animatable
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.snap
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.animation.AnimatedVisibility
import kotlinx.coroutines.launch
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.LifecycleStartEffect
import com.minirp.app.R
import kotlin.math.roundToInt

internal val EnsembleChat.canPreview get() = bubbleEligible && playerJoined && privateParticipant.isBlank()
internal fun ChatState.canQuickReply(scene: String) = !presetUpgradeRequired && !roomPaused && roomQuestion == null && !copilot.enabled &&
    ensembleChats?.any { it.id == scene && it.canPreview } == true

internal fun ChatState.withBubbleMessage(source: String, room: String, scene: String, message: BubbleMessage): ChatState {
    if (chatId != room || preset != source) return this
    val chats = ensembleChats ?: return this
    val target = chats.find { it.id == scene && it.canPreview } ?: return this
    val prior = target.recentMessages.indexOfFirst { it.id == message.id }
    if (prior >= 0 && target.recentMessages[prior] == message) return this
    val messages = if (prior < 0) (target.recentMessages + message).takeLast(5)
        else target.recentMessages.toMutableList().apply { set(prior, message) }
    val updated = target.copy(recentMessages = messages,
        unread = if (message.mine || prior >= 0) target.unread else target.unread + 1)
    return copy(ensembleChats = chats.map { if (it === target) updated else it })
}

@Composable
internal fun WorkspaceBubbles(model: ChatViewModel, state: ChatState, visible: Boolean, showing: String, open: (String) -> Unit) {
    val controller = model.bubbles
    LifecycleStartEffect(controller) {
        controller.foreground(true)
        onStopOrDispose { controller.foreground(false) }
    }
    if (!visible || state.presetUpgradeRequired || (showing.isBlank() && state.copilot.enabled)) return
    if (showing.isNotBlank()) MarkRead(model, state, showing)
    val chats = remember(state.ensembleChats, showing) {
        state.ensembleChats.orEmpty().filter { it.canPreview && it.id != showing }
    }
    if (chats.isNotEmpty()) FloatingChats(model, state, chats, open)
}

// Only the host changes. A separate Android window moves its small touchable
// region with the dock, while the workspace moves the same content in Compose.
@Composable
internal fun FloatingChats(
    model: ChatViewModel, state: ChatState, chats: List<EnsembleChat>, open: ((String) -> Unit)?,
    window: (@Composable (Boolean, Int, Int) -> Unit)? = null,
) {
    val controller = model.bubbles
    key(state.preset, state.chatId) {
        var selected by remember { mutableStateOf("") }
        val expanded = chats.any { it.id == selected }
        LaunchedEffect(expanded) { if (!expanded) selected = "" }
        if (window == null) BackHandler(expanded) { selected = "" }
        val bounds = if (window == null) Modifier.fillMaxSize().windowInsetsPadding(appSafeInsets)
        else Modifier.testTag("bubbleWindow").widthIn(max = 424.dp)
        BoxWithConstraints(bounds.imePadding().padding(12.dp)) {
            val density = LocalDensity.current
            val screen = androidx.compose.ui.platform.LocalConfiguration.current
            val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1f else 1f
            val areaWidth = if (window == null) maxWidth else screen.screenWidthDp.dp - 24.dp
            val areaHeight = if (window == null) maxHeight else screen.screenHeightDp.dp - 24.dp
            val width = with(density) { (areaWidth - 56.dp).toPx().coerceAtLeast(0f) }
            val height = with(density) { (areaHeight - 56.dp).toPx().coerceAtLeast(0f) }
            // Insets can change while a drag is in flight, especially when a
            // floating reply just dismissed its IME. Keep the pointer coroutine.
            val currentWidth by rememberUpdatedState(width.coerceAtLeast(1f))
            val currentHeight by rememberUpdatedState(height.coerceAtLeast(1f))
            val motion = MaterialTheme.motionScheme
            var dragging by remember { mutableStateOf(false) }
            val dock by animateFloatAsState(controller.dockX, if (dragging) snap() else motion.fastSpatialSpec(), label = "dock")
            val origin = {
                if (window != null) IntOffset.Zero else IntOffset(
                    ((dock - .5f) * width * direction * .32f).roundToInt(),
                    ((controller.dockY - .5f) * height * .6f).roundToInt(),
                )
            }
            BubbleExpansion(expanded, selected, TransformOrigin.Center, Modifier.align(Alignment.Center), origin,
                placeWindow = if (window == null) null else { panel ->
                    window(panel, (width * dock.coerceIn(0f, 1f)).roundToInt(), (height * controller.dockY).roundToInt())
                },
                button = { fade ->
                    val position = if (window != null) Modifier else Modifier.offset {
                        IntOffset((width * dock.coerceIn(0f, 1f)).roundToInt(), (height * controller.dockY).roundToInt())
                    }
                    val target = chats.maxBy { it.unread }
                    BubbleButton(model, state, target, chats.sumOf { it.unread }, position.then(fade).pointerInput(direction) {
                        fun settle() {
                            dragging = false
                            controller.dockX = if (controller.dockX < .5f) 0f else 1f
                        }
                        detectDragGestures(
                            onDragStart = { controller.dockX = dock.coerceIn(0f, 1f); dragging = true },
                            onDragEnd = ::settle, onDragCancel = ::settle,
                        ) { change, delta ->
                            change.consume()
                            controller.dockX = (controller.dockX + direction * delta.x / currentWidth).coerceIn(0f, 1f)
                            controller.dockY = (controller.dockY + delta.y / currentHeight).coerceIn(0f, 1f)
                        }
                    }) { if (!expanded) selected = target.id }
                }) { scene ->
                BubblePanel(model, state, chats, scene, { selected = it }, { selected = "" },
                    open?.let { jump -> { id -> selected = ""; jump(id) } }, Modifier.widthIn(max = 400.dp).fillMaxWidth(), active = expanded)
            }
        }
    }
}

@Composable
internal fun BubbleExpansion(
    expanded: Boolean, scene: String, anchor: TransformOrigin, modifier: Modifier = Modifier,
    origin: () -> IntOffset = { IntOffset.Zero }, placeWindow: (@Composable (Boolean) -> Unit)? = null,
    button: @Composable (Modifier) -> Unit, content: @Composable (String) -> Unit,
) {
    val motion = MaterialTheme.motionScheme
    // Keep only the outgoing scene ID during exit. Always resolve its messages against live membership.
    var lastScene by remember { mutableStateOf(scene) }
    SideEffect { if (expanded) lastScene = scene }
    // Share the fade so an interrupted transition cannot leave both surfaces invisible.
    val opacity by animateFloatAsState(if (expanded) 1f else 0f, motion.fastEffectsSpec(), label = "Bubble opacity")
    val progress by animateFloatAsState(if (expanded) 1f else 0f, motion.fastSpatialSpec(), label = "Bubble expansion")
    val showPanel by remember(expanded) { derivedStateOf { expanded || opacity > 0f } }
    val showButton by remember(expanded) { derivedStateOf { !expanded || opacity < 1f } }
    // A wrap-content overlay has only one anchor. Keep it centered until the
    // panel is gone so neither surface flashes at the other one's position.
    placeWindow?.invoke(showPanel)
    if (showPanel) {
        val interaction = if (expanded) Modifier else Modifier.clearAndSetSemantics { }.pointerInput(Unit) {
            awaitPointerEventScope {
                while (true) awaitPointerEvent(PointerEventPass.Initial).changes.forEach { it.consume() }
            }
        }
        Box(modifier.then(interaction).graphicsLayer {
            alpha = opacity.coerceIn(0f, 1f)
            transformOrigin = anchor
            scaleX = .62f + .38f * progress
            scaleY = scaleX
            val offset = origin()
            translationX = offset.x * (1f - progress)
            translationY = offset.y * (1f - progress)
        }) {
            content(if (expanded) scene else lastScene)
        }
    }
    if (showButton && (placeWindow == null || !showPanel))
        button(Modifier.graphicsLayer { alpha = 1f - opacity.coerceIn(0f, 1f) })
}

@Composable
private fun BubbleButton(model: ChatViewModel, state: ChatState, target: EnsembleChat, count: Int,
    modifier: Modifier, click: () -> Unit) {
    val description = stringResource(R.string.chat_bubbles)
    val unread = stringResource(R.string.bubble_unread)
    Surface(onClick = click, modifier = modifier.size(56.dp).testTag("bubbleDock").semantics {
        contentDescription = description
        if (count > 0) stateDescription = "$unread $count"
    }, shape = CircleShape, color = MaterialTheme.colorScheme.primaryContainer, shadowElevation = 4.dp) {
        Box(contentAlignment = Alignment.Center) {
            BadgedBox(badge = { if (count > 0) Badge { Text(if (count > 99) "99+" else count.toString()) } }) {
                ChatAvatar(model, state.preset, state.chatId, target.id, target.avatar, target.name, size = 42.dp)
            }
        }
    }
}

@Composable
private fun MarkRead(model: ChatViewModel, state: ChatState, scene: String) {
    val unread = state.ensembleChats?.find { it.id == scene }?.unread ?: 0
    if (unread <= 0) return
    LifecycleStartEffect(state.chatId, scene, unread) {
        model.markBubbleRead(state.chatId, scene)
        onStopOrDispose { }
    }
}

@Composable
private fun BubblePanel(
    model: ChatViewModel, state: ChatState, chats: List<EnsembleChat>, selected: String,
    select: (String) -> Unit, close: () -> Unit, open: ((String) -> Unit)?, modifier: Modifier = Modifier, active: Boolean = true,
) {
    val chat = chats.find { it.id == selected } ?: return
    val history = key(chat.id) { rememberLazyListState(initialFirstVisibleItemIndex = Int.MAX_VALUE) }
    val following = !history.canScrollForward
    if (active && following) MarkRead(model, state, chat.id)
    Surface(modifier.testTag("bubblePanel").heightIn(max = 440.dp),
        shape = MaterialTheme.shapes.extraLarge,
        color = MaterialTheme.colorScheme.surfaceContainerHigh,
        border = BorderStroke(1.dp, MaterialTheme.colorScheme.outlineVariant)) {
        // Resize the surface without re-recording the message list and composer on each frame.
        Column(Modifier.animateContentSize(MaterialTheme.motionScheme.defaultSpatialSpec())
            .graphicsLayer { }.padding(horizontal = 16.dp, vertical = 8.dp)) {
            ConversationTopBar(
                title = {
                    Text(chat.name.ifBlank { stringResource(R.string.new_chat) }, Modifier.semantics { heading() },
                        maxLines = 1, overflow = TextOverflow.Ellipsis)
                },
                navigationIcon = {
                    ChatAvatar(model, state.preset, state.chatId, chat.id, chat.avatar, chat.name, size = 32.dp)
                },
                actions = {
                    BubbleJump(history, !following, chat.unread > 0)
                    if (open != null) IconButton({ open(chat.id) }, enabled = active) {
                        Symbol("open_in_full", stringResource(R.string.bubble_open_chat))
                    }
                    IconButton(close, enabled = active) { Symbol("close", stringResource(R.string.close)) }
                },
                windowInsets = WindowInsets(0, 0, 0, 0),
                ink = LocalContentColor.current,
            )
            if (chats.size > 1) {
                val tabs = rememberLazyListState(chats.indexOf(chat))
                LazyRow(state = tabs, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    items(chats, key = { it.id }, contentType = { "channel" }) { other ->
                        FilterChip(other.id == selected, { select(other.id) }, enabled = active, leadingIcon = {
                            ChatAvatar(model, state.preset, state.chatId, other.id, other.avatar, other.name, size = 18.dp)
                        }, label = {
                            Text(other.name.ifBlank { stringResource(R.string.new_chat) }, Modifier.widthIn(max = 160.dp), maxLines = 1, overflow = TextOverflow.Ellipsis)
                            if (other.unread > 0) Badge { Text(other.unread.toString()) }
                        })
                    }
                }
            }
            // Reserve up to three short rows when switching chats. Keep the
            // reply field in place, but yield to the IME and small windows.
            val rows = if (chats.size > 1) chats.maxOf { it.recentMessages.size }.coerceAtMost(3) else 0
            val type = MaterialTheme.typography
            val minimum = with(LocalDensity.current) {
                if (rows == 0) 0.dp else (type.labelMedium.lineHeight.toDp() + type.bodyMedium.lineHeight.toDp()) * rows +
                    8.dp * (rows + 1)
            }
            // Fade only the incoming history. Never retain messages of a
            // previous chat while its membership may already be revoked.
            var opened by remember { mutableStateOf(false) }
            val reveal = remember(chat.id) { Animatable(if (opened) 0f else 1f) }
            val fade = MaterialTheme.motionScheme.fastEffectsSpec<Float>()
            LaunchedEffect(reveal) {
                if (opened) reveal.animateTo(1f, fade)
                opened = true
            }
            BubbleHistory(chat, Modifier.weight(1f, fill = false).heightIn(min = minimum)
                .graphicsLayer {
                    // The history consists of non-overlapping text rows.
                    compositingStrategy = CompositingStrategy.ModulateAlpha
                    alpha = reveal.value
                }, history)
            if (state.canQuickReply(chat.id)) key(chat.id) { BubbleInput(model, state, chat.id, active) }
            else if (state.roomPaused) CopilotActivity(state.copilot, Modifier.heightIn(min = 48.dp), paused = true)
        }
    }
}

@Composable
internal fun BubbleJump(scroll: LazyListState, visible: Boolean, unread: Boolean) {
    val scope = rememberCoroutineScope()
    AnimatedVisibility(visible) {
        FilledTonalIconButton(
            onClick = { scope.launch { scroll.animateScrollToItem((scroll.layoutInfo.totalItemsCount - 1).coerceAtLeast(0)) } },
            enabled = visible,
            modifier = Modifier.testTag("bubbleLatest")
        ) {
            BadgedBox(badge = { if (unread) Badge() }) {
                Symbol("arrow_downward", stringResource(R.string.latest_message))
            }
        }
    }
}

// While reading, let the lazy list keep the first visible message and its
// pixel offset, even when a tall reply grows or the oldest preview expires.
@Composable
internal fun BubbleHistory(chat: EnsembleChat, modifier: Modifier, scroll: LazyListState) {
    val messages = chat.recentMessages
    val follow = remember(scroll, messages) { !scroll.canScrollForward }
    LaunchedEffect(scroll, messages) { if (follow) scroll.requestScrollToItem(Int.MAX_VALUE) }
    FadingLazyColumn(
        modifier.fillMaxWidth().testTag("bubbleHistory"),
        state = scroll,
    ) {
        if (messages.isEmpty()) item { Text(stringResource(R.string.bubble_no_messages), Modifier.padding(top = 8.dp)) }
        items(messages, key = { it.id }, contentType = { "message" }) { message ->
            Column(Modifier.padding(top = 8.dp)) {
                Text(message.speaker, style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.primary)
                Text(message.content, style = MaterialTheme.typography.bodyMedium)
            }
        }
        // The last preview can exceed the viewport. Target the spacing after
        // it, so returning to the latest always reaches the bottom line.
        item(contentType = "tail") { Spacer(Modifier.height(8.dp)) }
    }
}

@Composable
internal fun BubbleInput(model: ChatViewModel, state: ChatState, scene: String, active: Boolean = true) {
    val controller = model.bubbles
    val key = BubbleTarget(state.preset, state.chatId, scene)
    val question = if (scene.isEmpty()) state.copilot.question?.id else null
    val value = controller.drafts[key] ?: TextFieldValue()
    val text = value.text
    DisposableEffect(key) {
        onDispose {
            controller.drafts[key]?.let { controller.drafts[key] = it.copy(composition = null) }
        }
    }
    val busy = controller.sending.containsKey(key)
    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedTextField(value, { controller.drafts[key] = it }, Modifier.weight(1f).testTag("bubbleReply"),
            label = { Text(stringResource(if (scene.isEmpty()) R.string.copilot else R.string.bubble_quick_reply)) },
            shape = MaterialTheme.shapes.large, maxLines = 3, enabled = active && !state.roomPaused)
        FilledIconButton({ controller.send(key, text, question) }, enabled = active && !state.roomPaused && !busy && text.isNotBlank()) {
            Symbol("send", stringResource(R.string.send))
        }
    }
}
