package com.minirp.app.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.text
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.launch

@Composable
internal fun CopilotChoices(
    info: CopilotState,
    answer: suspend (CopilotQuestion, Int) -> Boolean,
    modifier: Modifier = Modifier,
    speaker: String = "",
) {
    val loading = info.question == null && info.replying && !info.responseAcknowledged && info.update?.full != true
    AnimatedContent(
        targetState = Triple(info.question, loading, info.update),
        modifier = modifier.fillMaxWidth(),
        contentKey = { (question, pending, update) -> question?.let { "question:" + it.id } ?: if (pending) "loading" else update?.id },
        contentAlignment = Alignment.BottomCenter,
        transitionSpec = { (fadeIn() togetherWith fadeOut()).using(SizeTransform(clip = true)) },
        label = "Copilot panel",
    ) { (question, pending, update) ->
        when {
            question != null -> CopilotExpandedPanel(
                title = speaker.ifBlank { stringResource(R.string.copilot_question_heading) },
                summary = question.text, tag = "copilot-question", summaryRevealMs = question.revealMs, summaryStartedAt = question.startedAt,
            ) {
                CopilotPrompt(question, Modifier.fillMaxWidth().padding(horizontal = 16.dp).padding(bottom = 12.dp))
                CopilotOptions(question, answer)
            }
            pending -> Box(Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 14.dp, bottom = 4.dp)) {
                LoadingHighlight(Modifier.fillMaxWidth().height(12.dp).clip(CircleShape)
                    .background(MaterialTheme.colorScheme.surfaceContainerHighest)
                    .testTag("copilot-response-placeholder"))
            }
            update?.full == true -> CopilotExpandedPanel(
                title = stringResource(R.string.copilot_response),
                summary = update.text, tag = "copilot-status-full", summaryRevealMs = update.revealMs, summaryStartedAt = update.startedAt,
            ) {
                ReadAtPace(
                    update.text, update.revealMs, update.startedAt,
                    modifier = Modifier.fillMaxWidth().padding(horizontal = 16.dp).padding(bottom = 8.dp)
                        .semantics { liveRegion = LiveRegionMode.Polite },
                )
            }
            update != null -> ReadAtPace(
                update.text, update.revealMs, update.startedAt, maxLines = 4,
                modifier = Modifier.fillMaxWidth().padding(start = 16.dp, end = 16.dp, top = 12.dp)
                    .testTag("copilot-status").semantics { liveRegion = LiveRegionMode.Polite },
            )
        }
    }
}

