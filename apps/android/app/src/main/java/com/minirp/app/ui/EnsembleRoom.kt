package com.minirp.app.ui

import com.minirp.app.data.AssetUrl

import android.icu.text.ListFormatter

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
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
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.zIndex
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.dp
import androidx.core.text.BidiFormatter
import com.minirp.app.R
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

internal val RoomThinkingClearance = 54.dp

@Composable
internal fun EnsembleRoom(
    room: String,
    chats: List<EnsembleChat>,
    participants: List<Choice>,
    activity: List<EnsembleActivity>,
    background: PresetBackground?,
    blurBackground: Boolean,
    openChat: (String) -> Unit,
    openDebug: ((String) -> Unit)?,
    groups: List<EnsembleGroup> = emptyList(),
    showActivity: Boolean = true,
    avatars: Map<String, AssetUrl> = emptyMap(),
    avatarImages: CharacterAvatars? = null,
    chatAvatar: (@Composable (EnsembleChat) -> Unit)? = null,
    onActivityHeight: (Int) -> Unit = {},
) {
    val activeMembers = remember(activity, participants) { orderedThinkingMembers(activity, participants) }
    val sections = remember(chats, groups) {
        val buckets = chats.filter { it.privateParticipant.isBlank() }.groupBy(EnsembleChat::group)
        val names = groups.associate { it.id to it.name }
        (names.keys + buckets.keys).mapNotNull { group ->
            buckets[group]?.let { Triple(group, names[group].orEmpty().takeUnless { group == "default" }.orEmpty(), it) }
        }
    }
    Box(Modifier.fillMaxSize()) {
        PresetBackdrop(background, conversation = true, blur = blurBackground, modifier = Modifier.matchParentSize())
        val sceneColors = ListItemDefaults.colors(
            containerColor = if (background == null) MaterialTheme.colorScheme.surface else Color.Transparent,
        )
        Column(Modifier.fillMaxSize()) {
            LazyColumn(
                Modifier.weight(1f).fillMaxWidth().testTag("room-conversation-list"),
                contentPadding = PaddingValues(vertical = 8.dp),
            ) {
                for ((group, name, visible) in sections) {
                    if (name.isNotBlank()) item(key = "group:$group", contentType = "group-heading") {
                        Text(name, Modifier.padding(start = 16.dp, end = 16.dp, top = 16.dp, bottom = 4.dp)
                            .semantics { heading() }, style = MaterialTheme.typography.labelLarge,
                            color = MaterialTheme.colorScheme.onSurfaceVariant)
                    }
                    items(visible, key = { it.id }, contentType = { "conversation" }) { chat ->
                        RoomConversationItem(chat.name.ifBlank { stringResource(R.string.new_chat) }, sceneColors, { openChat(chat.id) },
                            leading = chatAvatar?.let { render -> { render(chat) } }) {
                            val members = remember(chat.presentMemberIds, chat.presentMembers, participants) {
                                if (chat.presentMemberIds.isNotEmpty()) chat.presentMemberIds.mapNotNull { id ->
                                    participants.firstOrNull { it.id == id }
                                } else chat.presentMembers.mapIndexed { index, name ->
                                    participants.firstOrNull { it.name == name } ?: Choice("member-$index", name)
                                }
                            }
                            if (members.isNotEmpty() || chat.singleThreaded && chat.playerJoined) {
                                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                                    if (members.isNotEmpty()) Row(verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                                        AvatarStack(members.take(3).map { EnsembleActivity(chat.id, it.id, it.name) },
                                            avatars, avatarImages, MaterialTheme.colorScheme.surface)
                                        Text(members.take(3).joinToString(" · ") { shortMemberName(it.name) } +
                                            if (members.size > 3) " · +${members.size - 3}" else "",
                                            Modifier.weight(1f, fill = false), style = MaterialTheme.typography.bodySmall,
                                            maxLines = 1, overflow = TextOverflow.Ellipsis)
                                    }
                                    if (chat.singleThreaded && chat.playerJoined)
                                        Text(stringResource(R.string.ensemble_present_here),
                                            color = MaterialTheme.colorScheme.primary, style = MaterialTheme.typography.labelSmall)
                                }
                            }
                        }
                    }
                }
                if (!showActivity) item { Spacer(Modifier.windowInsetsBottomHeight(appSafeInsets)) }
            }
            if (showActivity) Box(Modifier.fillMaxWidth()
                .windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Bottom))
                .onSizeChanged { onActivityHeight(it.height) }
                .padding(horizontal = 16.dp, vertical = 8.dp)) {
                key(room) {
                    EnsembleActivityRoster(activeMembers, participants, chats, activity, avatars, avatarImages, debug = openDebug)
                }
            }
        }
    }
}

