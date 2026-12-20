package com.minirp.app.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import com.minirp.app.R

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
internal fun RoomNetworkScreen(network: RoomNetwork, retry: () -> Unit, leave: () -> Unit) {
    val visible = remember { MutableTransitionState(false) }
    var lastNetwork by remember { mutableStateOf(network) }
    SideEffect {
        if (network != RoomNetwork.Connected) lastNetwork = network
        visible.targetState = network != RoomNetwork.Connected
    }
    if (!visible.currentState && !visible.targetState) return
    val motion = MaterialTheme.motionScheme
    Dialog(
        onDismissRequest = leave,
        properties = DialogProperties(usePlatformDefaultWidth = false, dismissOnClickOutside = false, decorFitsSystemWindows = false),
    ) {
        EdgeToEdgeDialogWindow()
        Surface(Modifier.fillMaxSize().testTag("room-network-screen")) {
            Box(Modifier.fillMaxSize().windowInsetsPadding(appSafeInsets).padding(24.dp),
                contentAlignment = Alignment.Center) {
                AnimatedVisibility(
                    visible,
                    enter = fadeIn(motion.defaultEffectsSpec()) + scaleIn(motion.fastSpatialSpec(), initialScale = .94f),
                    exit = fadeOut(motion.fastEffectsSpec()) + scaleOut(motion.fastSpatialSpec(), targetScale = .97f),
                ) {
                    NetworkRecoveryContent(lastNetwork, retry, leave)
                }
            }
        }
    }
}

@Composable
internal fun NetworkRecoveryCard(network: RoomNetwork, retry: () -> Unit, roomPaused: Boolean) {
    Box(Modifier.fillMaxWidth().padding(vertical = 8.dp), contentAlignment = Alignment.Center) {
        Surface(
            Modifier.widthIn(max = 360.dp).testTag("chat-network-card"),
            shape = MaterialTheme.shapes.large,
            color = MaterialTheme.colorScheme.surfaceContainerHigh,
        ) {
            NetworkRecoveryContent(network, retry, roomPaused = roomPaused)
        }
    }
}

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun NetworkRecoveryContent(
    network: RoomNetwork,
    retry: () -> Unit,
    leave: (() -> Unit)? = null,
    roomPaused: Boolean = leave != null,
) {
    val reconnecting = network == RoomNetwork.Reconnecting
    val isRoom = leave != null
    val motion = MaterialTheme.motionScheme
    Column(
        Modifier.widthIn(max = 360.dp)
            .then(if (isRoom) Modifier.verticalScroll(rememberScrollState()) else Modifier)
            .padding(if (isRoom) 24.dp else 16.dp)
            .semantics { liveRegion = LiveRegionMode.Polite },
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        val title = stringResource(R.string.room_network_title)
        val explanation = stringResource(if (roomPaused) R.string.room_network_paused else R.string.chat_network_waiting)
        if (reconnecting) {
            LoadingStatus(title, compact = !isRoom, subtitle = {
                Text(explanation, textAlign = TextAlign.Center)
            })
        } else {
            if (isRoom) {
                Surface(shape = MaterialTheme.shapes.large, color = MaterialTheme.colorScheme.secondaryContainer) {
                    Box(Modifier.size(56.dp), contentAlignment = Alignment.Center) { Symbol("cloud", size = 28) }
                }
            }
            Text(title, textAlign = TextAlign.Center,
                style = if (isRoom) MaterialTheme.typography.titleLarge else MaterialTheme.typography.titleSmall)
            Text(explanation, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant,
                textAlign = TextAlign.Center)
        }
        Button(onClick = retry, enabled = !reconnecting, modifier = Modifier.testTag("retry-room-network")) {
            AnimatedContent(reconnecting,
                transitionSpec = { fadeIn(motion.fastEffectsSpec()) togetherWith fadeOut(motion.fastEffectsSpec()) },
                label = "Connection retry",
            ) { loading ->
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    Text(stringResource(if (loading) R.string.room_network_reconnecting else R.string.room_network_retry))
                }
            }
        }
        if (leave != null) TextButton(onClick = leave) { Text(stringResource(R.string.room_network_leave)) }
    }
}
