package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavController
import androidx.navigation.toRoute
import com.minirp.app.R
import android.util.LruCache
import androidx.navigation.NavGraphBuilder

internal fun NavGraphBuilder.settingsRoutes(
    model: ChatViewModel,
    currentState: () -> ChatState,
    navigation: NavController,
    snackbars: SnackbarHostState,
    backFrom: (NavBackStackEntry) -> () -> Unit,
    open: (AppRoute, NavBackStackEntry?) -> Unit,
    openLink: (PluginSetting) -> Unit,
    pluginPages: () -> LruCache<Pair<String, String>, PluginSetting>,
    exportPlugin: (PluginInfo) -> Unit,
    backgroundTurnsEnabled: () -> Boolean,
    authorizeBackgroundTurns: () -> ((Boolean) -> Unit)?,
    pickTier: (AgentModelTier) -> Unit,
    pickModel: (AgentRole) -> Unit,
) {
    page<AppRoute.Settings> { entry ->
        val state = currentState()
        SettingsPage(stringResource(R.string.settings), backFrom(entry), snackbars) {
            DeclaredSettingsScreen(
                state.pluginSettings.filter { it.plugin == "base" },
                state,
                model,
                onPage = { open(it, entry) },
                onLink = {
                    if (navigation.currentBackStackEntry == entry) openLink(it)
                },
            )
        }
    }
    page<AppRoute.Providers> { entry ->
        val state = currentState()
        var help by rememberSaveable { mutableStateOf(false) }
        SettingsPage(stringResource(R.string.providers), backFrom(entry), snackbars,
            actions = { HelpIconButton { help = true } }) {
            ProvidersScreen(state, Modifier.fillMaxSize()) { open(AppRoute.Provider(it), entry) }
        }
        if (help) SetupHelpDialog { help = false }
    }
    page<AppRoute.Provider> { entry ->
        val state = currentState()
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
        val state = currentState()
        val back = backFrom(entry)
        SettingsPage(stringResource(R.string.research_apis), back, snackbars) {
            ResearchSettingsScreen(state.research, back) {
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
                backgroundTurnsEnabled(),
                authorizeBackgroundTurns(), model.bubbles,
            )
        }
    }
    page<AppRoute.Plugins> { entry ->
        val state = currentState()
        SettingsPage(stringResource(R.string.plugins), backFrom(entry), snackbars) {
            PluginsScreen(state, model, Modifier.fillMaxSize()) { plugin ->
                open(AppRoute.PluginDetails(plugin.id), entry)
            }
        }
    }
    page<AppRoute.PluginDetails> { entry ->
        val state = currentState()
        val back = backFrom(entry)
        val id = entry.toRoute<AppRoute.PluginDetails>().id
        val plugin = state.installedPlugins.firstOrNull { it.id == id }
        val loaded = state.installedPlugins.isNotEmpty()
        LaunchedEffect(plugin, loaded) {
            if (plugin == null && loaded && navigation.currentBackStackEntry == entry) back()
        }
        SettingsPage(plugin?.displayName().orEmpty(), back, snackbars) {
            if (plugin != null) {
                PluginDetailsScreen(
                    plugin,
                    state,
                    model,
                    onExport = { exportPlugin(plugin) },
                    onPage = { open(it, entry) },
                    onLink = {
                        if (navigation.currentBackStackEntry == entry) openLink(it)
                    },
                )
            }
        }
    }
    page<AppRoute.PluginPage> { entry ->
        val state = currentState()
        val settingPages = pluginPages()
        val (plugin, key) = remember(entry) { entry.toRoute<AppRoute.PluginPage>() }
        val pageKey = plugin to key
        val initial = remember(settingPages, pageKey) {
            settingPages.get(pageKey) ?: state.pluginSettings.findSetting(plugin, key)
        }
        var pageReady by remember(pageKey, settingPages) { mutableStateOf(settingPages.get(pageKey) != null) }
        val setting by
            produceState(
                initial, pageKey, settingPages,
            ) {
                value = initial
                pageReady = settingPages.get(pageKey) != null
                try {
                    value = settingPages.get(pageKey)?.takeIf { plugin == "base" && (key == "notices" || key.startsWith("license-")) }
                        ?: model.plugins.page(plugin, key).also {
                        settingPages.put(pageKey, it)
                    }
                } catch (cancelled: kotlinx.coroutines.CancellationException) {
                    throw cancelled
                } catch (failure: Exception) {
                    model.pluginFailure(failure)
                } finally {
                    pageReady = true
                }
            }
        SettingsPage(setting?.let { SettingTitle(it) }.orEmpty(), backFrom(entry), snackbars) {
            if (!pageReady) Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                LoadingStatus(stringResource(R.string.running), Modifier.padding(16.dp))
            } else setting?.let { content ->
                DeclaredSettingsScreen(
                    if (content.markdown.isBlank() && content.localizedMarkdown.isBlank() && content.assetUrl == null)
                        content.children
                    else
                        listOf(
                            content.copy(type = "markdown", children = emptyList())
                        ) + content.children,
                    state,
                    model,
                    licenseIndex = plugin == "base" && key == "notices",
                    onPage = { open(it, entry) },
                    onLink = {
                        if (navigation.currentBackStackEntry == entry) openLink(it)
                    },
                )
            }
        }
    }
    page<AppRoute.Models> { entry ->
        val state = currentState()
        SettingsPage(stringResource(R.string.models), backFrom(entry), snackbars,
            actions = { HelpIconButton(model::openModelHelp) }) {
            ModelsScreen(
                state,
                model,
                Modifier.fillMaxSize(),
                onProviders = { open(AppRoute.Providers, null) },
            )
        }
    }
    page<AppRoute.Agents> { entry ->
        val state = currentState()
        SettingsPage(stringResource(R.string.agents_settings), backFrom(entry), snackbars,
            actions = { HelpIconButton(model::openModelHelp) }) {
            AgentModelsScreen(state, model, Modifier.fillMaxSize(),
                onAssignTier = pickTier, onAssign = pickModel)
        }
    }
}

@Composable
internal fun SettingsPage(
    title: String,
    onBack: () -> Unit,
    snackbars: SnackbarHostState,
    actions: @Composable RowScope.() -> Unit = {},
    content: @Composable () -> Unit,
) {
    PageScaffold(
        topBar = {
            AppTopBar(
                title = {
                    Text(title, Modifier.semantics { heading() }, maxLines = 3, overflow = TextOverflow.Ellipsis,
                        style = if (largeSettingsText()) MaterialTheme.typography.titleMedium else LocalTextStyle.current)
                },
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

private fun List<PluginSetting>.findSetting(plugin: String, key: String): PluginSetting? {
    for (item in this) {
        if (item.plugin == plugin && item.key == key) return item
        item.children.findSetting(plugin, key)?.let {
            return it
        }
    }
    return null
}
