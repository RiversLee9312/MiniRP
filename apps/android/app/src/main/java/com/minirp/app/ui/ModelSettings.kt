package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.CancellationException

internal val ModelSettingsWidth = 640.dp
internal val ModelListPadding = PaddingValues(start = 16.dp, top = 12.dp, end = 16.dp, bottom = 24.dp)

@Composable
internal fun ModelsScreen(
    state: ChatState,
    model: ChatViewModel,
    modifier: Modifier,
    onProviders: () -> Unit,
) {
    val catalogScroll = rememberLazyListState()
    var providerId by rememberSaveable { mutableStateOf("") }
    var query by rememberSaveable { mutableStateOf("") }
    val provider = state.providers.find { it.id == providerId } ?: state.providers.firstOrNull()
    Column(modifier, horizontalAlignment = Alignment.CenterHorizontally) {
        val listModifier = Modifier.weight(1f).widthIn(max = ModelSettingsWidth).fillMaxWidth().testTag("models-list")
        ModelCatalogContent(state, model, provider, query, { query = it },
            { providerId = it; query = "" }, onProviders, catalogScroll, listModifier)
    }
    ModelSettingsHelp(model, state.assigned(AgentRole.Chat), state.professionalMode)
}

@Composable
internal fun AgentModelsScreen(
    state: ChatState, model: ChatViewModel, modifier: Modifier,
    onAssignTier: (AgentModelTier) -> Unit, onAssign: (AgentRole) -> Unit,
) {
    val rolesScroll = rememberLazyListState()
    val tiersScroll = rememberLazyListState()
    val useTiers = state.modelAssignmentMode == AgentModelMode.Tiers
    Column(modifier, horizontalAlignment = Alignment.CenterHorizontally) {
        val tabs: @Composable () -> Unit = {
            Tab(useTiers, { model.setAgentModelMode(AgentModelMode.Tiers) },
                text = { Text(stringResource(R.string.models_by_tier), textAlign = TextAlign.Center) },
                modifier = Modifier.testTag("agent-models-by-tier"))
            Tab(!useTiers, { model.setAgentModelMode(AgentModelMode.Roles) },
                text = { Text(stringResource(R.string.models_by_role), textAlign = TextAlign.Center) },
                modifier = Modifier.testTag("agent-models-by-role"))
        }
        val selected = if (useTiers) 0 else 1
        val tabWidth = Modifier.widthIn(max = ModelSettingsWidth)
        if (largeSettingsText()) {
            PrimaryScrollableTabRow(selectedTabIndex = selected, modifier = tabWidth, edgePadding = 12.dp, tabs = tabs)
        } else {
            PrimaryTabRow(selectedTabIndex = selected, modifier = tabWidth, tabs = tabs)
        }
        val listModifier = Modifier.weight(1f).widthIn(max = ModelSettingsWidth).fillMaxWidth().testTag("models-list")
        if (useTiers) {
            ModelTierAssignments(state, onAssign, onAssignTier, tiersScroll, listModifier)
        } else {
            ModelAssignments(state, onAssign, rolesScroll, listModifier)
        }
    }
    ModelSettingsHelp(model, state.assigned(AgentRole.Chat), state.professionalMode)
}

