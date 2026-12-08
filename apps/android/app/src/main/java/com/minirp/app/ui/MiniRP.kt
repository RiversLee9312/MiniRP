package com.minirp.app.ui

import android.content.ComponentName
import android.content.Intent
import android.content.ServiceConnection
import android.os.IBinder
import com.minirp.app.core.TurnForegroundService
import android.Manifest
import android.content.pm.PackageManager
import android.widget.FrameLayout
import android.widget.Toast
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModel
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.compose.currentStateAsState
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.NavController
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import com.minirp.app.R
import com.minirp.app.core.TurnProtection
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable

internal sealed interface AppRoute {
    @Serializable data class AgentChat(val role: String) : AppRoute
    @Serializable data class HomePreset(val x: Float, val y: Float, val width: Float, val height: Float) : AppRoute
    @Serializable data object Chat : AppRoute

    @Serializable data class Copilot(val room: String) : AppRoute

    @Serializable data class EnsembleChat(val room: String, val id: String, val privateParticipant: String = "") : AppRoute

    @Serializable data class EnsembleTrace(val room: String, val participant: String) : AppRoute

    @Serializable data class ArchivedChat(val preset: String, val room: String, val id: String, val name: String) : AppRoute

    @Serializable data object Settings : AppRoute

    @Serializable data object Providers : AppRoute
    @Serializable data class Provider(val id: String? = null) : AppRoute

    @Serializable data object Models : AppRoute
    @Serializable data object Agents : AppRoute

    @Serializable data object Research : AppRoute

    @Serializable data object BackgroundTurns : AppRoute

    @Serializable data object Plugins : AppRoute

    @Serializable data class PluginDetails(val id: String) : AppRoute

    @Serializable data class PluginPage(val plugin: String, val key: String) : AppRoute
}

