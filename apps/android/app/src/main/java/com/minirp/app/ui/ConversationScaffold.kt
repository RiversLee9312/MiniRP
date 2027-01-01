package com.minirp.app.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.Hyphens
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.minirp.app.R

@Composable
internal fun displayConversationTitle(name: String, untitledBranch: Boolean, fallback: Int): String {
    if (name.isNotBlank()) return name
    val placeholder = stringResource(fallback)
    return if (untitledBranch) stringResource(R.string.branch_title, placeholder) else placeholder
}

internal fun conversationFallback(ensemble: Boolean): Int = if (ensemble) R.string.new_room else R.string.new_chat

internal val ChatState.roomTitleFallback: Int
    get() = conversationFallback(roomEnsemble ?: (ensembleChats != null))

@Composable
internal fun WorkspaceDrawer(
    homePreset: HomePresetMotion,
    drawerState: DrawerState,
    gesturesEnabled: Boolean,
    drawerContent: @Composable () -> Unit,
    content: @Composable () -> Unit,
) {
    MiniRPDrawer(drawerState, gesturesEnabled && !homePreset.presented, drawerContent, content = content)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ChatToolbar(
    state: ChatState,
    onMenu: () -> Unit,
    onSettings: () -> Unit,
    onPanel: (String) -> Unit,
    onBack: (() -> Unit)? = null,
    conversationTitle: String? = null,
    onPresetHintSeen: (() -> Unit)? = null,
    onExportTranscript: (() -> Unit)? = null,
    onShareRoom: (() -> Unit)? = null,
    onArchive: (() -> Unit)? = null,
    onSubagents: (() -> Unit)? = null,
    subagents: Int = 0,
    onLeave: (() -> Unit)? = null,
    leaveEnabled: Boolean = true,
    onPresenceNote: (() -> Unit)? = null,
    onTrace: (() -> Unit)? = null,
    onCopilotHistory: (() -> Unit)? = null,
    onCopilotTrace: (() -> Unit)? = null,
    pauseAction: (@Composable () -> Unit)? = null,
    details: DetailsActions? = null,
    chatSettings: ToolbarAction? = null,
) {
    val hasChat = state.chatId.isNotEmpty()
    ConversationTopBar(
        title = {
            if (hasChat) {
                Text(
                    displayConversationTitle(
                        conversationTitle ?: state.chatName,
                        conversationTitle == null && state.untitledBranch,
                        if (conversationTitle != null) R.string.new_chat else state.roomTitleFallback,
                    ),
                    modifier =
                        Modifier.clickable(
                            enabled = chatSettings?.enabled == true,
                            onClickLabel = stringResource(R.string.chat_settings),
                            onClick = { chatSettings?.select?.invoke() },
                        ).heightIn(min = if (chatSettings?.enabled == true) 48.dp else 0.dp)
                            .wrapContentHeight(Alignment.CenterVertically).semantics { heading() },
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        },
        navigationIcon = {
            IconButton(onClick = onBack ?: onMenu) {
                if (onBack == null) Symbol("menu", stringResource(R.string.open_menu))
                else Symbol("arrow_back", stringResource(R.string.back))
            }
        },
        actions = {
            val directActions = buildList {
                if (onCopilotHistory != null) add(ToolbarAction(R.string.copilot_history, "schedule", onCopilotHistory, primary = true))
                if (onCopilotTrace != null) add(ToolbarAction(R.string.copilot_trace, "visibility", onCopilotTrace))
                if (pauseAction != null) add(ToolbarAction(R.string.room_pause, "pause", {}, primary = true, button = pauseAction))
                if (onSubagents != null) add(ToolbarAction(R.string.subagents, "account_tree", onSubagents, count = subagents,
                    button = { SubagentAction(subagents, onClick = onSubagents) }))
                if (onTrace != null) add(ToolbarAction(R.string.ensemble_member_trace, "visibility", onTrace, primary = true))
                if (onLeave != null) add(ToolbarAction(R.string.ensemble_leave_chat, "logout", onLeave, primary = true, enabled = leaveEnabled,
                    button = {
                        IconButton(onClick = onLeave, enabled = leaveEnabled, modifier = Modifier.testTag("ensemble-leave-chat")) {
                            Symbol("logout", stringResource(R.string.ensemble_leave_chat))
                        }
                    }))
                add(ToolbarAction(R.string.settings, "settings", onSettings, primary = none(ToolbarAction::primary)))
            }
            val overflow = if (!hasChat) emptyList() else buildList {
                if (details != null) add(details.toolbar)
                if (chatSettings != null) add(chatSettings)
                if (onShareRoom != null) add(ToolbarAction(R.string.share_room, "share", onShareRoom, enabled = !state.archiveBusy && !state.preparing))
                add(ToolbarAction(R.string.world, "public", { onPanel("env") }))
                add(ToolbarAction(R.string.preset, "auto_stories", { onPanel("preset") }))
                if (onExportTranscript != null) add(ToolbarAction(R.string.export_transcript, "share", onExportTranscript,
                    enabled = state.canExportTranscript))
                if (onPresenceNote != null) add(ToolbarAction(R.string.ensemble_presence_note, "edit", onPresenceNote))
                if (onArchive != null) add(ToolbarAction(R.string.ensemble_archived_chats, "archive", onArchive))
            }
            ToolbarActions(directActions, overflow, onPresetHintSeen)
        },
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun AppTopBar(
    title: @Composable () -> Unit,
    navigationIcon: @Composable () -> Unit = {},
    actions: @Composable RowScope.() -> Unit = {},
    windowInsets: WindowInsets = appSafeInsets.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal),
    colors: TopAppBarColors = TopAppBarDefaults.topAppBarColors(),
) {
    TopAppBar(
        title = { Box(Modifier.padding(vertical = 4.dp)) { title() } },
        navigationIcon = navigationIcon,
        actions = actions,
        expandedHeight = TopAppBarDefaults.TopAppBarExpandedHeight,
        windowInsets = windowInsets,
        colors = colors,
    )
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ConversationTopBar(
    title: @Composable () -> Unit,
    navigationIcon: @Composable () -> Unit = {},
    actions: @Composable RowScope.() -> Unit = {},
    windowInsets: WindowInsets = appSafeInsets.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal),
    ink: Color = conversationHeaderInk(),
) {
    AppTopBar(
        windowInsets = windowInsets,
        colors = TopAppBarDefaults.topAppBarColors(
            containerColor = Color.Transparent,
            scrolledContainerColor = Color.Transparent,
            navigationIconContentColor = ink,
            titleContentColor = ink,
            actionIconContentColor = ink,
        ),
        title = title, navigationIcon = navigationIcon, actions = actions,
    )
}

private val LocalConversationHeaderInk = compositionLocalOf<Color?> { null }

@Composable
internal fun conversationHeaderInk(): Color = LocalConversationHeaderInk.current ?: MaterialTheme.colorScheme.onBackground

@Composable
internal fun ConversationSheetTopBar(
    title: String, back: (() -> Unit)?, close: () -> Unit,
    actions: @Composable RowScope.() -> Unit,
) {
    ConversationTopBar(
        title = { Text(title, Modifier.semantics { heading() }, maxLines = 1, overflow = TextOverflow.Ellipsis) },
        navigationIcon = {
            if (back != null) IconButton(onClick = back) { Symbol("arrow_back", stringResource(R.string.back)) }
        },
        actions = {
            actions()
            if (back == null) IconButton(onClick = close) { Symbol("close", stringResource(R.string.close)) }
        },
        // FullSheetFrame already consumes the modal window insets.
        windowInsets = WindowInsets(0, 0, 0, 0),
    )
}

internal val LocalConversationFooter = staticCompositionLocalOf<MutableIntState?> { null }
internal val LocalWallpaperTraceEdge = staticCompositionLocalOf<MutableState<(() -> Int)?>?> { null }

@Composable
internal fun PageScaffold(
    topBar: @Composable () -> Unit,
    snackbarHost: @Composable () -> Unit,
    drawBehindNavigation: Boolean = false,
    sharedFooter: MutableIntState? = null,
    wallpaper: PresetBackground? = null,
    homeWallpaper: Boolean = false,
    blurWallpaper: Boolean = true,
    content: @Composable () -> Unit,
) {
    val insets = appSafeInsets
    val bottomInsets = appSafeInsets.only(WindowInsetsSides.Bottom)
    val ownFooter = remember { mutableIntStateOf(0) }
    val footer = sharedFooter ?: ownFooter
    val density = LocalDensity.current
    val traceEdge = remember { mutableStateOf<(() -> Int)?>(null) }
    val hideTopBar = drawBehindNavigation && hideConversationToolbarForKeyboard()
    Scaffold(
        topBar = { if (!hideTopBar) topBar() },
        snackbarHost = {
            val height = with(LocalDensity.current) { footer.intValue.toDp() }
            val clearance = if (drawBehindNavigation) Modifier.padding(bottom = height)
                .consumeWindowInsets(PaddingValues(bottom = height)).windowInsetsPadding(bottomInsets) else Modifier
            Box(clearance.testTag("page-snackbar")) {
                snackbarHost()
            }
        },
        contentWindowInsets = if (drawBehindNavigation)
            insets.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal)
        else insets.union(WindowInsets.ime.only(WindowInsetsSides.Bottom)),
    ) { padding ->
        Box(Modifier.fillMaxSize()) {
            val contrast = if (wallpaper != null && homeWallpaper) remember(wallpaper) { HomeWallpaperContrast() } else null
            PresetBackdrop(
                wallpaper, conversation = !homeWallpaper, blur = blurWallpaper,
                modifier = Modifier.matchParentSize(), contrast = contrast,
                headingEdge = { with(density) { padding.calculateTopPadding().toPx() } + (traceEdge.value?.invoke() ?: 0) },
            )
            Box(Modifier.fillMaxSize().padding(padding).consumeWindowInsets(padding)) {
                CompositionLocalProvider(
                    LocalConversationFooter provides footer,
                    LocalHomeWallpaperContrast provides contrast,
                    LocalWallpaperTraceEdge provides traceEdge.takeIf { wallpaper != null },
                ) { content() }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun FullSheet(
    title: String,
    onDismiss: () -> Unit,
    heightLimit: Dp = Dp.Unspecified,
    content: @Composable ColumnScope.() -> Unit,
) {
    FullSheetFrame(onDismiss, heightLimit = heightLimit) { close ->
        SheetHeading(title, null, {}, close)
        content()
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun FullSheetFrame(
    onDismiss: () -> Unit,
    dismissOnBack: Boolean = true,
    heightLimit: Dp = Dp.Unspecified,
    content: @Composable ColumnScope.(() -> Unit) -> Unit,
) {
    AppModalSheet(
        onDismiss = onDismiss,
        dismissOnBack = dismissOnBack,
        contentWindowInsets = { appSafeInsets.union(WindowInsets.ime.only(WindowInsetsSides.Bottom)) },
    ) { close ->
        Column(Modifier.heightIn(max = heightLimit).fillMaxSize()) {
            CompositionLocalProvider(
                LocalConversationHeaderInk provides LocalContentColor.current,
                LocalWallpaperTraceEdge provides null,
            ) {
                content(close)
            }
        }
    }
}

@Composable
internal fun SheetHeading(
    title: String,
    onBack: (() -> Unit)?,
    actions: @Composable () -> Unit,
    close: () -> Unit,
    titleMaxLines: Int = 2,
) {
    ConversationTopBar(
        title = {
            val large = largeSettingsText()
            val style = if (large) MaterialTheme.typography.titleMedium else LocalTextStyle.current
            Text(title, Modifier.semantics { heading() }, style = style.copy(hyphens = Hyphens.Auto),
                maxLines = if (large) maxOf(3, titleMaxLines) else titleMaxLines, overflow = TextOverflow.Ellipsis)
        },
        navigationIcon = {
            if (onBack != null) IconButton(onClick = onBack) { Symbol("arrow_back", stringResource(R.string.back)) }
        },
        actions = {
            actions()
            if (onBack == null) IconButton(onClick = close) { Symbol("close", stringResource(R.string.close)) }
        },
        windowInsets = WindowInsets(0, 0, 0, 0),
        ink = LocalContentColor.current,
    )
}
