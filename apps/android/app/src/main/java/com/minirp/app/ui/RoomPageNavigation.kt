package com.minirp.app.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.navigation.NavBackStackEntry
import androidx.navigation.NavController
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.toRoute

internal fun ChatState.ensembleScene(route: AppRoute.EnsembleChat): EnsembleChat? =
    ensembleChats?.takeIf { chatId == route.room }?.firstOrNull {
        if (route.id.isNotBlank()) it.id == route.id
        else route.privateParticipant.isNotBlank() && it.privateParticipant == route.privateParticipant
    }

@Composable
internal fun RoomPageNavigation(
    navigation: NavController,
    entry: NavBackStackEntry?,
    state: ChatState,
    model: ChatViewModel,
) {
    LaunchedEffect(navigation, model) {
        for (room in model.copilotFocus) {
            val current = navigation.currentBackStackEntry ?: continue
            val live = model.state.value
            if (live.chatId != room || !live.ensembleCamera || !live.copilot.enabled ||
                !current.destination.hasRoute<AppRoute.EnsembleChat>() ||
                current.toRoute<AppRoute.EnsembleChat>().room != room) continue
            navigation.pushPage(AppRoute.Copilot(room), from = current)
        }
    }
    LaunchedEffect(navigation, model) {
        for (branch in model.roomBranches) {
            if (branch.room == model.state.value.chatId) {
                navigation.navigate(AppRoute.EnsembleChat(branch.room, branch.conversation)) {
                    popUpTo<AppRoute.Chat>()
                }
            }
        }
    }
    val route = remember(entry) {
        val destination = entry?.destination ?: return@remember null
        when {
            destination.hasRoute<AppRoute.Chat>() -> AppRoute.Chat
            destination.hasRoute<AppRoute.EnsembleChat>() -> entry.toRoute<AppRoute.EnsembleChat>()
            destination.hasRoute<AppRoute.EnsembleTrace>() -> entry.toRoute<AppRoute.EnsembleTrace>()
            destination.hasRoute<AppRoute.ArchivedChat>() -> entry.toRoute<AppRoute.ArchivedChat>()
            destination.hasRoute<AppRoute.Copilot>() -> entry.toRoute<AppRoute.Copilot>()
            else -> null
        }
    }
    val room = when (route) {
        is AppRoute.EnsembleChat -> route.room
        is AppRoute.EnsembleTrace -> route.room
        is AppRoute.ArchivedChat -> route.room
        is AppRoute.Copilot -> route.room
        else -> null
    }
    val scene = (route as? AppRoute.EnsembleChat)?.let(state::ensembleScene)?.id
    val ensemble = state.ensembleChats != null
    val invalidRoom = room != null && (room != state.chatId || !ensemble ||
        route is AppRoute.ArchivedChat && route.preset != state.preset)
    val invalidScene = route is AppRoute.EnsembleChat && scene == null
    val invalidCamera = route is AppRoute.Copilot && !state.copilot.enabled && !state.copilotPreset

    LaunchedEffect(model, entry?.id, state.ready, state.preset, state.chatId, ensemble, scene,
        invalidRoom, invalidScene, invalidCamera, state.copilot.enabled) {
        if (entry == null || navigation.currentBackStackEntry != entry || !state.ready) return@LaunchedEffect
        // Validate and activate in one effect so an invalid entry never sends a scene command.
        when {
            invalidRoom -> navigation.popBackStack<AppRoute.Chat>(inclusive = false)
            invalidScene || invalidCamera -> navigation.popPage(entry)
            !ensemble -> Unit
            route == AppRoute.Chat -> model.roomActions.display(state.chatId)
            scene != null -> model.roomActions.display(state.chatId, conversation = scene)
            route is AppRoute.Copilot && state.copilot.enabled -> model.roomActions.display(route.room, followCopilot = true)
            else -> Unit
        }
    }
}
