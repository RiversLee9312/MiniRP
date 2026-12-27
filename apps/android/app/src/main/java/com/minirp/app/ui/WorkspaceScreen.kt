package com.minirp.app.ui

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import androidx.compose.ui.res.stringResource
import com.minirp.app.R
import com.minirp.app.core.TurnProtection

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun WorkspaceScreen(
    state: ChatState,
    model: ChatViewModel,
    appLocale: String,
    background: PresetBackground?,
    protection: TurnProtection.State?,
    requestingNotifications: State<Boolean>,
    authorizeBackgroundTurns: (Boolean) -> Unit,
) {
    if (state.ready && protection?.prompt != null && !requestingNotifications.value) {
        BackgroundTurnsPrompt(protection.prompt, authorizeBackgroundTurns)
    }
    val navigation = rememberNavController()
    val settingPages = remember(appLocale, state.preset, state.installedPlugins, state.pluginSettings) {
        model.plugins.pageCache(appLocale, state)
    }
    val destination by navigation.currentBackStackEntryAsState()
    val active = destination?.destination
    val isChat = active?.hasRoute<AppRoute.Chat>() != false
    var panel by rememberSaveable { mutableStateOf("") }
    var copilotLog by rememberSaveable(state.chatId) { mutableStateOf<Boolean?>(null) }
    var copilotOpenedThisVisit by rememberSaveable(state.preset, state.chatId) { mutableStateOf(false) }
    var pendingCopilotHint by rememberSaveable { mutableStateOf("") }
    var roomShare by rememberSaveable(state.chatId) { mutableStateOf(false) }
    val sceneFooter = remember(state.chatId) { mutableIntStateOf(0) }
    val roomActivityHeight = remember(state.chatId) { mutableIntStateOf(0) }
    val avatarImages = remember(model, state.preset) { CharacterAvatars(state.preset, model::readPresetAvatar) }
    val focusManager = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    fun dismissKeyboard() {
        focusManager.clearFocus()
        keyboard?.hide()
    }
    fun backFrom(entry: NavBackStackEntry): () -> Unit = {
        if (navigation.popPage(entry)) dismissKeyboard()
    }
    fun showCopilotLog(trace: Boolean) {
        dismissKeyboard()
        copilotLog = trace
    }
    val environmentQuestion = state.roomQuestion?.let { question ->
        RoomQuestionPrompt(question, state.roomQuestionSpeaker) { draft, optionId -> model.roomActions.answerQuestion(question, draft, optionId) }
    }
    val roomPauseAction: (@Composable () -> Unit)? = if (state.ensembleChats != null && state.chatId.isNotBlank()) {
        { RoomPauseAction(state.roomPaused) { paused -> model.roomActions.setPaused(state.chatId, paused) } }
    } else null
    var showSubagents by rememberSaveable(state.preset, state.chatId, state.ensembleChatId) { mutableStateOf(false) }
    val isConversation = isChat || active.hasRoute<AppRoute.EnsembleChat>() || active.hasRoute<AppRoute.Copilot>()
    val homePreset = rememberHomePresetMotion(state.preset, state.chatId, state.presetEditor != PresetEditorPhase.Closed)
    val presetOpening = state.presetEditor == PresetEditorPhase.Opening && !homePreset.presented
    val activePanel = if (isConversation && state.presetEditorOpen) "preset" else panel
    TrackWorkspaceDestinations(navigation, model) { pendingCopilotHint = it }
    fun exitAgentPage(toHome: Boolean): Boolean {
        if ((homePreset.presented || model.state.value.presetEditor != PresetEditorPhase.Closed) &&
            !model.closePresetEditor()
        ) return false
        if (homePreset.presented) homePreset.hide()
        panel = ""
        val current = navigation.currentDestination
        if (current?.hasRoute<AppRoute.AgentChat>() == true || current?.hasRoute<AppRoute.HomePreset>() == true) {
            if (toHome) navigation.popBackStack<AppRoute.Chat>(inclusive = false)
            else navigation.popBackStack()
        }
        return true
    }
    fun closePanel(): Boolean = exitAgentPage(false)
    var modelPicker by rememberSaveable { mutableStateOf<AgentRole?>(null) }
    var tierPicker by rememberSaveable { mutableStateOf<AgentModelTier?>(null) }
    var language by rememberSaveable { mutableStateOf(false) }
    val screens = rememberSaveableStateHolder()
    val drawer = rememberDrawerState(DrawerValue.Closed)
    val showPresetHints = state.ready && state.preset.isNotBlank() && !state.presetSetupPending && !state.presetUpgradeRequired &&
        !state.busy && !state.preparing && activePanel.isBlank() && drawer.isClosed &&
        modelPicker == null && tierPicker == null
    val homeHint: (() -> Unit)? =
        if (showPresetHints && isChat && state.chatId.isBlank() && !state.presetHomeHintSeen)
            ({ model.markPresetHintSeen(inChat = false) }) else null
    val chatHint: (() -> Unit)? =
        if (showPresetHints && isConversation && state.chatId.isNotBlank() && !state.presetChatHintSeen)
            ({ model.markPresetHintSeen(inChat = true) }) else null
    val snackbars = remember { SnackbarHostState() }
    fun open(route: AppRoute, from: NavBackStackEntry? = null) {
        navigation.pushPage(route, from)
    }
    val upgradePrompt = rememberSaveable(state.preset) { mutableStateOf(false) }
    val reviewUpgrade = {
        if (state.canEnterPresetEditor) {
            upgradePrompt.value = !state.presetUpgradePaused
            model.openPresetEditor(onFailure = { upgradePrompt.value = false })
        }
    }
    val context = LocalContext.current
    val archives = rememberArchivePicker(model)
    ExportProgressDialog(model)
    val assetDownloader = rememberAssetDownloader(model, snackbars)
    val actions =
        remember(context, navigation) { ActionsRouter(context, { open(it) }) { language = true } }
    fun openLink(setting: PluginSetting) {
        if (setting.plugin != "base" || setting.url?.let { actions.open(it.href) } != true)
            model.plugins.openSettingLink(setting)
    }
    LaunchedEffect(actions) { for (url in model.actions) actions.open(url.href) }
    LaunchedEffect(model, snackbars) {
        for (message in model.playerMessages) snackbars.showSnackbar(message)
    }
    if (language) LegacyLanguageSheet { language = false }
    RoomPageNavigation(navigation, destination, state, model)
    fun debugCharacter(participant: String) {
        if (!state.professionalMode) return
        val direct = state.ensembleChats?.firstOrNull { it.privateParticipant == participant } ?: return
        open(AppRoute.EnsembleChat(state.chatId, direct.id, participant))
    }
    PluginPickerHost(model.picker)
    LaunchedEffect(state.error, activePanel) {
        state.error?.let {
            snackbars.showSnackbar(it)
            model.clearError()
        }
    }
    LaunchedEffect(state.archiveSaved) {
        if (state.archiveSaved) {
            snackbars.showSnackbar(context.getString(R.string.saved))
            model.clearArchiveSaved()
        }
    }
    val library: @Composable (DrawerState, Boolean) -> Unit = { sheet, presetsFirst ->
        WorkspaceLibraryDrawer(state, model, sheet, archives, presetsFirst)
    }
    BindPresetEditorRoute(navigation, destination, isConversation, state, model, homePreset)
    val agentPage: @Composable (AgentRole, NavBackStackEntry) -> Unit = { role, entry ->
        AgentPanelPage(
            role, entry, destination == entry, state, model, navigation, homePreset,
            assetDownloader, screens, modelPicker, { modelPicker = it }, archives, library, snackbars,
            ::dismissKeyboard, ::exitAgentPage, { open(AppRoute.Settings) }, upgradePrompt,
        )
    }
    WorkspaceDrawer(
        homePreset = homePreset,
        drawerState = drawer,
        gesturesEnabled = isChat && activePanel.isBlank() && !presetOpening,
        drawerContent = { library(drawer, false) },
    ) {
        Surface(Modifier.fillMaxSize()) {
            val copilotBounds = remember(state.chatId) { mutableStateOf<androidx.compose.ui.geometry.Rect?>(null) }
            var copilotSurface by remember { mutableStateOf<String?>(null) }
            val roomSnackbarHeight = remember { mutableIntStateOf(0) }
            val roomSnackbar: @Composable (NavBackStackEntry) -> Unit = { entry ->
                SnackbarHost(snackbars, Modifier.onSizeChanged {
                    if (navigation.currentBackStackEntry == entry) roomSnackbarHeight.intValue = it.height
                })
            }
            PageNavHost(
                navigation,
                startDestination = AppRoute.Chat,
                modifier = if (presetOpening) Modifier.fillMaxSize().clearAndSetSemantics {} else Modifier.fillMaxSize(),
                backEnabled = !drawer.coversPage,
                isContainer = { it.hasRoute<AppRoute.Copilot>() },
            ) {
                settingsRoutes(
                    model, { state }, navigation, snackbars, ::backFrom, ::open, ::openLink,
                    pluginPages = { settingPages },
                    exportPlugin = { archives.export(ArchiveType.Plugin, it.name, "", it.id) },
                    backgroundTurnsEnabled = { protection?.enabled == true },
                    authorizeBackgroundTurns = {
                        authorizeBackgroundTurns.takeIf { protection != null && !requestingNotifications.value }
                    },
                    pickTier = { tierPicker = it },
                    pickModel = { modelPicker = it },
                )
                page<AppRoute.AgentChat> { entry ->
                    agentPage(if (entry.toRoute<AppRoute.AgentChat>().role == "env") AgentRole.World else AgentRole.Preset, entry)
                }
                // Saved navigation state from an older version may still contain this route.
                page<AppRoute.HomePreset> { entry -> agentPage(AgentRole.Preset, entry) }
                page<AppRoute.Chat> { entry ->
                    WorkspaceHomePage(
                        state, model, navigation, entry, destination == entry, isChat, homePreset, drawer,
                        background, screens, assetDownloader, avatarImages, environmentQuestion, homeHint,
                        chatHint, modelPicker, { modelPicker = it }, archives, agentPage,
                        openPanel = { panel = it }, share = { roomShare = true },
                        showSubagents = { showSubagents = true }, showCopilotLog = ::showCopilotLog,
                        pauseAction = roomPauseAction, onActivityHeight = { roomActivityHeight.intValue = it },
                        openDebug = ::debugCharacter.takeIf { state.professionalMode }, onClosePreset = ::closePanel,
                        reviewUpgrade = reviewUpgrade,
                        snackbar = { if (activePanel.isBlank()) roomSnackbar(entry) },
                    )
                }
                copilotPage(anchor = { copilotBounds.value }) { entry, settled ->
                    CopilotConversationPage(
                        state, model, navigation, entry, destination == entry, settled, background, screens,
                        assetDownloader, avatarImages, environmentQuestion, modelPicker, { modelPicker = it },
                        backFrom(entry), ::showCopilotLog, { roomShare = true }, roomPauseAction, snackbars,
                        ::debugCharacter.takeIf { state.professionalMode },
                        onEntered = { copilotOpenedThisVisit = true },
                        markSurface = { id -> copilotSurface = id },
                        clearSurface = { id -> if (copilotSurface == id) copilotSurface = null },
                    )
                }
                page<AppRoute.ArchivedChat> { entry ->
                    val route = entry.toRoute<AppRoute.ArchivedChat>()
                    val details = rememberDetailsActions(state.professionalMode, route) { block, _ ->
                        model.conversationDetails("archive", block, route.id)
                    }
                    PageScaffold(
                        drawBehindNavigation = true,
                        topBar = { EnsembleMemberToolbar(route.name.ifBlank { stringResource(R.string.new_chat) }, backFrom(entry),
                            details = details) },
                        snackbarHost = { roomSnackbar(entry) },
                    ) {
                        if (state.preset == route.preset && state.chatId == route.room) {
                            ArchivedChatHistory(
                                load = { before -> model.roomActions.archivedHistory(route.preset, route.room, route.id, before) },
                                onReplyDetails = details?.reply,
                                loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                                displayAssets = remember(route, model, assetDownloader) {
                                    DisplayAssets(model, assetDownloader, route.preset, route.room, route.id)
                                },
                            )
                        }
                    }
                }
                page<AppRoute.EnsembleChat> { entry ->
                    EnsembleScenePage(
                        state, model, navigation, entry, destination == entry, screens, sceneFooter,
                        background, avatarImages, assetDownloader, modelPicker, { modelPicker = it },
                        backFrom(entry), { open(it, from = entry) }, { panel = it },
                        roomPauseAction, chatHint.takeUnless { isChat },
                        ::debugCharacter.takeIf { state.professionalMode }, environmentQuestion,
                        snackbar = { if (activePanel.isBlank()) roomSnackbar(entry) },
                    )
                }
                page<AppRoute.EnsembleTrace> { entry ->
                    val (room, participant) = entry.toRoute<AppRoute.EnsembleTrace>()
                    val name = state.participants.firstOrNull { it.id == participant }?.name
                    if (state.chatId == room) {
                        EnsembleMemberTrace(
                            back = backFrom(entry),
                            subtitle = name,
                            snackbarHost = { roomSnackbar(entry) },
                            load = { model.roomActions.memberTrace(room, participant) },
                            details = rememberDetailsActions(state.professionalMode, room to participant) { block, _ ->
                                model.conversationDetails("member", block, participant = participant)
                            },
                            workerDetails = model.workerDetails(state.professionalMode, participant),
                            active = state.ensembleActivity.any { it.participant == participant },
                            displayAssets = DisplayAssets(model, assetDownloader, state.preset, room),
                        )
                    }
                }
            }
            WorkspaceBubbles(model, state,
                visible = isConversation && drawer.isClosed && activePanel.isBlank() && environmentQuestion == null && !presetOpening,
                showing = if (active?.hasRoute<AppRoute.EnsembleChat>() == true) state.ensembleChatId else "",
                open = { open(AppRoute.EnsembleChat(state.chatId, it), destination) },
            )
            WorkspaceCopilotWindow(
                state, model, navigation, destination, copilotSurface,
                drawer.isClosed && activePanel.isBlank() && environmentQuestion == null && !presetOpening,
                copilotOpenedThisVisit, { copilotOpenedThisVisit = true }, pendingCopilotHint, { pendingCopilotHint = "" },
                sceneFooter.intValue, roomActivityHeight.intValue, roomSnackbarHeight.intValue, snackbars,
                onBounds = { if (!it.isEmpty) copilotBounds.value = it },
            )
            if (presetOpening) {
                LaunchedEffect(Unit) { dismissKeyboard() }
                BackHandler { if (!state.presetExitLocked) closePanel() }
                AgentSessionLoadingScreen(Modifier.pointerInput(Unit) {
                    awaitPointerEventScope { while (true) awaitPointerEvent() }
                })
            }
        }
    }
    WorkspaceConversationOverlays(
        state, model, archives, assetDownloader, roomShare, copilotLog,
        showSubagents && isConversation && activePanel.isBlank(),
        dismissShare = { roomShare = false }, dismissLog = { copilotLog = null },
        dismissSubagents = { showSubagents = false },
    )
    WorkspaceModelAssignment(
        state, model, modelPicker, tierPicker, dismiss = { modelPicker = null; tierPicker = null },
        openSettings = {
            val fromWorkspace = isChat && !homePreset.presented
            closePanel()
            if (fromWorkspace) open(AppRoute.Settings)
            open(if (state.providers.isEmpty()) AppRoute.Providers else AppRoute.Models)
        },
    )
    val inspectingWorld = destination?.takeIf { it.destination.hasRoute<AppRoute.AgentChat>() }
        ?.toRoute<AppRoute.AgentChat>()?.role == "env"
    if (state.ensembleChats != null && state.chatId.isNotBlank() && !inspectingWorld) {
        RoomNetworkScreen(state.roomNetwork, model.roomActions::retryNetwork) { model.chooseChat(state.preset) }
    }
}
