package com.minirp.app

import android.app.Activity
import android.content.res.Configuration
import android.graphics.Rect
import android.os.Build
import android.util.Log
import android.view.inputmethod.InputMethodManager
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.ComposeTimeoutException
import androidx.compose.ui.test.junit4.ComposeTestRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import kotlin.math.abs

internal fun ComposeTestRule.assertComposerAboveIme(activity: Activity, step: String) {
    val card = onNodeWithTag("composer-card")
    val root = (card.fetchSemanticsNode().root as ViewRootForTest).view
    val expected = 16 * activity.resources.displayMetrics.density
    val ime = WindowInsetsCompat.Type.ime()
    val safeDrawing = WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout() or ime
    val safeArea = safeDrawing or WindowInsetsCompat.Type.mandatorySystemGestures()
    var gap: Float? = null
    var imeBottom: Int? = null
    try {
        waitUntil(8_000) {
            if (ViewCompat.getRootWindowInsets(root)?.isVisible(ime) != true)
                return@waitUntil false
            val bottom = card.fetchSemanticsNode().boundsInRoot.bottom
            gap = runOnIdle {
                val insets = ViewCompat.getRootWindowInsets(root) ?: return@runOnIdle null
                if (!insets.isVisible(ime)) return@runOnIdle null
                imeBottom = insets.getInsets(ime).bottom
                val location = IntArray(2)
                root.getLocationOnScreen(location)
                // A visible floating keyboard can leave the bottom edge unobstructed.
                val safeBottom = if (Build.VERSION.SDK_INT >= 30) {
                    activity.windowManager.currentWindowMetrics.bounds.bottom - insets.getInsets(safeArea).bottom
                } else Rect().also(root::getWindowVisibleDisplayFrame).bottom
                safeBottom - location[1] - bottom
            }
            gap?.let { abs(it - expected) <= 2f } == true
        }
    } catch (timeout: ComposeTimeoutException) {
        val editorFocused = onNodeWithTag("composer").fetchSemanticsNode()
            .config.getOrNull(SemanticsProperties.Focused)
        val inputState = runOnIdle {
            val decor = activity.window.decorView
            val rootInsets = ViewCompat.getRootWindowInsets(root)
            val decorInsets = ViewCompat.getRootWindowInsets(decor)
            val manager = activity.getSystemService(InputMethodManager::class.java)
            val configuration = activity.resources.configuration
            val hardwareKeyboard = when (configuration.keyboard) {
                Configuration.KEYBOARD_NOKEYS -> "absent"
                Configuration.KEYBOARD_UNDEFINED -> "unknown"
                else -> when (configuration.hardKeyboardHidden) {
                    Configuration.HARDKEYBOARDHIDDEN_NO -> "available"
                    Configuration.HARDKEYBOARDHIDDEN_YES -> "hidden"
                    else -> "present"
                }
            }
            "windowFocus=${decor.hasWindowFocus()}, rootWindowFocus=${root.hasWindowFocus()}, " +
                "editorFocused=$editorFocused, inputActive=${manager?.isActive(root)}, " +
                "acceptingText=${manager?.isAcceptingText}, hardwareKeyboard=$hardwareKeyboard, " +
                "rootImeVisible=${rootInsets?.isVisible(ime)}, rootImeBottom=${rootInsets?.getInsets(ime)?.bottom}, " +
                "windowImeVisible=${decorInsets?.isVisible(ime)}, windowImeBottom=${decorInsets?.getInsets(ime)?.bottom}"
        }
        throw AssertionError("$step composer gap was $gap px, expected $expected px above the safe area " +
            "(IME inset $imeBottom px, Compose root height ${root.height} px, " +
            "decor height ${activity.window.decorView.height} px; $inputState)", timeout)
    }
    Log.i("MiniRPIme", "$step gapPx=$gap expectedPx=$expected imeBottomPx=$imeBottom")
}
