package com.minirp.app.ui

import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.IconButton
import androidx.compose.material3.ListItemDefaults
import androidx.compose.material3.SegmentedListItem
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.res.stringResource
import com.minirp.app.R
import org.json.JSONObject

internal enum class ArchiveType(val id: String, val extension: String) {
    Plugin("plugin", "plugin"),
    Room("room", "minirp-room"),
    Preset("preset", "minirp-preset"),
    Save("save", "minirp-save"),
}

internal class ArchivePicker(
    val export: (ArchiveType, String, String, String) -> Unit,
    val importArchive: (ArchiveType) -> Unit,
    val exportTranscript: (String, TranscriptTarget) -> Unit,
)

internal data class TranscriptTarget(
    val preset: String,
    val agent: AgentRole,
    val chat: String = "",
    val conversation: String = "",
    val run: String = "",
)

@Composable
internal fun rememberArchivePicker(model: ChatViewModel): ArchivePicker {
    var destination by rememberSaveable { mutableStateOf<String?>(null) }
    var source by rememberSaveable { mutableStateOf<String?>(null) }
    val onSave: (android.net.Uri?) -> Unit = { uri ->
        val request = destination
        destination = null
        if (uri != null && request != null) model.exportArchive(uri, JSONObject(request))
    }
    val save = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/octet-stream"), onResult = onSave)
    val saveTranscript = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("application/x-ndjson"), onResult = onSave)
    val open = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        val type = source
        source = null
        if (uri != null && type != null) model.importArchive(uri, type)
    }
    return ArchivePicker(
        export = { type, name, preset, id ->
            destination = JSONObject().put("type", type.id).put("preset", preset)
                .put("room", if (type == ArchiveType.Room) id else "")
                .put("id", if (type == ArchiveType.Plugin) id else "").toString()
            save.launch(exportName(name, type.extension))
        },
        importArchive = { type ->
            source = type.id
            open.launch(arrayOf("*/*"))
        },
        exportTranscript = { name, target ->
            destination = JSONObject().put("type", "transcript").put("preset", target.preset)
                .put("agent", target.agent.id).put("chat", target.chat)
                .put("conversation", target.conversation).put("run", target.run).toString()
            saveTranscript.launch(exportName(name, "jsonl"))
        },
    )
}

private fun exportName(name: String, extension: String): String {
    val stem = name.filterNot { it.isISOControl() || it in "\\/:*?\"<>|" }
        .take(80).trim().trim('.').ifBlank { "MiniRP" }
    return "$stem.$extension"
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun RoomShareDialog(onDismiss: () -> Unit, onExportSave: () -> Unit, onExportTranscript: () -> Unit) {
    AlertDialog(onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.share_room)) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
                SegmentedListItem(onClick = { onDismiss(); onExportSave() },
                    shapes = ListItemDefaults.segmentedShapes(0, 2), leadingContent = { Symbol("archive") },
                    supportingContent = { Text(".minirp-room") }) { Text(stringResource(R.string.export_save)) }
                SegmentedListItem(onClick = { onDismiss(); onExportTranscript() },
                    shapes = ListItemDefaults.segmentedShapes(1, 2), leadingContent = { Symbol("chat_bubble") },
                    supportingContent = { Text(".jsonl") }) { Text(stringResource(R.string.export_transcript)) }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } })
}

@Composable
internal fun ExportTranscriptButton(onClick: () -> Unit, enabled: Boolean) {
    IconButton(onClick = onClick, enabled = enabled) {
        Symbol("share", stringResource(R.string.export_transcript))
    }
}

@Composable
internal fun ExportProgressDialog(model: ChatViewModel) {
    val progress by model.exportProgress.collectAsState()
    ExportProgressDialog(progress)
}

@Composable
internal fun ExportProgressDialog(progress: Int?) {
    val percent = progress ?: return
    // Avoid opening a transient window for exports that finish within one gesture.
    var visible by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) {
        kotlinx.coroutines.delay(250)
        visible = true
    }
    if (!visible) return
    AlertDialog(
        onDismissRequest = { visible = false },
        title = { Text(stringResource(R.string.export_archive)) },
        text = {
            Column {
                if (percent < 0) {
                    LinearProgressIndicator()
                } else {
                    val label = java.text.NumberFormat.getPercentInstance().format(percent / 100.0)
                    Text(label)
                    LinearProgressIndicator(progress = { percent / 100f })
                }
            }
        },
        confirmButton = {
            TextButton(onClick = { visible = false }) { Text(stringResource(R.string.close)) }
        },
    )
}
