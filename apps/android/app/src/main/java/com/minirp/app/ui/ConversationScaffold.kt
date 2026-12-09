package com.minirp.app.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.minirp.app.R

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
    onRename: () -> Unit,
    onPanel: (String) -> Unit,
    onBack: (() -> Unit)? = null,
    conversationTitle: String? = null,
    onPresetHintSeen: (() -> Unit)? = null,
    onExportTranscript: (() -> Unit)? = null,
    onShareRoom: (() -> Unit)? = null,
    onBackground: Boolean = false,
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
) {
    val hasChat = state.chatId.isNotEmpty()
    TopAppBar(
        colors = chatToolbarColors(onBackground),
        title = {
            if (hasChat) {
                Text(
                    conversationTitle
                        ?: state.chatName.ifBlank {
                            stringResource(
                                if (state.ensembleChats == null) R.string.new_chat
                                else R.string.new_room
                            )
                        },
                    modifier =
                        Modifier.clickable(
                            enabled = !state.busy && conversationTitle == null,
                            onClickLabel = stringResource(R.string.rename),
                            onClick = onRename,
                        ),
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
                if (onSubagents != null) add(ToolbarAction(R.string.subagents, "smart_toy", onSubagents, count = subagents,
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
                if (onShareRoom != null) add(ToolbarAction(R.string.share_room, "share", onShareRoom, enabled = !state.archiveBusy && !state.preparing))
                add(ToolbarAction(R.string.world, "language", { onPanel("env") }))
                add(ToolbarAction(R.string.preset, "smart_toy", { onPanel("preset") }))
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
internal fun chatToolbarColors(onBackground: Boolean): TopAppBarColors {
    if (!onBackground) return TopAppBarDefaults.topAppBarColors()
    val scheme = MaterialTheme.colorScheme
    return TopAppBarDefaults.topAppBarColors(
        containerColor = scheme.primaryContainer,
        scrolledContainerColor = scheme.primaryContainer,
        navigationIconContentColor = scheme.onPrimaryContainer,
        titleContentColor = scheme.onPrimaryContainer,
        actionIconContentColor = scheme.onPrimaryContainer,
    )
}

internal val LocalConversationFooter = staticCompositionLocalOf<MutableIntState?> { null }

@Composable
internal fun PageScaffold(
    topBar: @Composable () -> Unit,
    snackbarHost: @Composable () -> Unit,
    drawBehindNavigation: Boolean = false,
    toolbarOnBackground: Boolean = false,
    sharedFooter: MutableIntState? = null,
    content: @Composable () -> Unit,
) {
    val insets = ScaffoldDefaults.contentWindowInsets
    val bottomInsets = WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom)
    val ownFooter = remember { mutableIntStateOf(0) }
    val footer = sharedFooter ?: ownFooter
    Scaffold(
        topBar = topBar,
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
        Box(Modifier.fillMaxSize().padding(padding).consumeWindowInsets(padding)) {
            val bar = chatToolbarColors(toolbarOnBackground)
            CompositionLocalProvider(
                LocalTraceBarColors provides TraceBarColors(bar.containerColor, bar.titleContentColor),
                LocalConversationFooter provides footer,
            ) { content() }
        }
    }
}

@Composable
internal fun TitleDialog(
    state: ChatState,
    onDismiss: () -> Unit,
    onSave: (String) -> Unit,
    onGenerate: () -> Unit,
) {
    var title by rememberSaveable(state.chatId) { mutableStateOf(state.chatName) }
    val caption = if (state.ensembleChats == null) R.string.chat_name else R.string.rename
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(caption)) },
        text = {
            Column {
                OutlinedTextField(
                    title,
                    { title = it.take(140) },
                    Modifier.fillMaxWidth(),
                    singleLine = true,
                    label = { Text(stringResource(caption)) },
                )
                TextButton(
                    onClick = onGenerate,
                    enabled =
                        state.assigned(AgentRole.World) != null &&
                            (state.ensembleChats != null || state.blocks.any { it.user && it.role == AgentRole.Chat }),
                ) {
                    Text(stringResource(R.string.generate_title))
                }
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) }
        },
        confirmButton = {
            Button(
                onClick = { onSave(title) },
                enabled = title.isNotBlank() && title.trim() != state.chatName,
            ) {
                Text(stringResource(R.string.save))
            }
        },
    )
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
        contentWindowInsets = { WindowInsets.safeDrawing },
    ) { close ->
        Column(Modifier.heightIn(max = heightLimit).fillMaxSize()) {
            CompositionLocalProvider(
                LocalTraceBarColors provides TraceBarColors(BottomSheetDefaults.ContainerColor, LocalContentColor.current),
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
    titleMaxLines: Int = 1,
) {
    Row(
        Modifier.fillMaxWidth().padding(start = if (onBack == null) 12.dp else 4.dp, end = 8.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        if (onBack != null) {
            IconButton(onClick = onBack) {
                Symbol("arrow_back", stringResource(R.string.back))
            }
        }
        Text(
            title,
            Modifier.weight(1f).padding(start = if (onBack == null) 8.dp else 0.dp).semantics { heading() },
            style = MaterialTheme.typography.headlineSmall,
            maxLines = titleMaxLines,
            overflow = TextOverflow.Ellipsis,
        )
        actions()
        if (onBack == null) {
            IconButton(onClick = close) {
                Symbol("close", stringResource(R.string.close))
            }
        }
    }
}
