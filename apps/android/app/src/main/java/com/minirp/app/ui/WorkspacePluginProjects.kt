package com.minirp.app.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Button
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.RadioButton
import androidx.compose.material3.SegmentedListItem
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import com.minirp.app.core.CoreClient
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch
import org.json.JSONObject

data class PluginProjectItem(
    val id: String,
    val name: String,
    val legacy: Boolean = false,
    val packageName: String = "",
    val signer: String = "",
    val hasDeployment: Boolean = false,
    val selected: Boolean = false,
)

data class PluginProjectsState(
    val preset: String = "",
    val selected: String = "",
    val items: List<PluginProjectItem> = emptyList(),
    val loaded: Boolean = false,
) {
    val current: PluginProjectItem?
        get() = items.firstOrNull { it.id == selected }

    fun matches(preset: String): Boolean = preset.isNotBlank() && this.preset == preset
}

internal fun decodePluginProjects(value: JSONObject): PluginProjectsState? {
    val preset = value.optString("preset")
    if (preset.isBlank()) return null
    val selected = value.optString("selected")
    val items = value.optJSONArray("items")?.objects()?.mapNotNull { item ->
        val id = item.optString("id")
        val name = item.optString("name")
        if (id.isBlank() || name.isBlank()) null
        else PluginProjectItem(
            id = id,
            name = name,
            legacy = item.optBoolean("legacy"),
            packageName = item.optString("packageName"),
            signer = item.optString("signer"),
            hasDeployment = item.optBoolean("hasDeployment", item.optBoolean("deployment")),
            selected = item.optBoolean("selected") || id == selected,
        )
    }.orEmpty()
    return PluginProjectsState(preset, selected, items, loaded = true)
}

internal class WorkspacePluginProjects(
    private val client: suspend () -> CoreClient,
    private val receive: suspend (JSONObject) -> Unit,
) {
    suspend fun list(preset: String): PluginProjectsState = request("plugin_projects", preset)

    suspend fun create(preset: String, name: String): PluginProjectsState =
        request("plugin_project_create", preset) { put("name", name) }

    suspend fun select(preset: String, id: String): PluginProjectsState =
        request("plugin_project_select", preset) { put("id", id) }

    private suspend fun request(
        op: String,
        preset: String,
        build: JSONObject.() -> Unit = {},
    ): PluginProjectsState {
        val result = client().query(JSONObject().put("op", op).put("preset", preset).apply(build))
        check(result.optString("kind") == "plugin_projects") { "Unexpected plugin project response." }
        receive(result)
        return decodePluginProjects(result) ?: PluginProjectsState(preset = preset, loaded = true)
    }
}