private class EnsembleChatPreview : ViewModel() {
    var transcript: Pair<String, List<TraceBlock>>? = null
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MiniRP(model: ChatViewModel, darkTheme: Boolean = isSystemInDarkTheme()) {
    val serviceContext = LocalContext.current.applicationContext
    androidx.lifecycle.compose.LifecycleStartEffect(model, serviceContext) {
        var started = true
        var controller: TurnForegroundService.RunController? = null
        val connection = object : ServiceConnection {
            override fun onServiceConnected(name: ComponentName, binder: IBinder) {
                if (!started) return
                controller = binder as TurnForegroundService.RunController
                controller?.attach(this, model::setAgentForeground)
            }
            override fun onServiceDisconnected(name: ComponentName) {
                controller?.detach(this)
                controller = null
            }
        }
        val bound = serviceContext.bindService(
            Intent(serviceContext, TurnForegroundService::class.java), connection, android.content.Context.BIND_AUTO_CREATE,
        )
        onStopOrDispose {
            started = false
            controller?.detach(connection)
            if (bound) serviceContext.unbindService(connection)
        }
    }
    val state by model.state.collectAsStateWithLifecycle()
    val appLocale = LocalConfiguration.current.locales[0].toLanguageTag()
    LaunchedEffect(model, appLocale) { model.refreshPluginLocale(appLocale) }
    val protection = model.turnProtection?.state?.collectAsStateWithLifecycle()?.value
    val permissionContext = LocalContext.current
    var requestingNotifications by rememberSaveable { mutableStateOf(false) }
    val requestNotifications = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {
        requestingNotifications = false
        model.authorizeBackgroundTurns(it)
    }
    val authorizeBackgroundTurns: (Boolean) -> Unit = { enabled ->
        if (enabled && Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(permissionContext, Manifest.permission.POST_NOTIFICATIONS) !=
                PackageManager.PERMISSION_GRANTED
        ) {
            requestingNotifications = true
            requestNotifications.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else {
            model.authorizeBackgroundTurns(enabled)
        }
    }
    val view = LocalView.current
    DisposableEffect(model, view) {
        model.setPreviewWindow(view.rootView.findViewById<FrameLayout>(android.R.id.content))
        onDispose { model.setPreviewWindow(null) }
    }
    val background = rememberPresetBackground(model, state)
    WorkspaceEntry(
        showOnboarding = state.showOnboarding,
        darkTheme = darkTheme,
        seedColor = state.appearance.themeColor?.let(::Color) ?: background?.seedColor,
    ) { onboarding ->
        if (onboarding) {
            FirstRunGuide(state, model, authorizeBackgroundTurns.takeIf { protection != null })
            return@WorkspaceEntry
        }
        if (state.ready && protection?.prompt != null && !requestingNotifications) {
            BackgroundTurnsPrompt(protection.prompt, authorizeBackgroundTurns)
        }
        val navigation = rememberNavController()
        val settingPages = remember(appLocale, state.preset, state.installedPlugins, state.pluginSettings) {
            android.util.LruCache<Pair<String, String>, PluginSetting>(8)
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
            RoomQuestionPrompt(question, state.roomQuestionSpeaker) { draft, option -> model.answerRoomQuestion(question, draft, option) }
        }
        val roomPauseAction: (@Composable () -> Unit)? = if (state.ensembleChats != null && state.chatId.isNotBlank()) {
            { RoomPauseAction(state.roomPaused) { paused -> model.setRoomPaused(state.chatId, paused) } }
        } else null
        var showSubagents by rememberSaveable(state.preset, state.chatId, state.ensembleChatId) { mutableStateOf(false) }
        val isConversation = isChat || active.hasRoute<AppRoute.EnsembleChat>() || active.hasRoute<AppRoute.Copilot>()
        val homePreset = remember(state.preset, state.chatId) { HomePresetMotion() }
        val activePanel = if (isConversation && state.presetEditorOpen) "preset" else panel
        DisposableEffect(navigation, model) {
            var previous = navigation.currentBackStackEntry
            var copilotParent = navigation.previousBackStackEntry?.id
            val listener = NavController.OnDestinationChangedListener { controller, current, _ ->
                val leavingPreset = previous?.let { entry ->
                    entry.destination.hasRoute<AppRoute.HomePreset>() ||
                        entry.destination.hasRoute<AppRoute.AgentChat>() && entry.toRoute<AppRoute.AgentChat>().role == "preset"
                } == true
                val currentEntry = controller.currentBackStackEntry
                val previousCamera = previous?.takeIf { it.destination.hasRoute<AppRoute.Copilot>() }
                if (previousCamera != null && copilotParent != null && copilotParent == currentEntry?.id) {
                    val room = previousCamera.toRoute<AppRoute.Copilot>().room
                    val live = model.state.value
                    if (live.chatId == room && live.copilot.enabled && !live.copilotMinimizeHintSeen) {
                        pendingCopilotHint = room
                    }
                }
                if (current.hasRoute<AppRoute.Copilot>()) copilotParent = controller.previousBackStackEntry?.id
                previous = currentEntry
                if (leavingPreset && (current.hasRoute<AppRoute.Chat>() || current.hasRoute<AppRoute.EnsembleChat>() || current.hasRoute<AppRoute.Copilot>()) &&
                    model.state.value.presetEditorOpen) {
                    model.closePresetEditor()
                }
            }
            navigation.addOnDestinationChangedListener(listener)
            onDispose { navigation.removeOnDestinationChangedListener(listener) }
        }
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
        var editTitle by rememberSaveable { mutableStateOf(false) }
        var modelPicker by rememberSaveable { mutableStateOf<AgentRole?>(null) }
        var tierPicker by rememberSaveable { mutableStateOf<AgentModelTier?>(null) }
        var language by rememberSaveable { mutableStateOf(false) }
        val screens = rememberSaveableStateHolder()
        val drawer = rememberDrawerState(DrawerValue.Closed)
        val showPresetHints = state.ready && state.preset.isNotBlank() && !state.presetSetupPending &&
            !state.busy && !state.preparing && activePanel.isBlank() && drawer.isClosed &&
            modelPicker == null && tierPicker == null && !editTitle
        val homeHint: (() -> Unit)? =
            if (showPresetHints && isChat && state.chatId.isBlank() && !state.presetHomeHintSeen)
                ({ model.markPresetHintSeen(inChat = false) }) else null
        val chatHint: (() -> Unit)? =
            if (showPresetHints && isConversation && state.chatId.isNotBlank() && !state.presetChatHintSeen)
                ({ model.markPresetHintSeen(inChat = true) }) else null
        val scope = rememberCoroutineScope()
        val snackbars = remember { SnackbarHostState() }
        fun open(route: AppRoute, from: NavBackStackEntry? = null) {
            navigation.pushPage(route, from)
        }
        val context = LocalContext.current
        val archives = rememberArchivePicker(model)
        val assetDownloader = rememberAssetDownloader(model, snackbars)
        val actions =
            remember(context, navigation) { ActionsRouter(context, { open(it) }) { language = true } }
        fun openLink(setting: PluginSetting) {
            if (setting.plugin != "base" || !actions.open(setting.url))
                model.openSettingLink(setting)
        }
        LaunchedEffect(actions) { for (url in model.actions) actions.open(url) }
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
            fun canNavigate() = !presetsFirst || !model.state.value.presetWorking
            ConversationDrawer(
                state,
                model,
                sheet,
                sheet.currentValue == DrawerValue.Open,
                onSelect = { preset, id ->
                    scope.launch {
                        sheet.close()
                        if (!presetsFirst && canNavigate()) model.chooseChat(preset, id)
                    }
                },
                onSelectPreset = { preset ->
                    scope.launch {
                        sheet.close()
                        if (canNavigate()) model.selectPreset(preset)
                    }
                },
                onCreateConversation = { preset, ensemble ->
                    scope.launch {
                        sheet.close()
                        if (!presetsFirst && canNavigate()) {
                            if (ensemble) model.createEnsembleRoom(preset) else model.createChat(preset)
                        }
                    }
                },
                onCreatePreset = {
                    scope.launch {
                        sheet.close()
                        if (canNavigate()) model.openPresetEditor(create = true)
                    }
                },
                onArchiveExport = { type, name, preset, id ->
                    scope.launch {
                        sheet.close()
                        if (canNavigate()) archives.export(type, name, preset, id)
                    }
                },
                onArchiveImport = { type ->
                    scope.launch {
                        sheet.close()
                        if (canNavigate()) archives.importArchive(type)
                    }
                },
                presetsFirst = presetsFirst,
            )
        }
        LaunchedEffect(state.presetEditor, state.ready, destination) {
            if (!state.ready || destination == null) return@LaunchedEffect
            if (state.presetEditorOpen && isConversation && !homePreset.presented) {
                val entry = destination ?: return@LaunchedEffect
                entry.lifecycle.currentStateFlow.first { it.isAtLeast(Lifecycle.State.RESUMED) }
                if (model.state.value.presetEditorOpen) open(AppRoute.AgentChat("preset"), from = entry)
            } else if (state.presetEditor == PresetEditorPhase.Closed &&
                (active?.hasRoute<AppRoute.HomePreset>() == true ||
                    destination?.takeIf { it.destination.hasRoute<AppRoute.AgentChat>() }?.toRoute<AppRoute.AgentChat>()?.role == "preset")) {
                destination?.let(navigation::popPage)
            }
        }
        val agentPage: @Composable (AgentRole, NavBackStackEntry, Boolean) -> Unit = { role, entry, showTranscript ->
            val homeMotion = homePreset.takeIf { role == AgentRole.Preset && entry.destination.hasRoute<AppRoute.Chat>() }
            val activePage = destination == entry && (homeMotion == null || homeMotion.presented && !homeMotion.closing)
            fun closeEditor(toHome: Boolean = false): Boolean {
                if (navigation.currentBackStackEntry != entry) return false
                if (homeMotion == null) return exitAgentPage(toHome)
                if (model.state.value.presetExitLocked) return false
                dismissKeyboard()
                return homeMotion.requestClose()
            }
            val session = if (role == AgentRole.Preset) state.preset else state.chatId
            val assets = remember(model, assetDownloader, state.preset, state.chatId, role) {
                DisplayAssets(model, assetDownloader, state.preset, if (role == AgentRole.Preset) "" else state.chatId)
            }
            val presetActions = if (role == AgentRole.Preset) remember(model, context, session, entry) {
                OpenUiInteractions(
                    reply = { _, _, _ -> false },
                    restore = { id -> model.openUiDraft(session, id) },
                    save = { id, value -> model.saveOpenUiDraft(session, id, value) },
                    hostAction = hostAction@{ id, _ ->
                        if (navigation.currentBackStackEntry != entry) return@hostAction false
                        val result = model.presetCardReturnStatus(session, id)
                        val message = when (result) {
                            PresetHomeResult.SetupPending -> R.string.preset_return_home_setup_pending
                            PresetHomeResult.Working -> R.string.preset_return_home_working
                            else -> null
                        }
                        if (message != null) Toast.makeText(context, message, Toast.LENGTH_SHORT).show()
                        if (result == PresetHomeResult.Available && closeEditor(toHome = true)) {
                            // The toolbar and the card pop the same navigation entry.
                            // Reloading an already visible home would replace the
                            // conversation while the container is still shrinking.
                            if (model.state.value.chatId.isNotBlank()) {
                                model.chooseChat(session)
                            }
                            true
                        } else false
                    },
                )
            } else null
            val renderConversation: @Composable (Modifier) -> Unit = { modifier ->
                if (homeMotion?.composerMounted == false) Spacer(modifier)
                else screens.SaveableStateProvider("${role.id}:$session") {
                    val draft = if (role == AgentRole.Preset) state.presetBranchDraft else state.branchDraft?.takeIf { it.agent == role }
                    AgentConversation(
                        state,
                        role,
                        modifier,
                        model::cancel,
                        { draft ->
                            if (!draft.system && draft.text.trim() == "/close" &&
                                draft.files.isEmpty() && draft.quotes.isEmpty()
                            ) {
                                navigation.currentBackStackEntry == entry && closeEditor()
                            } else model.sendFromPanel(role, draft)
                        },
                        { modelPicker = it },
                        onBranch = { model.branch(it, agent = role) },
                        onBranchReply = { model.branch(it, afterReply = true, agent = role) },
                        loadThumbnail = { model.thumbnail(role, it) },
                        displayAssets = assets,
                        openUi = presetActions,
                        onRetryPresetInterview = model::retryPresetInterview,
                        onRetryRun = { model.retryRun(role) },
                        onRetryNetwork = (model::retryRoomNetwork).takeIf {
                            role == AgentRole.World
                        },
                        editorDraft = rememberAgentEditorDraft(draft),
                        modelPicker = modelPicker,
                        showTranscript = showTranscript,
                    )
                }
            }
            key(role, session) {
                AgentPanel(
                    role,
                    if (showTranscript) state.blocks else emptyList(),
                    assets,
                    { if (navigation.currentBackStackEntry == entry) closeEditor() },
                    active = activePage,
                    locked = role == AgentRole.Preset && state.presetExitLocked,
                    canSwitchPreset = role != AgentRole.Preset || !state.presetWorking,
                    canExportTranscript = state.canExportTranscript && session.isNotBlank(),
                    showExportTranscript = role != AgentRole.World || state.ensembleChats == null,
                    onExportTranscript = { name, run ->
                        if (role == AgentRole.Preset) {
                            val targetRole = if (run.isEmpty()) AgentRole.Preset else AgentRole.Plugin
                            archives.exportTranscript(name.ifBlank { state.presetName },
                                TranscriptTarget(state.preset, targetRole, run = run))
                        } else {
                            archives.exportTranscript(state.chatName,
                                TranscriptTarget(state.preset, AgentRole.World, state.chatId))
                        }
                    },
                    onSettings = { open(AppRoute.Settings) },
                    library = { library(it, true) },
                    snackbarHost = { if (homeMotion?.presented != false) SnackbarHost(snackbars) },
                    conversation = renderConversation,
                )
            }
        }
        WorkspaceDrawer(
            homePreset = homePreset,
            drawerState = drawer,
            gesturesEnabled = isChat && activePanel.isBlank(),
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
                    modifier = Modifier.fillMaxSize(),
                    backEnabled = !drawer.coversPage,
                    isContainer = { it.hasRoute<AppRoute.Copilot>() },
                ) {
                    page<AppRoute.Settings> { entry ->
                        SettingsPage(stringResource(R.string.settings), backFrom(entry), snackbars) {
                            DeclaredSettingsScreen(
                                state.pluginSettings.filter { it.plugin == "base" },
                                state,
                                model,
                                onPage = { open(it, from = entry) },
                                onLink = {
                                    if (navigation.currentBackStackEntry == entry) openLink(it)
                                },
                            )
                        }
                    }
                    page<AppRoute.Providers> { entry ->
                        var help by rememberSaveable { mutableStateOf(false) }
                        SettingsPage(stringResource(R.string.providers), backFrom(entry), snackbars,
                            actions = { HelpIconButton { help = true } }) {
                            ProvidersScreen(state, Modifier.fillMaxSize()) { open(AppRoute.Provider(it), from = entry) }
                        }
                        if (help) SetupHelpDialog { help = false }
                    }
                    page<AppRoute.Provider> { entry ->
                        val back = backFrom(entry)
                        val id = remember(entry) { entry.toRoute<AppRoute.Provider>().id }
                        val initial = remember(id, state.providers) { state.providers.firstOrNull { it.id == id } }
                        val draft = remember(id) { ProviderConfig() }
                        SettingsPage(stringResource(if (id == null) R.string.add_provider else R.string.edit_provider), back, snackbars) {
                            ProviderEditor(initial ?: draft, state.catalog,
                                onSave = {
                                    if (navigation.currentBackStackEntry == entry) {
                                        model.saveProvider(it)
                                        back()
                                    }
                                },
                                onDelete = initial?.let { provider -> {
                                    if (navigation.currentBackStackEntry == entry) {
                                        model.deleteProvider(provider.id)
                                        back()
                                    }
                                } },
                                onDismiss = back, asPage = true)
                        }
                    }
                    page<AppRoute.Research> { entry ->
                        val back = backFrom(entry)
                        SettingsPage(stringResource(R.string.providers), back, snackbars) {
                            ResearchSettingsScreen(state.research) {
                                if (navigation.currentBackStackEntry == entry) {
                                    model.researchSettings(it)
                                    back()
                                }
                            }
                        }
                    }
                    page<AppRoute.BackgroundTurns> { entry ->
                        SettingsPage(stringResource(R.string.background_turns), backFrom(entry), snackbars) {
                            BackgroundTurnsSettingsScreen(
                                protection?.enabled == true,
                                authorizeBackgroundTurns.takeIf { protection != null && !requestingNotifications },
                            )
                        }
                    }
                    page<AppRoute.Plugins> { entry ->
                        SettingsPage(stringResource(R.string.plugins), backFrom(entry), snackbars) {
                            PluginsScreen(state, model, Modifier.fillMaxSize()) { plugin ->
                                open(AppRoute.PluginDetails(plugin.id), from = entry)
                            }
                        }
                    }
                    page<AppRoute.PluginDetails> { entry ->
                        val back = backFrom(entry)
                        val id = entry.toRoute<AppRoute.PluginDetails>().id
                        val plugin = state.installedPlugins.firstOrNull { it.id == id }
                        val loaded = state.installedPlugins.isNotEmpty()
                        LaunchedEffect(plugin, loaded) {
                            if (plugin == null && loaded && navigation.currentBackStackEntry == entry) back()
                        }
                        SettingsPage(plugin?.name.orEmpty(), back, snackbars) {
                            if (plugin != null) {
                                PluginDetailsScreen(
                                    plugin,
                                    state,
                                    model,
                                    onExport = { archives.export(ArchiveType.Plugin, plugin.name, "", plugin.id) },
                                    onPage = { open(it, from = entry) },
                                    onLink = {
                                        if (navigation.currentBackStackEntry == entry) openLink(it)
                                    },
                                )
                            }
                        }
                    }
                    page<AppRoute.PluginPage> { entry ->
                        val (plugin, key) = remember(entry) { entry.toRoute<AppRoute.PluginPage>() }
                        val pageKey = plugin to key
                        val initial = remember(settingPages, pageKey) {
                            settingPages.get(pageKey) ?: state.pluginSettings.findSetting(plugin, key)
                        }
                        val setting by
                            produceState(
                                initial, pageKey, settingPages,
                            ) {
                                value = initial
                                try {
                                    value = settingPages.get(pageKey)?.takeIf { plugin == "base" && (key == "notices" || key.startsWith("license-")) }
                                        ?: model.pluginPage(plugin, key).also {
                                        settingPages.put(pageKey, it)
                                    }
                                } catch (cancelled: kotlinx.coroutines.CancellationException) {
                                    throw cancelled
                                } catch (failure: Exception) {
                                    model.pluginFailure(failure)
                                }
                            }
                        SettingsPage(setting?.let { SettingTitle(it) }.orEmpty(), backFrom(entry), snackbars) {
                            setting?.let { content ->
                                DeclaredSettingsScreen(
                                    if (content.markdown.isBlank() && content.localizedMarkdown.isBlank() && content.assetUrl.isBlank())
                                        content.children
                                    else
                                        listOf(
                                            content.copy(type = "markdown", children = emptyList())
                                        ) + content.children,
                                    state,
                                    model,
                                    licenseIndex = plugin == "base" && key == "notices",
                                    onPage = { open(it, from = entry) },
                                    onLink = {
                                        if (navigation.currentBackStackEntry == entry) openLink(it)
                                    },
                                )
                            }
                        }
                    }
                    page<AppRoute.Models> { entry ->
                        SettingsPage(stringResource(R.string.models), backFrom(entry), snackbars,
                            actions = { HelpIconButton(model::openModelHelp) }) {
                            ModelsScreen(
                                state,
                                model,
                                Modifier.fillMaxSize(),
                                onProviders = { open(AppRoute.Providers) },
                            )
                        }
                    }
                    page<AppRoute.Agents> { entry ->
                        SettingsPage(stringResource(R.string.agents_settings), backFrom(entry), snackbars,
                            actions = { HelpIconButton(model::openModelHelp) }) {
                            AgentModelsScreen(state, model, Modifier.fillMaxSize(),
                                onAssignTier = { tierPicker = it }) { modelPicker = it }
                        }
                    }
                    page<AppRoute.AgentChat> { entry ->
                        agentPage(if (entry.toRoute<AppRoute.AgentChat>().role == "env") AgentRole.World else AgentRole.Preset, entry, true)
                    }
                    // Saved navigation state from an older version may still contain this route.
                    page<AppRoute.HomePreset> { entry -> agentPage(AgentRole.Preset, entry, true) }
                    page<AppRoute.Chat> { entry ->
                        val focus = LocalFocusManager.current
                        val roomLifecycle by entry.lifecycle.currentStateAsState()
                        var archiveOpen by rememberSaveable(state.chatId) { mutableStateOf(false) }
                        val archiveScroll = key(state.chatId) { rememberLazyListState() }
                        val presetMotion = homePreset.takeIf { state.preset.isNotBlank() && state.chatId.isBlank() }
                        val homeCovered by remember(presetMotion) {
                            derivedStateOf { presetMotion?.progress == 1f }
                        }
                        val home: @Composable () -> Unit = {
                            PageScaffold(
                                drawBehindNavigation = true,
                                toolbarOnBackground = background != null,
                                topBar = {
                                    ChatToolbar(
                                        state,
                                        onMenu = { scope.launch { drawer.open() } },
                                        onSettings = {
                                            focus.clearFocus()
                                            open(AppRoute.Settings, from = entry)
                                        },
                                        onRename = { editTitle = true },
                                        onPanel = {
                                            if (navigation.currentBackStackEntry == entry) {
                                                when (it) {
                                                    "preset" -> model.openPresetEditor()
                                                    "env" -> open(AppRoute.AgentChat("env"), from = entry)
                                                    else -> panel = it
                                                }
                                            }
                                        },
                                        onExportTranscript = {
                                            archives.exportTranscript(state.chatName, TranscriptTarget(state.preset, AgentRole.Chat, state.chatId))
                                        }.takeIf { state.chatId.isNotBlank() && state.ensembleChats == null },
                                        onShareRoom = ({ roomShare = true }).takeIf { state.ensembleChats != null },
                                        onPresetHintSeen = chatHint.takeIf { isChat },
                                        onBackground = background != null,
                                        onArchive = ({ archiveOpen = true }).takeIf { state.ensembleChats != null },
                                        onSubagents = ({ showSubagents = true }).takeIf {
                                            state.chatId.isNotBlank() && state.ensembleChats == null
                                        },
                                        subagents = remember(state.blocks) { subagentCount(AgentRole.Chat, state.blocks) },
                                        onCopilotHistory = { showCopilotLog(false) }.takeIf {
                                            state.copilot.enabled && state.ensembleChats == null
                                        },
                                        onCopilotTrace = { showCopilotLog(true) }.takeIf {
                                            state.copilot.enabled && state.ensembleChats == null && state.professionalMode
                                        },
                                        pauseAction = roomPauseAction,
                                    )
                                },
                                snackbarHost = { if (activePanel.isBlank()) roomSnackbar(entry) },
                            ) {
                                if (state.ensembleChats != null) {
                                    Box(Modifier.fillMaxSize()) {
                                        EnsembleRoom(
                                            state.chatId,
                                            state.ensembleChats.orEmpty(),
                                            state.participants,
                                            state.ensembleActivity,
                                            background = background,
                                            blurBackground = state.appearance.blurBackground,
                                            openChat = { open(AppRoute.EnsembleChat(state.chatId, it), from = entry) },
                                            openDebug = ::debugCharacter.takeIf { state.professionalMode },
                                            groups = state.ensembleGroups,
                                            showActivity = environmentQuestion == null,
                                            avatars = state.appearance.characterAvatars,
                                            avatarImages = avatarImages,
                                            onActivityHeight = { roomActivityHeight.intValue = it },
                                        )
                                        AgentConversation(state.copy(copilot = CopilotState()), AgentRole.Chat, Modifier.fillMaxSize(),
                                            model::cancel, { false }, {}, showComposer = false, showTranscript = false,
                                            environmentQuestion = environmentQuestion)
                                    }
                                } else if (state.chatId.isBlank() && state.presetSetupPending) {
                                    HomeGreeting(
                                        state.presetName,
                                        Modifier.fillMaxSize().windowInsetsPadding(
                                            WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom),
                                        ),
                                        { model.openPresetEditor() },
                                        enabled = state.ready && !state.busy && !state.preparing,
                                    )
                                } else if (
                                    state.chatId.isBlank() &&
                                        (state.chatMode == "ensemble" || state.chatGreeting || state.copilotPreset)
                                ) {
                                    val ensemble = state.chatMode == "ensemble"
                                    PresetBackdropLayout(background, Modifier.fillMaxSize(), home = true) { contrast ->
                                        Column(
                                            Modifier.fillMaxSize()
                                                .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom))
                                                .padding(
                                                    horizontal = if (contrast == null) 24.dp else 0.dp,
                                                    vertical = 24.dp,
                                                ),
                                            verticalArrangement =
                                                Arrangement.spacedBy(16.dp, Alignment.CenterVertically),
                                            horizontalAlignment = Alignment.CenterHorizontally,
                                        ) {
                                            HomeGreeting(
                                                state.presetName,
                                                Modifier.fillMaxWidth(),
                                                { model.openPresetEditor() },
                                                enabled = state.ready && !state.busy && !state.preparing,
                                                contrast = contrast,
                                                onHintSeen = homeHint,
                                            )
                                            Button(
                                                onClick = {
                                                    if (ensemble) model.createEnsembleRoom()
                                                    else model.createChat()
                                                },
                                                enabled = state.ready && !state.busy && !state.preparing,
                                            ) {
                                                Text(
                                                    stringResource(
                                                        if (ensemble) R.string.new_room
                                                        else R.string.new_chat
                                                    )
                                                )
                                            }
                                        }
                                    }
                                } else
                                    screens.SaveableStateProvider("chat:${state.conversationViewKey}") {
                                        AgentConversation(
                                            state,
                                            AgentRole.Chat,
                                            Modifier.fillMaxSize(),
                                            model::cancel,
                                            { draft ->
                                                if (state.copilot.enabled) model.sendCopilot(state.chatId, state.copilot.question?.id.orEmpty(), draft)
                                                else model.send(draft, AgentRole.Chat)
                                            },
                                            { modelPicker = it },
                                            modelPicker = modelPicker,
                                            onBranch = { model.branch(it) },
                                            onBranchReply = { model.branch(it, afterReply = true) },
                                            loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                                            onOpenPreset = { model.openPresetEditor() },
                                            onPresetHintSeen = homeHint,
                                            onCreatePreset = { model.openPresetEditor(create = true) },
                                            background = background,
                                            onCopilotAnswer = { question, option, draft ->
                                                model.sendCopilot(state.chatId, question.id, draft, option)
                                            },
                                            onRetryNetwork = model::retryRoomNetwork,
                                            onRetryRun = { model.retryRun(AgentRole.Chat) },
                                            onRetryReadiness = model::retryCopilotReadiness,
                                            displayAssets = remember(model, assetDownloader, state.preset, state.chatId) {
                                                DisplayAssets(model, assetDownloader, state.preset, state.chatId)
                                            },
                                            openUi =
                                                remember(model, state.chatId) {
                                                    val chatId = state.chatId
                                                    OpenUiInteractions(
                                                        reply = { id, text, data ->
                                                            model.respondToOpenUi(
                                                                chatId,
                                                                id,
                                                                text,
                                                                data,
                                                            )
                                                        },
                                                        restore = { id ->
                                                            model.openUiDraft(chatId, id)
                                                        },
                                                        save = { id, value ->
                                                            model.saveOpenUiDraft(chatId, id, value)
                                                        },
                                                    )
                                                }.takeUnless { state.copilot.enabled },
                                        )
                                    }
                            }
                        }
                        Box(Modifier.fillMaxSize()) {
                            CompositionLocalProvider(
                                LocalHomePresetLaunch provides { launch ->
                                    if (!isChat || drawer.coversPage || homePreset.presented ||
                                        state.chatId.isNotBlank() || state.presetEditor != PresetEditorPhase.Closed) false
                                    else {
                                        presetTrace("Preset editor show requested") { homePreset.show(launch) }
                                        true
                                    }
                                },
                                LocalBackdropMotionEnabled provides (presetMotion?.presented != true),
                            ) {
                                Box(Modifier.then(
                                    if (presetMotion == null) Modifier else Modifier.graphicsLayer { alpha = presetMotion.homeAlpha() }
                                ).then(if (homeCovered) Modifier.clearAndSetSemantics {} else Modifier)) { home() }
                            }
                            if (presetMotion != null) {
                                HomePresetSurface(presetMotion, state.presetName,
                                    active = destination == entry && !drawer.coversPage, locked = state.presetExitLocked,
                                    openEditor = { model.openPresetEditor(fromHome = true, onFailure = presetMotion::abandon) },
                                    onClose = ::closePanel, onDismissed = presetMotion::hide) {
                                    agentPage(AgentRole.Preset, entry,
                                        presetMotion.transcriptReady && state.presetEditor != PresetEditorPhase.Opening)
                                }
                            }
                        }
                        if (archiveOpen && roomLifecycle == Lifecycle.State.RESUMED && state.ensembleChats != null) {
                            ArchivedChatPicker(load = { model.archivedChats(state.preset, state.chatId) }, scroll = archiveScroll,
                                close = { archiveOpen = false }, open = { chat ->
                                    open(AppRoute.ArchivedChat(state.preset, state.chatId, chat.id, chat.name), from = entry)
                                })
                        }
                    }
                    copilotPage(anchor = { copilotBounds.value }) { entry, settled ->
                        DisposableEffect(entry) {
                            copilotSurface = entry.id
                            onDispose { if (copilotSurface == entry.id) copilotSurface = null }
                        }
                        val room = entry.toRoute<AppRoute.Copilot>().room
                        if (destination == entry && state.chatId == room) SideEffect { copilotOpenedThisVisit = true }
                        var previousCamera by remember(entry.id) { mutableStateOf<ChatState?>(null) }
                        val liveCamera = state.takeIf { it.chatId == room && it.ensembleCamera }
                        if (liveCamera != null) SideEffect { previousCamera = liveCamera }
                        val cameraSnapshot = liveCamera ?: previousCamera.takeIf { destination != entry }
                        if (state.chatId == room && state.copilot.enabled) {
                            val scene = cameraSnapshot?.ensembleChatId.orEmpty()
                            val sceneTitle = state.copilot.sceneName.ifBlank { stringResource(R.string.copilot) }
                            val activity = remember(state.ensembleActivity, state.participants) {
                                orderedThinkingMembers(state.ensembleActivity, state.participants)
                            }
                            PageScaffold(
                                drawBehindNavigation = true,
                                toolbarOnBackground = background != null,
                                topBar = {
                                    EnsembleMemberToolbar(sceneTitle, backFrom(entry),
                                        subtitle = stringResource(R.string.copilot).takeIf { state.copilot.sceneName.isNotBlank() },
                                        onBackground = background != null, minimize = true,
                                        onCopilotHistory = { showCopilotLog(false) },
                                        onCopilotTrace = { showCopilotLog(true) }.takeIf { state.professionalMode },
                                        onShareRoom = { roomShare = true }, shareEnabled = !state.archiveBusy && !state.preparing,
                                        pauseAction = roomPauseAction)
                                },
                                snackbarHost = { SnackbarHost(snackbars) },
                            ) {
                                AgentSessionOpening(cameraSnapshot != null, background, state.appearance.blurBackground) {
                                screens.SaveableStateProvider("copilot:$room") {
                                    AgentConversation(
                                        state.copy(blocks = cameraSnapshot?.ensembleBlocks.orEmpty()),
                                        AgentRole.Chat,
                                        Modifier.fillMaxSize(),
                                        model::cancel,
                                        { draft -> navigation.currentBackStackEntry == entry &&
                                            model.sendCopilot(room, state.copilot.question?.id.orEmpty(), draft) },
                                        { modelPicker = it },
                                        modelPicker = modelPicker,
                                        onBranch = { id: String -> model.branch(id, conversation = scene) }.takeIf { scene.isNotBlank() },
                                        onBranchReply = { id: String -> model.branch(id, afterReply = true, conversation = scene) }.takeIf { scene.isNotBlank() },
                                        loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                                        displayAssets = remember(model, assetDownloader, state.preset, room, scene) {
                                            DisplayAssets(model, assetDownloader, state.preset, room, scene)
                                        },
                                        sceneKey = scene,
                                        showTranscript = settled,
                                        environmentQuestion = environmentQuestion,
                                        onRetryReadiness = model::retryCopilotReadiness,
                                        composerStatus = {
                                            if (environmentQuestion == null && state.copilot.question == null)
                                                EnsembleActivityRoster(activity, state.participants, state.ensembleChats.orEmpty(),
                                                    state.ensembleActivity, state.appearance.characterAvatars, avatarImages,
                                                    Modifier.padding(horizontal = 16.dp), activePage = destination == entry,
                                                    debug = ::debugCharacter.takeIf { state.professionalMode })
                                        },
                                        onCopilotAnswer = { question, option, draft ->
                                            navigation.currentBackStackEntry == entry && model.sendCopilot(room, question.id, draft, option)
                                        },
                                    )
                                }
                                }
                            }
                        }
                    }
                    page<AppRoute.ArchivedChat> { entry ->
                        val route = entry.toRoute<AppRoute.ArchivedChat>()
                        PageScaffold(
                            drawBehindNavigation = true,
                            topBar = { EnsembleMemberToolbar(route.name.ifBlank { stringResource(R.string.chat) }, backFrom(entry)) },
                            snackbarHost = { roomSnackbar(entry) },
                        ) {
                            if (state.preset == route.preset && state.chatId == route.room) {
                                ArchivedChatHistory(
                                    load = { before -> model.archivedHistory(route.preset, route.room, route.id, before) },
                                    loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                                    displayAssets = remember(route, model, assetDownloader) {
                                        DisplayAssets(model, assetDownloader, route.preset, route.room, route.id)
                                    },
                                )
                            }
                        }
                    }
                    page<AppRoute.EnsembleChat> { entry ->
                        val route = entry.toRoute<AppRoute.EnsembleChat>()
                        val room = route.room
                        val info = state.ensembleScene(route)
                        val conversation = info?.id.orEmpty()
                        val privateParticipant = info?.privateParticipant.orEmpty()
                        val privateChat = privateParticipant.isNotBlank()
                        val sceneId = conversation
                        val editingBranch = state.branchDraft?.conversation?.let { it.isNotBlank() && it == sceneId } == true
                        val observing = state.copilot.enabled && !editingBranch
                        val selectionLoaded = !state.ensembleCamera && state.chatId == room && state.ensembleChatId == sceneId &&
                            sceneId.isNotBlank() && state.ensemblePrivateParticipant == privateParticipant
                        val presence = info?.takeIf { !state.copilot.enabled && !privateChat && it.singleThreaded }
                        val canParticipate = privateChat || !observing && info?.takeIf(EnsembleChat::singleThreaded)?.playerJoined != false
                        var presenceUpdating by remember(room, sceneId) { mutableStateOf(false) }
                        var presenceNote by rememberSaveable(room, sceneId) { mutableStateOf(false) }
                        val sceneScope = rememberCoroutineScope()
                        val setPresence: (Boolean) -> Unit = { join ->
                            if (navigation.currentBackStackEntry == entry && !presenceUpdating) {
                                presenceUpdating = true
                                sceneScope.launch {
                                    try { model.setEnsemblePresence(room, sceneId, join, "") }
                                    finally { presenceUpdating = false }
                                }
                            }
                        }
                        val activity = remember(state.ensembleActivity, sceneId, state.participants) {
                            orderedThinkingMembers(state.ensembleActivity.filter { it.conversation == sceneId || it.isEnvironment }, state.participants)
                        }
                        val preview = viewModel<EnsembleChatPreview>(viewModelStoreOwner = entry) { EnsembleChatPreview() }
                        if (selectionLoaded) SideEffect { preview.transcript = sceneId to state.ensembleBlocks }
                        val selectedBlocks = if (selectionLoaded) state.ensembleBlocks else preview.transcript
                            ?.takeIf { (scene, _) -> state.chatId == room && sceneId == scene }?.second
                        val activityRoster: @Composable () -> Unit = {
                            EnsembleActivityRoster(activity, state.participants, state.ensembleChats.orEmpty(),
                                state.ensembleActivity, state.appearance.characterAvatars, avatarImages,
                                Modifier.padding(horizontal = 16.dp), activePage = destination == entry,
                                debug = ::debugCharacter.takeIf { state.professionalMode })
                        }
                        val focus = LocalFocusManager.current
                        PageScaffold(
                            drawBehindNavigation = true,
                            sharedFooter = sceneFooter.takeIf { observing || privateChat },
                            toolbarOnBackground = background != null,
                            topBar = {
                                ChatToolbar(
                                    state,
                                    onMenu = {},
                                    onBack = backFrom(entry),
                                    conversationTitle = info?.name.orEmpty(),
                                    onTrace = ({ open(AppRoute.EnsembleTrace(room, privateParticipant), from = entry) }).takeIf { privateChat },
                                    pauseAction = roomPauseAction,
                                    onLeave = ({
                                        focus.clearFocus()
                                        setPresence(false)
                                    }).takeIf { selectionLoaded && presence?.playerJoined == true },
                                    leaveEnabled = !presenceUpdating,
                                    onPresenceNote = ({ presenceNote = true }).takeIf { selectionLoaded && presence != null && !presenceUpdating },
                                    onSettings = {
                                        focus.clearFocus()
                                        open(AppRoute.Settings, from = entry)
                                    },
                                    onRename = {},
                                    onPanel = {
                                        if (navigation.currentBackStackEntry == entry) {
                                            when (it) {
                                                "preset" -> model.openPresetEditor()
                                                "env" -> open(AppRoute.AgentChat("env"), from = entry)
                                                else -> panel = it
                                            }
                                        }
                                    },
                                    onPresetHintSeen = chatHint.takeUnless { isChat },
                                    onBackground = background != null,
                                )
                            },
                            snackbarHost = { if (activePanel.isBlank()) roomSnackbar(entry) },
                        ) {
                            AgentSessionOpening(selectedBlocks != null, background, state.appearance.blurBackground) {
                                screens.SaveableStateProvider("ensemble:$room:$sceneId") {
                                    AgentConversation(
                                        state.copy(blocks = selectedBlocks.orEmpty(), copilot = if (privateChat || editingBranch) CopilotState() else state.copilot),
                                        AgentRole.Chat,
                                        Modifier.fillMaxSize(),
                                        model::cancel,
                                        { draft -> selectionLoaded && navigation.currentBackStackEntry == entry && model.send(draft, AgentRole.Chat) },
                                        { modelPicker = it },
                                        systemMessageMode = true.takeIf { privateChat },
                                        modelPicker = modelPicker,
                                        loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                                        onBranch = { model.branch(it, conversation = sceneId) },
                                        onBranchReply = { model.branch(it, afterReply = true, conversation = sceneId) },
                                        displayAssets = remember(model, assetDownloader, state.preset, room, sceneId) {
                                            DisplayAssets(model, assetDownloader, state.preset, room, sceneId)
                                        },
                                        openUi =
                                            remember(model, room) {
                                                OpenUiInteractions(
                                                    reply = { id, text, data -> navigation.currentBackStackEntry == entry &&
                                                        model.respondToOpenUi(room, id, text, data) },
                                                    restore = { id -> model.openUiDraft(room, id) },
                                                    save = { id, value ->
                                                        model.saveOpenUiDraft(room, id, value)
                                                    },
                                                )
                                            }.takeUnless { !canParticipate || privateChat },
                                        composerStatus = {
                                            if (!observing && environmentQuestion == null)
                                                activityRoster()
                                        },
                                        showComposer = canParticipate,
                                        environmentQuestion = environmentQuestion,
                                        composerReplacement = {
                                            Column {
                                                activityRoster()
                                                if (presence != null) Button(
                                                    onClick = { setPresence(true) },
                                                    enabled = !presenceUpdating,
                                                    modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp)
                                                        .testTag("ensemble-join-chat"),
                                                ) { Text(stringResource(R.string.ensemble_join_chat)) }
                                            }
                                        },
                                    )
                                }
                            }
                        }
                        if (presenceNote && presence != null && destination == entry) {
                            EnsemblePresenceNote(presence, close = { presenceNote = false }) { join, note ->
                                model.setEnsemblePresence(room, sceneId, join, note)
                            }
                        }
                    }
                    page<AppRoute.EnsembleTrace> { entry ->
                        val (room, participant) = entry.toRoute<AppRoute.EnsembleTrace>()
                        val name = state.participants.firstOrNull { it.id == participant }?.name
                        if (state.chatId == room) {
                            EnsembleMemberTrace(
                                back = backFrom(entry),
                                subtitle = name,
                                snackbarHost = { roomSnackbar(entry) },
                                load = { model.loadEnsembleTrace(room, participant) },
                                active = state.ensembleActivity.any { it.participant == participant },
                                displayAssets = DisplayAssets(model, assetDownloader, state.preset, room),
                            )
                        }
                    }
                }
                val copilotPageOpen = active?.hasRoute<AppRoute.Copilot>() == true
                val copilotReturnEntry = if (copilotPageOpen) navigation.previousBackStackEntry else destination
                val copilotReturnPage = copilotReturnEntry?.destination
                val roomReturn = copilotReturnPage?.hasRoute<AppRoute.Chat>() == true
                val sceneReturn = copilotReturnPage?.hasRoute<AppRoute.EnsembleChat>() == true
                val roomPage = roomReturn || sceneReturn ||
                    copilotReturnPage?.hasRoute<AppRoute.ArchivedChat>() == true || copilotReturnPage?.hasRoute<AppRoute.EnsembleTrace>() == true
                val activeScenes = state.ensembleChats
                if (roomPage && activeScenes != null && state.copilot.enabled) {
                    val canShowWindow = !copilotPageOpen && copilotSurface == null && drawer.isClosed &&
                        activePanel.isBlank() && environmentQuestion == null
                    val autoOpen = roomReturn && canShowWindow && !copilotOpenedThisVisit && state.chatId.isNotBlank() &&
                        !state.preparing && state.branchDraft?.conversation.isNullOrEmpty()
                    val hint = stringResource(R.string.copilot_minimize_hint)
                    fun openCopilot() {
                        if (navigation.pushPage(AppRoute.Copilot(state.chatId), from = copilotReturnEntry)) {
                            copilotOpenedThisVisit = true
                            snackbars.currentSnackbarData?.takeIf { it.visuals.message == hint }?.dismiss()
                        }
                    }
                    LaunchedEffect(state.preset, state.chatId, autoOpen) { if (autoOpen) openCopilot() }
                    if (canShowWindow && !autoOpen && pendingCopilotHint.isNotBlank() &&
                        pendingCopilotHint == state.chatId && !state.copilotMinimizeHintSeen
                    ) {
                        LaunchedEffect(state.chatId) {
                            pendingCopilotHint = ""
                            model.markCopilotMinimizeHintSeen()
                            scope.launch { snackbars.showSnackbar(hint, withDismissAction = true, duration = SnackbarDuration.Long) }
                        }
                    }
                    val sceneRoute = if (sceneReturn) copilotReturnEntry.toRoute<AppRoute.EnsembleChat>() else null
                    val debugReturn = sceneRoute != null && (sceneRoute.privateParticipant.isNotBlank() ||
                        activeScenes.any { it.id == sceneRoute.id && it.privateParticipant.isNotBlank() })
                    val windowClearance = when {
                        sceneReturn -> with(LocalDensity.current) {
                            // The measured footer already includes the bottom inset applied by the composer.
                            val bottomInset = WindowInsets.safeDrawing.getBottom(this)
                            (sceneFooter.intValue - bottomInset).coerceAtLeast(0).toDp()
                        }.takeUnless { it == 0.dp } ?: if (debugReturn) 96.dp else RoomThinkingClearance
                        roomReturn -> with(LocalDensity.current) {
                            roomActivityHeight.intValue.toDp().takeUnless { it == 0.dp } ?: RoomThinkingClearance
                        }
                        else -> 0.dp
                    }
                    val snackbarClearance = with(LocalDensity.current) { roomSnackbarHeight.intValue.toDp() }
                    CopilotWindow(
                        room = state.chatId,
                        info = state.copilot,
                        visible = canShowWindow && !autoOpen,
                        covered = copilotPageOpen || copilotSurface != null,
                        open = ::openCopilot,
                        bottomClearance = if (sceneReturn) windowClearance + snackbarClearance else maxOf(windowClearance, snackbarClearance),
                        onBounds = { if (!it.isEmpty) copilotBounds.value = it },
                    )
                }
            }
        }
        if (roomShare && state.ensembleChats != null && state.chatId.isNotBlank()) {
            val name = state.chatName.ifBlank { stringResource(R.string.new_room) }
            RoomShareDialog(onDismiss = { roomShare = false },
                onExportSave = { archives.export(ArchiveType.Room, name, state.preset, state.chatId) },
                onExportTranscript = { archives.exportTranscript(name, TranscriptTarget(state.preset, AgentRole.Chat, state.chatId)) })
        }
        copilotLog?.let { trace ->
            if (state.copilot.enabled && (!trace || state.professionalMode)) {
                CopilotHistorySheet(
                    trace = trace,
                    onDismiss = { copilotLog = null },
                    load = { before -> model.loadCopilotHistory(state.chatId, trace, before) },
                    displayAssets = DisplayAssets(model, assetDownloader, state.preset, state.chatId),
                    loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                    onBranch = { block: String, conversation: String, afterReply: Boolean ->
                        copilotLog = null
                        model.branch(block, afterReply = afterReply, conversation = conversation)
                    }.takeIf { state.ensembleChats != null },
                )
            }
        }
        if (editTitle) {
            TitleDialog(
                state,
                onDismiss = { editTitle = false },
                onSave = {
                    model.rename(it)
                    editTitle = false
                },
                onGenerate = {
                    model.generateTitle()
                    editTitle = false
                },
            )
        }
        state.roomLoading?.let { RoomLoadingScreen(it, model::cancel) }
        if (showSubagents && isConversation && activePanel.isBlank()) {
            val scene = state.ensembleChatId.takeUnless { state.ensembleChats == null }.orEmpty()
            val assets = remember(model, assetDownloader, state.preset, state.chatId, scene) {
                DisplayAssets(model, assetDownloader, state.preset, state.chatId, scene)
            }
            AgentPanel(
                AgentRole.Chat, if (scene.isBlank()) state.blocks else state.ensembleBlocks,
                assets, onClose = { showSubagents = false },
            )
        }
        val selectedTier = tierPicker
        (modelPicker ?: AgentRole.Chat.takeIf { selectedTier != null })?.let { role ->
            fun dismissPicker() { modelPicker = null; tierPicker = null }
            AssignmentSheet(
                role,
                state,
                onDismiss = ::dismissPicker,
                onChoose = {
                    if (selectedTier != null) model.assignTier(selectedTier, it) else model.assign(role, it)
                    dismissPicker()
                },
                onUseUtility = {
                    model.inheritTierMedia(role)
                    dismissPicker()
                },
                onManage = {
                    dismissPicker()
                    val fromWorkspace = isChat && !homePreset.presented
                    closePanel()
                    if (fromWorkspace) open(AppRoute.Settings)
                    open(if (state.providers.isEmpty()) AppRoute.Providers else AppRoute.Models)
                },
                tierOverride = selectedTier,
            )
        }
        val inspectingWorld = destination?.takeIf { it.destination.hasRoute<AppRoute.AgentChat>() }
            ?.toRoute<AppRoute.AgentChat>()?.role == "env"
        if (state.ensembleChats != null && state.chatId.isNotBlank() && !inspectingWorld) {
            RoomNetworkScreen(state.roomNetwork, model::retryRoomNetwork) { model.chooseChat(state.preset) }
        }
    }
}

@Composable
private fun WorkspaceDrawer(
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
private fun SettingsPage(
    title: String,
    onBack: () -> Unit,
    snackbars: SnackbarHostState,
    actions: @Composable RowScope.() -> Unit = {},
    content: @Composable () -> Unit,
) {
    PageScaffold(
        topBar = {
            TopAppBar(
                title = { Text(title, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                navigationIcon = {
                    IconButton(onClick = onBack) {
                        Symbol("arrow_back", stringResource(R.string.back))
                    }
                },
                actions = actions,
            )
        },
        snackbarHost = { SnackbarHost(snackbars) },
        content = content,
    )
}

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

private fun List<PluginSetting>.findSetting(plugin: String, key: String): PluginSetting? {
    for (item in this) {
        if (item.plugin == plugin && item.key == key) return item
        item.children.findSetting(plugin, key)?.let {
            return it
        }
    }
    return null
}

@Composable
private fun TitleDialog(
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
