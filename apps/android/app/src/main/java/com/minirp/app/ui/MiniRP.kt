package com.minirp.app.ui

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.*
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable
fun MiniRP(model: ChatViewModel, darkTheme: Boolean = isSystemInDarkTheme()) {
    BindTurnForegroundService(model)
    val state by model.state.collectAsStateWithLifecycle()
    val appLocale = LocalConfiguration.current.locales[0].toLanguageTag()
    LaunchedEffect(model, appLocale) { model.plugins.refreshLocale(appLocale) }
    val protection = model.turnProtection?.state?.collectAsStateWithLifecycle()?.value
    val (requestingNotifications, authorizeBackgroundTurns) = rememberBackgroundTurnsAuthorization(model)
    BindWorkspacePreviewWindow(model)
    val background = rememberPresetBackground(model, state)
    WorkspaceEntry(
        showOnboarding = state.showOnboarding,
        darkTheme = darkTheme,
        seedColor = state.appearance.themeColor?.let(::Color) ?: background?.seedColor,
    ) { onboarding ->
        if (onboarding) {
            FirstRunGuide(state, model, authorizeBackgroundTurns.takeIf { protection != null })
            return@WorkspaceEntry
        }
        WorkspaceScreen(state, model, appLocale, background, protection, requestingNotifications, authorizeBackgroundTurns)
    }
}
