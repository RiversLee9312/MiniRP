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
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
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
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.minirp.app.R
import com.minirp.app.data.AttachmentStore
import com.minirp.app.data.DraftAttachment
import kotlinx.coroutines.launch

private val symbols = FontFamily(Font(R.font.material_symbols_rounded))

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

internal fun Modifier.fadingVerticalScroll(scroll: ScrollState): Modifier =
    fadingScrollEdges(scroll, Orientation.Vertical)
        .progressiveScrollBlur({ scroll.canScrollBackward }, { scroll.canScrollForward })
        .verticalScroll(scroll)

@Composable
internal fun FadingLazyColumn(
    modifier: Modifier = Modifier,
    state: LazyListState = rememberLazyListState(),
    contentPadding: PaddingValues = PaddingValues(0.dp),
    verticalArrangement: Arrangement.Vertical = Arrangement.Top,
    bottomBarHeight: Dp = 0.dp,
    bottomBarInset: Dp = 0.dp,
    topFadeOffset: (() -> Int)? = null,
    content: LazyListScope.() -> Unit,
) {
    LazyColumn(
        modifier = modifier.fadingScrollEdges(state, bottomBarHeight, bottomBarInset, topFadeOffset)
            .progressiveScrollBlur({ state.canScrollBackward }, { state.canScrollForward }, topFadeOffset,
                bottomBarHeight, bottomBarInset),
        state = state,
        contentPadding = contentPadding,
        verticalArrangement = verticalArrangement,
        content = content,
    )
}

internal fun Modifier.fadingScrollEdges(scroll: ScrollState, orientation: Orientation): Modifier =
    fadingScrollEdges(orientation) { reach ->
        if (scroll.maxValue == Int.MAX_VALUE) 0f to 0f
        else minOf(reach, scroll.value.toFloat()) to minOf(reach, (scroll.maxValue - scroll.value).coerceAtLeast(0).toFloat())
    }

private fun Modifier.fadingScrollEdges(
    scroll: LazyListState,
    bottomBarHeight: Dp,
    bottomBarInset: Dp,
    topFadeOffset: (() -> Int)?,
): Modifier =
    fadingScrollEdges(Orientation.Vertical, bottomBarHeight, bottomBarInset, topFadeOffset) { reach ->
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

private fun Modifier.fadingScrollEdges(
    orientation: Orientation,
    bottomBarHeight: Dp = 0.dp,
    bottomBarInset: Dp = 0.dp,
    topFadeOffset: (() -> Int)? = null,
    distances: (Float) -> Pair<Float, Float>,
): Modifier =
    graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }.drawWithContent {
        drawContent()
        val horizontal = orientation == Orientation.Horizontal
        val length = if (horizontal) size.width else size.height
        if (length <= 0f) return@drawWithContent
        val (leading, trailing) = distances(minOf(16.dp.toPx(), length / 2))
        if (leading == 0f && trailing == 0f) return@drawWithContent
        val reverse = horizontal && layoutDirection == LayoutDirection.Rtl
        val leftOrTop = if (reverse) trailing else leading
        val rightOrBottom = if (reverse) leading else trailing
        // With an overlaid composer, fade across its whole visible height, not the keyboard or navigation inset.
        val hasBar = bottomBarHeight > 0.dp && rightOrBottom > 0f
        val end = if (hasBar) (length - bottomBarInset.toPx()).coerceIn(1f.coerceAtMost(length), length) else length
        val startOfEnd = if (hasBar) (end - bottomBarHeight.toPx()).coerceAtLeast(0f) else end - rightOrBottom
        val leadWidth = if (topFadeOffset == null) leftOrTop else leftOrTop * (traceEdgeFadeHeight / 16.dp)
        val (fadeFrom, fadeTo) = leadingFadeRange(topFadeOffset?.invoke()?.toFloat() ?: 0f,
            leadWidth, startOfEnd, end)
        val endAlpha = if (hasBar) 1f - (rightOrBottom / 16.dp.toPx()).coerceIn(0f, 1f)
            else if (rightOrBottom > 0f) 0f else 1f
        val hasLeading = fadeTo > fadeFrom
        val stops = buildList {
            add(0f to if (hasLeading) Color.Transparent else Color.Black)
            if (hasLeading && topFadeOffset != null) {
                for ((position, opacity) in traceEdgeProgress)
                    add((fadeFrom + (fadeTo - fadeFrom) * position) to Color.Black.copy(alpha = opacity))
            } else {
                add(fadeFrom to if (hasLeading) Color.Transparent else Color.Black)
                add(fadeTo to Color.Black)
            }
            add((startOfEnd / end) to Color.Black)
            add(1f to Color.Black.copy(alpha = endAlpha))
        }.toTypedArray()
        val mask = if (horizontal) Brush.horizontalGradient(*stops) else Brush.verticalGradient(*stops, endY = end)
        drawRect(mask, blendMode = BlendMode.DstIn)
    }