@Composable
private fun ModelTierAssignments(
    state: ChatState, onAssign: (AgentRole) -> Unit, onAssignTier: (AgentModelTier) -> Unit,
    scroll: LazyListState, modifier: Modifier,
) {
    val mediaRoles = remember { AgentRole.entries.filter { it.independentModel } }
    LazyColumn(modifier, state = scroll, contentPadding = ModelListPadding,
        verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
        itemsIndexed(AgentModelTier.entries, key = { _, tier -> "tier:${tier.id}" }, contentType = { _, _ -> "tier" }) { index, tier ->
            val roles = AgentRole.entries.filter { it.modelTier == tier && !it.independentModel }
            val roleLabels = roles.map { stringResource(it.modelLabel) }.joinToString(" · ")
            val fallback = if (tier == AgentModelTier.Primary) R.string.select_model else R.string.use_chat_model
            SegmentedListItem(
                onClick = { onAssignTier(tier) },
                modifier = Modifier.testTag("agent-tier-${tier.id}"),
                shapes = ListItemDefaults.segmentedShapes(index, AgentModelTier.entries.size),
                colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
                leadingContent = if (largeSettingsText()) null else ({ Symbol(tier.symbol, size = 20) }),
                supportingContent = {
                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        if (roleLabels.isNotBlank()) Text(roleLabels, style = MaterialTheme.typography.bodySmall)
                        SecondaryLabel(state.tierSelection(tier)?.choice?.name ?: stringResource(fallback))
                    }
                },
                trailingContent = { Symbol("chevron_right") },
            ) { Text(stringResource(tier.label)) }
        }
        item(key = "assignment-gap", contentType = "space") { Spacer(Modifier.height(14.dp)) }
        modelAssignmentRows(mediaRoles, state, onAssign)
    }
}

@Composable
private fun ModelAssignments(
    state: ChatState,
    onAssign: (AgentRole) -> Unit,
    scroll: LazyListState,
    modifier: Modifier,
) {
    val assignmentRoles = remember { AgentRole.entries.filter { !it.independentModel } }
    val descriptionRoles = remember { AgentRole.entries.filter { it.independentModel } }
    LazyColumn(modifier, state = scroll, contentPadding = ModelListPadding,
        verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
        modelAssignmentRows(assignmentRoles, state, onAssign)
        item(key = "assignment-gap", contentType = "space") { Spacer(Modifier.height(14.dp)) }
        modelAssignmentRows(descriptionRoles, state, onAssign)
    }
}

private fun LazyListScope.modelAssignmentRows(roles: List<AgentRole>, state: ChatState, onAssign: (AgentRole) -> Unit) {
    itemsIndexed(roles, key = { _, role -> "assignment:${role.id}" }, contentType = { _, _ -> "assignment" }) { index, role ->
        val selection = state.assigned(role)
        SegmentedListItem(
            onClick = { onAssign(role) },
            shapes = ListItemDefaults.segmentedShapes(index, roles.size),
            colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
            supportingContent = {
                SecondaryLabel(selection?.choice?.name ?: stringResource(
                    if (!role.independentModel) R.string.select_model else R.string.media_description_off,
                ))
            },
            leadingContent = if (largeSettingsText()) null else ({ Symbol(role.assignmentSymbol, size = 20) }),
            trailingContent = { Symbol("chevron_right") },
        ) { Text(stringResource(role.modelLabel)) }
    }
}

internal val AgentRole.assignmentSymbol: String
    get() = when (this) {
        AgentRole.Chat -> "chat_bubble"
        AgentRole.Search -> "search"
        AgentRole.World -> "public"
        AgentRole.Browser -> "browse"
        AgentRole.Preset -> "auto_stories"
        AgentRole.Plugin -> "extension"
        AgentRole.ImageDescription -> "image"
        AgentRole.AudioDescription -> "graphic_eq"
        AgentRole.Embedding -> "schema"
    }

