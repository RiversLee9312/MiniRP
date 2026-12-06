package com.minirp.app.ui

import android.os.Bundle
import androidx.compose.animation.core.animateFloatAsState
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.minirp.app.R
import com.minirp.app.data.AttachmentStore
import com.minirp.app.data.DraftAttachment
import kotlinx.coroutines.launch

private val symbols = FontFamily(Font(R.font.material_symbols_rounded))

internal data class ComposerSubmission(
    val text: String,
    val files: List<String>,
    val system: Boolean,
    val pluginAttachment: PluginAttachmentType?,
    val quotes: List<QuoteAttachment>,
)

private val draftQuoteSaver = listSaver<List<QuoteAttachment>, String>(
    save = { quotes -> quotes.flatMap { listOf(it.id, it.text) } },
    restore = { saved -> saved.chunked(2).map { (id, text) -> QuoteAttachment(id, text) } },
)

internal class AgentEditorDraft(source: BranchDraft?, saved: Bundle?) {
    val text = mutableStateOf(saved?.getString("text") ?: source?.text.orEmpty())
    val files = mutableStateOf(saved?.getStringArrayList("files") ?: ArrayList(source?.attachments.orEmpty().keys))
    val quotes = mutableStateOf(saved?.getStringArrayList("quotes")?.chunked(2)?.mapNotNull {
        if (it.size == 2) QuoteAttachment(it[0], it[1]) else null
    } ?: source?.quotes.orEmpty())
    val attachedType = mutableStateOf(saved?.getString("attachedType").orEmpty())
    val pendingType = mutableStateOf(saved?.getString("pendingType").orEmpty())

    fun save() = Bundle().apply {
        putString("text", text.value)
        putStringArrayList("files", files.value)
        putStringArrayList("quotes", ArrayList(quotes.value.flatMap { listOf(it.id, it.text) }))
        putString("attachedType", attachedType.value)
        putString("pendingType", pendingType.value)
    }
}

@Composable
internal fun rememberAgentEditorDraft(source: BranchDraft?): AgentEditorDraft {
    val registry = LocalSaveableStateRegistry.current
    // The caller scopes this registry to one agent session. Its navigation entry can change.
    val key = "agent-editor-draft"
    val draft = remember(registry) { AgentEditorDraft(source, registry?.consumeRestored(key) as? Bundle) }
    DisposableEffect(registry, draft) {
        val entry = registry?.registerProvider(key, draft::save)
        onDispose { entry?.unregister() }
    }
    return draft
}

@Composable
internal fun rememberDraftQuotes(draft: BranchDraft?): MutableState<List<QuoteAttachment>> =
    rememberSaveable(stateSaver = draftQuoteSaver) { mutableStateOf(draft?.quotes.orEmpty()) }

@Composable
internal fun rememberDraftFiles(draft: BranchDraft?): MutableState<ArrayList<String>> =
    rememberSaveable { mutableStateOf(ArrayList(draft?.attachments.orEmpty().keys)) }

@Composable
fun Symbol(name: String, description: String? = null, size: Int = 24) {
    val mirrored =
        LocalLayoutDirection.current == LayoutDirection.Rtl &&
            name in setOf("arrow_back", "arrow_forward", "chevron_left", "chevron_right", "reply")
    Text(
        name,
        fontFamily = symbols,
        fontSize = size.sp,
        modifier =
            Modifier.graphicsLayer { scaleX = if (mirrored) -1f else 1f }
                .clearAndSetSemantics { if (description != null) contentDescription = description },
    )
}

internal enum class ChevronDirection { Down, Up, End }

@Composable
internal fun DisclosureChevron(
    expanded: Boolean,
    description: String? = null,
    size: Int = 24,
    closedDirection: ChevronDirection = ChevronDirection.Down,
) {
    val rtl = LocalLayoutDirection.current == LayoutDirection.Rtl
    val closed = when (closedDirection) {
        ChevronDirection.Down -> 0f
        ChevronDirection.Up -> 180f
        ChevronDirection.End -> if (rtl) 90f else -90f
    }
    val rotation by animateFloatAsState(
        targetValue = if (!expanded) closed else if (closedDirection == ChevronDirection.Down) 180f else 0f,
        animationSpec = MaterialTheme.motionScheme.fastSpatialSpec(),
        label = "Disclosure chevron",
    )
    Box(Modifier.graphicsLayer { rotationZ = rotation }) { Symbol("expand_more", description, size) }
}

