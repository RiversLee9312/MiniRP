package com.minirp.app.ui

import androidx.compose.runtime.Composable

@Composable
internal fun WorkspaceModelAssignment(
    state: ChatState,
    model: ChatViewModel,
    modelPicker: AgentRole?,
    tierPicker: AgentModelTier?,
    dismiss: () -> Unit,
    openSettings: () -> Unit,
) {
    val selectedTier = tierPicker
    (modelPicker ?: AgentRole.Chat.takeIf { selectedTier != null })?.let { role ->
        AssignmentSheet(
            role,
            state,
            onDismiss = dismiss,
            onChoose = {
                if (selectedTier != null) model.assignTier(selectedTier, it) else model.assign(role, it)
                dismiss()
            },
            onUseUtility = {
                model.inheritTierMedia(role)
                dismiss()
            },
            onManage = { dismiss(); openSettings() },
            tierOverride = selectedTier,
        )
    }
}
