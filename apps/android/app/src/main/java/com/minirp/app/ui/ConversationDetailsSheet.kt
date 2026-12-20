package com.minirp.app.ui

import android.icu.text.MeasureFormat
import android.icu.util.Measure
import android.icu.util.MeasureUnit
import androidx.annotation.StringRes
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.Animatable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.CancellationException
import java.text.DateFormat
import java.text.NumberFormat
import java.util.Date
import java.util.Locale

internal class DetailsActions(val conversation: () -> Unit, val reply: (TraceBlock) -> Unit) {
    val toolbar = ToolbarAction(R.string.conversation_details, "info", conversation)
}

// Keep selection outside the lazy list. A new reply or page of history can move its row off screen.
@Composable
internal fun rememberDetailsActions(
    professionalMode: Boolean,
    identity: Any,
    load: suspend (block: String, scene: String) -> ConversationDetails,
): DetailsActions? = if (!professionalMode) null else key(identity) {
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    var block by rememberSaveable { mutableStateOf<String?>(null) }
    var scene by rememberSaveable { mutableStateOf("") }
    var sentAt by rememberSaveable { mutableLongStateOf(0L) }
    block?.let { selected ->
        ConversationDetailsSheet(selected.isNotEmpty(), { load(selected, scene) }, { block = null }, sentAt)
    }
    remember(focus, keyboard) {
        fun show(item: TraceBlock?) {
            focus.clearFocus()
            keyboard?.hide()
            scene = item?.branchConversation.orEmpty()
            sentAt = item?.sentAtMs ?: 0L
            // A legacy copy footer exists only in the UI, so query its original message.
            block = if (item?.replyEnd?.firstBlock == "") item.id.removePrefix("copy:") else item?.id.orEmpty()
        }
        DetailsActions({ show(null) }, ::show)
    }
}

@Composable
internal fun ConversationInfoButton(onClick: () -> Unit) {
    IconButton(onClick = onClick) { Symbol("info", stringResource(R.string.conversation_details)) }
}

@Composable
internal fun ConversationDetailsSheet(
    reply: Boolean,
    load: suspend () -> ConversationDetails,
    dismiss: () -> Unit,
    sentAtMs: Long = 0L,
) {
    val title = stringResource(if (reply) R.string.reply_details else R.string.conversation_details)
    val latestLoad by rememberUpdatedState(load)
    var attempt by remember { mutableIntStateOf(0) }
    val result by produceState<Result<ConversationDetails>?>(null, attempt) {
        value = null
        value = try {
            Result.success(latestLoad())
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            Result.failure(error)
        }
    }
    FullSheetFrame(onDismiss = dismiss, heightLimit = 640.dp) { close ->
        val motion = MaterialTheme.motionScheme
        Column(Modifier.fillMaxSize().testTag("details-sheet").semantics { paneTitle = title }) {
            SheetHeading(title, null, {}, close, titleMaxLines = 2)
            Column(
                Modifier.weight(1f).fillMaxWidth().testTag("details-scroll")
                    .verticalScroll(rememberScrollState())
                    .padding(horizontal = 20.dp).padding(top = 12.dp, bottom = 20.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                if (sentAtMs > 0L) {
                    val locale = LocalConfiguration.current.locales[0]
                    val timestamp = remember(locale, sentAtMs) {
                        DateFormat.getDateTimeInstance(DateFormat.MEDIUM, DateFormat.SHORT, locale).format(Date(sentAtMs))
                    }
                    Text(timestamp, color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium)
                }
                Crossfade(result, Modifier.fillMaxWidth(),
                    animationSpec = motion.defaultEffectsSpec(), label = "Conversation details") { loaded ->
                    Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        when {
                            loaded == null -> LoadingStatus(stringResource(R.string.running), Modifier.padding(vertical = 24.dp))
                            loaded.isFailure -> {
                                Text(stringResource(R.string.details_load_failed),
                                    Modifier.semantics { liveRegion = LiveRegionMode.Polite })
                                FilledTonalButton(onClick = { attempt++ }) { Text(stringResource(R.string.retry)) }
                            }
                            else -> DetailsContent(loaded.getOrThrow(), reply)
                        }
                    }
                }
            }
        }
    }
}

internal val ConversationDetails.totalTokens: Long?
    get() {
        val input = inputTokens ?: return null
        val output = outputTokens ?: return null
        return if (input >= 0 && output in 0L..(Long.MAX_VALUE - input)) input + output else null
    }

internal val ConversationDetails.contextRatio: Double?
    get() {
        val used = contextTokens?.takeIf { it >= 0 } ?: return null
        val window = contextWindow?.takeIf { it > 0 } ?: return null
        return used.toDouble() / window
    }

