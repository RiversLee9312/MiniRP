package com.minirp.app.ui

import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.constrainHeight
import androidx.compose.ui.unit.constrainWidth
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.offset
import com.minirp.app.R
import com.minirp.app.data.AttachmentStore
import com.minirp.app.data.DraftAttachment

@Composable
fun Composer(busy: Boolean, onCancel: () -> Unit, onSend: (String) -> Unit) =
    Composer(
        busy,
        false,
        onCancel,
        onSubmit = { message ->
            onSend(message.text)
            true
        },
        allowAttachments = false,
    )

@Composable
internal fun Composer(
    busy: Boolean,
    preparing: Boolean,
    onCancel: () -> Unit,
    onSubmit: suspend (ComposerSubmission) -> Boolean,
    allowAttachments: Boolean = true,
    steering: Boolean = busy,
    pluginTypes: List<PluginAttachmentType> = emptyList(),
    draft: BranchDraft? = null,
    textState: MutableState<String> = rememberSaveable { mutableStateOf(draft?.text.orEmpty()) },
    systemMessageMode: Boolean? = null,
    filesState: MutableState<ArrayList<String>> = rememberDraftFiles(draft),
    quotesState: MutableState<List<QuoteAttachment>> = rememberDraftQuotes(draft),
    cardInputInteraction: MutableInteractionSource? = null,
    modelActions: (@Composable (Modifier) -> Unit)? = null,
    @androidx.annotation.StringRes placeholder: Int? = null,
    pendingTypeState: MutableState<String> = rememberSaveable { mutableStateOf("") },
    attachedTypeState: MutableState<String> = rememberSaveable { mutableStateOf("") },
    cardHeader: (@Composable (Modifier) -> Unit)? = null,
    centerActions: Boolean = false,
    locked: Boolean = false,
) {
    var text by textState
    val retained = draft?.attachments.orEmpty()
    var files by filesState
    var quotes by quotesState
    var sendMenu by remember { mutableStateOf(false) }
    val attachedType by attachedTypeState
    val selectedType = pluginTypes.firstOrNull { it.key == attachedType }
    val submittedFiles = if (allowAttachments) files else emptyList()
    val submittedQuotes = if (allowAttachments) quotes else emptyList()
    val hasAttachments = submittedFiles.isNotEmpty() || submittedQuotes.isNotEmpty()
    val fileLimit = (maxMessageAttachments - quotes.size).coerceAtLeast(0)
    val attachmentsAvailable = submittedFiles.isEmpty() || attachedType.isEmpty() || selectedType != null
    val context = LocalContext.current
    val drafts by
        produceState(emptyList<DraftAttachment>(), submittedFiles, retained) {
            value = AttachmentStore(context).describe(submittedFiles, retained)
        }
    var previewUri by rememberSaveable { mutableStateOf<String?>(null) }
    var previewOrigin by remember { mutableStateOf<AttachmentOrigin?>(null) }
    drafts.firstOrNull { it.uri == previewUri }?.preview?.let {
        AttachmentPreviewDialog(it, previewOrigin) { previewUri = null; previewOrigin = null }
    }
    val sender = rememberComposerSender(
        canSubmit = (!busy || steering) && !preparing && attachmentsAvailable && !locked,
        defaultSystem = systemMessageMode == true,
        allowAttachments, textState, filesState, quotesState, attachedTypeState, selectedType, onSubmit,
    )
    val inCard = cardInputInteraction != null
    val attachments: @Composable () -> Unit = {
        if (drafts.isNotEmpty() || submittedQuotes.isNotEmpty()) {
            LazyRow(
                modifier = Modifier.testTag("composer-attachments"),
                contentPadding = PaddingValues(horizontal = 16.dp, vertical = if (inCard) 8.dp else 0.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                items(submittedQuotes, key = { it.id }) { quote ->
                    val label = stringResource(R.string.quote_reply)
                    InputChip(
                        selected = false,
                        onClick = { if (!locked) quotes = quotes - quote },
                        enabled = !sender.submitting && !locked,
                        leadingIcon = { Symbol("reply", label, size = 18) },
                        label = {
                            Text(quote.text, maxLines = 1, overflow = androidx.compose.ui.text.style.TextOverflow.Ellipsis)
                        },
                        trailingIcon = {
                            Symbol("close", stringResource(R.string.remove_attachment, label), size = 16)
                        },
                        modifier = Modifier.widthIn(max = 230.dp).testTag("draft-quote:${quote.id}"),
                    )
                }
                items(drafts, key = { it.uri }) { draft ->
                    AttachmentChip(
                        name = draft.name,
                        file = draft.preview,
                        open = { previewOrigin = it; previewUri = draft.uri },
                        enabled = !sender.submitting && !locked,
                        remove = { if (!locked) files = ArrayList(files.filterNot { it == draft.uri }) },
                        modifier = Modifier.testTag("draft-file"),
                    )
                }
            }
        }
    }
    val picker = rememberComposerAttachmentPicker(fileLimit, filesState, pendingTypeState, attachedTypeState)
    val addAttachment: @Composable () -> Unit = {
        if (allowAttachments) ComposerAttachmentButton(
            inCard, enabled = (!busy || steering) && !preparing && !sender.submitting && fileLimit > 0 && !locked,
            pluginTypes, picker,
        )
    }
    val field: @Composable (Modifier) -> Unit = { modifier ->
        val scheme = MaterialTheme.colorScheme
        val inputColors = if (inCard) OutlinedTextFieldDefaults.colors(
            focusedContainerColor = Color.Transparent,
            unfocusedContainerColor = Color.Transparent,
            focusedBorderColor = Color.Transparent,
            unfocusedBorderColor = Color.Transparent,
        ) else OutlinedTextFieldDefaults.colors(
            focusedContainerColor = scheme.surface,
            unfocusedContainerColor = scheme.surface,
        )
        OutlinedTextField(
            value = text,
            onValueChange = { text = it },
            placeholder = { Text(stringResource(placeholder ?: if (systemMessageMode == true) R.string.system_message else R.string.input_hint)) },
            modifier = modifier.testTag("composer"),
            shape = MaterialTheme.shapes.extraLarge,
            colors = inputColors,
            interactionSource = cardInputInteraction,
            minLines = 1,
            maxLines = if (cardHeader == null) 8 else 3,
            enabled = !locked,
            readOnly = sender.submitting,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
            keyboardActions = KeyboardActions(onSend = { sender.send() }),
        )
    }
    val sendButton: @Composable () -> Unit = {
        val stopping = steering && text.isBlank()
        val canSend =
            !preparing &&
                !sender.submitting &&
                (!busy || steering) &&
                !locked &&
                (stopping ||
                    attachmentsAvailable && (text.isNotBlank() || hasAttachments))
        val systemLabel = stringResource(R.string.send_as_system)
        val canChooseSystem = systemMessageMode == null && !locked && (text.isNotBlank() || hasAttachments)
        val scheme = MaterialTheme.colorScheme
        Box {
            Surface(
                shape = if (inCard) CircleShape else MaterialTheme.shapes.large,
                color = when {
                    !canSend -> scheme.surfaceContainerHighest
                    inCard && stopping -> scheme.error
                    else -> scheme.primary
                },
                contentColor = when {
                    !canSend -> scheme.onSurfaceVariant
                    inCard && stopping -> scheme.onError
                    else -> scheme.onPrimary
                },
            ) {
                Box(
                    Modifier.size(if (inCard) 48.dp else 56.dp)
                        .testTag("send")
                        .combinedClickable(
                            enabled = canSend,
                            role = androidx.compose.ui.semantics.Role.Button,
                            onClick = { if (stopping) onCancel() else sender.send() },
                            onLongClickLabel = systemLabel.takeIf { canChooseSystem },
                            onLongClick = if (canChooseSystem) ({ sendMenu = true }) else null,
                        ),
                    contentAlignment = Alignment.Center,
                ) {
                    if (preparing)
                        LoadingGlyph(Modifier.size(24.dp))
                    else
                        Symbol(
                            when {
                                stopping -> "stop"
                                steering -> "reply"
                                else -> "arrow_upward"
                            },
                            stringResource(
                                when {
                                    stopping -> R.string.stop
                                    steering -> R.string.steer
                                    systemMessageMode == true -> R.string.send_as_system
                                    else -> R.string.send
                                }
                            ),
                        )
                }
            }
            DropdownMenu(sendMenu, { sendMenu = false }) {
                DropdownMenuItem(
                    text = { Text(systemLabel) },
                    onClick = {
                        sendMenu = false
                        sender.send(true)
                    },
                )
                if (steering)
                    DropdownMenuItem(
                        text = { Text(stringResource(R.string.stop)) },
                        onClick = {
                            sendMenu = false
                            onCancel()
                        },
                    )
            }
        }
    }
    if (inCard) {
        val input: @Composable (Modifier) -> Unit = { modifier ->
            field(modifier.fillMaxWidth().padding(horizontal = 4.dp))
        }
        val actions: @Composable () -> Unit = {
            Row(
                Modifier.fillMaxWidth().padding(start = 8.dp, end = 8.dp, bottom = 8.dp)
                    .testTag("composer-actions"),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                if (centerActions) Box(Modifier.width(48.dp), contentAlignment = Alignment.CenterStart) { addAttachment() }
                else addAttachment()
                if (modelActions != null) modelActions(Modifier.weight(1f))
                else Spacer(Modifier.weight(1f))
                if (centerActions) Box(Modifier.width(48.dp), contentAlignment = Alignment.CenterEnd) { sendButton() }
                else sendButton()
            }
        }
        if (cardHeader != null) ComposerWithHeader(cardHeader, attachments, input, actions)
        else Column(Modifier.fillMaxWidth()) {
            attachments()
            input(Modifier.weight(1f, fill = false))
            actions()
        }
    } else {
        Column(Modifier.fillMaxWidth()) {
            attachments()
            Row(
                Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp),
                verticalAlignment = Alignment.Bottom,
            ) {
                addAttachment()
                field(Modifier.weight(1f))
                Spacer(Modifier.width(8.dp))
                sendButton()
            }
        }
    }
}

