package com.minirp.app

import android.app.Activity
import android.graphics.Rect
import android.os.Build
import android.util.Log
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.test.ComposeTimeoutException
import androidx.compose.ui.test.junit4.ComposeTestRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import kotlin.math.abs

internal fun ComposeTestRule.assertComposerAboveIme(activity: Activity, step: String) {
    val card = onNodeWithTag("composer-card")
    val root = (card.fetchSemanticsNode().root as ViewRootForTest).view
    val expected = 8 * activity.resources.displayMetrics.density
    var gap: Float? = null
    try {
        waitUntil(8_000) {
            if (ViewCompat.getRootWindowInsets(root)?.isVisible(WindowInsetsCompat.Type.ime()) != true)
                return@waitUntil false
            val bottom = card.fetchSemanticsNode().boundsInRoot.bottom
            val current = runOnIdle {
                val location = IntArray(2)
                root.getLocationOnScreen(location)
                val keyboardTop = if (Build.VERSION.SDK_INT >= 30) {
                    val ime = checkNotNull(ViewCompat.getRootWindowInsets(root)).getInsets(WindowInsetsCompat.Type.ime())
                    activity.windowManager.currentWindowMetrics.bounds.bottom - ime.bottom
                } else Rect().also(root::getWindowVisibleDisplayFrame).bottom
                keyboardTop - location[1] - bottom
            }
            gap = current
            abs(current - expected) <= 2f
        }
    } catch (timeout: ComposeTimeoutException) {
        throw AssertionError("$step composer gap was $gap px, expected $expected px above the visible IME", timeout)
    }
    Log.i("MiniRPIme", "$step gapPx=$gap expectedPx=$expected")
}
