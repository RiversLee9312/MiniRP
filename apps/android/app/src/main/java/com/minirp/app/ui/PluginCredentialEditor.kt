package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import com.minirp.app.data.ProviderUrl
import org.json.JSONObject

@Composable
internal fun PluginCredentialEditor(
    generation: String,
    enabled: Boolean,
    save: (JSONObject, () -> Unit) -> Unit,
) {
    var open by remember(generation) { mutableStateOf(false) }
    val apiKey = stringResource(R.string.api_key)
    Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
        OutlinedButton(onClick = { open = !open }, enabled = enabled) { Text("$apiKey / OAuth") }
        if (!open) return@Column
        // Never save credentials in instance state or the navigation back stack.
        val fields = remember(generation) { mutableStateMapOf<String, String>() }
        var oauth by remember(generation) { mutableStateOf(false) }
        var post by remember(generation) { mutableStateOf(false) }
        var customHeader by remember(generation) { mutableStateOf(false) }

        @Composable
        fun field(key: String, label: String, password: Boolean = false) {
            OutlinedTextField(
                value = fields[key].orEmpty(),
                onValueChange = { fields[key] = it },
                label = { Text(label) },
                enabled = enabled,
                singleLine = true,
                modifier = Modifier.fillMaxWidth(),
                textStyle = LocalTextStyle.current.copy(textDirection = TextDirection.Ltr),
                keyboardOptions = if (password) KeyboardOptions(keyboardType = KeyboardType.Password) else KeyboardOptions.Default,
                visualTransformation = if (password) PasswordVisualTransformation() else VisualTransformation.None,
            )
        }

        field("id", stringResource(R.string.plugin_credential_id))
        field("resource", stringResource(R.string.base_url))
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            FilterChip(selected = post, onClick = { post = !post }, label = { Text(if (post) "POST" else "GET") }, enabled = enabled)
            FilterChip(selected = oauth, onClick = { oauth = !oauth; fields.remove("value") },
                label = { Text("OAuth 2.0") }, enabled = enabled)
        }
        if (oauth) {
            field("clientId", stringResource(R.string.plugin_oauth_client_id))
            field("scope", stringResource(R.string.plugin_oauth_scope))
            field("device", stringResource(R.string.plugin_oauth_device_url))
            field("token", stringResource(R.string.plugin_oauth_token_url))
            field("revoke", stringResource(R.string.plugin_oauth_revoke_url))
        } else {
            FilterChip(selected = customHeader, onClick = { customHeader = !customHeader }, enabled = enabled,
                label = { Text(if (customHeader) "X-API-Key" else "Authorization (Bearer)") })
            field("value", apiKey, password = true)
        }
        val required = listOf("id", "resource") +
            if (oauth) listOf("clientId", "device", "token", "revoke") else listOf("value")
        val endpointKeys = if (oauth) listOf("resource", "device", "token", "revoke") else listOf("resource")
        val endpoints = endpointKeys.associateWith { ProviderUrl.parse(fields[it].orEmpty().trim()) }
        Button(
            enabled = enabled && required.all { !fields[it].isNullOrBlank() } &&
                endpoints.values.all { it?.href?.startsWith("https://") == true },
            onClick = {
                val config = JSONObject().put("id", fields["id"]).put("resource", endpoints["resource"]?.toJson())
                    .put("method", if (post) "POST" else "GET")
                if (oauth) {
                    val binding = JSONObject().put("clientId", fields["clientId"]).put("scope", fields["scope"])
                    for (key in listOf("device", "token", "revoke")) binding.put(key, endpoints[key]?.toJson())
                    config.put("oauth", binding)
                } else {
                    config.put("value", fields["value"]).put("header", if (customHeader) "x-api-key" else "authorization")
                }
                save(config) { fields.clear(); open = false }
            },
        ) { Text(stringResource(R.string.save)) }
    }
}