@Composable
internal fun PluginProjectsSheet(
    preset: String,
    projects: PluginProjectsState,
    onRefresh: suspend () -> PluginProjectsState,
    onCreate: suspend (String) -> PluginProjectsState,
    onSelect: suspend (String) -> PluginProjectsState,
    onDismiss: () -> Unit,
) {
    val fallbackError = stringResource(R.string.error)
    val scope = rememberCoroutineScope()
    var list by remember(preset) { mutableStateOf(projects.takeIf { it.matches(preset) }) }
    var loading by remember(preset) { mutableStateOf(list == null || !list!!.loaded) }
    var pending by remember(preset) { mutableStateOf<String?>(null) }
    var problem by remember(preset) { mutableStateOf<String?>(null) }
    var name by rememberSaveable(preset) { mutableStateOf("") }
    LaunchedEffect(preset) {
        loading = true
        try {
            val result = onRefresh()
            if (result.matches(preset)) list = result
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            problem = failure.message?.takeIf(String::isNotBlank) ?: fallbackError
        } finally {
            loading = false
        }
    }
    val current = list?.takeIf { it.matches(preset) } ?: projects.takeIf { it.matches(preset) }
        ?: PluginProjectsState(preset = preset)
    val busy = pending != null
    fun select(item: PluginProjectItem) {
        if (busy) return
        pending = "select:${item.id}"
        problem = null
        scope.launch {
            try {
                val result = onSelect(item.id)
                if (result.matches(preset)) list = result
                pending = null
                onDismiss()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                problem = failure.message?.takeIf(String::isNotBlank) ?: fallbackError
            } finally {
                pending = null
            }
        }
    }
    fun create() {
        val trimmed = name.trim()
        if (trimmed.isEmpty() || busy) return
        pending = "create"
        problem = null
        scope.launch {
            try {
                val result = onCreate(trimmed)
                if (result.matches(preset)) list = result
                name = ""
                pending = null
                onDismiss()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                problem = failure.message?.takeIf(String::isNotBlank) ?: fallbackError
            } finally {
                pending = null
            }
        }
    }
    FullSheetFrame(onDismiss) { close ->
        SheetHeading(stringResource(R.string.plugin_projects), onBack = null, actions = {}, close = close)
        problem?.let { message ->
            Text(
                message,
                Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 4.dp)
                    .testTag("plugin-project-error")
                    .semantics { liveRegion = LiveRegionMode.Assertive },
                color = MaterialTheme.colorScheme.error,
                style = MaterialTheme.typography.bodyMedium,
            )
        }
        FadingLazyColumn(
            Modifier.weight(1f).fillMaxWidth().selectableGroup().testTag("plugin-projects-list"),
            contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap),
        ) {
            if (current.items.isEmpty()) {
                item(key = if (loading) "loading" else "empty", contentType = "message") {
                    if (loading) {
                        LoadingStatus(stringResource(R.string.running), Modifier.padding(16.dp))
                    } else {
                        Text(
                            stringResource(R.string.plugin_project_empty),
                            Modifier.padding(horizontal = 4.dp, vertical = 12.dp),
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            } else {
                itemsIndexedProjects(current.items, ::select, busy)
            }
        }
        HorizontalDivider()
        Column(
            Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 10.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Text(
                stringResource(R.string.plugin_project_new),
                style = MaterialTheme.typography.titleSmall,
                color = MaterialTheme.colorScheme.primary,
            )
            OutlinedTextField(
                value = name,
                onValueChange = { value -> name = value.filterNot(Char::isISOControl).take(120) },
                modifier = Modifier.fillMaxWidth().testTag("plugin-project-name"),
                label = { Text(stringResource(R.string.plugin_project_name)) },
                singleLine = true,
                enabled = !busy,
                keyboardOptions = KeyboardOptions(imeAction = ImeAction.Done),
                keyboardActions = KeyboardActions(onDone = { create() }),
            )
            Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End, verticalAlignment = Alignment.CenterVertically) {
                Button(
                    onClick = ::create,
                    enabled = !busy && name.isNotBlank(),
                    modifier = Modifier.heightIn(min = 48.dp).testTag("plugin-project-create"),
                ) {
                    Text(stringResource(R.string.plugin_project_create))
                }
            }
        }
    }
}

private fun androidx.compose.foundation.lazy.LazyListScope.itemsIndexedProjects(
    projects: List<PluginProjectItem>,
    onSelect: (PluginProjectItem) -> Unit,
    busy: Boolean,
) {
    items(
        projects.size,
        key = { index -> "project:${projects[index].id}" },
        contentType = { "project" },
    ) { index ->
        val item = projects[index]
        val legacyLabel = if (item.legacy) stringResource(R.string.plugin_project_legacy) else ""
        SegmentedListItem(
            selected = item.selected,
            onClick = { if (!busy) onSelect(item) },
            shapes = ListItemDefaults.segmentedShapes(index, projects.size),
            colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
            modifier = Modifier.testTag("plugin-project-row:${item.id}"),
            leadingContent = { RadioButton(selected = item.selected, onClick = null) },
            supportingContent = if (item.packageName.isNotBlank() || legacyLabel.isNotBlank()) {
                {
                    Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        if (item.packageName.isNotBlank()) Text(
                            item.packageName,
                            style = MaterialTheme.typography.bodySmall,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                        if (legacyLabel.isNotBlank()) Text(
                            legacyLabel,
                            style = MaterialTheme.typography.labelSmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            } else null,
        ) {
            Text(item.name, maxLines = 2, overflow = TextOverflow.Ellipsis)
        }
    }
}