internal fun Modifier.fadingScrollEdges(scroll: ScrollState, orientation: Orientation): Modifier =
    fadingScrollEdges(orientation) { reach ->
        if (scroll.maxValue == Int.MAX_VALUE) 0f to 0f
        else minOf(reach, scroll.value.toFloat()) to minOf(reach, (scroll.maxValue - scroll.value).coerceAtLeast(0).toFloat())
    }

internal fun Modifier.fadingScrollEdges(scroll: LazyListState): Modifier =
    fadingScrollEdges(Orientation.Vertical) { reach ->
        val layout = scroll.layoutInfo
        val last = layout.visibleItemsInfo.lastOrNull()
        val before = when {
            !scroll.canScrollBackward -> 0f
            scroll.firstVisibleItemIndex == 0 -> minOf(reach, scroll.firstVisibleItemScrollOffset.toFloat())
            else -> reach
        }
        val after = when {
            !scroll.canScrollForward -> 0f
            last != null && last.index == layout.totalItemsCount - 1 ->
                (last.offset + last.size + layout.afterContentPadding - layout.viewportEndOffset).toFloat().coerceIn(0f, reach)
            else -> reach
        }
        if (layout.reverseLayout) after to before else before to after
    }

private fun Modifier.fadingScrollEdges(orientation: Orientation, distances: (Float) -> Pair<Float, Float>): Modifier =
    graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }.drawWithContent {
        drawContent()
        val horizontal = orientation == Orientation.Horizontal
        val length = if (horizontal) size.width else size.height
        if (length <= 0f) return@drawWithContent
        val (leading, trailing) = distances(minOf(16.dp.toPx(), length / 2))
        if (leading == 0f && trailing == 0f) return@drawWithContent
        val before = leading / length
        val after = trailing / length
        val reverse = horizontal && layoutDirection == LayoutDirection.Rtl
        val start = if (reverse) after else before
        val end = if (reverse) before else after
        val stops = arrayOf(
            0f to (if (start > 0f) Color.Transparent else Color.Black),
            start to Color.Black,
            (1f - end) to Color.Black,
            1f to (if (end > 0f) Color.Transparent else Color.Black),
        )
        val mask = if (horizontal) Brush.horizontalGradient(*stops) else Brush.verticalGradient(*stops)
        drawRect(mask, blendMode = BlendMode.DstIn)
    }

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
) {
    var text by textState
    val retained = draft?.attachments.orEmpty()
    var files by filesState
    var quotes by quotesState
    var submitting by remember { mutableStateOf(false) }
    var mediaMenu by remember { mutableStateOf(false) }
    var sendMenu by remember { mutableStateOf(false) }
    var pendingType by pendingTypeState
    var attachedType by attachedTypeState
    val selectedType = pluginTypes.firstOrNull { it.key == attachedType }
    val submittedFiles = if (allowAttachments) files else emptyList()
    val submittedQuotes = if (allowAttachments) quotes else emptyList()
    val hasAttachments = submittedFiles.isNotEmpty() || submittedQuotes.isNotEmpty()
    val fileLimit = (maxMessageAttachments - quotes.size).coerceAtLeast(0)
    val attachmentsAvailable = submittedFiles.isEmpty() || attachedType.isEmpty() || selectedType != null
    val context = LocalContext.current
    val picker =
        rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
            if (uris.isNotEmpty()) {
                val existing = if (attachedType == pendingType) files else emptyList()
                files = ArrayList((existing + uris.map { it.toString() }).distinct().take(fileLimit))
                attachedType = pendingType
            }
            pendingType = ""
        }
    val photos =
        rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia(20)) {
            uris ->
            if (uris.isNotEmpty()) {
                val existing = if (attachedType.isEmpty()) files else emptyList()
                files = ArrayList((existing + uris.map { it.toString() }).distinct().take(fileLimit))
                attachedType = ""
            }
        }
    val drafts by
        produceState(emptyList<DraftAttachment>(), submittedFiles, retained) {
            value = AttachmentStore(context).describe(submittedFiles, retained)
        }
    var previewUri by rememberSaveable { mutableStateOf<String?>(null) }
    drafts.firstOrNull { it.uri == previewUri }?.preview?.let { AttachmentPreviewDialog(it) { previewUri = null } }
    val scope = rememberCoroutineScope()
    fun send(system: Boolean = systemMessageMode == true) {
        if (
            (text.isNotBlank() || hasAttachments) &&
                (!busy || steering) &&
                !submitting &&
                !preparing &&
                attachmentsAvailable
        ) {
            val message = ComposerSubmission(
                text, submittedFiles, system, selectedType, submittedQuotes,
            )
            submitting = true
            scope.launch {
                try {
                    if (onSubmit(message)) {
                        if (text.startsWith(message.text))
                            text = text.removePrefix(message.text).trimStart('\n')
                        quotes = quotes - message.quotes.toSet()
                        files = arrayListOf()
                        attachedType = ""
                    }
                } finally {
                    submitting = false
                }
            }
        }
    }
    val attachments: @Composable () -> Unit = {
        if (drafts.isNotEmpty() || submittedQuotes.isNotEmpty()) {
            LazyRow(
                modifier = Modifier.testTag("composer-attachments"),
                contentPadding = PaddingValues(horizontal = 16.dp),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                items(submittedQuotes, key = { it.id }) { quote ->
                    val label = stringResource(R.string.quote_reply)
                    InputChip(
                        selected = false,
                        onClick = { quotes = quotes - quote },
                        enabled = !submitting,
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
                        open = { previewUri = draft.uri },
                        enabled = !submitting,
                        remove = { files = ArrayList(files.filterNot { it == draft.uri }) },
                        modifier = Modifier.testTag("draft-file"),
                    )
                }
            }
        }
    }
    val inCard = cardInputInteraction != null
    val addAttachment: @Composable () -> Unit = {
        if (allowAttachments)
            Box {
                val enabled = (!busy || steering) && !preparing && !submitting && fileLimit > 0
                val icon: @Composable () -> Unit = {
                    Symbol("add", stringResource(R.string.add_attachment))
                }
                if (inCard) FilledTonalIconButton(onClick = { mediaMenu = true }, enabled = enabled, content = icon)
                else IconButton(onClick = { mediaMenu = true }, enabled = enabled, content = icon)
                DropdownMenu(mediaMenu, { mediaMenu = false }) {
                    DropdownMenuItem(
                        text = { Text(stringResource(R.string.photos_videos)) },
                        onClick = {
                            mediaMenu = false
                            photos.launch(
                                PickVisualMediaRequest(
                                    ActivityResultContracts.PickVisualMedia.ImageAndVideo
                                )
                            )
                        },
                    )
                    DropdownMenuItem(
                        text = { Text(stringResource(R.string.choose_files)) },
                        onClick = {
                            mediaMenu = false
                            pendingType = ""
                            picker.launch(arrayOf("*/*"))
                        },
                    )
                    pluginTypes.forEach { type ->
                        DropdownMenuItem(
                            text = { Text(type.name) },
                            onClick = {
                                mediaMenu = false
                                pendingType = type.key
                                picker.launch(type.mimeTypes.toTypedArray())
                            },
                        )
                    }
                }
            }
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
            readOnly = submitting,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Send),
            keyboardActions = KeyboardActions(onSend = { send() }),
        )
    }
    val sendButton: @Composable () -> Unit = {
        val stopping = steering && text.isBlank()
        val canSend =
            !preparing &&
                !submitting &&
                (!busy || steering) &&
                (stopping ||
                    attachmentsAvailable && (text.isNotBlank() || hasAttachments))
        val systemLabel = stringResource(R.string.send_as_system)
        val canChooseSystem = systemMessageMode == null && (text.isNotBlank() || hasAttachments)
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
                            onClick = { if (stopping) onCancel() else send() },
                            onLongClickLabel = systemLabel.takeIf { canChooseSystem },
                            onLongClick = if (canChooseSystem) ({ sendMenu = true }) else null,
                        ),
                    contentAlignment = Alignment.Center,
                ) {
                    if (preparing)
                        CircularProgressIndicator(Modifier.size(20.dp), strokeWidth = 2.dp)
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
                        send(system = true)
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
        Column(Modifier.fillMaxWidth()) {
            cardHeader?.invoke(Modifier.weight(1f, fill = false))
            attachments()
            field((if (cardHeader == null) Modifier.weight(1f, fill = false) else Modifier)
                .fillMaxWidth().padding(horizontal = 4.dp))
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
