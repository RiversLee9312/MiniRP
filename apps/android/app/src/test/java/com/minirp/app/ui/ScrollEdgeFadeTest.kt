package com.minirp.app.ui

import org.junit.Assert.assertEquals
import org.junit.Test

class ScrollEdgeFadeTest {
    @Test fun pinnedHeaderMovesTheSameFadeBelowItsBottomEdge() {
        assertEquals(0f to .125f, leadingFadeRange(0f, 16f, 128f, 128f))
        assertEquals(.5f to .625f, leadingFadeRange(64f, 16f, 128f, 128f))
    }

    @Test fun shortViewportClipsTheFadeBeforeTheFooter() {
        assertEquals(.5f to .5625f, leadingFadeRange(64f, 16f, 72f, 128f))
        assertEquals(.5625f to .5625f, leadingFadeRange(80f, 16f, 72f, 128f))
    }
}
