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
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.CancellationException

private val ModelSettingsWidth = 640.dp
private val ModelListPadding = PaddingValues(start = 16.dp, top = 12.dp, end = 16.dp, bottom = 24.dp)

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
    ModelSettingsHelp(model, state.assigned(AgentRole.Chat))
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
        PrimaryTabRow(selectedTabIndex = if (useTiers) 0 else 1, modifier = Modifier.widthIn(max = ModelSettingsWidth)) {
            Tab(useTiers, { model.setAgentModelMode(AgentModelMode.Tiers) },
                text = { Text(stringResource(R.string.models_by_tier), textAlign = TextAlign.Center) },
                modifier = Modifier.testTag("agent-models-by-tier"))
            Tab(!useTiers, { model.setAgentModelMode(AgentModelMode.Roles) },
                text = { Text(stringResource(R.string.models_by_role), textAlign = TextAlign.Center) },
                modifier = Modifier.testTag("agent-models-by-role"))
        }
        val listModifier = Modifier.weight(1f).widthIn(max = ModelSettingsWidth).fillMaxWidth().testTag("models-list")
        if (useTiers) {
            ModelTierAssignments(state, onAssign, onAssignTier, tiersScroll, listModifier)
        } else {
            ModelAssignments(state, onAssign, rolesScroll, listModifier)
        }
    }
    ModelSettingsHelp(model, state.assigned(AgentRole.Chat))
}

