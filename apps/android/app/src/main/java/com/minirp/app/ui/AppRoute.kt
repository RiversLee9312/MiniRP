package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import kotlinx.serialization.Serializable

internal sealed interface AppRoute {
    @Serializable data class AgentChat(val role: String) : AppRoute
    @Serializable data class HomePreset(val x: Float, val y: Float, val width: Float, val height: Float) : AppRoute
    @Serializable data object Chat : AppRoute

    @Serializable data class Copilot(val room: String) : AppRoute

    @Serializable data class EnsembleChat(val room: String, val id: String, val privateParticipant: String = "") : AppRoute

    @Serializable data class EnsembleTrace(val room: String, val participant: String) : AppRoute

    @Serializable data class ArchivedChat(val preset: String, val room: String, val id: String, val name: String) : AppRoute

    @Serializable data object Settings : AppRoute

    @Serializable data object Providers : AppRoute
    @Serializable data class Provider(val id: String? = null) : AppRoute

    @Serializable data object Models : AppRoute
    @Serializable data object Agents : AppRoute

    @Serializable data object Research : AppRoute

    @Serializable data object BackgroundTurns : AppRoute

    @Serializable data object Plugins : AppRoute

    @Serializable data class PluginDetails(val id: String) : AppRoute

    @Serializable data class PluginPage(val plugin: String, val key: String) : AppRoute
}
