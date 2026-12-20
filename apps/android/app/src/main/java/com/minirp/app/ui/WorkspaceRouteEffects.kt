package com.minirp.app.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.snapshotFlow
import androidx.lifecycle.Lifecycle
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavController
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.NavHostController
import androidx.navigation.toRoute
import kotlinx.coroutines.flow.first

@Composable
internal fun TrackWorkspaceDestinations(navigation: NavHostController, model: ChatViewModel, onCopilotHint: (String) -> Unit) {
    val showCopilotHint by rememberUpdatedState(onCopilotHint)
    DisposableEffect(navigation, model) {
        var previous = navigation.currentBackStackEntry
        var copilotParent = navigation.previousBackStackEntry?.id
        val listener = NavController.OnDestinationChangedListener { controller, current, _ ->
            val leavingPreset = previous?.let { entry ->
                entry.destination.hasRoute<AppRoute.HomePreset>() ||
                    entry.destination.hasRoute<AppRoute.AgentChat>() && entry.toRoute<AppRoute.AgentChat>().role == "preset"
            } == true
            val currentEntry = controller.currentBackStackEntry
            val previousCamera = previous?.takeIf { it.destination.hasRoute<AppRoute.Copilot>() }
            if (previousCamera != null && copilotParent != null && copilotParent == currentEntry?.id) {
                val room = previousCamera.toRoute<AppRoute.Copilot>().room
                val live = model.state.value
                if (live.chatId == room && live.copilot.enabled && !live.copilotMinimizeHintSeen) {
                    showCopilotHint(room)
                }
            }
            if (current.hasRoute<AppRoute.Copilot>()) copilotParent = controller.previousBackStackEntry?.id
            previous = currentEntry
            if (leavingPreset && (current.hasRoute<AppRoute.Chat>() || current.hasRoute<AppRoute.EnsembleChat>() || current.hasRoute<AppRoute.Copilot>()) &&
                model.state.value.presetEditorOpen) {
                model.closePresetEditor()
            }
        }
        navigation.addOnDestinationChangedListener(listener)
        onDispose { navigation.removeOnDestinationChangedListener(listener) }
    }
}

@Composable
internal fun BindPresetEditorRoute(
    navigation: NavHostController,
    destination: NavBackStackEntry?,
    isConversation: Boolean,
    state: ChatState,
    model: ChatViewModel,
    homePreset: HomePresetMotion,
) {
    LaunchedEffect(state.presetEditor, state.ready, destination, homePreset) {
        if (!state.ready || destination == null) return@LaunchedEffect
        if (state.presetEditorOpen && isConversation && !homePreset.presented) {
            destination.lifecycle.currentStateFlow.first { it.isAtLeast(Lifecycle.State.RESUMED) }
            val live = model.state.value
            if (!live.presetEditorOpen || navigation.currentBackStackEntry != destination) return@LaunchedEffect
            if (destination.destination.hasRoute<AppRoute.Chat>() && live.chatId.isBlank() &&
                live.preset.isNotBlank() && !live.presetUpgradeRequired) {
                // Creation and restored editors already have a session. Keep the
                // home underneath them so the return uses the same container motion.
                val anchor = snapshotFlow { homePreset.anchor }.first { it != null } ?: return@LaunchedEffect
                if (model.state.value.presetEditorOpen && navigation.currentBackStackEntry == destination && !homePreset.presented)
                    homePreset.showOpenedEditor(anchor)
            } else navigation.pushPage(AppRoute.AgentChat("preset"), destination)
        } else if (state.presetEditor == PresetEditorPhase.Closed &&
            (destination.destination.hasRoute<AppRoute.HomePreset>() ||
                destination.takeIf { it.destination.hasRoute<AppRoute.AgentChat>() }?.toRoute<AppRoute.AgentChat>()?.role == "preset")) {
            navigation.popPage(destination)
        }
    }
}