@Composable
private fun ModelTierAssignments(
    state: ChatState, onAssign: (AgentRole) -> Unit, onAssignTier: (AgentModelTier) -> Unit,
    scroll: LazyListState, modifier: Modifier,
) {
    val mediaRoles = remember { AgentRole.entries.filter { it.descriptionKind != null } }
    LazyColumn(modifier, state = scroll, contentPadding = ModelListPadding,
        verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
        itemsIndexed(AgentModelTier.entries, key = { _, tier -> "tier:${tier.id}" }, contentType = { _, _ -> "tier" }) { index, tier ->
            val roles = AgentRole.entries.filter { it.modelTier == tier && it.descriptionKind == null }
            val roleLabels = roles.map { stringResource(it.modelLabel) }.joinToString(" · ")
            val fallback = if (tier == AgentModelTier.Primary) R.string.select_model else R.string.use_chat_model
            SegmentedListItem(
                onClick = { onAssignTier(tier) },
                modifier = Modifier.testTag("agent-tier-${tier.id}"),
                shapes = ListItemDefaults.segmentedShapes(index, AgentModelTier.entries.size),
                colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
                leadingContent = { Symbol(tier.symbol, size = 20) },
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
    val assignmentRoles = remember { AgentRole.entries.filter { it.descriptionKind == null } }
    val descriptionRoles = remember { AgentRole.entries.filter { it.descriptionKind != null } }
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
            colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
            supportingContent = {
                SecondaryLabel(selection?.choice?.name ?: stringResource(
                    if (role.descriptionKind == null) R.string.select_model else R.string.media_description_off,
                ))
            },
            leadingContent = { Symbol(role.assignmentSymbol, size = 20) },
            trailingContent = { Symbol("chevron_right") },
        ) { Text(stringResource(role.modelLabel)) }
    }
}

private val AgentRole.assignmentSymbol: String
    get() = when (this) {
        AgentRole.Chat -> "chat_bubble"
        AgentRole.Search -> "search"
        AgentRole.World -> "language"
        AgentRole.Browser -> "browse"
        AgentRole.Preset -> "auto_stories"
        AgentRole.Plugin -> "extension"
        AgentRole.ImageDescription -> "image"
        AgentRole.AudioDescription -> "graphic_eq"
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
        Column(modifier.padding(ModelListPadding), horizontalAlignment = Alignment.CenterHorizontally,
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
                FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    FilledTonalButton(onClick = { addingById = true }) {
                        Symbol("add", size = 18)
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.add_model_by_id))
                    }
                    OutlinedButton(onClick = { model.refreshModels(provider) }, enabled = !catalog.loading) {
                        Text(stringResource(R.string.refresh_models))
                    }
                }
                if (catalog.loading) LinearProgressIndicator(Modifier.fillMaxWidth().testTag("model-catalog-loading"))
                catalog.error?.let { ModelMessage(it, "info", error = true) }
            }
        }
        if (models.isEmpty() && !catalog.loading && catalog.error == null) {
            item(key = "catalog-empty", contentType = "message") {
                ModelMessage(stringResource(R.string.no_models), if (query.isBlank()) "smart_toy" else "search")
            }
        }
        itemsIndexed(models, key = { _, choice -> "model:${provider.id}:${choice.id}" },
            contentType = { _, _ -> "catalog-model" }) { index, choice ->
            val checked = choice.id in configured
            SegmentedListItem(
                checked = checked,
                onCheckedChange = { model.enableModel(SavedModel(provider.id, choice), it) },
                shapes = settingSwitchShapes(index, models.size),
                colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
                modifier = Modifier.semantics { role = Role.Switch },
                supportingContent = choice.id.takeUnless { it == choice.name }?.let { id -> { SecondaryLabel(id) } },
                trailingContent = {
                    Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                        if (checked) {
                            IconButton(onClick = { editingModel = choice.id }) {
                                Symbol("settings", description = stringResource(R.string.model_settings))
                            }
                        }
                        Switch(checked, onCheckedChange = null)
                    }
                },
            ) { Text(choice.name, maxLines = 2, overflow = TextOverflow.Ellipsis) }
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
            onSave = { compaction, effort, levels, mediaInput ->
                model.saveModelSettings(selected, compaction, effort, levels, mediaInput)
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
            colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
            modifier = Modifier.fillMaxWidth().testTag("model-provider-picker"),
            leadingContent = { Symbol("cloud") },
            overlineContent = { Text(stringResource(R.string.provider_type)) },
            trailingContent = { DisclosureChevron(expanded) },
        ) { Text(provider.name, maxLines = 2, overflow = TextOverflow.Ellipsis) }
        DropdownMenu(expanded, { expanded = false }, Modifier.heightIn(max = 420.dp)) {
            providers.forEach { item ->
                val active = provider.id == item.id
                DropdownMenuItem(
                    text = { Text(item.name, maxLines = 2, overflow = TextOverflow.Ellipsis) },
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
private fun ModelSearchField(query: String, onQueryChange: (String) -> Unit, modifier: Modifier = Modifier) {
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
private fun SecondaryLabel(text: String, maxLines: Int = 2) {
    Text(text, maxLines = maxLines, overflow = TextOverflow.Ellipsis)
}

@Composable
private fun ModelMessage(text: String, icon: String, error: Boolean = false) {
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

@Composable
private fun ModelSettingsSheet(
    model: SavedModel,
    provider: ProviderConfig,
    catalogLoading: Boolean,
    fetchEffortLevels: suspend (ProviderConfig, String) -> List<String>?,
    onDismiss: () -> Unit,
    onSave: (CompactionSettings, String, List<String>?, MediaInputSettings) -> Unit,
) {
    var value by rememberSaveable(model.provider, model.choice.id) {
        mutableStateOf(model.compaction.threshold.toString())
    }
    var background by rememberSaveable(model.provider, model.choice.id) {
        mutableStateOf(model.compaction.background)
    }
    var startValue by rememberSaveable(model.provider, model.choice.id) {
        mutableStateOf(model.compaction.backgroundThreshold.toString())
    }
    var requestedEffort by rememberSaveable(model.provider, model.choice.id) { mutableStateOf(model.reasoningEffort) }
    var describeImages by rememberSaveable(model.provider, model.choice.id) { mutableStateOf(model.mediaInput.describeImages) }
    var describeAudio by rememberSaveable(model.provider, model.choice.id) { mutableStateOf(model.mediaInput.describeAudio) }
    var saving by remember { mutableStateOf(false) }
    val (effortLevels, loadFailed, reported) = rememberThinkingEffortOptions(provider, model.choice, catalogLoading, fetchEffortLevels)
    val effort = requestedEffort.takeIf { !reported || it in effortLevels.orEmpty() }.orEmpty()
    val percent = value.toIntOrNull()?.takeIf { it in 1..100 }
    val start = startValue.toIntOrNull()?.takeIf { it in 1..99 && percent != null && it < percent }
    val context = model.choice.contextWindow
    FullSheetFrame(onDismiss) { close ->
        SheetHeading(stringResource(R.string.model_settings), onBack = null, actions = {}, close = close)
        Column(
            Modifier.align(Alignment.CenterHorizontally).widthIn(max = ModelSettingsWidth)
                .fillMaxWidth().weight(1f).verticalScroll(rememberScrollState())
                .padding(start = 20.dp, end = 20.dp, top = 12.dp, bottom = 20.dp)
                .testTag("model-editor-fields"),
            verticalArrangement = Arrangement.spacedBy(20.dp),
        ) {
            ListItem(
                colors = ListItemDefaults.colors(containerColor = Color.Transparent),
                leadingContent = { Symbol("smart_toy") },
                overlineContent = { Text(provider.name) },
                supportingContent = if (model.choice.id == model.choice.name) null else ({
                    SelectionContainer { Text(model.choice.id) }
                }),
                content = { Text(model.choice.name, Modifier.semantics { heading() }, style = MaterialTheme.typography.titleLarge) },
            )
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                ThinkingEffortField(effortLevels, effort, loadFailed) { requestedEffort = it }
            }
            Column(verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
                SettingsGroupLabel(stringResource(R.string.model_media_input))
                val useImages = describeImages ?: model.choice.needsDescription("image", provider.protocol)
                val useAudio = describeAudio ?: model.choice.needsDescription("audio", provider.protocol)
                ModelSwitch(R.string.describe_images_for_model, useImages, { describeImages = it },
                    index = 0, count = 2, icon = AgentRole.ImageDescription.assignmentSymbol)
                ModelSwitch(R.string.describe_audio_for_model, useAudio, { describeAudio = it },
                    index = 1, count = 2, icon = AgentRole.AudioDescription.assignmentSymbol)
            }
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                    SettingsGroupLabel(stringResource(R.string.compaction_threshold))
                    Text(
                        if (context > 0) stringResource(R.string.compaction_model_context, context)
                        else stringResource(R.string.compaction_fallback_context, provider.contextWindow),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
                OutlinedTextField(
                    value,
                    { if (it.length <= 3 && it.all(Char::isDigit)) value = it },
                    Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.compaction_context_percentage)) },
                    suffix = { Text("%") },
                    supportingText = { Text(stringResource(R.string.compaction_percentage_range)) },
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    singleLine = true,
                    isError = value.isNotEmpty() && percent == null,
                )
                ModelSwitch(R.string.background_compaction, background, { background = it }, icon = "schedule")
                if (background) {
                    OutlinedTextField(
                        startValue,
                        { if (it.length <= 2 && it.all(Char::isDigit)) startValue = it },
                        Modifier.fillMaxWidth(),
                        label = { Text(stringResource(R.string.background_compaction_threshold)) },
                        suffix = { Text("%") },
                        supportingText = { Text(stringResource(R.string.background_compaction_range)) },
                        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                        singleLine = true,
                        isError = startValue.isNotEmpty() && start == null,
                    )
                }
            }
        }
        HorizontalDivider()
        FlowRow(
            Modifier.align(Alignment.CenterHorizontally).widthIn(max = ModelSettingsWidth)
                .fillMaxWidth().padding(horizontal = 20.dp, vertical = 8.dp).testTag("model-editor-actions"),
            horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End),
        ) {
            TextButton(onClick = close) { Text(stringResource(R.string.cancel)) }
            Button(
                onClick = {
                    if (percent != null && (!background || start != null) && !saving) {
                        saving = true
                        onSave(CompactionSettings(percent, background, start ?: model.compaction.backgroundThreshold),
                            effort, effortLevels.takeIf { reported }, MediaInputSettings(describeImages, describeAudio))
                        close()
                    }
                },
                enabled = percent != null && (!background || start != null) && !saving,
            ) {
                Text(stringResource(R.string.save))
            }
        }
    }
}

