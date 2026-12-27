package com.minirp.app.ui

import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.graphics.blur.BlurRadiusSpec
import androidx.compose.ui.graphics.blur.BlurStop
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpOffset
import androidx.compose.ui.unit.dp

internal val traceEdgeFadeHeight = 48.dp
internal val traceEdgeProgress = listOf(0f to 0f, .25f to .15f, .5f to .5f, .75f to .85f, 1f to 1f)

// The alpha mask remains the fallback on versions without progressive blur.
internal fun Modifier.progressiveScrollBlur(
    before: () -> Boolean,
    after: () -> Boolean,
    topOffset: (() -> Int)? = null,
    footerHeight: Dp = 0.dp,
    footerInset: Dp = 0.dp,
): Modifier = blur {
    val leading = before()
    val trailing = after()
    val bottom = size.height - if (trailing && footerHeight > 0.dp) footerInset else 0.dp
    val top = if (leading) (topOffset?.invoke() ?: 0).toDp().coerceAtLeast(0.dp) else 0.dp
    blurRadiusSpec = if ((!leading && !trailing) || bottom <= top) BlurRadiusSpec.uniform(0.dp) else {
        val available = bottom - top
        val limit = if (leading && trailing) available * .45f else available
        val leadWidth = (if (topOffset == null) 36.dp else traceEdgeFadeHeight).coerceAtMost(limit)
        val tailWidth = maxOf(36.dp, footerHeight).coerceAtMost(limit)
        val stops = buildList {
            add(BlurStop(0f, if (leading) 10.dp else 0.dp))
            if (leading) {
                if (top > 0.dp) add(BlurStop(top / bottom, 10.dp))
                if (topOffset == null) {
                    add(BlurStop((top + leadWidth * .45f) / bottom, 4.dp))
                    add(BlurStop((top + leadWidth) / bottom, 0.dp))
                } else {
                    for ((position, opacity) in traceEdgeProgress.drop(1))
                        add(BlurStop((top + leadWidth * position) / bottom, 10.dp * (1f - opacity)))
                }
            }
            if (trailing) {
                if (tailWidth < bottom) add(BlurStop((bottom - tailWidth) / bottom, 0.dp))
                add(BlurStop((bottom - tailWidth * .45f) / bottom, 4.dp))
                add(BlurStop(1f, 10.dp))
            } else if (top + leadWidth < bottom) add(BlurStop(1f, 0.dp))
        }
        BlurRadiusSpec.linearGradient(start = DpOffset.Zero, end = DpOffset(0.dp, bottom), stops = stops)
    }
}

// A sticky header moves the fade down to its lower edge. Keep the fade inside
// the unobstructed viewport when the footer and header approach each other.
internal fun leadingFadeRange(offset: Float, width: Float, trailingStart: Float, end: Float): Pair<Float, Float> {
    val start = offset.coerceIn(0f, trailingStart)
    return start / end to (start + width).coerceAtMost(trailingStart) / end
}