@Composable
private fun ModelCatalogContent(
    state: ChatState,
    model: ChatViewModel,
    provider: ProviderConfig?,
    query: String,
    onQueryChange: (String) -> Unit,
    onProvider: (String) -> Unit,
    onProviders: () -> Unit,
    scroll: LazyListState,
    modifier: Modifier,
) {
    var editingModel by rememberSaveable(provider?.id) { mutableStateOf<String?>(null) }
    var addingById by rememberSaveable(provider?.id) { mutableStateOf(false) }
    if (provider == null) {
        Column(modifier.verticalScroll(rememberScrollState()).padding(ModelListPadding), horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp, Alignment.CenterVertically)) {
            Surface(shape = MaterialTheme.shapes.extraLarge, color = MaterialTheme.colorScheme.secondaryContainer) {
                Box(Modifier.size(56.dp), contentAlignment = Alignment.Center) { Symbol("cloud", size = 28) }
            }
            Text(stringResource(R.string.no_provider_configured), style = MaterialTheme.typography.bodyLarge,
                textAlign = TextAlign.Center)
            Button(onClick = onProviders) {
                Text(stringResource(R.string.add_provider))
            }
        }
        return
    }
    LaunchedEffect(provider.id) {
        if (provider.id !in state.modelCatalogs) model.refreshModels(provider)
    }
    val catalog = state.modelCatalogs[provider.id] ?: ModelCatalog(loading = true)
    val configured = remember(state.savedModels, provider.id) {
        state.savedModels.filter { it.provider == provider.id }.associateBy { it.choice.id }
    }
    val models = remember(catalog.choices, configured, query) {
        val keyword = query.trim()
        (catalog.choices + configured.values.map { it.choice })
            .distinctBy { it.id }
            .filter { it.name.contains(keyword, true) || it.id.contains(keyword, true) }
    }
    LazyColumn(modifier, state = scroll, contentPadding = ModelListPadding,
        verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
        item(key = "catalog-controls", contentType = "controls") {
            Column(Modifier.padding(bottom = 12.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
                ModelProviderPicker(provider, state.providers, onProvider, onProviders)
                ModelSearchField(query, onQueryChange)
                FlowRow(
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    FilledTonalButton(onClick = { addingById = true }) {
                        Symbol("add", size = 18)
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.add_model_by_id))
                    }
                    OutlinedButton(onClick = { model.refreshModels(provider) }, enabled = !catalog.loading) {
                        Text(stringResource(R.string.refresh_models))
                    }
                }
                if (!catalog.loading) catalog.error?.let { ModelMessage(it, "info", error = true) }
            }
        }
        if (catalog.loading) {
            item(key = "catalog-loading", contentType = "progress") {
                LoadingStatus(stringResource(R.string.running), Modifier.padding(bottom = 8.dp)
                    .testTag("model-catalog-loading"), compact = true)
            }
        } else if (models.isEmpty() && catalog.error == null) {
            item(key = "catalog-empty", contentType = "message") {
                ModelMessage(stringResource(R.string.no_models), if (query.isBlank()) "model_training" else "search")
            }
        }
        if (!catalog.loading) itemsIndexed(models, key = { _, choice -> "model:${provider.id}:${choice.id}" },
            contentType = { _, _ -> "catalog-model" }) { index, choice ->
            val checked = choice.id in configured
            val stacked = largeSettingsText()
            val actions: @Composable () -> Unit = {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (checked) {
                        IconButton(onClick = { editingModel = choice.id }) {
                            Symbol("settings", description = stringResource(R.string.model_settings))
                        }
                    }
                    Switch(checked, onCheckedChange = null)
                }
            }
            SegmentedListItem(
                checked = checked,
                onCheckedChange = { model.enableModel(SavedModel(provider.id, choice), it) },
                shapes = settingSwitchShapes(index, models.size),
                colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
                modifier = Modifier.semantics { role = Role.Switch },
                supportingContent = if (stacked || choice.id != choice.name) ({
                    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.End) {
                        if (choice.id != choice.name) Text(choice.id, Modifier.fillMaxWidth())
                        if (stacked) actions()
                    }
                }) else null,
                trailingContent = if (stacked) null else actions,
            ) { Text(choice.name) }
        }
    }
    if (addingById) {
        AddModelByIdDialog(onDismiss = { addingById = false }) { id ->
            val choice = catalog.choices.find { it.id == id } ?: Choice(id, id)
            if (id !in configured) model.enableModel(SavedModel(provider.id, choice), true)
            editingModel = id
            addingById = false
        }
    }
    val selected = editingModel?.let(configured::get)
    if (selected != null) {
        ModelSettingsSheet(
            selected,
            provider,
            catalog.loading,
            fetchEffortLevels = model::fetchModelEffortLevels,
            onDismiss = { editingModel = null },
            onSave = { compaction, effort, levels, mediaInput, window ->
                model.saveModelSettings(selected, compaction, effort, levels, mediaInput, window)
            },
        )
    }
}

