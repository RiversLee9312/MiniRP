package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import com.minirp.app.R

@Composable
internal fun StorageMigrationScreen(migration: StorageMigration?, error: String?, retry: () -> Unit) {
    SurfaceBackHandler(enabled = migration != null) {}
    Surface(Modifier.fillMaxSize()) {
        Box(Modifier.fillMaxSize().windowInsetsPadding(appSafeInsets), contentAlignment = Alignment.Center) {
            if (migration == null) {
                if (error == null) LoadingStatus(stringResource(R.string.running))
                else Text(error, Modifier.verticalScroll(rememberScrollState()).padding(24.dp))
                return@Box
            }
            val failed = migration.failed > 0
            Column(
                Modifier.widthIn(max = 440.dp).fillMaxWidth().verticalScroll(rememberScrollState())
                    .padding(24.dp).testTag("storage-migration"),
                horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(20.dp),
            ) {
                if (failed) {
                    Symbol("info", size = 48)
                    Text(stringResource(R.string.storage_migration_failed),
                        Modifier.semantics { heading(); liveRegion = LiveRegionMode.Polite },
                        style = MaterialTheme.typography.titleLarge, textAlign = TextAlign.Center)
                    Button(onClick = retry) { Text(stringResource(R.string.retry)) }
                } else LoadingStatus(
                    stringResource(R.string.storage_migration_title),
                    progress = migration.progress,
                )
            }
        }
    }
}
