package com.minirp.app.ui

import android.Manifest
import android.content.pm.PackageManager
import android.widget.FrameLayout
import android.widget.Toast
import android.os.Build
import android.window.OnBackInvokedCallback
import android.window.OnBackInvokedDispatcher
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.expandHorizontally
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkHorizontally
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
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogWindowProvider
import androidx.core.content.ContextCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.compose.currentStateAsState
import androidx.navigation.NavDestination.Companion.hasRoute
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

    @Serializable data class EnsembleChat(val room: String, val id: String, val privateParticipant: String = "") : AppRoute

    @Serializable data class EnsembleTrace(val room: String, val participant: String) : AppRoute

    @Serializable data class ArchivedChat(val preset: String, val room: String, val id: String, val name: String) : AppRoute

    @Serializable data object Settings : AppRoute

    @Serializable data object Providers : AppRoute

    @Serializable data object Models : AppRoute

    @Serializable data object Research : AppRoute

    @Serializable data object BackgroundTurns : AppRoute

    @Serializable data object Plugins : AppRoute

    @Serializable data class PluginDetails(val id: String) : AppRoute

    @Serializable data class PluginPage(val plugin: String, val key: String) : AppRoute
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun MiniRP(model: ChatViewModel, darkTheme: Boolean = isSystemInDarkTheme()) {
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
    MiniRPTheme(darkTheme = darkTheme, seedColor = state.appearance.themeColor?.let(::Color) ?: background?.seedColor) {
        if (state.showOnboarding) {
            FirstRunGuide(state, model)
            return@MiniRPTheme
        }
        if (state.ready && protection?.prompt != null && !requestingNotifications) {
            BackgroundTurnsPrompt(protection.prompt, authorizeBackgroundTurns)
        }
        val navigation = rememberNavController()
        LaunchedEffect(navigation, model) {
            for (page in model.branchPages) navigation.navigate(page) {
                popUpTo<AppRoute.Chat>()
            }
        }
        val settingPages = remember(appLocale, state.preset, state.installedPlugins, state.pluginSettings) {
            android.util.LruCache<Pair<String, String>, PluginSetting>(8)
        }
        val destination by navigation.currentBackStackEntryAsState()
        val active = destination?.destination
        val isChat = active?.hasRoute<AppRoute.Chat>() != false
        var panel by rememberSaveable { mutableStateOf("") }
        var showSubagents by rememberSaveable(state.preset, state.chatId, state.ensembleChatId) { mutableStateOf(false) }
        val isConversation = isChat || active.hasRoute<AppRoute.EnsembleChat>()
        val activePanel = if (state.presetEditorOpen && isConversation) "preset" else panel
        var homeLaunch by remember { mutableStateOf<AppRoute.HomePreset?>(null) }
        fun exitAgentPage(toHome: Boolean): Boolean {
            if (model.state.value.presetEditorOpen && !model.closePresetEditor()) return false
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
        var language by rememberSaveable { mutableStateOf(false) }
        val screens = rememberSaveableStateHolder()
        val drawer = rememberDrawerState(DrawerValue.Closed)
        val showPresetHints = state.ready && state.preset.isNotBlank() && !state.presetSetupPending &&
            !state.busy && !state.preparing && activePanel.isBlank() && drawer.isClosed &&
            modelPicker == null && !editTitle
        val homeHint: (() -> Unit)? =
            if (showPresetHints && isChat && state.chatId.isBlank() && !state.presetHomeHintSeen)
                ({ model.markPresetHintSeen(inChat = false) }) else null
        val chatHint: (() -> Unit)? =
            if (showPresetHints && isConversation && state.chatId.isNotBlank() && !state.presetChatHintSeen)
                ({ model.markPresetHintSeen(inChat = true) }) else null
        val scope = rememberCoroutineScope()
        val snackbars = remember { SnackbarHostState() }
        fun open(route: AppRoute) {
            navigation.navigate(route) {
                // Nested declared pages share a destination type and need distinct back-stack entries.
                launchSingleTop = route !is AppRoute.PluginPage
            }
        }
        val context = LocalContext.current
        val archives = rememberArchivePicker(model)
        val assetDownloader = rememberAssetDownloader(model, snackbars)
        val actions =
            remember(context, navigation) { ActionsRouter(context, ::open) { language = true } }
        fun openLink(setting: PluginSetting) {
            if (setting.plugin != "base" || !actions.open(setting.url))
                model.openSettingLink(setting)
        }
        LaunchedEffect(actions) { for (url in model.actions) actions.open(url) }
        if (language) LegacyLanguageSheet { language = false }
        LaunchedEffect(isChat, state.chatId) {
            if (isChat) model.leaveEnsembleChat()
        }
        LaunchedEffect(destination, state.ready, state.chatId, state.ensembleChats) {
            val entry = destination ?: return@LaunchedEffect
            val ensembleChat = entry.takeIf { it.destination.hasRoute<AppRoute.EnsembleChat>() }
                ?.toRoute<AppRoute.EnsembleChat>()
            val room = ensembleChat?.room ?: entry.destination.takeIf { it.hasRoute<AppRoute.EnsembleTrace>() }
                ?.let { entry.toRoute<AppRoute.EnsembleTrace>().room }
                ?: entry.takeIf { it.destination.hasRoute<AppRoute.ArchivedChat>() }?.toRoute<AppRoute.ArchivedChat>()?.room
            val missingScene = ensembleChat?.id?.takeIf { it.isNotBlank() }?.let { id ->
                state.ensembleChats?.none { it.id == id }
            } == true
            if (state.ready && room != null && (room != state.chatId || missingScene)) {
                if (navigation.currentBackStackEntry == entry) navigation.popBackStack<AppRoute.Chat>(inclusive = false)
            }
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
                    if (canNavigate()) model.chooseChat(preset, id)
                    scope.launch { sheet.close() }
                },
                onSelectPreset = { preset ->
                    if (canNavigate()) model.selectPreset(preset)
                    scope.launch { sheet.close() }
                },
                onCreateConversation = { preset, ensemble ->
                    if (canNavigate()) {
                        if (ensemble) model.createEnsembleRoom(preset) else model.createChat(preset)
                    }
                    scope.launch { sheet.close() }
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
            val launchingHome = homeLaunch != null && state.presetEditor == PresetEditorPhase.Opening &&
                state.preset.isNotBlank()
            if ((state.presetEditorOpen || launchingHome) && isConversation) {
                // Reuse the session state only after a departing instance has left composition.
                destination?.lifecycle?.currentStateFlow?.first { it.isAtLeast(Lifecycle.State.RESUMED) }
                val route = homeLaunch ?: AppRoute.AgentChat("preset")
                homeLaunch = null
                open(route)
            } else if (state.presetEditor == PresetEditorPhase.Closed && (active?.hasRoute<AppRoute.HomePreset>() == true ||
                destination?.takeIf { it.destination.hasRoute<AppRoute.AgentChat>() }?.toRoute<AppRoute.AgentChat>()?.role == "preset")) {
                navigation.popBackStack()
            }
        }
        val agentPage: @Composable (AgentRole, Boolean) -> Unit = { role, homePreset ->
            val session = if (role == AgentRole.Preset) state.preset else state.chatId
            val assets = remember(model, assetDownloader, state.preset, state.chatId, role) {
                DisplayAssets(model, assetDownloader, state.preset, if (role == AgentRole.Preset) "" else state.chatId)
            }
            val presetActions = if (role == AgentRole.Preset) remember(model, context, session) {
                OpenUiInteractions(
                    reply = { _, _, _ -> false },
                    restore = { id -> model.openUiDraft(session, id) },
                    save = { id, value -> model.saveOpenUiDraft(session, id, value) },
                    hostAction = { id, _ ->
                        val result = model.presetCardReturnStatus(session, id)
                        val message = when (result) {
                            PresetHomeResult.SetupPending -> R.string.preset_return_home_setup_pending
                            PresetHomeResult.Working -> R.string.preset_return_home_working
                            else -> null
                        }
                        if (message != null) Toast.makeText(context, message, Toast.LENGTH_SHORT).show()
                        if (result == PresetHomeResult.Available && exitAgentPage(toHome = true)) {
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
                AgentConversation(
                    state,
                    role,
                    modifier,
                    model::cancel,
                    { draft ->
                        if (!draft.system && draft.text.trim() == "/close" &&
                            draft.files.isEmpty() && draft.quotes.isEmpty()
                        ) {
                            closePanel()
                        } else model.sendFromPanel(role, draft)
                    },
                    { modelPicker = it },
                    onBranch = { model.branch(it, agent = role) },
                    onBranchReply = { model.branch(it, afterReply = true, agent = role) },
                    loadThumbnail = { model.thumbnail(role, it) },
                    displayAssets = assets,
                    openUi = presetActions,
                    onRetryPresetInterview = model::retryPresetInterview,
                )
            }
            val currentConversation by rememberUpdatedState(renderConversation)
            // Keep saveable field keys independent of each navigation entry's positional key.
            val conversation = remember(role, session) {
                movableContentOf<Modifier> { modifier ->
                    screens.SaveableStateProvider("${role.id}:$session") { currentConversation(modifier) }
                }
            }
            key(role, session) {
                AgentPanel(
                    role,
                    state.blocks,
                    assets,
                    ::closePanel,
                    navigationHandlesBack = homePreset,
                    locked = role == AgentRole.Preset && state.presetExitLocked,
                    canSwitchPreset = role != AgentRole.Preset || !state.presetWorking,
                    canExportTranscript = state.canExportTranscript && session.isNotBlank(),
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
                    snackbarHost = { SnackbarHost(snackbars) },
                    conversation = conversation,
                )
            }
        }
        ModalNavigationDrawer(
            drawerState = drawer,
            gesturesEnabled = isChat && activePanel.isBlank(),
            drawerContent = { library(drawer, false) },
        ) {
            Surface(Modifier.fillMaxSize()) {
                val back: () -> Unit = { navigation.popBackStack() }
                PageNavHost(
                    navigation,
                    startDestination = AppRoute.Chat,
                    modifier = Modifier.fillMaxSize(),
                ) {
                    page<AppRoute.Settings> { entry ->
                        SettingsPage(stringResource(R.string.settings), back, snackbars) {
                            DeclaredSettingsScreen(
                                state.pluginSettings.filter { it.plugin == "base" },
                                state,
                                model,
                                onPage = {
                                    if (navigation.currentBackStackEntry == entry) open(it)
                                },
                                onLink = {
                                    if (navigation.currentBackStackEntry == entry) openLink(it)
                                },
                            )
                        }
                    }
                    page<AppRoute.Providers> {
                        SettingsPage(stringResource(R.string.providers), back, snackbars) {
                            ProvidersScreen(state, model, Modifier.fillMaxSize())
                        }
                    }
                    page<AppRoute.Research> {
                        SettingsPage(stringResource(R.string.providers), back, snackbars) {
                            ResearchSettingsScreen(state.research) {
                                model.researchSettings(it)
                                back()
                            }
                        }
                    }
                    page<AppRoute.BackgroundTurns> {
                        SettingsPage(stringResource(R.string.background_turns), back, snackbars) {
                            BackgroundTurnsSettingsScreen(
                                protection?.enabled == true,
                                authorizeBackgroundTurns.takeIf { protection != null && !requestingNotifications },
                            )
                        }
                    }
                    page<AppRoute.Plugins> {
                        SettingsPage(stringResource(R.string.plugins), back, snackbars) {
                            PluginsScreen(state, model, Modifier.fillMaxSize()) { plugin ->
                                navigation.navigate(AppRoute.PluginDetails(plugin.id)) { launchSingleTop = true }
                            }
                        }
                    }
                    page<AppRoute.PluginDetails> { entry ->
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
                                    onPage = {
                                        if (navigation.currentBackStackEntry == entry) open(it)
                                    },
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
                        SettingsPage(setting?.let { SettingTitle(it) }.orEmpty(), back, snackbars) {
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
                                    onPage = {
                                        if (navigation.currentBackStackEntry == entry) open(it)
                                    },
                                    onLink = {
                                        if (navigation.currentBackStackEntry == entry) openLink(it)
                                    },
                                )
                            }
                        }
                    }
                    page<AppRoute.Models> {
                        SettingsPage(stringResource(R.string.models), back, snackbars) {
                            ModelsScreen(
                                state,
                                model,
                                Modifier.fillMaxSize(),
                                onAssign = { modelPicker = it },
                                onProviders = { open(AppRoute.Providers) },
                            )
                        }
                    }
                    page<AppRoute.AgentChat> { entry ->
                        agentPage(if (entry.toRoute<AppRoute.AgentChat>().role == "env") AgentRole.World else AgentRole.Preset, false)
                    }
                    homePresetPage(navigation, { if (model.state.value.presetEditorOpen) model.closePresetEditor() }) {
                        if (state.presetEditor != PresetEditorPhase.Opening) agentPage(AgentRole.Preset, true)
                    }
                    chatHomePage({ homeLaunch = it }) { entry ->
                        val focus = LocalFocusManager.current
                        val roomLifecycle by entry.lifecycle.currentStateAsState()
                        var archiveOpen by rememberSaveable(state.chatId) { mutableStateOf(false) }
                        val archiveScroll = key(state.chatId) { rememberLazyListState() }
                        PageScaffold(
                            drawBehindNavigation = true,
                            toolbarOnBackground = background != null,
                            topBar = {
                                ChatToolbar(
                                    state,
                                    onMenu = { scope.launch { drawer.open() } },
                                    onSettings = {
                                        focus.clearFocus()
                                        open(AppRoute.Settings)
                                    },
                                    onRename = { editTitle = true },
                                    onPanel = {
                                        when (it) { "preset" -> model.openPresetEditor(); "env" -> open(AppRoute.AgentChat("env")); else -> panel = it }
                                    },
                                    onExportTranscript = {
                                        archives.exportTranscript(state.chatName, TranscriptTarget(state.preset, AgentRole.Chat, state.chatId))
                                    }.takeIf { state.chatId.isNotBlank() && state.ensembleChats == null },
                                    onPresetHintSeen = chatHint.takeIf { isChat },
                                    onBackground = background != null,
                                    onArchive = ({ archiveOpen = true }).takeIf { state.ensembleChats != null },
                                    onSubagents = ({ showSubagents = true }).takeIf {
                                        state.chatId.isNotBlank() && state.ensembleChats == null
                                    },
                                    subagents = remember(state.blocks) { subagentCount(AgentRole.Chat, state.blocks) },
                                )
                            },
                            snackbarHost = { if (activePanel.isBlank()) SnackbarHost(snackbars) },
                        ) {
                            if (state.ensembleChats != null) {
                                EnsembleRoom(
                                    state.chatId,
                                    state.ensembleChats.orEmpty(),
                                    state.participants,
                                    state.ensembleActivity,
                                    state.ensemblePrivateInStory,
                                    background = background,
                                    blurBackground = state.appearance.blurBackground,
                                    openChat = { open(AppRoute.EnsembleChat(state.chatId, it)) },
                                    openPrivate = { open(AppRoute.EnsembleChat(state.chatId, "", privateParticipant = it)) },
                                )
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
                                    (state.chatMode == "ensemble" || state.chatGreeting)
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
                                        { draft -> model.send(draft, AgentRole.Chat) },
                                        { modelPicker = it },
                                        onBranch = { model.branch(it) },
                                        onBranchReply = { model.branch(it, afterReply = true) },
                                        loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                                        onOpenPreset = { model.openPresetEditor() },
                                        onPresetHintSeen = homeHint,
                                        onCreatePreset = { model.openPresetEditor(create = true) },
                                        background = background,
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
                                            },
                                    )
                                }
                        }
                        if (archiveOpen && roomLifecycle == Lifecycle.State.RESUMED && state.ensembleChats != null) {
                            ArchivedChatPicker(load = { model.archivedChats(state.preset, state.chatId) }, scroll = archiveScroll,
                                close = { archiveOpen = false }, open = { chat ->
                                    open(AppRoute.ArchivedChat(state.preset, state.chatId, chat.id, chat.name))
                                })
                        }
                    }
                    page<AppRoute.ArchivedChat> { entry ->
                        val route = entry.toRoute<AppRoute.ArchivedChat>()
                        PageScaffold(
                            drawBehindNavigation = true,
                            topBar = { EnsembleMemberToolbar(route.name.ifBlank { stringResource(R.string.chat) }, back) },
                            snackbarHost = { SnackbarHost(snackbars) },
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
                        val (room, conversation, privateParticipant) = entry.toRoute<AppRoute.EnsembleChat>()
                        val privateChat = privateParticipant.isNotBlank()
                        val member = state.participants.firstOrNull { it.id == privateParticipant }
                        val info = state.ensembleChats?.firstOrNull { it.id == conversation }
                        val sceneId = if (privateChat) state.ensembleChatId else conversation
                        val selectionLoaded = state.chatId == room && state.ensembleChatId == sceneId &&
                            sceneId.isNotBlank() && state.ensemblePrivateParticipant == privateParticipant
                        val systemOnly = privateChat && !state.ensemblePrivateInStory
                        val activity = remember(state.ensembleActivity, sceneId, state.participants) {
                            orderedThinkingMembers(state.ensembleActivity.filter { it.conversation == sceneId }, state.participants)
                        }
                        LaunchedEffect(room, conversation, privateParticipant) {
                            model.openEnsembleChat(room, conversation, privateParticipant)
                        }
                        val focus = LocalFocusManager.current
                        PageScaffold(
                            drawBehindNavigation = true,
                            toolbarOnBackground = background != null,
                            topBar = {
                                if (privateChat) EnsembleMemberToolbar(
                                    member?.name ?: stringResource(R.string.ensemble_private_messages),
                                    back,
                                    onTrace = { open(AppRoute.EnsembleTrace(room, privateParticipant)) },
                                    onSubagents = ({ showSubagents = true }).takeIf { selectionLoaded },
                                    subagents = remember(state.ensembleBlocks) { subagentCount(AgentRole.Chat, state.ensembleBlocks) },
                                    onBackground = background != null,
                                ) else ChatToolbar(
                                    state,
                                    onMenu = {},
                                    onBack = back,
                                    conversationTitle = info?.name.orEmpty(),
                                    onSettings = {
                                        focus.clearFocus()
                                        open(AppRoute.Settings)
                                    },
                                    onRename = {},
                                    onPanel = {
                                        when (it) { "preset" -> model.openPresetEditor(); "env" -> open(AppRoute.AgentChat("env")); else -> panel = it }
                                    },
                                    onExportTranscript = {
                                        archives.exportTranscript(info?.name.orEmpty(),
                                            TranscriptTarget(state.preset, AgentRole.Chat, room, conversation))
                                    }.takeIf { state.chatId == room && state.ensembleChatId == conversation },
                                    onPresetHintSeen = chatHint.takeUnless { isChat },
                                    onBackground = background != null,
                                )
                            },
                            snackbarHost = { if (activePanel.isBlank()) SnackbarHost(snackbars) },
                        ) {
                            if (selectionLoaded)
                                screens.SaveableStateProvider("ensemble:$room:$sceneId") {
                                    AgentConversation(
                                        state.copy(blocks = state.ensembleBlocks),
                                        AgentRole.Chat,
                                        Modifier.fillMaxSize(),
                                        model::cancel,
                                        { draft -> model.send(draft, AgentRole.Chat) },
                                        { modelPicker = it },
                                        loadThumbnail = { model.thumbnail(AgentRole.Chat, it) },
                                        onBranch = { model.branch(it, conversation = sceneId) },
                                        onBranchReply = { model.branch(it, afterReply = true, conversation = sceneId) },
                                        background = background,
                                        displayAssets = remember(model, assetDownloader, state.preset, room, sceneId) {
                                            DisplayAssets(model, assetDownloader, state.preset, room, sceneId)
                                        },
                                        openUi =
                                            remember(model, room) {
                                                OpenUiInteractions(
                                                    reply = { id, text, data ->
                                                        model.respondToOpenUi(room, id, text, data)
                                                    },
                                                    restore = { id -> model.openUiDraft(room, id) },
                                                    save = { id, value ->
                                                        model.saveOpenUiDraft(room, id, value)
                                                    },
                                                )
                                            }.takeUnless { systemOnly },
                                        composerStatus = {
                                            if (systemOnly)
                                                PrivateMessageNotice(Modifier.padding(horizontal = 16.dp, vertical = 4.dp))
                                            if (!privateChat)
                                                EnsembleThinking(activity, Modifier.padding(horizontal = 16.dp))
                                        },
                                        systemMessageMode = systemOnly.takeIf { privateChat },
                                    )
                                }
                            else
                                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                                    CircularProgressIndicator()
                                }
                        }
                    }
                    page<AppRoute.EnsembleTrace> { entry ->
                        val (room, participant) = entry.toRoute<AppRoute.EnsembleTrace>()
                        val name = state.participants.firstOrNull { it.id == participant }?.name
                        val publicScenes = remember(state.ensembleChats) { state.ensembleChats.orEmpty().map { it.id }.toSet() }
                        if (state.chatId == room) {
                            EnsembleMemberTrace(
                                back = back,
                                subtitle = name,
                                snackbarHost = { SnackbarHost(snackbars) },
                                load = { model.loadEnsembleTrace(room, participant) },
                                activeScene = state.ensembleActivity.firstOrNull {
                                    it.participant == participant && it.conversation in publicScenes
                                }?.conversation,
                                displayAssets = { scene -> DisplayAssets(model, assetDownloader, state.preset, room, scene) },
                            )
                        }
                    }
                }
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
        modelPicker?.let { role ->
            AssignmentSheet(
                role,
                state,
                onDismiss = { modelPicker = null },
                onChoose = {
                    model.assign(role, it)
                    modelPicker = null
                },
                onManage = {
                    modelPicker = null
                    closePanel()
                    if (isChat) open(AppRoute.Settings)
                    open(if (state.providers.isEmpty()) AppRoute.Providers else AppRoute.Models)
                },
            )
        }
    }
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
    onBackground: Boolean = false,
    onArchive: (() -> Unit)? = null,
    onSubagents: (() -> Unit)? = null,
    subagents: Int = 0,
) {
    val hasChat = state.chatId.isNotEmpty()
    val motion = MaterialTheme.motionScheme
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
            if (onSubagents != null) SubagentAction(subagents, onClick = onSubagents)
            IconButton(onClick = onSettings) {
                Symbol("settings", stringResource(R.string.settings))
            }
            AnimatedVisibility(
                visible = hasChat,
                enter =
                    expandHorizontally(motion.fastSpatialSpec(), expandFrom = Alignment.End) +
                        fadeIn(motion.fastEffectsSpec()),
                exit =
                    shrinkHorizontally(motion.fastSpatialSpec(), shrinkTowards = Alignment.End) +
                        fadeOut(motion.fastEffectsSpec()),
            ) {
                ConversationActions(hasChat, open = onPanel, onPresetHintSeen = onPresetHintSeen,
                    onExportTranscript = onExportTranscript, canExportTranscript = state.canExportTranscript,
                    onArchive = onArchive)
            }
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

@OptIn(ExperimentalMaterial3Api::class)
private val LocalSettingsList = staticCompositionLocalOf { false }

@Composable
internal fun settingsListPadding(horizontal: androidx.compose.ui.unit.Dp, vertical: androidx.compose.ui.unit.Dp): PaddingValues {
    val bottom = if (LocalSettingsList.current) WindowInsets.safeDrawing.asPaddingValues().calculateBottomPadding() else 0.dp
    return PaddingValues(start = horizontal, end = horizontal, top = vertical, bottom = vertical + bottom)
}

@Composable
private fun SettingsPage(
    title: String,
    onBack: () -> Unit,
    snackbars: SnackbarHostState,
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
            )
        },
        snackbarHost = { SnackbarHost(snackbars) },
        drawBehindNavigation = true,
        content = {
            CompositionLocalProvider(LocalSettingsList provides true) {
                Box(Modifier.fillMaxSize().imePadding()) { content() }
            }
        },
    )
}