private fun shortMemberName(name: String): String {
    val length = name.codePointCount(0, name.length)
    return if (length <= 18) name else name.substring(0, name.offsetByCodePoints(0, 17)) + "…"
}

@Composable
private fun AvatarStack(people: List<EnsembleActivity>, avatars: Map<String, AssetUrl>, images: CharacterAvatars?, ring: Color) {
    Row(horizontalArrangement = Arrangement.spacedBy((-7).dp)) {
        people.forEachIndexed { index, member ->
            key(member.participant) {
                Box(Modifier.zIndex((people.size - index).toFloat())) {
                    ThinkingAvatar(member, avatars[member.participant], images, ring)
                }
            }
        }
    }
}

@Composable
internal fun EnsemblePresenceNote(chat: EnsembleChat, close: () -> Unit, submit: suspend (Boolean, String) -> Boolean) {
    var note by rememberSaveable(chat.id) { mutableStateOf("") }
    var saving by remember(chat.id) { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val action = stringResource(if (chat.playerJoined) R.string.ensemble_leave_chat else R.string.ensemble_join_chat)
    AlertDialog(
        onDismissRequest = { if (!saving) close() },
        title = { Text(action) },
        text = { OutlinedTextField(note, { note = it }, label = { Text(stringResource(R.string.ensemble_presence_note)) },
            modifier = Modifier.fillMaxWidth(), enabled = !saving, maxLines = 6) },
        confirmButton = {
            TextButton(modifier = Modifier.testTag("ensemble-confirm-presence"), enabled = !saving && note.length <= 16000, onClick = {
                val join = !chat.playerJoined
                saving = true
                scope.launch {
                    try { if (submit(join, note)) close() }
                    finally { saving = false }
                }
            }) { Text(action) }
        },
        dismissButton = { TextButton(onClick = close, enabled = !saving) { Text(stringResource(R.string.cancel)) } },
    )
}

@Composable
private fun RoomConversationItem(
    name: String,
    colors: ListItemColors,
    open: () -> Unit,
    modifier: Modifier = Modifier,
    leading: (@Composable () -> Unit)? = null,
    supporting: (@Composable () -> Unit)? = null,
) {
    ListItem(
        content = { Text(name, maxLines = 1, overflow = TextOverflow.Ellipsis) },
        leadingContent = leading,
        supportingContent = supporting,
        trailingContent = { Symbol("chevron_right") },
        colors = colors,
        modifier = modifier.heightIn(min = 56.dp).clickable(role = Role.Button, onClick = open),
    )
}

internal fun orderedThinkingMembers(activity: List<EnsembleActivity>, participants: List<Choice>): List<EnsembleActivity> {
    val actors = activity.associateBy(EnsembleActivity::participant)
    return participants.mapNotNull { member ->
        actors[member.id]?.let { it.copy(speaker = it.speaker.ifBlank { member.name }) }
    } + activity.filter { member ->
        (member.isEnvironment || member.speaker.isNotBlank()) && participants.none { it.id == member.participant }
    }
}

@Composable
internal fun EnsembleThinking(
    activity: List<EnsembleActivity>,
    avatars: Map<String, AssetUrl>,
    images: CharacterAvatars?,
    modifier: Modifier = Modifier,
    onOpen: (() -> Unit)? = null,
    capsuleModifier: Modifier = Modifier,
) {
    val rtl = LocalLayoutDirection.current == LayoutDirection.Rtl
    val bidi = remember(rtl) { BidiFormatter.getInstance(rtl) }
    val locale = LocalConfiguration.current.locales[0]
    val formatter = remember(locale) { ListFormatter.getInstance(locale, ListFormatter.Type.UNITS, ListFormatter.Width.SHORT) }
    val motion = MaterialTheme.motionScheme
    var lastVisibleActivity by remember { mutableStateOf(activity) }
    SideEffect { if (activity.isNotEmpty()) lastVisibleActivity = activity }
    AnimatedVisibility(
        visible = activity.isNotEmpty() || onOpen != null,
        modifier = Modifier.fillMaxWidth().then(modifier),
        enter = expandVertically(motion.fastSpatialSpec(), expandFrom = Alignment.Bottom) + fadeIn(motion.fastEffectsSpec()),
        exit = shrinkVertically(motion.fastSpatialSpec(), shrinkTowards = Alignment.Bottom) + fadeOut(motion.fastEffectsSpec()),
    ) {
        val people = if (onOpen == null) activity.ifEmpty { lastVisibleActivity } else activity
        val shown = people.take(3)
        val world = stringResource(R.string.world)
        val visibleNames = shown.map { bidi.unicodeWrap(shortMemberName(if (it.isEnvironment) world else it.speaker)) }
        val names = if (locale.language == "zh" || locale.language == "ja") visibleNames.joinToString("、")
            else formatter.format(visibleNames)
        val label = stringResource(when {
            people.isEmpty() -> R.string.room_character_activity
            people.singleOrNull()?.isEnvironment == true -> R.string.room_story_advancing
            people.size == 1 -> R.string.ensemble_member_thinking
            people.size > shown.size -> R.string.ensemble_members_thinking_more
            else -> R.string.ensemble_members_thinking
        }, names)
        val colors = MaterialTheme.colorScheme
        Box(Modifier.fillMaxWidth().padding(vertical = 3.dp), contentAlignment = Alignment.Center) {
            Surface(
                modifier = capsuleModifier.testTag("ensemble-thinking").semantics(mergeDescendants = true) { liveRegion = LiveRegionMode.Polite }
                    .then(if (onOpen != null) Modifier.clickable(role = Role.Button, onClick = onOpen) else Modifier),
                shape = CircleShape,
                color = colors.surfaceContainerHigh,
                contentColor = colors.onSurfaceVariant,
            ) {
                Row(Modifier.padding(horizontal = 10.dp, vertical = 5.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Box(Modifier.sizeIn(minWidth = 22.dp, minHeight = 22.dp).testTag("ensemble-thinking-leading"),
                        contentAlignment = Alignment.Center) {
                        if (shown.isEmpty()) ActivityCapsuleIcon("groups", 18)
                        else AvatarStack(shown, avatars, images, colors.surfaceContainerHigh)
                    }
                    Text(label, Modifier.weight(1f, fill = false).testTag("ensemble-thinking-label"),
                        style = MaterialTheme.typography.labelMedium,
                        overflow = TextOverflow.Ellipsis, maxLines = 1)
                    if (onOpen != null) Box(Modifier.size(22.dp).testTag("ensemble-thinking-arrow"),
                        contentAlignment = Alignment.Center) { ActivityCapsuleIcon("expand_less", 16) }
                }
            }
        }
    }
}

@Composable
private fun ActivityCapsuleIcon(name: String, size: Int) {
    val density = LocalDensity.current.density
    CompositionLocalProvider(LocalDensity provides Density(density, fontScale = 1f)) {
        Symbol(name, size = size)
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
    minimize: Boolean = false,
    onCopilotHistory: (() -> Unit)? = null,
    onCopilotTrace: (() -> Unit)? = null,
    onShareRoom: (() -> Unit)? = null,
    shareEnabled: Boolean = true,
    pauseAction: (@Composable () -> Unit)? = null,
    details: DetailsActions? = null,
) {
    TopAppBar(
        windowInsets = appSafeInsets.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal),
        colors = chatToolbarColors(onBackground),
        title = {
            Column {
                if (minimize) CopilotTextTransition(title, label = "Copilot scene title") {
                    Text(it, maxLines = 1, overflow = TextOverflow.Ellipsis)
                } else Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis)
                if (!subtitle.isNullOrBlank()) Text(
                    subtitle,
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        },
        navigationIcon = {
            IconButton(onClick = back) {
                Symbol(
                    if (minimize) "expand_more" else "arrow_back",
                    stringResource(if (minimize) R.string.copilot_minimize else R.string.back),
                )
            }
        },
        actions = {
            val controls = buildList {
                if (pauseAction != null) add(ToolbarAction(R.string.room_pause, "pause", {}, primary = true, button = pauseAction))
                if (onCopilotHistory != null) add(ToolbarAction(R.string.copilot_history, "schedule", onCopilotHistory, primary = true))
                if (onCopilotTrace != null) add(ToolbarAction(R.string.copilot_trace, "visibility", onCopilotTrace))
                if (onSubagents != null && (!hideSubagentsWhenEmpty || subagents > 0))
                    add(ToolbarAction(R.string.subagents, "account_tree", onSubagents, button = { SubagentAction(subagents, onClick = onSubagents) }))
                if (onTrace != null) add(ToolbarAction(R.string.ensemble_member_trace, "visibility", onTrace, primary = true))
                if (details != null) add(details.toolbar)
            }
            val share = onShareRoom?.let { listOf(ToolbarAction(R.string.share_room, "share", it, enabled = shareEnabled)) }.orEmpty()
            ToolbarActions(controls, share)
        },
    )
}

@Composable
internal fun EnsembleMemberTrace(
    back: () -> Unit,
    subtitle: String?,
    snackbarHost: @Composable () -> Unit,
    load: suspend () -> List<TraceBlock>,
    details: DetailsActions?,
    workerDetails: WorkerDetailsLoader?,
    active: Boolean,
    displayAssets: DisplayAssets?,
) {
    var blocks by remember { mutableStateOf<List<TraceBlock>?>(null) }
    var failed by remember { mutableStateOf(false) }
    var attempt by remember { mutableIntStateOf(0) }
    var showSubagents by rememberSaveable { mutableStateOf(false) }
    val newestLoad by rememberUpdatedState(load)
    LaunchedEffect(active, attempt) {
        failed = false
        do {
            try {
                blocks = newestLoad()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                failed = true
                break
            }
            if (active) delay(1100)
        } while (active)
    }
    val snapshot = blocks
    val count = remember(snapshot) { subagentCount(AgentRole.Chat, snapshot.orEmpty()) }
    PageScaffold(topBar = {
        EnsembleMemberToolbar(stringResource(R.string.ensemble_member_trace), back, subtitle = subtitle,
            details = details,
            onSubagents = { showSubagents = true }, subagents = count, hideSubagentsWhenEmpty = true)
    }, snackbarHost = snackbarHost, drawBehindNavigation = true) {
        when {
            failed && snapshot == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(stringResource(R.string.ensemble_trace_load_failed))
                    TextButton(onClick = { attempt++ }) { Text(stringResource(R.string.retry)) }
                }
            }
            snapshot == null -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                LoadingStatus(stringResource(R.string.running), Modifier.padding(16.dp))
            }
            snapshot.isEmpty() -> Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                Text(stringResource(R.string.ensemble_no_trace), color = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            else -> {
                val mainTrace = remember(snapshot) { snapshot.filter { it.subagentRole == null } }
                Column(Modifier.fillMaxSize()) {
                    if (failed) {
                        TextButton(onClick = { attempt++ }) { Text(stringResource(R.string.retry)) }
                    }
                    TraceLog(
                        mainTrace,
                        expandThoughts = true,
                        modifier = Modifier.weight(1f).fillMaxWidth(),
                        displayAssets = displayAssets,
                        expandActivity = true,
                        onReplyDetails = details?.reply,
                        bottomOverlay = appSafeInsets.asPaddingValues().calculateBottomPadding(),
                    )
                }
                if (showSubagents) AgentPanel(AgentRole.Chat, snapshot, displayAssets, onClose = { showSubagents = false },
                    showExportTranscript = false, workerDetails = workerDetails)
            }
        }
    }
}
