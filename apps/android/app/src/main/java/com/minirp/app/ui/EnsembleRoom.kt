package com.minirp.app.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.togetherWith
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.core.text.BidiFormatter
import com.minirp.app.R
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay

@Composable
internal fun EnsembleRoom(
    room: String,
    chats: List<EnsembleChat>,
    participants: List<Choice>,
    activity: List<EnsembleActivity>,
    privateInStory: Boolean,
    background: PresetBackground?,
    blurBackground: Boolean,
    openChat: (String) -> Unit,
    openPrivate: (String) -> Unit,
) {
    var choosePrivate by rememberSaveable(room) { mutableStateOf(false) }
    val membersByScene = remember(activity, participants) {
        activity.groupBy(EnsembleActivity::conversation).mapValues { (_, members) ->
            orderedThinkingMembers(members, participants)
        }
    }
    Box(Modifier.fillMaxSize()) {
        PresetBackdrop(background, conversation = true, blur = blurBackground, modifier = Modifier.matchParentSize())
        val sceneColors = ListItemDefaults.colors(
            containerColor = if (background == null) MaterialTheme.colorScheme.surface else Color.Transparent,
        )
        val privateList = choosePrivate && participants.isNotEmpty()
        val groupScroll = androidx.compose.foundation.lazy.rememberLazyListState()
        val privateScroll = androidx.compose.foundation.lazy.rememberLazyListState()
        val listOffset = with(androidx.compose.ui.platform.LocalDensity.current) { 12.dp.roundToPx() }
        AnimatedContent(privateList, modifier = Modifier.fillMaxSize(), transitionSpec = {
            val direction = if (targetState) 1 else -1
            val offset = listOffset * direction
            (fadeIn(tween(200)) + slideInVertically(tween(200)) { offset }) togetherWith
                (fadeOut(tween(140)) + slideOutVertically(tween(160)) { -offset })
        }, label = "Room conversation list") { showPrivate ->
            LazyColumn(
                Modifier.fillMaxSize(),
                state = if (showPrivate) privateScroll else groupScroll,
                contentPadding = PaddingValues(top = 8.dp, bottom = if (participants.isEmpty()) 8.dp else 92.dp),
            ) {
                item {
                    Text(
                        stringResource(if (showPrivate) R.string.ensemble_private_messages else R.string.conversations),
                        modifier = Modifier.padding(start = 20.dp, top = 12.dp, bottom = 8.dp).semantics { heading() },
                        style = MaterialTheme.typography.titleMedium,
                    )
                }
                if (showPrivate) {
                    if (!privateInStory) item { PrivateMessageNotice(Modifier.padding(horizontal = 16.dp, vertical = 8.dp)) }
                    items(participants, key = { "member:" + it.id }, contentType = { "member" }) { member ->
                        RoomConversationItem(member.name, sceneColors, { if (privateList) openPrivate(member.id) },
                            modifier = Modifier.testTag("ensemble-private-member:${member.id}"))
                    }
                } else items(chats, key = { it.id }, contentType = { "conversation" }) { chat ->
                    RoomConversationItem(chat.name, sceneColors, { if (!privateList) openChat(chat.id) }) {
                        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Text(chat.members.joinToString(" · "), maxLines = 2, overflow = TextOverflow.Ellipsis)
                            EnsembleThinking(membersByScene[chat.id].orEmpty())
                        }
                    }
                }
                item { Spacer(Modifier.windowInsetsBottomHeight(WindowInsets.safeDrawing)) }
            }
        }
        if (participants.isNotEmpty()) {
            val label = stringResource(if (privateList) R.string.ensemble_group_chats else R.string.ensemble_private_messages)
            val corner by animateDpAsState(if (privateList) 28.dp else 16.dp, tween(200), label = "Room switch shape")
            ExtendedFloatingActionButton(
                shape = RoundedCornerShape(corner),
                onClick = { choosePrivate = !privateList },
                icon = {
                    Crossfade(privateList, animationSpec = tween(180), label = "Room switch icon") {
                        Symbol(if (it) "groups" else "reply")
                    }
                },
                text = {
                    Crossfade(privateList, modifier = Modifier.clearAndSetSemantics { contentDescription = label },
                        animationSpec = tween(180), label = "Room switch label") {
                        Text(stringResource(if (it) R.string.ensemble_group_chats else R.string.ensemble_private_messages))
                    }
                },
                modifier = Modifier.align(Alignment.BottomEnd)
                    .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom))
                    .padding(16.dp)
                    .testTag("ensemble-private-fab"),
            )
        }
    }

}