@Composable
private fun ComposerWithHeader(
    header: @Composable (Modifier) -> Unit,
    attachments: @Composable () -> Unit,
    input: @Composable (Modifier) -> Unit,
    actions: @Composable () -> Unit,
) {
    Layout(
        modifier = Modifier.fillMaxWidth(),
        content = {
            Box { header(Modifier.fillMaxWidth()) }
            Box { attachments() }
            input(Modifier)
            actions()
        },
    ) { (header, attachments, input, actions), constraints ->
        // Keep the text field composed and focused while the IME animates.
        val inline = constraints.hasBoundedWidth && constraints.maxWidth >= 480.dp.roundToPx() &&
            constraints.maxHeight < 168.dp.roundToPx()
        val available = constraints.copy(minHeight = 0)
        if (inline) {
            val headerWidth = constraints.maxWidth / 3
            val actionWidth = 184.dp.roundToPx()
            val inputWidth = constraints.maxWidth - headerWidth - actionWidth
            val headerSpace = available.copy(minWidth = headerWidth, maxWidth = headerWidth)
            val chips = attachments.measure(headerSpace)
            val panel = header.measure(headerSpace.offset(vertical = -chips.height))
            val field = input.measure(available.copy(minWidth = inputWidth, maxWidth = inputWidth))
            val buttons = actions.measure(available.copy(minWidth = actionWidth, maxWidth = actionWidth))
            val height = constraints.constrainHeight(maxOf(panel.height + chips.height, field.height, buttons.height))
            layout(constraints.maxWidth, height) {
                panel.placeRelative(0, height - panel.height - chips.height)
                chips.placeRelative(0, height - chips.height)
                field.placeRelative(headerWidth, (height - field.height) / 2)
                buttons.placeRelative(headerWidth + inputWidth, (height - buttons.height) / 2)
            }
        } else {
            // Measure the buttons first so long answers can scroll above an accessible action row.
            val buttons = actions.measure(available)
            val chips = attachments.measure(available.offset(vertical = -buttons.height))
            val field = input.measure(available.offset(vertical = -buttons.height - chips.height))
            val panel = header.measure(available.offset(vertical = -buttons.height - chips.height - field.height))
            val width = constraints.constrainWidth(maxOf(panel.width, chips.width, field.width, buttons.width))
            val height = constraints.constrainHeight(panel.height + chips.height + field.height + buttons.height)
            layout(width, height) {
                val buttonsTop = height - buttons.height
                val fieldTop = buttonsTop - field.height
                panel.placeRelative(0, fieldTop - chips.height - panel.height)
                chips.placeRelative(0, fieldTop - chips.height)
                field.placeRelative(0, fieldTop)
                buttons.placeRelative(0, buttonsTop)
            }
        }
    }
}
