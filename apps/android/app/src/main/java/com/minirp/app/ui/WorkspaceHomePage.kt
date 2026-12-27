package com.minirp.app.ui

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.DrawerState
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.SaveableStateHolder
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.currentStateAsState
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavHostController
import kotlinx.coroutines.launch

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun WorkspaceHomePage(
    state: ChatState,
    model: ChatViewModel,
    navigation: NavHostController,
    entry: NavBackStackEntry,
    visible: Boolean,
    isChat: Boolean,
    homePreset: HomePresetMotion,
    drawer: DrawerState,
    background: PresetBackground?,
    screens: SaveableStateHolder,
    assetDownloader: AssetDownloader,
    avatarImages: CharacterAvatars,
    environmentQuestion: RoomQuestionPrompt?,
    homeHint: (() -> Unit)?,
    chatHint: (() -> Unit)?,
    modelPicker: AgentRole?,
    pickModel: (AgentRole) -> Unit,
    archives: ArchivePicker,
    agentPage: @Composable (AgentRole, NavBackStackEntry) -> Unit,
    openPanel: (String) -> Unit,
    share: () -> Unit,
    showSubagents: () -> Unit,
    showCopilotLog: (Boolean) -> Unit,
    pauseAction: (@Composable () -> Unit)?,
    onActivityHeight: (Int) -> Unit,
    openDebug: ((String) -> Unit)?,
    onClosePreset: () -> Boolean,
    reviewUpgrade: () -> Unit,
    snackbar: @Composable () -> Unit,
) {
    val focus = LocalFocusManager.current
    val scope = rememberCoroutineScope()
    val roomLifecycle by entry.lifecycle.currentStateAsState()
    var archiveOpen by rememberSaveable(state.chatId) { mutableStateOf(false) }
    val archiveScroll = key(state.chatId) { rememberLazyListState() }
    val details = rememberDetailsActions(state.professionalMode, state.preset to state.chatId) { block, _ ->
        model.conversationDetails(if (state.ensembleChats == null) "chat" else "room", block)
    }
    val presetMotion = homePreset.takeIf { state.preset.isNotBlank() && state.chatId.isBlank() }
    val homeCovered by remember(presetMotion) {
        derivedStateOf { presetMotion?.progress == 1f }
    }
    LaunchedEffect(presetMotion, presetMotion?.presented, state.presetEditor) {
        // A load may fail after rotation has recreated the motion state.
        if (presetMotion?.presented == true && !presetMotion.closing && state.presetEditor == PresetEditorPhase.Closed)
            presetMotion.abandon()
    }
    val home: @Composable () -> Unit = {
        val isHome = state.chatId.isBlank()
        val showWallpaper = state.preset.isNotBlank() && !state.presetUpgradeRequired &&
            !(isHome && state.presetSetupPending)
        PageScaffold(
            drawBehindNavigation = true,
            wallpaper = background.takeIf { showWallpaper },
            homeWallpaper = isHome,
            blurWallpaper = state.appearance.blurBackground,
            topBar = {
                ChatToolbar(
                    state,
                    details = details,
                    chatSettings = chatSettingsAction(model, state),
                    onMenu = { scope.launch { drawer.open() } },
                    onSettings = {
                        focus.clearFocus()
                        navigation.pushPage(AppRoute.Settings, entry)
                    },
                    onPanel = {
                        if (navigation.currentBackStackEntry == entry) {
                            when (it) {
                                "preset" -> model.openPresetEditor()
                                "env" -> navigation.pushPage(AppRoute.AgentChat("env"), entry)
                                else -> openPanel(it)
                            }
                        }
                    },
                    onShareRoom = share.takeIf { state.chatId.isNotBlank() },
                    onPresetHintSeen = chatHint.takeIf { isChat },
                    onArchive = ({ archiveOpen = true }).takeIf { state.ensembleChats != null },
                    onSubagents = showSubagents.takeIf {
                        state.chatId.isNotBlank() && state.ensembleChats == null
                    },
                    subagents = remember(state.blocks) { subagentCount(AgentRole.Chat, state.blocks) },
                    onCopilotHistory = { showCopilotLog(false) }.takeIf {
                        state.copilot.enabled && state.ensembleChats == null
                    },
                    onCopilotTrace = { showCopilotLog(true) }.takeIf {
                        state.copilot.enabled && state.ensembleChats == null && state.professionalMode
                    },
                    pauseAction = pauseAction,
                )
            },
            snackbarHost = snackbar,
        ) {
            if (state.presetUpgradeRequired) PresetUpgradeHome(
                state,
                review = reviewUpgrade,
                editor = { model.openPresetEditor() },
                choose = { scope.launch { drawer.open() } },
            ) else ChatOpeningTransition(state.openingChat != null && state.roomLoading == null, state.chatId) {
                ChatPageContent(
                    state, model, screens, assetDownloader, avatarImages, environmentQuestion,
                    homeHint, modelPicker, pickModel,
                    openScene = { navigation.pushPage(AppRoute.EnsembleChat(state.chatId, it), entry) },
                    openDebug = openDebug,
                    onReplyDetails = details?.reply,
                    onActivityHeight = onActivityHeight,
                )
            }
        }
    }
    Box(Modifier.fillMaxSize()) {
        CompositionLocalProvider(
            LocalHomePresetLaunch provides { launch ->
                if (!isChat || drawer.coversPage || homePreset.presented ||
                    state.chatId.isNotBlank() || !state.canEnterPresetEditor) false
                else {
                    presetTrace("Preset editor show requested") { homePreset.show(launch) }
                    model.openPresetEditor(fromHome = true, onFailure = homePreset::abandon)
                    true
                }
            },
            LocalHomePresetAnchor provides homePreset::updateAnchor,
            LocalHomePresetTitleAlpha provides homePreset::homeTitleAlpha,
            LocalHomePresetTitleStyle provides homePreset::updateTitleStyle,
            LocalBackdropMotionEnabled provides (presetMotion?.presented != true),
        ) {
            Box(Modifier.then(
                if (presetMotion == null) Modifier else Modifier.graphicsLayer { alpha = presetMotion.homeAlpha() }
            ).then(if (homeCovered) Modifier.clearAndSetSemantics {} else Modifier)) { home() }
        }
        if (presetMotion != null) {
            HomePresetSurface(presetMotion, state.presetName,
                active = visible && !drawer.coversPage, locked = state.presetExitLocked,
                ready = state.presetEditorOpen,
                onClose = onClosePreset, onDismissed = presetMotion::hide) {
                agentPage(AgentRole.Preset, entry)
            }
        }
    }
    if (archiveOpen && roomLifecycle == Lifecycle.State.RESUMED && state.ensembleChats != null) {
        ArchivedChatPicker(load = { model.roomActions.archivedChats(state.preset, state.chatId) }, scroll = archiveScroll,
            close = { archiveOpen = false }, open = { chat ->
                navigation.pushPage(AppRoute.ArchivedChat(state.preset, state.chatId, chat.id, chat.name), entry)
            })
    }
}
