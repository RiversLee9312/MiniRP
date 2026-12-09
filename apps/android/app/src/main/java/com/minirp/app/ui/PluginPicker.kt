package com.minirp.app.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.minirp.app.R
import com.minirp.app.data.AttachmentStore
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import org.json.JSONArray
import org.json.JSONObject

internal class PluginPicker {
    data class Request(val event: JSONObject, val answer: CompletableDeferred<JSONObject>)

    val pending = MutableStateFlow<Request?>(null)

    suspend fun request(event: JSONObject): JSONObject {
        val request = Request(event, CompletableDeferred())
        check(pending.compareAndSet(null, request)) { "A picker is already in use." }
        return try {
            request.answer.await()
        } finally {
            pending.compareAndSet(request, null)
        }
    }
}

@Composable
internal fun PluginPickerHost(picker: PluginPicker) {
    val request by picker.pending.collectAsStateWithLifecycle()
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    fun complete(uris: List<android.net.Uri>) {
        val active = request ?: return
        scope.launch {
            try {
                val items = AttachmentStore(context).import(uris.map { it.toString() })
                active.answer.complete(JSONObject().put("files", items))
            } catch (failure: Exception) {
                active.answer.completeExceptionally(failure)
            }
        }
    }
    val file =
        rememberLauncherForActivityResult(
            ActivityResultContracts.OpenMultipleDocuments(),
            ::complete,
        )
    val media =
        rememberLauncherForActivityResult(
            ActivityResultContracts.PickMultipleVisualMedia(20),
            ::complete,
        )
    var approved by remember { mutableStateOf(false) }
    LaunchedEffect(request) { approved = false }
    val active = request ?: return
    if (!approved)
        AlertDialog(
            onDismissRequest = { active.answer.complete(JSONObject().put("files", JSONArray())) },
            title = {
                Text(
                    stringResource(R.string.plugin_resource_request, active.event.getString("name"))
                )
            },
            dismissButton = {
                TextButton(
                    onClick = { active.answer.complete(JSONObject().put("files", JSONArray())) }
                ) {
                    Text(stringResource(R.string.cancel))
                }
            },
            confirmButton = {
                Button(
                    onClick = {
                        approved = true
                        val args = active.event.optJSONObject("arguments") ?: JSONObject()
                        if (active.event.optString("picker") == "media") {
                            val type =
                                when (args.optString("type")) {
                                    "image" -> ActivityResultContracts.PickVisualMedia.ImageOnly
                                    "video" -> ActivityResultContracts.PickVisualMedia.VideoOnly
                                    else -> ActivityResultContracts.PickVisualMedia.ImageAndVideo
                                }
                            media.launch(PickVisualMediaRequest(type))
                        } else
                            file.launch(
                                args.strings("mimeTypes").take(16).toTypedArray().ifEmpty {
                                    arrayOf("*/*")
                                }
                            )
                    }
                ) {
                    Text(stringResource(R.string.choose_files))
                }
            },
        )
}
