package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.NavController
import androidx.navigation.toRoute
import com.minirp.app.R
import kotlinx.coroutines.launch
import androidx.compose.ui.geometry.Rect

@Composable
internal fun WorkspaceCopilotWindow(
    state: ChatState,
    model: ChatViewModel,
    navigation: NavController,
    destination: NavBackStackEntry?,
    copilotSurface: String?,
    available: Boolean,
    copilotOpenedThisVisit: Boolean,
    markOpened: () -> Unit,
    pendingCopilotHint: String,
    clearHint: () -> Unit,
    sceneFooterHeight: Int,
    roomActivityHeight: Int,
    roomSnackbarHeight: Int,
    snackbars: SnackbarHostState,
    onBounds: (Rect) -> Unit,
) {
    val scope = rememberCoroutineScope()
    val copilotPageOpen = destination?.destination?.hasRoute<AppRoute.Copilot>() == true
    val copilotReturnEntry = if (copilotPageOpen) navigation.previousBackStackEntry else destination
    val copilotReturnPage = copilotReturnEntry?.destination
    val roomReturn = copilotReturnPage?.hasRoute<AppRoute.Chat>() == true
    val sceneReturn = copilotReturnPage?.hasRoute<AppRoute.EnsembleChat>() == true
    val roomPage = roomReturn || sceneReturn ||
        copilotReturnPage?.hasRoute<AppRoute.ArchivedChat>() == true || copilotReturnPage?.hasRoute<AppRoute.EnsembleTrace>() == true
    val activeScenes = state.ensembleChats
    if (roomPage && activeScenes != null && state.copilot.enabled) {
        val canShowWindow = !copilotPageOpen && copilotSurface == null && available
        val autoOpen = roomReturn && canShowWindow && !copilotOpenedThisVisit && state.chatId.isNotBlank() &&
            !state.preparing && state.branchDraft?.conversation.isNullOrEmpty()
        val hint = stringResource(R.string.copilot_minimize_hint)
        fun openCopilot() {
            if (navigation.pushPage(AppRoute.Copilot(state.chatId), from = copilotReturnEntry)) {
                markOpened()
                snackbars.currentSnackbarData?.takeIf { it.visuals.message == hint }?.dismiss()
            }
        }
        LaunchedEffect(state.preset, state.chatId, autoOpen) { if (autoOpen) openCopilot() }
        if (canShowWindow && !autoOpen && pendingCopilotHint.isNotBlank() &&
            pendingCopilotHint == state.chatId && !state.copilotMinimizeHintSeen
        ) {
            LaunchedEffect(state.chatId) {
                clearHint()
                model.markCopilotMinimizeHintSeen()
                scope.launch { snackbars.showSnackbar(hint, withDismissAction = true, duration = SnackbarDuration.Long) }
            }
        }
        val sceneRoute = if (sceneReturn) copilotReturnEntry.toRoute<AppRoute.EnsembleChat>() else null
        val debugReturn = sceneRoute != null && (sceneRoute.privateParticipant.isNotBlank() ||
            activeScenes.any { it.id == sceneRoute.id && it.privateParticipant.isNotBlank() })
        val windowClearance = when {
            sceneReturn -> with(LocalDensity.current) {
                // The measured footer already includes the bottom inset applied by the composer.
                val bottomInset = WindowInsets.safeDrawing.getBottom(this)
                (sceneFooterHeight - bottomInset).coerceAtLeast(0).toDp()
            }.takeUnless { it == 0.dp } ?: if (debugReturn) 96.dp else RoomThinkingClearance
            roomReturn -> with(LocalDensity.current) {
                roomActivityHeight.toDp().takeUnless { it == 0.dp } ?: RoomThinkingClearance
            }
            else -> 0.dp
        }
        val snackbarClearance = with(LocalDensity.current) { roomSnackbarHeight.toDp() }
        CopilotWindow(
            room = state.chatId,
            info = state.copilot,
            visible = canShowWindow && !autoOpen,
            covered = copilotPageOpen || copilotSurface != null,
            open = ::openCopilot,
            bottomClearance = if (sceneReturn) windowClearance + snackbarClearance else maxOf(windowClearance, snackbarClearance),
            onBounds = onBounds,
        )
    }
}
