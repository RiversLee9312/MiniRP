@file:OptIn(androidx.compose.material3.ExperimentalMaterial3ExpressiveApi::class)

package com.minirp.app.ui

import androidx.compose.animation.*
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.*
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import kotlinx.coroutines.delay

internal typealias SwitchBranch = (block: String, target: String) -> Unit

// The target screen has a different SaveableStateProvider. Retain only the
// workspace IDs and direction, never the outgoing conversation.
private class BranchSlide(val source: String, val target: String, val direction: Int)
private val LocalBranchSlide = staticCompositionLocalOf<MutableState<BranchSlide?>?> { null }

@Composable
internal fun BranchMotionHost(loading: Boolean = false, content: @Composable () -> Unit) {
    val slide = remember { mutableStateOf<BranchSlide?>(null) }
    LaunchedEffect(slide.value, loading) {
        // A large room may still be loading. Only expire an idle request that
        // never reached its destination, such as a failed or cancelled switch.
        val request = slide.value
        if (!loading && request != null) {
            delay(2000)
            if (slide.value === request) slide.value = null
        }
    }
    CompositionLocalProvider(LocalBranchSlide provides slide, content = content)
}

internal data class BranchAnchor(val index: Int, val key: String)

// Block IDs change on replay. Resolve the matching sibling set on the target,
// preferring the reply footer. A stopped branch may only have an input.
@Composable
internal fun rememberBranchAnchor(workspace: String?, blocks: List<TraceBlock>): BranchAnchor? {
    val slide = LocalBranchSlide.current?.value?.takeIf { it.target == workspace } ?: return null
    var consumed by remember(slide) { mutableStateOf(false) }
    if (consumed || blocks.isEmpty()) return null
    SideEffect { consumed = true }
    var input: BranchAnchor? = null
    for ((index, block) in blocks.withIndex()) {
        val branches = block.retryBranches ?: continue
        if (branches.ids[branches.index] != workspace || slide.source !in branches.ids) continue
        when {
            block.replyEnd != null || (block.system && block.speaker.isNotBlank() && block.role == AgentRole.Chat) ->
                return BranchAnchor(index, TimelineItem.ReplyActions(block, "").id)
            block.user -> input = BranchAnchor(index, TimelineItem.Message(block).id)
        }
    }
    return input
}

@Composable
internal fun Modifier.branchEntrance(workspace: String): Modifier {
    val holder = LocalBranchSlide.current ?: return this
    val slide = holder.value?.takeIf { it.target == workspace } ?: return this
    val motion = MaterialTheme.motionScheme
    val progress = remember(slide) { Animatable(0f) }
    val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -slide.direction else slide.direction
    LaunchedEffect(slide) {
        progress.animateTo(1f, motion.defaultSpatialSpec())
        if (holder.value === slide) holder.value = null
    }
    return graphicsLayer {
        alpha = progress.value.coerceIn(0f, 1f)
        translationX = direction * 24.dp.toPx() * (1f - progress.value)
    }
}

@ConsistentCopyVisibility
data class RetryBranches private constructor(val ids: List<String>, val index: Int) {
    companion object {
        internal fun parse(size: Int, index: Int, read: (Int) -> String?): RetryBranches? {
            if (size < 2 || index !in 0 until size) return null
            val seen = HashSet<String>()
            val ids = List(size) { read(it)?.takeIf { id -> id.isNotBlank() && seen.add(id) } ?: return null }
            return RetryBranches(ids, index)
        }
    }
}

// Keep all touch targets intact. Only move the picker below the actions if
// the measured controls (including the localized large text) cannot fit.
@Composable
internal fun ReplyActionRow(id: String, branches: RetryBranches?, switch: SwitchBranch?, actions: @Composable RowScope.() -> Unit) {
    if (branches == null) {
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically, content = actions)
        return
    }
    Layout(content = {
        Row(verticalAlignment = Alignment.CenterVertically, content = actions)
        Box { RetryBranchPicker(id, branches, switch) }
    }, modifier = Modifier.fillMaxWidth()) { items, constraints ->
        val loose = constraints.copy(minWidth = 0)
        val leading = items.first().measure(loose)
        val picker = items.last().measure(loose)
        val wrap = leading.width + picker.width > constraints.maxWidth
        val height = if (wrap) leading.height + picker.height else maxOf(leading.height, picker.height)
        layout(constraints.maxWidth, height) {
            leading.placeRelative(0, if (wrap) 0 else (height - leading.height) / 2)
            picker.placeRelative(constraints.maxWidth - picker.width,
                if (wrap) leading.height else (height - picker.height) / 2)
        }
    }
}

@Composable
internal fun RetryBranchPicker(id: String, branches: RetryBranches, switch: SwitchBranch?, modifier: Modifier = Modifier) {
    val motion = MaterialTheme.motionScheme
    val position = branches.index
    val total = branches.ids.size
    val description = stringResource(R.string.branch_position, position + 1, total)
    val locale = LocalConfiguration.current.locales[0]
    val visible = remember { MutableTransitionState(false).apply { targetState = true } }
    val holder = LocalBranchSlide.current
    val source = branches.ids[position]
    val pending = holder?.value?.source == source
    fun choose(index: Int) {
        if (pending || switch == null || index !in branches.ids.indices) return
        if (holder?.value?.source == source) return
        holder?.value = BranchSlide(source, branches.ids[index], index - position)
        switch(id, branches.ids[index])
    }
    AnimatedVisibility(visible, modifier, enter = fadeIn(motion.fastEffectsSpec()) +
        scaleIn(motion.fastSpatialSpec(), initialScale = .88f), label = "Branch picker") {
        Surface(shape = MaterialTheme.shapes.extraLarge, color = MaterialTheme.colorScheme.surfaceContainer,
            modifier = Modifier.testTag("branch-picker:$id")) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                IconButton(onClick = { choose(position - 1) }, enabled = !pending && switch != null && position > 0,
                    modifier = Modifier.testTag("branch-previous:$id")) {
                    Symbol("chevron_left", stringResource(R.string.previous_branch), 20)
                }
                AnimatedContent(position to total, transitionSpec = {
                    val sign = if (targetState.first > initialState.first) 1 else -1
                    (slideInVertically(motion.fastSpatialSpec()) { it * sign } + fadeIn(motion.fastEffectsSpec())) togetherWith
                        (slideOutVertically(motion.fastSpatialSpec()) { -it * sign } + fadeOut(motion.fastEffectsSpec()))
                }, label = "Branch position", modifier = Modifier.weight(1f, fill = false).clearAndSetSemantics {
                    contentDescription = description
                    liveRegion = LiveRegionMode.Polite
                }) { (index, size) ->
                    Text(String.format(locale, "%d/%d", index + 1, size), maxLines = 1,
                        style = MaterialTheme.typography.labelLarge.copy(textDirection = TextDirection.Ltr))
                }
                IconButton(onClick = { choose(position + 1) }, enabled = !pending && switch != null && position + 1 < total,
                    modifier = Modifier.testTag("branch-next:$id")) {
                    Symbol("chevron_right", stringResource(R.string.next_branch), 20)
                }
            }
        }
    }
}
