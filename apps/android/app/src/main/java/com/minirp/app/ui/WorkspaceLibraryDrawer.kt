package com.minirp.app.ui

import androidx.compose.material3.DrawerState
import androidx.compose.material3.DrawerValue
import androidx.compose.runtime.Composable
import androidx.compose.runtime.rememberCoroutineScope
import kotlinx.coroutines.launch

@Composable
internal fun WorkspaceLibraryDrawer(
    state: ChatState, model: ChatViewModel, sheet: DrawerState, archives: ArchivePicker, presetsFirst: Boolean,
) {
    val scope = rememberCoroutineScope()
    fun canNavigate() = !presetsFirst || !model.state.value.presetWorking
    ConversationDrawer(
        state,
        model,
        sheet,
        sheet.currentValue == DrawerValue.Open,
        onSelect = { preset, id ->
            scope.launch {
                sheet.close()
                if (!presetsFirst && canNavigate()) model.chooseChat(preset, id)
            }
        },
        onSelectPreset = { preset ->
            scope.launch {
                sheet.close()
                if (canNavigate()) model.selectPreset(preset)
            }
        },
        onCreateConversation = { preset, ensemble ->
            scope.launch {
                sheet.close()
                if (!presetsFirst && canNavigate()) {
                    if (ensemble) model.createEnsembleRoom(preset) else model.createChat(preset)
                }
            }
        },
        onCreatePreset = {
            scope.launch {
                sheet.close()
                if (canNavigate()) model.openPresetEditor(create = true)
            }
        },
        onArchiveExport = { type, name, preset, id ->
            scope.launch {
                sheet.close()
                if (canNavigate()) archives.export(type, name, preset, id)
            }
        },
        onArchiveImport = { type ->
            scope.launch {
                sheet.close()
                if (canNavigate()) archives.importArchive(type)
            }
        },
        presetsFirst = presetsFirst,
    )
}