// The switch already conveys the state. Keep checked rows connected to their group.
@Composable
private fun settingSwitchShapes(index: Int, count: Int): ListItemShapes {
    val segmented = ListItemDefaults.segmentedShapes(index, count)
    return segmented.copy(selectedShape = segmented.shape)
}

@Composable
private fun SettingsGroupLabel(text: String) {
    Text(text, Modifier.padding(start = 12.dp, bottom = 4.dp).semantics { heading() },
        style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.primary)
}

@Composable
private fun ModelSwitch(
    label: Int,
    checked: Boolean,
    onToggle: (Boolean) -> Unit,
    index: Int = 0,
    count: Int = 1,
    icon: String? = null,
) {
    SegmentedListItem(
        checked = checked, onCheckedChange = onToggle,
        shapes = settingSwitchShapes(index, count),
        colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
        modifier = Modifier.semantics { role = Role.Switch },
        leadingContent = icon?.let { name -> { Symbol(name, size = 20) } },
        trailingContent = { Switch(checked, onCheckedChange = null) },
    ) { Text(stringResource(label)) }
}

internal data class ThinkingEffortOptions(
    val levels: List<String>? = null,
    val failed: Boolean = false,
    val reported: Boolean = levels != null,
)

@Composable
internal fun rememberThinkingEffortOptions(
    provider: ProviderConfig?,
    choice: Choice?,
    catalogLoading: Boolean,
    fetchLevels: suspend (ProviderConfig, String) -> List<String>?,
): ThinkingEffortOptions {
    val listed = choice?.effortLevels
    val fetchDetails = provider != null && choice != null && listed == null && !catalogLoading
    var fetched by remember(provider, choice?.id, fetchDetails) { mutableStateOf(ThinkingEffortOptions()) }
    LaunchedEffect(provider, choice?.id, fetchDetails) {
        if (fetchDetails) {
            try {
                val levels = fetchLevels(provider, choice.id)
                fetched = ThinkingEffortOptions(levels.orEmpty(), reported = levels != null)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (_: Exception) {
                fetched = ThinkingEffortOptions(failed = true)
            }
        }
    }
    return when {
        listed != null -> ThinkingEffortOptions(listed)
        fetchDetails -> fetched
        catalogLoading -> ThinkingEffortOptions()
        else -> ThinkingEffortOptions(emptyList(), reported = false)
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun ThinkingEffortField(
    levels: List<String>?,
    effort: String,
    loadFailed: Boolean,
    onSelect: (String) -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }
    val label = stringResource(R.string.thinking_effort)
    if (levels.isNullOrEmpty()) {
        Text(label, style = MaterialTheme.typography.titleMedium)
        Text(
            stringResource(
                when {
                    loadFailed -> R.string.thinking_effort_load_failed
                    levels == null -> R.string.thinking_effort_loading
                    else -> R.string.thinking_effort_unavailable
                }
            ),
            style = MaterialTheme.typography.bodyMedium,
            color = MaterialTheme.colorScheme.onSurfaceVariant,
        )
        return
    }
    val selectedEffort = effort.takeIf { it in levels } ?: levels.highestEffort()
    ExposedDropdownMenuBox(expanded, { expanded = it }) {
        OutlinedTextField(
            value = selectedEffort,
            onValueChange = {},
            modifier = Modifier.fillMaxWidth().testTag("model-thinking-effort")
                .menuAnchor(ExposedDropdownMenuAnchorType.PrimaryNotEditable),
            readOnly = true,
            label = { Text(label) },
            supportingText = if (effort !in levels) ({ Text(stringResource(R.string.thinking_effort_default)) }) else null,
            trailingIcon = { DisclosureChevron(expanded) },
        )
        ExposedDropdownMenu(expanded, onDismissRequest = { expanded = false }) {
            levels.forEach { value ->
                val active = value == selectedEffort
                DropdownMenuItem(
                    text = { Text(value) },
                    modifier = Modifier.semantics { selected = active },
                    trailingIcon = { if (active) Symbol("check", size = 20) },
                    onClick = {
                        onSelect(value)
                        expanded = false
                    },
                )
            }
        }
    }
}

@Composable
internal fun AssignmentSheet(
    role: AgentRole,
    state: ChatState,
    onDismiss: () -> Unit,
    onChoose: (SavedModel?) -> Unit,
    onManage: (() -> Unit)?,
    onUseUtility: (() -> Unit)? = null,
    tierOverride: AgentModelTier? = null,
) {
    AppModalSheet(onDismiss, contentWindowInsets = { WindowInsets.safeDrawing }) { close ->
        var query by rememberSaveable { mutableStateOf("") }
        val kind = role.descriptionKind
        val useTiers = state.modelAssignmentMode == AgentModelMode.Tiers
        val tier = tierOverride ?: role.modelTier.takeIf { useTiers && kind == null }
        val useUtility = onUseUtility.takeIf { useTiers && kind != null }
        val followsUtility = useUtility != null && role !in state.tierMediaAssignments
        val selected = when {
            tier != null -> state.tierSelection(tier)
            useTiers -> state.tierMediaAssignments[role]
            else -> state.assignments[role]
        }
        val choices = state.savedModels.filter { state.canAssignModel(role, it) }
        val filtered = remember(choices, query) {
            val keyword = query.trim()
            choices.filter { it.choice.name.contains(keyword, true) || it.choice.id.contains(keyword, true) }
        }
        val hasDefault = if (tier != null) tier != AgentModelTier.Primary else role != AgentRole.Chat
        val defaultLabel = when {
            kind != null -> R.string.media_description_off
            tier == AgentModelTier.Utility -> R.string.media_description_off
            tier == null && role == AgentRole.Plugin -> R.string.use_preset_model
            else -> R.string.use_chat_model
        }
        val defaultIndex = if (useUtility == null) 0 else 1
        val modelOffset = defaultIndex + if (hasDefault) 1 else 0
        val count = filtered.size + modelOffset
        Column(Modifier.widthIn(max = ModelSettingsWidth).fillMaxWidth().heightIn(max = 600.dp)) {
            SheetHeading(stringResource(tier?.label ?: role.modelLabel), onBack = null, actions = {}, close = close)
            LazyColumn(
                Modifier.fillMaxWidth().weight(1f, fill = false).selectableGroup(),
                contentPadding = ModelListPadding,
                verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap),
            ) {
                if (kind != null || tier == AgentModelTier.Utility) item(key = "help", contentType = "message") {
                    Text(
                        stringResource(when (kind) {
                            "image" -> R.string.image_description_help
                            "audio" -> R.string.audio_description_help
                            else -> R.string.utility_agents_media_help
                        }),
                        Modifier.padding(start = 4.dp, end = 4.dp, bottom = 12.dp),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
                if (choices.isNotEmpty()) item(key = "search", contentType = "search") {
                    ModelSearchField(query, { query = it }, Modifier.padding(bottom = 10.dp))
                }
                if (useUtility != null) item(key = "utility", contentType = "assignment-option") {
                    ModelAssignmentOption(stringResource(R.string.use_utility_model), followsUtility, 0, count,
                        state.inheritedTierMedia(role)?.choice?.name, useUtility)
                }
                if (hasDefault)
                    item(key = "default", contentType = "assignment-option") {
                        ModelAssignmentOption(stringResource(defaultLabel), selected == null && !followsUtility,
                            defaultIndex, count) { onChoose(null) }
                    }
                itemsIndexed(filtered, key = { _, model -> "model:${model.provider}:${model.choice.id}" },
                    contentType = { _, _ -> "assignment-option" }) { index, entry ->
                    val provider = state.providers.find { it.id == entry.provider }
                    ModelAssignmentOption(entry.choice.name, entry.sameModel(selected),
                        index + modelOffset, count, provider?.name) { onChoose(entry) }
                }
                if (filtered.isEmpty()) item(key = "empty", contentType = "message") {
                    Spacer(Modifier.height(10.dp))
                    ModelMessage(stringResource(R.string.no_models), if (query.isBlank()) "smart_toy" else "search")
                }
            }
            if (choices.isEmpty() && onManage != null) {
                HorizontalDivider()
                Button(onClick = onManage, modifier = Modifier.align(Alignment.End).padding(horizontal = 20.dp, vertical = 8.dp)) {
                    Text(stringResource(R.string.manage_models))
                }
            }
        }
    }
}

@Composable
private fun ModelAssignmentOption(
    label: String,
    selected: Boolean,
    index: Int,
    count: Int,
    detail: String? = null,
    onChoose: () -> Unit,
) {
    SegmentedListItem(
        selected = selected, onClick = onChoose,
        shapes = ListItemDefaults.segmentedShapes(index, count),
        colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerLow),
        leadingContent = { RadioButton(selected, onClick = null) },
        supportingContent = detail?.let { name -> { SecondaryLabel(name) } },
    ) { Text(label, maxLines = 2, overflow = TextOverflow.Ellipsis) }
}
