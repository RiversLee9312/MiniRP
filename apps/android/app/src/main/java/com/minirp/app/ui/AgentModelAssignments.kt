package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.minirp.app.R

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
        val useTiers = role != AgentRole.Embedding && state.modelAssignmentMode == AgentModelMode.Tiers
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
            role.independentModel -> R.string.media_description_off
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
