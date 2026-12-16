package com.minirp.app.ui

import android.content.ClipData
import androidx.annotation.StringRes
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.platform.UriHandler
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.mikepenz.markdown.compose.MarkdownElement
import com.mikepenz.markdown.m3.Markdown
import com.mikepenz.markdown.model.MarkdownAnimations
import com.mikepenz.markdown.model.State
import com.mikepenz.markdown.model.rememberMarkdownState
import com.mikepenz.markdown.model.rememberStreamingMarkdownState
import com.minirp.app.R
import com.minirp.app.data.AttachmentStore
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.conflate
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.intellij.markdown.ast.ASTNode

@Composable
internal fun TranscriptMarker(label: String) {
    BoxWithConstraints(Modifier.fillMaxWidth().padding(vertical = 6.dp).testTag("transcript-marker")
        .semantics(mergeDescendants = true) {}) {
        val labelWidth = (maxWidth - 56.dp).coerceAtLeast(0.dp)
        Row(
            Modifier.fillMaxWidth(),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            HorizontalDivider(Modifier.weight(1f))
            Text(label, Modifier.widthIn(max = labelWidth).testTag("transcript-marker-label"),
                maxLines = 1, softWrap = false, overflow = TextOverflow.Ellipsis,
                color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.labelSmall)
            HorizontalDivider(Modifier.weight(1f))
        }
    }
}

@Composable
internal fun ReplyParagraph(item: TimelineItem.Paragraph, displayAssets: DisplayAssets?, formulas: TranscriptFormulas?) {
    val external = LocalUriHandler.current
    val links = remember(external, displayAssets, item.block.id) {
        object : UriHandler {
            override fun openUri(uri: String) {
                if (isDisplayAssetUrl(uri)) displayAssets?.download(item.block.id, uri)
                else external.openUri(uri)
            }
        }
    }
    CompositionLocalProvider(LocalUriHandler provides links) {
        Markdown(
            item.document,
            modifier = Modifier.fillMaxWidth(),
            typography = chatMarkdownTypography(),
            animations = stillMarkdown,
            annotator = chatMathAnnotator,
            inlineContent = chatMathInlineContent(item.document.content, item.node, formulas),
            components = replyMarkdownComponents,
            success = { state, components, _ -> MarkdownElement(item.node, components, state.content) },
        )
    }
}

