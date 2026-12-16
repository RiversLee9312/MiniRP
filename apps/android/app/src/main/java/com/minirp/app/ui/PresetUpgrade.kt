package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.minirp.app.R

@Composable
internal fun PresetUpgradeHome(state: ChatState, review: () -> Unit, editor: () -> Unit, choose: () -> Unit) {
    // The shared page handles the status bar and cutouts; keep the scroll range above the gesture bar.
    Box(Modifier.fillMaxSize().windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Bottom)),
        contentAlignment = Alignment.Center) {
        Column(
            Modifier.widthIn(max = 480.dp).fillMaxWidth().verticalScroll(rememberScrollState())
                .padding(24.dp).testTag("preset-upgrade-home"),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Surface(shape = MaterialTheme.shapes.extraLarge, color = MaterialTheme.colorScheme.secondaryContainer) {
                Box(Modifier.size(64.dp), contentAlignment = Alignment.Center) { Symbol("auto_fix_high", size = 32) }
            }
            Text(state.presetName, Modifier.semantics { heading() }, style = MaterialTheme.typography.headlineMedium,
                textAlign = TextAlign.Center, maxLines = 3, overflow = TextOverflow.Ellipsis)
            Text(stringResource(R.string.preset_upgrade_detail), textAlign = TextAlign.Center,
                color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyLarge)
            Spacer(Modifier.height(4.dp))
            Button(onClick = review, enabled = state.canEnterPresetEditor,
                modifier = Modifier.fillMaxWidth().testTag("review-preset-upgrade")) {
                Text(stringResource(if (state.presetUpgradePaused) R.string.continue_generation else R.string.preset_upgrade))
            }
            FilledTonalButton(onClick = editor, enabled = state.canEnterPresetEditor, modifier = Modifier.fillMaxWidth()) {
                Text(stringResource(R.string.edit_preset))
            }
            TextButton(onClick = choose, enabled = !state.preparing,
                modifier = Modifier.fillMaxWidth().testTag("upgrade-choose-preset")) {
                Text(stringResource(R.string.choose_preset))
            }
        }
    }
}
