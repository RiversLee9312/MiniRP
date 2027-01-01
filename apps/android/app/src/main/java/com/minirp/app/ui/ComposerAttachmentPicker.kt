package com.minirp.app.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Box
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import com.minirp.app.R

internal data class ComposerAttachmentPicker(
    val pickFiles: (PluginAttachmentType?) -> Unit,
    val pickPhotos: () -> Unit,
)

@Composable
internal fun rememberComposerAttachmentPicker(
    fileLimit: Int,
    filesState: MutableState<ArrayList<String>>,
    pendingTypeState: MutableState<String>,
    attachedTypeState: MutableState<String>,
): ComposerAttachmentPicker {
    var pendingType by pendingTypeState
    var attachedType by attachedTypeState
    var files by filesState
    val picker =
        rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
            if (uris.isNotEmpty()) {
                val existing = if (attachedType == pendingType) files else emptyList()
                files = ArrayList((existing + uris.map { it.toString() }).distinct().take(fileLimit))
                attachedType = pendingType
            }
            pendingType = ""
        }
    val photos =
        rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(20)) {
            uris ->
            if (uris.isNotEmpty()) {
                val existing = if (attachedType.isEmpty()) files else emptyList()
                files = ArrayList((existing + uris.map { it.toString() }).distinct().take(fileLimit))
                attachedType = ""
            }
        }
    return ComposerAttachmentPicker(
        pickFiles = { type ->
            pendingType = type?.key.orEmpty()
            picker.launch(type?.mimeTypes?.toTypedArray() ?: arrayOf("*/*"))
        },
        pickPhotos = {
            photos.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageAndVideo))
        },
    )
}

@Composable
internal fun ComposerAttachmentButton(
    inCard: Boolean,
    enabled: Boolean,
    pluginTypes: List<PluginAttachmentType>,
    picker: ComposerAttachmentPicker,
) {
    var mediaMenu by remember { mutableStateOf(false) }
    Box {
        val icon: @Composable () -> Unit = {
            Symbol("add", stringResource(R.string.add_attachment))
        }
        val modifier = Modifier.testTag("composer-add-attachment")
        if (inCard) FilledTonalIconButton(onClick = { mediaMenu = true }, modifier = modifier, enabled = enabled, content = icon)
        else IconButton(onClick = { mediaMenu = true }, modifier = modifier, enabled = enabled, content = icon)
        DropdownMenu(mediaMenu, { mediaMenu = false }) {
            DropdownMenuItem(
                text = { Text(stringResource(R.string.photos_videos)) },
                onClick = {
                    mediaMenu = false
                    picker.pickPhotos()
                },
            )
            DropdownMenuItem(
                text = { Text(stringResource(R.string.choose_files)) },
                onClick = {
                    mediaMenu = false
                    picker.pickFiles(null)
                },
            )
            pluginTypes.forEach { type ->
                DropdownMenuItem(
                    text = { Text(type.name) },
                    onClick = {
                        mediaMenu = false
                        picker.pickFiles(type)
                    },
                )
            }
        }
    }
}