@Composable
private fun ModelProviderPicker(
    provider: ProviderConfig,
    providers: List<ProviderConfig>,
    onSelect: (String) -> Unit,
    onManage: () -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }
    Box(Modifier.fillMaxWidth()) {
        SegmentedListItem(
            onClick = { expanded = true },
            shapes = ListItemDefaults.segmentedShapes(0, 1),
            colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
            modifier = Modifier.fillMaxWidth().testTag("model-provider-picker"),
            leadingContent = if (largeSettingsText()) null else ({ Symbol("cloud") }),
            overlineContent = { Text(stringResource(R.string.provider_type)) },
            trailingContent = { DisclosureChevron(expanded) },
        ) { Text(provider.name) }
        DropdownMenu(expanded, { expanded = false }, Modifier.heightIn(max = 420.dp)) {
            providers.forEach { item ->
                val active = provider.id == item.id
                DropdownMenuItem(
                    text = { Text(item.name) },
                    modifier = Modifier.semantics { this.selected = active },
                    onClick = {
                        expanded = false
                        if (!active) onSelect(item.id)
                    },
                    trailingIcon = { if (active) Symbol("check", size = 20) },
                )
            }
            HorizontalDivider()
            DropdownMenuItem(
                text = { Text(stringResource(R.string.providers)) },
                leadingIcon = { Symbol("settings", size = 20) },
                onClick = { expanded = false; onManage() },
            )
        }
    }
}

@Composable
internal fun ModelSearchField(query: String, onQueryChange: (String) -> Unit, modifier: Modifier = Modifier) {
    TextField(
        query, onQueryChange, modifier.fillMaxWidth(), singleLine = true,
        label = { Text(stringResource(R.string.search_models)) },
        leadingIcon = { Symbol("search") },
        trailingIcon = if (query.isEmpty()) null else ({
            IconButton(onClick = { onQueryChange("") }) { Symbol("close", stringResource(R.string.reset)) }
        }),
        shape = MaterialTheme.shapes.extraLarge,
        colors = TextFieldDefaults.colors(
            focusedContainerColor = MaterialTheme.colorScheme.surfaceContainerHigh,
            unfocusedContainerColor = MaterialTheme.colorScheme.surfaceContainer,
            focusedIndicatorColor = Color.Transparent,
            unfocusedIndicatorColor = Color.Transparent,
        ),
    )
}

@Composable
internal fun SecondaryLabel(text: String) {
    Text(text)
}

@Composable
internal fun ModelMessage(text: String, icon: String, error: Boolean = false) {
    val colors = MaterialTheme.colorScheme
    Surface(Modifier.fillMaxWidth(), MaterialTheme.shapes.large,
        color = if (error) colors.errorContainer else colors.surfaceContainerLow,
        contentColor = if (error) colors.onErrorContainer else colors.onSurfaceVariant) {
        Row(Modifier.padding(16.dp), horizontalArrangement = Arrangement.spacedBy(12.dp),
            verticalAlignment = Alignment.CenterVertically) {
            Symbol(icon, size = 20)
            Text(text, style = MaterialTheme.typography.bodyMedium)
        }
    }
}

@Composable
internal fun AddModelByIdDialog(onDismiss: () -> Unit, onAdd: (String) -> Unit) {
    var id by rememberSaveable { mutableStateOf("") }
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.add_model_by_id)) },
        text = {
            OutlinedTextField(
                id, { id = it }, singleLine = true,
                label = { Text(stringResource(R.string.model_id)) },
                modifier = Modifier.fillMaxWidth(),
            )
        },
        dismissButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
        confirmButton = {
            Button(onClick = { onAdd(id.trim()) }, enabled = id.isNotBlank()) {
                Text(stringResource(R.string.save))
            }
        },
    )
}