@Composable
internal fun ConversationStatus(@StringRes status: Int, modifier: Modifier = Modifier) {
    Text(
        stringResource(status),
        modifier = modifier.padding(vertical = 8.dp).semantics { liveRegion = LiveRegionMode.Polite },
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

@Composable
internal fun ReplyActions(
    text: String,
    id: String,
    canBranch: Boolean,
    onBranch: ((String) -> Unit)?,
    onReplay: ((String) -> Unit)? = null,
    retryId: String = "",
    branches: RetryBranches? = null,
    onSwitchBranch: SwitchBranch? = null,
    onDetails: (() -> Unit)? = null,
) {
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val copy = stringResource(R.string.copy)
    ReplyActionRow(id, branches, onSwitchBranch) {
        IconButton(
            enabled = text.isNotBlank(),
            onClick = {
                scope.launch {
                    clipboard.setClipEntry(ClipEntry(ClipData.newPlainText(copy, text)))
                }
            },
        ) {
            Symbol("content_copy", copy, size = 20)
        }
        if (onReplay != null && retryId.isNotBlank()) {
            IconButton(onClick = { onReplay(retryId) }, modifier = Modifier.testTag("retry-reply:$id")) {
                Symbol("refresh", stringResource(R.string.retry), size = 20)
            }
        }
        if (canBranch) {
            IconButton(onClick = { onBranch?.invoke(id) }, enabled = onBranch != null,
                modifier = Modifier.testTag("branch-reply:$id")) {
                Symbol("fork_right", stringResource(R.string.branch_chat), size = 20)
            }
        }
        if (onDetails != null) {
            IconButton(onClick = onDetails, modifier = Modifier.testTag("reply-details:$id")) {
                Symbol("info", stringResource(R.string.reply_details), size = 20)
            }
        }
    }
}

private val stillMarkdown =
    object : MarkdownAnimations {
        override val animateTextSize: Modifier.() -> Modifier = { this }
    }

internal data class MarkdownParts(val document: State.Success, val nodes: List<ASTNode>)

@Composable
internal fun rememberStreamingParagraphs(text: String): MarkdownParts? {
    val stream = rememberStreamingMarkdownState(flavour = ChatMathFlavour)
    val source by rememberUpdatedState(text)
    var parts by remember { mutableStateOf<MarkdownParts?>(null) }
    LaunchedEffect(stream) {
        var consumed = 0
        snapshotFlow { source }
            .conflate()
            .collect { current ->
                if (current.length > consumed) {
                    val snapshot =
                        withContext(Dispatchers.Default) {
                            stream.append(current.substring(consumed))
                        }
                    consumed = current.length
                    val nodes = snapshot.stableAst + snapshot.unstableAstTail
                    val root = nodes.firstOrNull() ?: return@collect
                    parts =
                        MarkdownParts(
                            State.Success(root, current, true, stream.referenceLinkHandler),
                            nodes,
                        )
                }
            }
    }
    return parts
}

@Composable
internal fun UserMessage(
    block: TraceBlock,
    branch: ((String) -> Unit)?,
    loadThumbnail: (suspend (AttachmentThumbnail) -> ByteArray)?,
    onReplay: ((String) -> Unit)? = null,
    onRevealed: () -> Unit = {},
) {
    val context = LocalContext.current
    val store = remember(context) { AttachmentStore(context) }
    var previewId by rememberSaveable(block.id) { mutableStateOf<String?>(null) }
    var previewOrigin by remember(block.id) { mutableStateOf<AttachmentOrigin?>(null) }
    block.attachments.firstOrNull { it.id == previewId }?.let { selected ->
        val file = remember(store, selected.id, selected.name, selected.mime) {
            store.saved(selected.id, selected.name, selected.mime)
        }
        file?.let {
            AttachmentPreviewDialog(it, previewOrigin) {
                previewId = null
                previewOrigin = null
            }
        }
    }
    var menu by remember(block.id) { mutableStateOf(false) }
    val canCopy = block.content.isNotBlank()
    val canBranch = branch != null && block.version.isNotBlank()
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val copy = stringResource(R.string.copy)
    val branchLabel = stringResource(R.string.branch_edit_message)
    val menuLabel = when {
        canCopy && canBranch -> stringResource(R.string.more_options)
        canCopy -> copy
        else -> branchLabel
    }
    Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.End) {
        Box(Modifier.fillMaxWidth(0.86f), contentAlignment = Alignment.CenterEnd) {
            Surface(
                color = MaterialTheme.colorScheme.surfaceContainerHigh,
                shape = MaterialTheme.shapes.large,
                modifier = Modifier.testTag("user-message:${block.id}").then(
                    if (canCopy || canBranch) {
                        Modifier.combinedClickable(
                            onClick = {},
                            onLongClickLabel = menuLabel,
                            onLongClick = { menu = true },
                        )
                    } else Modifier,
                ),
            ) {
                Column(Modifier.padding(horizontal = 14.dp, vertical = 10.dp)) {
                    val speaker = block.speaker.ifBlank { if (block.system) stringResource(R.string.system_message) else "" }
                    if (speaker.isNotBlank())
                        Text(
                            speaker,
                            modifier = Modifier.align(Alignment.End),
                            style = MaterialTheme.typography.labelMedium,
                            color = MaterialTheme.colorScheme.primary,
                        )
                    block.quotes.forEach { quote ->
                        key(quote.id) { QuoteAttachmentCard(quote) }
                    }
                    block.attachments.forEach { attachment ->
                        key(attachment.id) {
                            val file = remember(store, attachment.id, attachment.name, attachment.mime) {
                                store.saved(attachment.id, attachment.name, attachment.mime)
                            }
                            val thumbnail = rememberAttachmentThumbnail(attachment.thumbnail, loadThumbnail)
                            AttachmentChip(attachment.name, file, {
                                previewOrigin = it
                                previewId = attachment.id
                            }, preview = thumbnail,
                                modifier = Modifier.padding(bottom = 5.dp))
                        }
                    }
                    val messageStyle = MaterialTheme.typography.bodyLarge
                    if (block.revealMs > 0)
                        ReadAtPace(block.content, block.revealMs, block.revealedFrom, messageStyle, onFinished = onRevealed)
                    else if (block.content.isNotBlank()) Text(block.content, style = messageStyle)
                }
            }
            DropdownMenu(menu && (canCopy || canBranch), { menu = false }) {
                if (canCopy) DropdownMenuItem(
                    text = { Text(copy) },
                    leadingIcon = { Symbol("content_copy", size = 20) },
                    onClick = {
                        menu = false
                        scope.launch { clipboard.setClipEntry(ClipEntry(ClipData.newPlainText(copy, block.content))) }
                    },
                )
                if (canBranch && onReplay != null) DropdownMenuItem(
                    text = { Text(stringResource(R.string.retry)) },
                    leadingIcon = { Symbol("refresh", size = 20) },
                    onClick = { menu = false; onReplay(block.id) },
                )
                if (canBranch) DropdownMenuItem(
                    text = { Text(branchLabel) },
                    leadingIcon = { Symbol("edit", size = 20) },
                    onClick = {
                        menu = false
                        branch.invoke(block.id)
                    },
                )
            }
        }
    }
}

@Composable
internal fun MessageMarkdown(text: String, streaming: Boolean = false) {
    if (streaming) {
        val state = rememberStreamingMarkdownState()
        val source by rememberUpdatedState(text)
        LaunchedEffect(state) {
            var consumed = 0
            snapshotFlow { source }
                .conflate()
                .collect { current ->
                    if (current.length > consumed) {
                        withContext(Dispatchers.Default) {
                            state.append(current.substring(consumed))
                        }
                        consumed = current.length
                    }
                }
        }
        Markdown(
            streamingMarkdownState = state,
            modifier = Modifier.fillMaxWidth(),
            components = chatMarkdownComponents,
        )
    } else {
        Markdown(
            rememberMarkdownState(text, retainState = true),
            modifier = Modifier.fillMaxWidth(),
            components = chatMarkdownComponents,
        )
    }
}