@Composable
private fun CopilotExpandedPanel(title: String, summary: String, tag: String,
    summaryRevealMs: Int, summaryStartedAt: Long, content: @Composable ColumnScope.() -> Unit,
) {
    var collapsed by rememberSaveable { mutableStateOf(false) }
    val scroll = rememberScrollState()
    val motion = MaterialTheme.motionScheme
    Column(Modifier.fillMaxWidth().padding(start = 12.dp, top = 4.dp, end = 12.dp, bottom = 4.dp).testTag(tag)) {
        Row(
            Modifier.fillMaxWidth().padding(start = 16.dp, end = 4.dp).testTag("$tag-header"),
            verticalAlignment = Alignment.CenterVertically,
        ) {
            if (collapsed) {
                ReadAtPace(summary, summaryRevealMs, summaryStartedAt, style = MaterialTheme.typography.titleSmall,
                    modifier = Modifier.weight(1f).testTag("$tag-text"), maxLines = 1)
            } else Text(
                title, Modifier.weight(1f).padding(vertical = 8.dp),
                style = MaterialTheme.typography.titleSmall, color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
            IconButton(onClick = { collapsed = !collapsed }, modifier = Modifier.testTag("$tag-toggle")) {
                DisclosureChevron(
                    expanded = !collapsed,
                    description = stringResource(if (collapsed) R.string.expand else R.string.collapse),
                    closedDirection = ChevronDirection.Up,
                )
            }
        }
        AnimatedVisibility(
            visible = !collapsed,
            modifier = Modifier.weight(1f, fill = false).fillMaxWidth(),
            enter = expandVertically(motion.fastSpatialSpec()) + fadeIn(motion.fastEffectsSpec()),
            exit = shrinkVertically(motion.fastSpatialSpec()) + fadeOut(motion.fastEffectsSpec()),
        ) {
            Column(
                Modifier.fillMaxWidth().padding(vertical = 4.dp).testTag("$tag-scroll")
                    .fadingScrollEdges(scroll, Orientation.Vertical).verticalScroll(scroll),
                content = content,
            )
        }
    }
}

@Composable
internal fun CopilotTextTransition(
    text: String, modifier: Modifier = Modifier, label: String, content: @Composable (String) -> Unit,
) {
    val travel = with(LocalDensity.current) { 6.dp.roundToPx() }
    AnimatedContent(
        text, modifier = modifier, label = label,
        transitionSpec = {
            val arrive = CubicBezierEasing(.2f, .75f, .25f, 1f)
            ((fadeIn(tween(200, delayMillis = 35)) + slideInVertically(tween(240, easing = arrive)) { travel }) togetherWith
                (fadeOut(tween(125)) + slideOutVertically(tween(170)) { -travel }))
                .using(SizeTransform(clip = true) { _, _ -> tween(240, easing = arrive) })
        },
    ) { content(it) }
}

@Composable
private fun CopilotPrompt(question: CopilotQuestion, modifier: Modifier) {
    ReadAtPace(
        question.text, question.revealMs, question.startedAt,
        modifier = modifier.testTag("copilot-question-text").clearAndSetSemantics {
            text = AnnotatedString(question.text)
            heading()
            liveRegion = LiveRegionMode.Polite
        },
        style = MaterialTheme.typography.titleMedium, reserveSpace = true,
    )
}

@Composable
private fun CopilotOptions(question: CopilotQuestion, answer: suspend (CopilotQuestion, Int) -> Boolean) {
    var submitting by remember(question.id) { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    Column(
        Modifier.fillMaxWidth().padding(bottom = 4.dp),
        verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap),
    ) {
        question.options.forEachIndexed { index, option ->
            SegmentedListItem(
                onClick = {
                    submitting = true
                    scope.launch {
                        try { answer(question, index) }
                        finally { submitting = false }
                    }
                },
                shapes = ListItemDefaults.segmentedShapes(index, question.options.size),
                modifier = Modifier.fillMaxWidth().testTag("copilot-choice-$index"),
                enabled = !submitting,
                supportingContent = option.description.takeIf(String::isNotBlank)?.let { description ->
                    { ReadAtPace(description, option.descriptionRevealMs, question.startedAt, style = LocalTextStyle.current, reserveSpace = true,
                        modifier = Modifier.clearAndSetSemantics { text = AnnotatedString(description) }) }
                },
                verticalAlignment = Alignment.Top,
            ) {
                ReadAtPace(option.label, option.labelRevealMs, question.startedAt, style = LocalTextStyle.current, reserveSpace = true,
                    modifier = Modifier.clearAndSetSemantics { text = AnnotatedString(option.label) })
            }
        }
    }
}

@Composable
internal fun CopilotActivity(info: CopilotState, modifier: Modifier = Modifier) {
    val activity = when {
        info.question != null -> R.string.copilot_waiting
        info.waitingForHandoff -> R.string.copilot_waiting_for_characters
        info.replying -> R.string.copilot_replying
        info.showingWork -> R.string.running
        else -> R.string.copilot_idle
    }
    AnimatedContent(
        targetState = activity,
        modifier = modifier.testTag("copilot-activity").semantics { liveRegion = LiveRegionMode.Polite },
        contentAlignment = Alignment.Center,
        transitionSpec = {
            fadeIn(tween(durationMillis = 140, delayMillis = 90)) togetherWith fadeOut(tween(durationMillis = 90))
        },
        label = "Copilot activity",
    ) { state ->
        Box(Modifier.fillMaxWidth(), contentAlignment = Alignment.Center) {
            val busy = state == R.string.running || state == R.string.copilot_replying
            Row(Modifier.then(if (state == R.string.copilot_replying) Modifier.testTag("copilot-status-pending") else Modifier),
                verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                if (busy) CircularProgressIndicator(Modifier.size(12.dp), strokeWidth = 1.5.dp)
                Text(stringResource(state), Modifier.testTag("copilot-activity-label"), style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 2, overflow = TextOverflow.Ellipsis,
                    textAlign = TextAlign.Center)
                if (busy) Spacer(Modifier.size(12.dp))
            }
        }
    }
}

@Composable
internal fun CopilotHistoryStatus(update: CopilotUpdate) {
    val colors = MaterialTheme.colorScheme
    Box(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 4.dp), contentAlignment = Alignment.Center) {
        Card(Modifier.widthIn(max = 440.dp).testTag("copilot-history-status"), shape = MaterialTheme.shapes.large,
            colors = CardDefaults.cardColors(containerColor = if (update.full) colors.secondaryContainer else colors.surfaceContainerHigh,
                contentColor = if (update.full) colors.onSecondaryContainer else colors.onSurface)) {
            Column(Modifier.padding(horizontal = 16.dp, vertical = 12.dp), horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(4.dp)) {
                if (update.full) Text(stringResource(R.string.copilot_response),
                    style = MaterialTheme.typography.labelLarge, textAlign = TextAlign.Center)
                Text(update.text.ifBlank { stringResource(R.string.copilot_status_cleared) },
                    style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center)
            }
        }
    }
}