@Composable
private fun DetailsContent(details: ConversationDetails, reply: Boolean) {
    val locale = LocalConfiguration.current.locales[0]
    val numbers = remember(locale) { NumberFormat.getIntegerInstance(locale) }
    val colors = MaterialTheme.colorScheme
    val shapes = MaterialTheme.shapes
    val hasUsage = details.inputTokens != null || details.outputTokens != null ||
        details.cachedTokens != null || details.reasoningTokens != null
    if (hasUsage) {
        Surface(shape = shapes.extraLarge, color = colors.primaryContainer, modifier = Modifier.fillMaxWidth()) {
            Column(Modifier.padding(18.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Column(Modifier.semantics(mergeDescendants = true) { heading() }) {
                    Text(stringResource(R.string.details_tokens), style = MaterialTheme.typography.titleMedium)
                    details.totalTokens?.let {
                        Text(numbers.format(it), style = MaterialTheme.typography.displaySmall,
                            modifier = Modifier.testTag("details-total"))
                    }
                }
                details.inputTokens?.let { DetailsLine(R.string.details_input, numbers.format(it)) }
                details.cachedTokens?.let { DetailsLine(R.string.details_cached, numbers.format(it), nested = true) }
                details.outputTokens?.let { DetailsLine(R.string.details_output, numbers.format(it)) }
                details.reasoningTokens?.let { DetailsLine(R.string.details_reasoning, numbers.format(it), nested = true) }
                if (details.partial)
                    Text(stringResource(R.string.details_partial), style = MaterialTheme.typography.bodySmall)
            }
        }
    } else Text(stringResource(R.string.details_unavailable), color = colors.onSurfaceVariant,
        modifier = Modifier.fillMaxWidth().padding(vertical = 4.dp))
    if (details.contextTokens != null || (details.contextWindow ?: 0) > 0)
        ContextWindow(details, locale, numbers)
    if (reply && !hasUsage && details.model.isBlank() && details.requests == 0 && details.tools == 0 &&
        details.durationMs == null && details.firstTextMs == null) return
    Surface(shape = shapes.large, color = colors.surfaceContainerHigh, modifier = Modifier.fillMaxWidth()) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            if (details.model.isNotBlank()) {
                Column(Modifier.semantics(mergeDescendants = true) {}) {
                    Text(stringResource(R.string.details_model), style = MaterialTheme.typography.labelMedium,
                        color = colors.onSurfaceVariant)
                    Text(details.model, style = MaterialTheme.typography.titleMedium)
                }
            }
            if (!reply) DetailsLine(R.string.details_messages, numbers.format(details.messages))
            if (details.requests > 0 || hasUsage) DetailsLine(R.string.details_requests, numbers.format(details.requests))
            if (details.tools > 0 || details.requests > 0) DetailsLine(R.string.details_tools, numbers.format(details.tools))
            val durations = remember(locale) { MeasureFormat.getInstance(locale, MeasureFormat.FormatWidth.SHORT) }
            fun time(ms: Long) = durations.format(if (ms < 1000) Measure(ms, MeasureUnit.MILLISECOND)
                else Measure(ms / 1000.0, MeasureUnit.SECOND))
            details.durationMs?.let { DetailsLine(R.string.details_duration, time(it)) }
            details.firstTextMs?.let { DetailsLine(R.string.details_first_text, time(it)) }
        }
    }
}

@Composable
private fun ContextWindow(details: ConversationDetails, locale: Locale, numbers: NumberFormat) {
    val colors = MaterialTheme.colorScheme
    val ratio = details.contextRatio
    val motion = MaterialTheme.motionScheme
    val progress = remember { Animatable(0f) }
    LaunchedEffect(ratio) {
        if (ratio != null) progress.animateTo(ratio.toFloat().coerceIn(0f, 1f), motion.defaultSpatialSpec())
    }
    Surface(shape = MaterialTheme.shapes.large, color = colors.secondaryContainer,
        modifier = Modifier.fillMaxWidth().testTag("details-context")) {
        Column(Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
            val percent = remember(locale, ratio) {
                ratio?.let { NumberFormat.getPercentInstance(locale).apply { maximumFractionDigits = 1 }.format(it) }
            }
            DetailsLine(R.string.details_context, percent ?: details.contextWindow?.let(numbers::format).orEmpty())
            if (ratio != null) {
                LinearProgressIndicator(
                    progress = { progress.value },
                    modifier = Modifier.fillMaxWidth().height(8.dp).clearAndSetSemantics {},
                    color = colors.onSecondaryContainer,
                    trackColor = colors.onSecondaryContainer.copy(alpha = .16f),
                )
            }
            details.contextTokens?.let { tokens ->
                Column(Modifier.semantics(mergeDescendants = true) {}, verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(stringResource(R.string.details_last_input), style = MaterialTheme.typography.labelMedium)
                    val used = numbers.format(tokens)
                    val count = if (ratio == null) used else "$used / ${numbers.format(details.contextWindow)}"
                    Text(count, style = MaterialTheme.typography.titleMedium.copy(textDirection = TextDirection.Ltr))
                    if (details.estimated)
                        Text(stringResource(R.string.details_estimated), style = MaterialTheme.typography.labelSmall)
                }
            }
        }
    }
}

@Composable
private fun DetailsLine(@StringRes label: Int, value: String, nested: Boolean = false) {
    val typography = MaterialTheme.typography
    Row(Modifier.fillMaxWidth().padding(start = if (nested) 16.dp else 0.dp)
        .semantics(mergeDescendants = true) {}, verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(12.dp)) {
        Text(stringResource(label), Modifier.weight(1f),
            style = if (nested) typography.bodySmall else typography.bodyMedium)
        if (value.isNotEmpty()) Text(value, Modifier.weight(1f), textAlign = TextAlign.End,
            style = if (nested) typography.labelLarge else typography.titleMedium)
    }
}
