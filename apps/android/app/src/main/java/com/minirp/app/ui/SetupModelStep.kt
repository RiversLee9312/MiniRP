package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.selection.selectable
import androidx.compose.material3.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.dp
import com.minirp.app.R

internal val SetupMediaRoles = listOf(AgentRole.ImageDescription, AgentRole.AudioDescription)

internal fun LazyListScope.setupModelItems(
    tier: AgentModelTier,
    provider: ProviderConfig?,
    catalog: ModelCatalog?,
    choice: Choice?,
    selectedId: String,
    modelSearch: String,
    changeSearch: (String) -> Unit,
    select: (String) -> Unit,
    addById: () -> Unit,
    refresh: () -> Unit,
) {
    item {
        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
            val roles = AgentRole.entries.filter { it.assignable && it.modelTier == tier && !it.independentModel }
            if (roles.isNotEmpty()) Text(roles.map { stringResource(it.modelLabel) }.joinToString(" · "),
                style = MaterialTheme.typography.bodyMedium)
            Text(provider?.name.orEmpty(), style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
    if (catalog == null || catalog.loading) {
        item {
            LoadingStatus(stringResource(R.string.running), Modifier.padding(vertical = 12.dp), compact = true)
        }
    } else if (catalog.choices.isEmpty()) {
        item {
            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Text(
                    stringResource(
                        if (catalog.error == null) R.string.no_models else R.string.model_fetch_failed,
                    ),
                    style = MaterialTheme.typography.titleMedium,
                )
                Text(stringResource(R.string.setup_model_fallback))
                OutlinedTextField(
                    value = selectedId,
                    onValueChange = select,
                    label = { Text(stringResource(R.string.model_id)) },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                )
                if (provider != null)
                    TextButton(onClick = refresh) {
                        Text(stringResource(R.string.retry))
                    }
            }
        }
    } else {
        item {
            OutlinedTextField(
                value = modelSearch,
                onValueChange = changeSearch,
                label = { Text(stringResource(R.string.search_models)) },
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
            )
            FlowRow {
                TextButton(onClick = addById) { Text(stringResource(R.string.add_model_by_id)) }
                TextButton(onClick = refresh) { Text(stringResource(R.string.refresh_models)) }
            }
            if (catalog.error != null)
                Text(stringResource(R.string.model_fetch_failed), color = MaterialTheme.colorScheme.error)
            if (choice != null && catalog.choices.none { it.id == choice.id }) {
                Text(choice.id, style = MaterialTheme.typography.bodyMedium)
            }
        }
        items(
            catalog.choices.filter { it.name.contains(modelSearch, true) || it.id.contains(modelSearch, true) },
            key = { it.id },
        ) { entry ->
            val checked = choice?.id == entry.id
            ListItem(
                content = { Text(entry.name) },
                supportingContent = if (entry.name != entry.id) { { Text(entry.id) } } else null,
                trailingContent = { RadioButton(selected = checked, onClick = null) },
                colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surfaceContainer),
                modifier = Modifier.selectable(checked, role = Role.RadioButton) {
                    select(entry.id)
                },
            )
        }
    }
}

internal fun setupAssignments(
    provider: String,
    primary: Choice,
    effortLevels: List<String>?,
    effortReported: Boolean,
    requestedEffort: String,
    choiceFor: (AgentModelTier) -> Choice?,
    mediaChoice: (AgentRole) -> Choice?,
): Pair<Map<AgentModelTier, SavedModel>, Map<AgentRole, SavedModel?>> {
    val selected = requestedEffort.takeIf { it in effortLevels.orEmpty() }.orEmpty()
    val primaryModel = SavedModel(provider, primary.copy(effortLevels = effortLevels.takeIf { effortReported }), reasoningEffort = selected)
    val models = AgentModelTier.entries.mapNotNull { tier ->
        val choice = choiceFor(tier) ?: return@mapNotNull null
        tier to if (choice.id == primary.id) primaryModel else SavedModel(provider, choice)
    }.toMap()
    val media = SetupMediaRoles.associateWith { role ->
        mediaChoice(role)?.let { choice ->
            models.values.firstOrNull { it.choice.id == choice.id } ?: SavedModel(provider, choice)
        }
    }
    return models to media
}
