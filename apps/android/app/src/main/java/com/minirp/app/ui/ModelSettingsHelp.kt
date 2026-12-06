package com.minirp.app.ui

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.minirp.app.R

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
            val list = rememberLazyListState()
            val activeTurn = session.turn
            val hasFooter = activeTurn != null || session.failed
            LaunchedEffect(session.messages.size, hasFooter) {
                list.scrollToItem(session.messages.size + if (hasFooter) 1 else 0)
            }
            LazyColumn(
                Modifier.fillMaxWidth().weight(1f).testTag("model-help-messages"),
                state = list,
                contentPadding = PaddingValues(16.dp),
                verticalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                item(key = "introduction", contentType = "intro") {
                    Text(stringResource(R.string.model_help_intro), style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant)
                }
                items(session.messages, key = ModelHelpMessage::id, contentType = { it.fromUser }) { message ->
                    if (message.fromUser) {
                        Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.CenterEnd) {
                            Surface(shape = MaterialTheme.shapes.large, color = MaterialTheme.colorScheme.secondaryContainer) {
                                Text(message.text, Modifier.padding(horizontal = 14.dp, vertical = 10.dp),
                                    style = MaterialTheme.typography.bodyLarge)
                            }
                        }
                    } else SelectionContainer { MessageMarkdown(message.text) }
                }
                if (activeTurn != null) item(key = "stream-$activeTurn", contentType = "reply") {
                    if (session.partial.isEmpty()) LinearProgressIndicator(Modifier.fillMaxWidth())
                    else MessageMarkdown(session.partial, streaming = true)
                }
                if (session.failed) item(key = "failure", contentType = "message") {
                    Text(stringResource(R.string.model_help_failed), color = MaterialTheme.colorScheme.error,
                        style = MaterialTheme.typography.bodyMedium)
                }
            }
            HorizontalDivider()
            Composer(
                busy = activeTurn != null,
                preparing = false,
                onCancel = model::stopModelHelp,
                onSubmit = { model.sendModelHelp(it.text) },
                allowAttachments = false,
                steering = false,
            )
        }
    }
}
