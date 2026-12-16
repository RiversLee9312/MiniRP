package com.minirp.app.ui

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

@Composable
internal fun ProvidersScreen(state: ChatState, modifier: Modifier, edit: (String?) -> Unit) {
    LazyColumn(modifier, contentPadding = PaddingValues(horizontal = 16.dp, vertical = 0.dp)) {
        items(state.providers, key = { it.id }) { provider ->
            SettingsRow(
                content = { Text(provider.name) },
                leadingContent = { Symbol("cloud") },
                supportingContent = {
                    Text(provider.url)
                },
                trailingContent = { Symbol("chevron_right") },
                modifier = Modifier.clickable { edit(provider.id) },
            )
        }
        item {
            TextButton(onClick = { edit(null) }) {
                Symbol("add")
                Text(stringResource(R.string.add_provider))
            }
        }
    }
}

@Composable
internal fun ProviderEditor(
    initial: ProviderConfig,
    templates: List<ProviderConfig>,
    onSave: (ProviderConfig) -> Unit,
    onDelete: (() -> Unit)?,
    onDismiss: () -> Unit,
    asPage: Boolean = false,
) {
    var provider by remember(initial.id) { mutableStateOf(initial) }
    var showKey by remember { mutableStateOf(false) }
    var delete by remember { mutableStateOf(false) }
    val protocols =
        mapOf(
            "openai" to "OpenAI Chat Completions",
            "responses" to "OpenAI Responses",
            "anthropic" to "Anthropic Messages",
            "gemini" to "Gemini",
            "ollama" to "Ollama",
        )
    val form: @Composable ColumnScope.() -> Unit = {
        LazyColumn(
            Modifier.weight(1f),
            contentPadding = PaddingValues(horizontal = 16.dp, vertical = 16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            item {
                val templatesMenu = rememberPopupBackState()
                Box {
                    OutlinedButton(onClick = { templatesMenu.expanded = true }) {
                        Text(stringResource(R.string.provider_type), Modifier.weight(1f, fill = false))
                        DisclosureChevron(templatesMenu.expanded, size = 18)
                    }
                    DropdownMenu(
                        templatesMenu.expanded,
                        { templatesMenu.expanded = false },
                        Modifier.heightIn(max = 360.dp),
                    ) {
                        templates.forEach { template ->
                            DropdownMenuItem(
                                text = {
                                    Text(
                                        if (template.url.isBlank())
                                            stringResource(R.string.custom_provider)
                                        else template.name
                                    )
                                },
                                onClick = {
                                    provider =
                                        provider.copy(
                                            name = template.name,
                                            protocol = template.protocol,
                                            url = template.url,
                                            key = provider.key.takeIf { provider.url == template.url }.orEmpty(),
                                        )
                                    templatesMenu.expanded = false
                                },
                            )
                        }
                    }
                }
            }
            item {
                OutlinedTextField(
                    provider.name,
                    { provider = provider.copy(name = it) },
                    Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.provider_name)) },
                    singleLine = true,
                )
            }
            item {
                val protocolsMenu = rememberPopupBackState()
                Box {
                    OutlinedButton(onClick = { protocolsMenu.expanded = true }) {
                        Text(
                            stringResource(R.string.protocol) +
                                " · " +
                                (protocols[provider.protocol] ?: provider.protocol),
                            Modifier.weight(1f, fill = false),
                        )
                        DisclosureChevron(protocolsMenu.expanded, size = 18)
                    }
                    DropdownMenu(protocolsMenu.expanded, { protocolsMenu.expanded = false }) {
                        protocols.forEach { (id, name) ->
                            DropdownMenuItem(
                                text = { Text(name) },
                                onClick = {
                                    provider = provider.copy(protocol = id)
                                    protocolsMenu.expanded = false
                                },
                            )
                        }
                    }
                }
            }
            item {
                OutlinedTextField(
                    provider.url,
                    { provider = provider.copy(url = it) },
                    Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.base_url)) },
                    singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Uri),
                )
            }
            item {
                OutlinedTextField(
                    provider.key,
                    { provider = provider.copy(key = it) },
                    Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.api_key)) },
                    singleLine = true,
                    visualTransformation =
                        if (showKey) VisualTransformation.None else PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Password),
                    trailingIcon = {
                        IconButton(onClick = { showKey = !showKey }) {
                            Symbol(
                                if (showKey) "visibility_off" else "visibility",
                                stringResource(
                                    if (showKey) R.string.hide_key else R.string.show_key
                                ),
                            )
                        }
                    },
                )
            }
            item {
                FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(12.dp, androidx.compose.ui.Alignment.End),
                    verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (onDelete != null)
                        TextButton(onClick = { delete = true }) {
                            Text(stringResource(R.string.delete_provider))
                        }
                    Button(
                        enabled =
                            provider.name.isNotBlank() &&
                                provider.url.trim().toHttpUrlOrNull() != null,
                        onClick = {
                            onSave(
                                provider.copy(
                                    name = provider.name.trim(),
                                    url = provider.url.trim().trimEnd('/'),
                                    key = provider.key.trim(),
                                )
                            )
                        },
                    ) {
                        Text(stringResource(R.string.save))
                    }
                }
            }
        }
    }
    if (asPage) Column(Modifier.fillMaxSize(), content = form)
    else FullSheet(stringResource(if (initial.name.isBlank()) R.string.add_provider else R.string.edit_provider), onDismiss) { form() }
    if (delete)
        AlertDialog(
            onDismissRequest = { delete = false },
            text = { Text(stringResource(R.string.delete_provider_question, initial.name)) },
            dismissButton = {
                TextButton(onClick = { delete = false }) { Text(stringResource(R.string.cancel)) }
            },
            confirmButton = {
                TextButton(onClick = { delete = false; onDelete?.invoke() }) {
                    Text(stringResource(R.string.delete))
                }
            },
        )
}
