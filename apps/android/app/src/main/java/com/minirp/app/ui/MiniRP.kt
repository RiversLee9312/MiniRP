package com.minirp.app.ui

import android.os.SystemClock
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.*
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.lifecycle.compose.collectAsStateWithLifecycle

@Composable
fun MiniRP(model: ChatViewModel, darkTheme: Boolean = isSystemInDarkTheme()) {
    BindTurnForegroundService(model)
    val state by model.state.collectAsStateWithLifecycle()
    var readingCutoff by remember { mutableLongStateOf(0L) }
    LaunchedEffect(state.ensembleReadingAnimation) {
        if (!state.ensembleReadingAnimation) readingCutoff = SystemClock.elapsedRealtime()
    }
    val appLocale = LocalConfiguration.current.locales[0].toLanguageTag()
    LaunchedEffect(model, appLocale) { model.plugins.refreshLocale(appLocale) }
    val protection = model.turnProtection?.state?.collectAsStateWithLifecycle()?.value
    val (requestingNotifications, authorizeBackgroundTurns) = rememberBackgroundTurnsAuthorization(model)
    BindWorkspacePreviewWindow(model)
    // Keep launch bindings alive, but never restore navigation or dispatch screen requests before ready.
    if (!state.ready) {
        MiniRPTheme(darkTheme) {
            StorageMigrationScreen(state.storageMigration, state.error, model::retryStorageMigration)
        }
        return
    }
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
        BranchMotionHost(loading = state.busy || state.preparing) {
            val readingSince = if (state.ensembleChats == null) 0L
                else readingCutoff.takeIf { state.ensembleReadingAnimation }
            CompositionLocalProvider(LocalReadingAnimationSince provides readingSince) {
                WorkspaceScreen(state, model, appLocale, background, protection, requestingNotifications, authorizeBackgroundTurns)
            }
        }
    }
}
