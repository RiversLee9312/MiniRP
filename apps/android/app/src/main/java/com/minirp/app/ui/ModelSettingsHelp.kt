package com.minirp.app.ui

import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.IconButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.minirp.app.R

@Composable
internal fun HelpIconButton(onClick: () -> Unit) {
    val label = stringResource(R.string.model_help_title)
    IconButton(onClick = onClick, modifier = Modifier.semantics { contentDescription = label }) {
        Box(
            Modifier.size(20.dp).border(1.5.dp, MaterialTheme.colorScheme.onSurfaceVariant, CircleShape)
                .clearAndSetSemantics {},
            contentAlignment = Alignment.Center,
        ) {
            Text("?", style = MaterialTheme.typography.labelMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

internal data class ModelHelpMessage(val id: String, val text: String, val fromUser: Boolean = false)

internal data class ModelHelpState(
    val id: String,
    val messages: List<ModelHelpMessage> = emptyList(),
    val turn: String? = null,
    val partial: String = "",
    val failed: Boolean = false,
)

@Composable
internal fun ModelSettingsHelp(model: ChatViewModel, chatModel: SavedModel?) {
    val state by model.modelHelp.collectAsStateWithLifecycle()
    val session = state ?: return
    DisposableEffect(model, session.id) {
        onDispose { model.closeModelHelp(session.id) }
    }
    FullSheetFrame(onDismiss = { model.closeModelHelp(session.id) },
        heightLimit = if (chatModel == null) 220.dp else 600.dp) { close ->
        SheetHeading(stringResource(R.string.model_help_title), onBack = null, actions = {}, close = close)
        Column(Modifier.align(Alignment.CenterHorizontally).widthIn(max = 640.dp).fillMaxWidth().weight(1f)) {
            if (chatModel == null) {
                Box(Modifier.fillMaxWidth().weight(1f).padding(20.dp), contentAlignment = Alignment.Center) {
                    Text(stringResource(R.string.model_help_no_model), style = MaterialTheme.typography.bodyLarge)
                }
                return@Column
            }
            val guide = stringResource(R.string.model_help_intro)
            val failed = stringResource(R.string.model_help_failed)
            val role = AgentRole.World
            val blocks = remember(session.messages, session.turn, session.partial, guide) {
                buildList {
                    add(TraceBlock("intro", agent = role.id, content = guide))
                    session.messages.forEach { message ->
                        add(TraceBlock(message.id, agent = role.id, user = message.fromUser, content = message.text))
                        if (!message.fromUser)
                            add(TraceBlock("end-${message.id}", agent = role.id, replyEnd = ReplyEnd(message.text, message.id)))
                    }
                    if (session.turn != null && session.partial.isNotEmpty())
                        add(TraceBlock("assistant-${session.turn}", agent = role.id, content = session.partial, streaming = true))
                }
            }
            val running = session.turn != null
            AgentConversation(
                ChatState(
                    blocks = blocks,
                    busy = running,
                    generating = role.takeIf { running },
                    replyError = ReplyError(role, failed).takeIf { session.failed },
                ),
                role,
                Modifier.fillMaxWidth().weight(1f).testTag("model-help-messages"),
                onCancel = model::stopModelHelp,
                onSend = { model.sendModelHelp(it.text) },
                onModels = {},
                systemMessageMode = false,
                allowAttachments = false,
                allowSteering = false,
            )
        }
    }
}