@Composable
internal fun PageScaffold(
    topBar: @Composable () -> Unit,
    snackbarHost: @Composable () -> Unit,
    drawBehindNavigation: Boolean = false,
    toolbarOnBackground: Boolean = false,
    content: @Composable () -> Unit,
) {
    val insets = ScaffoldDefaults.contentWindowInsets
    val bottomInsets = WindowInsets.safeDrawing.only(WindowInsetsSides.Bottom)
    Scaffold(
        topBar = topBar,
        snackbarHost = {
            Box(if (drawBehindNavigation) Modifier.windowInsetsPadding(bottomInsets) else Modifier) {
                snackbarHost()
            }
        },
        contentWindowInsets = if (drawBehindNavigation)
            insets.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal) else insets,
    ) { padding ->
        val contentInsets = if (drawBehindNavigation) Modifier else Modifier.imePadding()
        Box(Modifier.fillMaxSize().padding(padding).consumeWindowInsets(padding).then(contentInsets)) {
            val bar = chatToolbarColors(toolbarOnBackground)
            CompositionLocalProvider(LocalTraceBarColors provides TraceBarColors(bar.containerColor, bar.titleContentColor)) { content() }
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
private fun ConversationActions(
    enabled: Boolean,
    open: (String) -> Unit,
    onPresetHintSeen: (() -> Unit)? = null,
    onExportTranscript: (() -> Unit)? = null,
    canExportTranscript: Boolean = false,
    onArchive: (() -> Unit)? = null,
) {
    var menu by remember { mutableStateOf(false) }
    LaunchedEffect(enabled) { if (!enabled) menu = false }
    PresetEntryHint(stringResource(R.string.preset_chat_hint), onPresetHintSeen.takeUnless { menu }) {
        IconButton(
            onClick = {
                onPresetHintSeen?.invoke()
                menu = true
            },
            enabled = enabled,
        ) {
            Symbol("more_horiz", stringResource(R.string.more_options))
        }
    }
    DropdownMenu(menu && enabled, { menu = false }) {
        listOf("env" to R.string.world, "preset" to R.string.preset)
            .forEach { (panel, label) ->
                DropdownMenuItem(
                    text = { Text(stringResource(label)) },
                    leadingIcon = { Symbol(if (panel == "env") "auto_awesome" else "smart_toy") },
                    onClick = {
                        menu = false
                        open(panel)
                    },
                )
            }
        if (onExportTranscript != null) {
            DropdownMenuItem(
                text = { Text(stringResource(R.string.export_transcript)) },
                leadingIcon = { Symbol("share") },
                enabled = canExportTranscript,
                onClick = {
                    menu = false
                    onExportTranscript()
                },
            )
        }
        if (onArchive != null) {
            DropdownMenuItem(
                text = { Text(stringResource(R.string.ensemble_archived_chats)) },
                leadingIcon = { Symbol("archive") },
                onClick = {
                    menu = false
                    onArchive()
                },
            )
        }
    }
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
                        state.assigned(AgentRole.Title) != null &&
                            state.blocks.any { it.user && it.role == AgentRole.Chat },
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
    onBack: (() -> Unit)? = null,
    actions: @Composable () -> Unit = {},
    heightLimit: Dp = Dp.Unspecified,
    content: @Composable ColumnScope.() -> Unit,
) {
    val state =
        rememberBottomSheetState(
            initialValue = SheetValue.Hidden,
            enabledValues = setOf(SheetValue.Hidden, SheetValue.Expanded),
        )
    val scope = rememberCoroutineScope()
    val dismiss by rememberUpdatedState(onDismiss)
    ModalBottomSheet(
        onDismissRequest = onDismiss,
        sheetState = state,
        properties = ModalBottomSheetProperties(shouldDismissOnBackPress = onBack == null),
        contentWindowInsets = { WindowInsets.safeDrawing },
    ) {
        if (onBack != null) SheetPageBackHandler(onBack)
        Column(Modifier.heightIn(max = heightLimit).fillMaxSize()) {
            SheetHeading(title, onBack, actions) {
                scope.launch {
                    state.hide()
                    dismiss()
                }
            }
            CompositionLocalProvider(LocalTraceBarColors provides TraceBarColors(BottomSheetDefaults.ContainerColor, LocalContentColor.current)) { content() }
        }
    }
}

@Composable
private fun SheetPageBackHandler(onBack: () -> Unit) {
    val window = (LocalView.current.parent as? DialogWindowProvider)?.window
    if (Build.VERSION.SDK_INT < 33 || window == null) {
        BackHandler(onBack = onBack)
        return
    }
    val back by rememberUpdatedState(onBack)
    // Handle the page inside the sheet's own window while sheet dismissal is disabled.
    DisposableEffect(window) {
        val dispatcher = window.onBackInvokedDispatcher
        val callback = OnBackInvokedCallback { back() }
        dispatcher.registerOnBackInvokedCallback(OnBackInvokedDispatcher.PRIORITY_OVERLAY, callback)
        onDispose { dispatcher.unregisterOnBackInvokedCallback(callback) }
    }
}

@Composable
private fun SheetHeading(
    title: String,
    onBack: (() -> Unit)?,
    actions: @Composable () -> Unit,
    close: () -> Unit,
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
            maxLines = 1,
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
