package com.minirp.app.ui

import androidx.compose.foundation.layout.*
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
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.CancellationException

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun ModelSettingsSheet(
    model: SavedModel,
    provider: ProviderConfig,
    catalogLoading: Boolean,
    fetchEffortLevels: suspend (ProviderConfig, String) -> List<String>?,
    onDismiss: () -> Unit,
    onSave: (CompactionSettings, String, List<String>?, MediaInputSettings, Int?) -> Unit,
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
    val limit = model.choice.contextLimit(provider)
    var windowInput by rememberSaveable(model.provider, model.choice.id) {
        mutableStateOf(model.contextWindowOverride.boundedContextWindow(limit)?.toString().orEmpty())
    }
    val window = windowInput.toIntOrNull()?.takeIf { it in MIN_CONTEXT_WINDOW..limit }
    val validWindow = windowInput.isEmpty() || window != null
    val canSave = validWindow && percent != null && (!background || start != null) && !saving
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
                leadingContent = { Symbol("model_training") },
                overlineContent = { Text(provider.name) },
                supportingContent = if (model.choice.id == model.choice.name) null else ({
                    SelectionContainer { Text(model.choice.id) }
                }),
                content = { Text(model.choice.name, Modifier.semantics { heading() }, style = MaterialTheme.typography.titleLarge) },
            )
            val limitLabel = stringResource(
                if (model.choice.contextWindow > 0) R.string.compaction_model_context else R.string.compaction_fallback_context,
                limit,
            )
            if (limit >= MIN_CONTEXT_WINDOW) {
                TextField(
                    value = windowInput,
                    onValueChange = { if (it.length <= 12 && it.all(Char::isDigit)) windowInput = it },
                    modifier = Modifier.fillMaxWidth().testTag("model-context-window"),
                    label = { Text(stringResource(R.string.context_size)) },
                    placeholder = { Text(limit.toString()) },
                    supportingText = {
                        Text(if (validWindow) limitLabel else stringResource(R.string.context_size_range, MIN_CONTEXT_WINDOW, limit))
                    },
                    trailingIcon = if (windowInput.isEmpty()) null else ({
                        IconButton(onClick = { windowInput = "" }) { Symbol("close", stringResource(R.string.reset)) }
                    }),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
                    singleLine = true,
                    isError = !validWindow,
                    shape = TextFieldDefaults.roundedShape,
                    colors = TextFieldDefaults.tonalColors(),
                )
            } else Text(limitLabel, color = MaterialTheme.colorScheme.onSurfaceVariant)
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
                SettingsGroupLabel(stringResource(R.string.compaction_threshold))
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
                    if (canSave) {
                        saving = true
                        onSave(CompactionSettings(percent, background, start ?: model.compaction.backgroundThreshold),
                            effort, effortLevels.takeIf { reported }, MediaInputSettings(describeImages, describeAudio), window)
                        close()
                    }
                },
                enabled = canSave,
            ) {
                Text(stringResource(R.string.save))
            }
        }
    }
}

// The switch already conveys the state. Keep checked rows connected to their group.
@Composable
internal fun settingSwitchShapes(index: Int, count: Int): ListItemShapes {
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
