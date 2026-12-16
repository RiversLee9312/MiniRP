package com.minirp.app.ui

import android.content.Context
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.paging.compose.collectAsLazyPagingItems
import androidx.paging.compose.itemKey
import com.minirp.app.R
import com.minirp.app.data.AttachmentStore
import java.io.File
import java.util.UUID
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject

@Composable
internal fun PluginsScreen(
    state: ChatState,
    model: ChatViewModel,
    modifier: Modifier,
    onOpen: (PluginInfo) -> Unit,
) {
    val context = LocalContext.current
    var candidate by remember { mutableStateOf<Pair<File, PluginInfo>?>(null) }
    val scope = rememberCoroutineScope()
    val installer =
        rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
            if (uri != null)
                scope.launch {
                    var file: File? = null
                    try {
                        file = stagePlugin(context, uri)
                        candidate = file to model.plugins.inspect(file)
                    } catch (failure: Exception) {
                        file?.delete()
                        model.pluginFailure(failure)
                    }
                }
        }
    LazyColumn(modifier, contentPadding = PaddingValues(horizontal = 16.dp, vertical = 16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
        if (state.legacyPluginsDisabled) item(key = "legacy-plugins", contentType = "notice") {
            Text(stringResource(R.string.plugin_upgrade_detail), style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        item(key = "install", contentType = "action") {
            FilledTonalButton(onClick = { installer.launch(arrayOf("*/*")) }) {
                Symbol("add", size = 18)
                Spacer(Modifier.width(8.dp))
                Text(stringResource(R.string.install_plugin))
            }
        }
        items(state.installedPlugins, key = { it.id }, contentType = { "plugin" }) { plugin ->
            Surface(shape = MaterialTheme.shapes.large, color = MaterialTheme.colorScheme.surfaceContainerLow) {
                SettingsRow(
                    content = { Text(plugin.name) },
                    supportingContent = { Text(stringResource(plugin.status)) },
                    leadingContent = { Symbol("extension") },
                    trailingContent = { Symbol("chevron_right") },
                    modifier = Modifier.testTag("plugin:${plugin.id}").clickable(role = Role.Button) { onOpen(plugin) },
                    colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
                )
            }
        }
    }
    candidate?.let { (file, plugin) ->
        fun discard() {
            candidate = null
            file.delete()
        }
        AlertDialog(
            onDismissRequest = ::discard,
            title = { Text(plugin.name) },
            text = {
                val permissions = plugin.permissions.map { permission ->
                    if (permission == "workspace.execute") stringResource(R.string.permission_workspace_execute) else permission
                }
                Text(
                    (listOf(plugin.packageName, plugin.signer) +
                            permissions +
                            plugin.network)
                        .filter(String::isNotBlank)
                        .joinToString("\n")
                )
            },
            dismissButton = {
                TextButton(onClick = ::discard) { Text(stringResource(R.string.cancel)) }
            },
            confirmButton = {
                Button(
                    onClick = {
                        candidate = null
                        scope.launch {
                            try {
                                model.plugins.install(file)
                            } catch (failure: Exception) {
                                model.pluginFailure(failure)
                            } finally {
                                file.delete()
                            }
                        }
                    }
                ) {
                    Text(stringResource(R.string.install_plugin))
                }
            },
        )
    }
}

@Composable
internal fun PluginDetailsScreen(
    plugin: PluginInfo,
    state: ChatState,
    model: ChatViewModel,
    onExport: () -> Unit,
    onPage: (AppRoute.PluginPage) -> Unit,
    onLink: (PluginSetting) -> Unit,
) {
    val scope = rememberCoroutineScope()
    var editingScope by rememberSaveable(plugin.id) { mutableStateOf(false) }
    var confirmingRemoval by rememberSaveable(plugin.id) { mutableStateOf(false) }
    var updating by remember(plugin.id) { mutableStateOf(false) }
    fun update(operation: () -> Job) {
        if (updating) return
        updating = true
        val pending = operation()
        scope.launch {
            try {
                pending.join()
            } finally {
                updating = false
            }
        }
    }
    val enabled = !updating
    val colors = MaterialTheme.colorScheme
    val canRun = plugin.command && plugin.availableIn(state.preset)
    LazyColumn(
        Modifier.fillMaxSize().testTag("plugin-details:${plugin.id}"),
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        item(key = "identity") {
            Surface(shape = MaterialTheme.shapes.extraLarge, color = colors.surfaceContainer) {
                SettingsRow(
                    content = { Text(stringResource(plugin.status)) },
                    supportingContent = { Text(plugin.packageName.ifBlank { plugin.id }) },
                    leadingContent = { Symbol("extension", size = 28) },
                    trailingContent = if (plugin.builtIn) null else {
                        { Switch(checked = plugin.enabled, onCheckedChange = null, enabled = enabled) }
                    },
                    modifier = if (plugin.builtIn) Modifier else Modifier.testTag("plugin-enabled:${plugin.id}")
                        .toggleable(plugin.enabled, enabled = enabled, role = Role.Switch) { next ->
                            update { model.plugins.setEnabled(plugin.id, next) }
                        },
                    colors = ListItemDefaults.colors(containerColor = colors.surfaceContainer),
                )
            }
        }
        if (canRun || !plugin.builtIn) {
            item(key = "actions") {
                Surface(shape = MaterialTheme.shapes.large, color = colors.surfaceContainerLow) {
                    Column {
                        if (canRun) {
                            PluginDetailAction(R.string.run_plugin, "play_arrow", enabled) { model.plugins.run(plugin.id) }
                        }
                        if (!plugin.builtIn) {
                            if (canRun) HorizontalDivider(Modifier.padding(horizontal = 16.dp))
                            PluginDetailAction(R.string.plugin_scope, "tune", enabled, support = plugin.scope.mode.label) {
                                editingScope = true
                            }
                            HorizontalDivider(Modifier.padding(horizontal = 16.dp))
                            PluginDetailAction(
                                R.string.export_archive, "download", enabled && !state.archiveBusy,
                                Modifier.testTag("plugin-export:${plugin.id}"),
                                onClick = onExport,
                            )
                        }
                    }
                }
            }
        }
        if (!plugin.builtIn) {
            if (plugin.availableIn(state.preset) && plugin.signer.isNotBlank() &&
                "secrets" in plugin.permissions && "http" in plugin.permissions) {
                item(key = "credentials") {
                    PluginCredentialEditor(plugin.generation, enabled) { config, done ->
                        update { model.plugins.configureCredential(plugin, config, done) }
                    }
                }
            }
            declaredSettingsRows(
                state.pluginSettings.filter { it.plugin == plugin.id },
                state,
                model,
                onPage,
                onLink,
            )
            item(key = "uninstall") {
                OutlinedButton(
                    onClick = { confirmingRemoval = true }, enabled = enabled && !state.archiveBusy,
                    modifier = Modifier.fillMaxWidth().testTag("plugin-uninstall:${plugin.id}"),
                    colors = ButtonDefaults.outlinedButtonColors(contentColor = colors.error),
                ) {
                    Symbol("delete", size = 18)
                    Spacer(Modifier.width(8.dp))
                    Text(stringResource(R.string.remove_plugin))
                }
            }
        }
    }
    if (editingScope) PluginScopeSheet(plugin, model, onDismiss = { editingScope = false })
    if (confirmingRemoval) {
        val dismiss = { confirmingRemoval = false }
        AlertDialog(
            onDismissRequest = dismiss,
            title = { Text(stringResource(R.string.uninstall_plugin_title, plugin.name)) },
            dismissButton = { TextButton(onClick = dismiss) { Text(stringResource(R.string.cancel)) } },
            confirmButton = {
                Button(
                    onClick = {
                        dismiss()
                        update { model.plugins.remove(plugin.id) }
                    },
                    colors = ButtonDefaults.buttonColors(containerColor = colors.error, contentColor = colors.onError),
                ) { Text(stringResource(R.string.remove_plugin)) }
            },
        )
    }
}

@Composable
private fun PluginDetailAction(
    label: Int, icon: String, enabled: Boolean, modifier: Modifier = Modifier, support: Int? = null,
    onClick: () -> Unit,
) {
    val colors = MaterialTheme.colorScheme
    SettingsRow(
        content = { Text(stringResource(label)) },
        leadingContent = { Symbol(icon) },
        supportingContent = support?.let { { Text(stringResource(it)) } },
        trailingContent = if (support == null) null else { { Symbol("chevron_right") } },
        modifier = modifier.clickable(enabled = enabled, role = Role.Button, onClick = onClick),
        colors = ListItemDefaults.colors(containerColor = colors.surfaceContainerLow),
        enabled = enabled,
    )
}

@Composable
private fun PluginScopeSheet(plugin: PluginInfo, model: ChatViewModel, onDismiss: () -> Unit) {
    val presets = model.presets.collectAsLazyPagingItems()
    var mode by rememberSaveable(plugin.id) { mutableStateOf(plugin.scope.mode) }
    var checked by rememberSaveable(plugin.id) { mutableStateOf(ArrayList(plugin.scope.presets)) }
    var saving by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    FullSheetFrame(onDismiss) { close ->
        SheetHeading(stringResource(R.string.plugin_scope), null, {}, close)
        LazyColumn(Modifier.weight(1f).fillMaxWidth()) {
            item(key = "mode", contentType = "mode") {
                Column(Modifier.selectableGroup()) {
                    PluginScopeMode.entries.forEach { option ->
                        SettingsRow(
                            content = { Text(stringResource(option.label)) },
                            leadingContent = {
                                RadioButton(selected = mode == option, onClick = null)
                            },
                            modifier =
                                Modifier.selectable(
                                    selected = mode == option,
                                    role = Role.RadioButton,
                                    enabled = !saving,
                                    onClick = { mode = option },
                                ),
                        )
                    }
                }
            }
            if (mode != PluginScopeMode.Global) {
                items(
                    presets.itemCount,
                    key = presets.itemKey { "preset:${it.id}" },
                    contentType = { "preset" },
                ) { index ->
                    val preset = presets[index] ?: return@items
                    val selected = preset.id in checked
                    SettingsRow(
                        content = { Text(preset.name) },
                        leadingContent = { Checkbox(checked = selected, onCheckedChange = null) },
                        modifier =
                            Modifier.toggleable(
                                value = selected,
                                role = Role.Checkbox,
                                enabled = !saving,
                            ) { value ->
                                checked =
                                    ArrayList(
                                        if (value) checked + preset.id else checked - preset.id
                                    )
                            },
                    )
                }
                pagingStatus(presets)
            }
        }
        EditorActions {
            TextButton(onClick = close, enabled = !saving) { Text(stringResource(R.string.cancel)) }
            Button(
                onClick = {
                    saving = true
                    scope.launch {
                        try {
                            model.plugins.setScope(plugin.id, PluginScope(mode, checked.toSet()))
                            close()
                        } catch (cancelled: kotlinx.coroutines.CancellationException) {
                            throw cancelled
                        } catch (failure: Exception) {
                            model.pluginFailure(failure)
                        } finally {
                            saving = false
                        }
                    }
                },
                enabled = !saving && (mode != PluginScopeMode.Include || checked.isNotEmpty()),
            ) {
                Text(stringResource(R.string.save))
            }
        }
    }
}

private suspend fun stagePlugin(context: Context, uri: android.net.Uri): File =
    withContext(Dispatchers.IO) {
        val file = context.cacheDir.resolve(UUID.randomUUID().toString() + ".plugin")
        try {
            val input = context.contentResolver.openInputStream(uri) ?: error("Cannot open plugin")
            input.use { source ->
                file.outputStream().use { output ->
                    val buffer = ByteArray(64 * 1024)
                    var size = 0L
                    while (true) {
                        kotlinx.coroutines.currentCoroutineContext().ensureActive()
                        val read = source.read(buffer)
                        if (read < 0) break
                        size += read
                        check(size <= 128L * 1024 * 1024) { "Plugin package is too large." }
                        output.write(buffer, 0, read)
                    }
                }
            }
            file
        } catch (failure: Exception) {
            file.delete()
            throw failure
        }
    }