@Composable
private fun RoomConversationItem(
    name: String,
    colors: ListItemColors,
    open: () -> Unit,
    modifier: Modifier = Modifier,
    supporting: (@Composable () -> Unit)? = null,
) {
    ListItem(
        content = { Text(name, maxLines = 1, overflow = TextOverflow.Ellipsis) },
        supportingContent = supporting,
        trailingContent = { Symbol("chevron_right") },
        colors = colors,
        modifier = modifier.heightIn(min = 72.dp).clickable(role = Role.Button, onClick = open),
    )
}

internal fun orderedThinkingMembers(activity: List<EnsembleActivity>, participants: List<Choice>): List<EnsembleActivity> {
    val actors = activity.associateBy(EnsembleActivity::participant)
    return participants.mapNotNull { member ->
        actors[member.id]?.let { it.copy(speaker = it.speaker.ifBlank { member.name }) }
    }
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun EnsembleThinking(activity: List<EnsembleActivity>, modifier: Modifier = Modifier) {
    val rtl = LocalLayoutDirection.current == LayoutDirection.Rtl
    val bidi = remember(rtl) { BidiFormatter.getInstance(rtl) }
    val motion = MaterialTheme.motionScheme
    var lastVisibleActivity by remember { mutableStateOf(activity) }
    SideEffect { if (activity.isNotEmpty()) lastVisibleActivity = activity }
    AnimatedVisibility(
        visible = activity.isNotEmpty(),
        modifier = modifier,
        enter = expandVertically(motion.fastSpatialSpec(), expandFrom = Alignment.Bottom) + fadeIn(motion.fastEffectsSpec()),
        exit = shrinkVertically(motion.fastSpatialSpec(), shrinkTowards = Alignment.Bottom) + fadeOut(motion.fastEffectsSpec()),
    ) {
        FlowRow(
            Modifier
                .fillMaxWidth()
                .heightIn(max = 96.dp)
                .verticalScroll(rememberScrollState())
                .testTag("ensemble-thinking")
                .semantics { liveRegion = LiveRegionMode.Polite },
            horizontalArrangement = Arrangement.spacedBy(6.dp),
            verticalArrangement = Arrangement.spacedBy(6.dp),
        ) {
            activity.ifEmpty { lastVisibleActivity }.forEach { member ->
                key(member.participant) {
                    Surface(
                        shape = CircleShape,
                        color = MaterialTheme.colorScheme.secondaryContainer,
                        contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
                    ) {
                        Row(
                            Modifier.padding(horizontal = 10.dp, vertical = 5.dp),
                            horizontalArrangement = Arrangement.spacedBy(6.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Spacer(Modifier.size(5.dp).background(MaterialTheme.colorScheme.secondary, CircleShape))
                            Text(
                                stringResource(R.string.ensemble_member_thinking, bidi.unicodeWrap(member.speaker)),
                                style = MaterialTheme.typography.labelMedium,
                                overflow = TextOverflow.Ellipsis,
                                maxLines = 1,
                            )
                        }
                    }
                }
            }
        }
    }
}

@Composable
internal fun PrivateMessageNotice(modifier: Modifier = Modifier) {
    Surface(
        modifier = modifier.fillMaxWidth(),
        shape = MaterialTheme.shapes.large,
        color = MaterialTheme.colorScheme.secondaryContainer,
        contentColor = MaterialTheme.colorScheme.onSecondaryContainer,
    ) {
        Row(
            Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
            horizontalArrangement = Arrangement.spacedBy(10.dp),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            Symbol("info", size = 20)
            Text(stringResource(R.string.ensemble_out_of_story), style = MaterialTheme.typography.bodyMedium)
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun EnsembleMemberToolbar(
    title: String,
    back: () -> Unit,
    subtitle: String? = null,
    onTrace: (() -> Unit)? = null,
    onBackground: Boolean = false,
    onSubagents: (() -> Unit)? = null,
    subagents: Int = 0,
    hideSubagentsWhenEmpty: Boolean = false,
) {
    TopAppBar(
        colors = chatToolbarColors(onBackground),
        title = {
            Column {
                Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (!subtitle.isNullOrBlank()) Text(
                    subtitle,
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        },
        navigationIcon = { IconButton(onClick = back) { Symbol("arrow_back", stringResource(R.string.back)) } },
        actions = {
            if (onSubagents != null) SubagentAction(subagents, hideSubagentsWhenEmpty, onSubagents)
            if (onTrace != null) IconButton(onClick = onTrace) {
                Symbol("visibility", stringResource(R.string.ensemble_member_trace))
            }
        },
    )
}

@Composable
internal fun EnsembleMemberTrace(
    back: () -> Unit,
    subtitle: String?,
    snackbarHost: @Composable () -> Unit,
    load: suspend () -> List<EnsembleTraceScene>,
    activeScene: String?,
    displayAssets: (String) -> DisplayAssets?,
) {
    var scenes by remember { mutableStateOf<List<EnsembleTraceScene>?>(null) }
    var failed by remember { mutableStateOf(false) }
    var attempt by remember { mutableIntStateOf(0) }
    var selected by rememberSaveable { mutableStateOf("") }
    var showSubagents by rememberSaveable { mutableStateOf(false) }
    val newestLoad by rememberUpdatedState(load)
    LaunchedEffect(activeScene, attempt) {
        failed = false
        do {
            try {
                scenes = newestLoad()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                failed = true
                break
            }
            if (activeScene != null) delay(1100)
        } while (activeScene != null)
    }
    val snapshot = scenes
    val scene = snapshot?.firstOrNull { it.id == selected }
        ?: snapshot?.firstOrNull { it.id == activeScene }
        ?: snapshot?.lastOrNull()
    val count = remember(scene) { subagentCount(AgentRole.Chat, scene?.blocks.orEmpty()) }
    PageScaffold(topBar = {
        EnsembleMemberToolbar(stringResource(R.string.ensemble_member_trace), back, subtitle = subtitle,
            onSubagents = { showSubagents = true }, subagents = count, hideSubagentsWhenEmpty = true)
    }, snackbarHost = snackbarHost, drawBehindNavigation = true) {
    when {
        failed && snapshot == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(stringResource(R.string.ensemble_trace_load_failed))
                TextButton(onClick = { attempt++ }) { Text(stringResource(R.string.retry)) }
            }
        }
        snapshot == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) { CircularProgressIndicator() }
        scene == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
            Text(stringResource(R.string.ensemble_no_trace), color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        else -> {
            val mainTrace = remember(scene) { scene.blocks.filter { it.subagentRole == null } }
            Column(Modifier.fillMaxSize()) {
                if (snapshot.size > 1) {
                    Row(
                        Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 16.dp),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        snapshot.forEach { item ->
                            FilterChip(
                                selected = item.id == scene.id,
                                onClick = { selected = item.id },
                                label = { Text(item.name.ifBlank { stringResource(R.string.chat) }) },
                            )
                        }
                    }
                }
                if (failed) {
                    TextButton(onClick = { attempt++ }) { Text(stringResource(R.string.retry)) }
                }
                key(scene.id) {
                    TraceLog(
                        mainTrace,
                        expandThoughts = true,
                        modifier = Modifier.weight(1f).fillMaxWidth(),
                        displayAssets = displayAssets(scene.id),
                        expandActivity = true,
                        bottomOverlay = WindowInsets.safeDrawing.asPaddingValues().calculateBottomPadding(),
                    )
                }
            }
            if (showSubagents) key(scene.id) {
                AgentPanel(AgentRole.Chat, scene.blocks, displayAssets(scene.id), onClose = { showSubagents = false })
            }
        }
    }
    }
}
