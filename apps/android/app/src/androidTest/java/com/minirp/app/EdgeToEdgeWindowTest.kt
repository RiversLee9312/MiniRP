package com.minirp.app

import android.content.pm.ActivityInfo
import android.graphics.Bitmap
import android.os.Build
import android.view.Surface
import android.view.View
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.Density
import androidx.compose.ui.window.DialogWindowProvider
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.*
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class EdgeToEdgeWindowTest {
    @get:Rule val compose = createAndroidComposeRule<EdgeToEdgeTestActivity>()

    // Distinguish the application surface from any uncovered system-bar or cutout strip.
    private val marker = Color(0xFF71D6B1)

    @Suppress("DEPRECATION")
    private fun configureWindow() {
        val rotation = when (InstrumentationRegistry.getArguments().getString("edgeRotation")) {
            "left" -> Surface.ROTATION_90 to ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE
            "right" -> Surface.ROTATION_270 to ActivityInfo.SCREEN_ORIENTATION_REVERSE_LANDSCAPE
            "portrait" -> Surface.ROTATION_0 to ActivityInfo.SCREEN_ORIENTATION_PORTRAIT
            else -> null
        }
        if (rotation != null) {
            compose.runOnIdle { compose.activity.requestedOrientation = rotation.second }
            compose.waitUntil(10_000) { compose.activity.windowManager.defaultDisplay.rotation == rotation.first }
        }
    }

    @Composable
    private fun MarkedTheme(content: @Composable () -> Unit) {
        MiniRPTheme(darkTheme = false) {
            MaterialTheme(colorScheme = MaterialTheme.colorScheme.copy(background = marker, surface = marker), content = content)
        }
    }

    private fun safeBounds(view: View): Rect = compose.runOnIdle {
        val types = WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout() or
            WindowInsetsCompat.Type.mandatorySystemGestures() or WindowInsetsCompat.Type.ime()
        val insets = checkNotNull(ViewCompat.getRootWindowInsets(view)).getInsets(types)
        Rect(insets.left.toFloat(), insets.top.toFloat(), view.width - insets.right.toFloat(), view.height - insets.bottom.toFloat())
    }

    private fun assertSafe(node: SemanticsNodeInteraction) {
        val semantics = node.assertIsDisplayed().fetchSemanticsNode()
        val view = (semantics.root as ViewRootForTest).view
        val safe = safeBounds(view)
        val bounds = semantics.boundsInRoot
        assertTrue("Controls must avoid the real window insets: $bounds vs $safe",
            bounds.left >= safe.left - 1 && bounds.top >= safe.top - 1 &&
                bounds.right <= safe.right + 1 && bounds.bottom <= safe.bottom + 1)
    }

    private fun assertTransparentDialog(node: SemanticsNodeInteraction) {
        val view = (node.fetchSemanticsNode().root as ViewRootForTest).view
        compose.runOnIdle {
            val window = (view.parent as DialogWindowProvider).window
            if (Build.VERSION.SDK_INT >= 29) {
                assertTrue("Dialog navigation must show its application background", !window.isNavigationBarContrastEnforced)
            }
        }
    }

    private fun captureWindow(name: String) {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        if (InstrumentationRegistry.getArguments().getString("captureBottomBars") != "true") return
        val directory = instrumentation.targetContext.cacheDir.resolve("bottom-bars").apply { mkdirs() }
        instrumentation.uiAutomation.waitForIdle(300, 5_000)
        val bitmap = checkNotNull(instrumentation.uiAutomation.takeScreenshot())
        directory.resolve("$name.png").outputStream().use { check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)) }
        bitmap.recycle()
    }

    @Test fun realWindowPaintsBehindSystemBarsAndKeepsEachPageInsideInsets() {
        configureWindow()
        var page by mutableStateOf("chat")
        lateinit var drawingInsets: WindowInsets
        lateinit var imeInsets: WindowInsets
        lateinit var gestureInsets: WindowInsets
        lateinit var density: Density
        val state = ChatState(ready = true, preset = "fixture", chatId = "fixture-chat", chatName = "Fixture")
        compose.setContent {
            MarkedTheme {
                val safeDrawing = WindowInsets.safeDrawing
                val ime = WindowInsets.ime
                val gestures = WindowInsets.mandatorySystemGestures
                val localDensity = LocalDensity.current
                SideEffect {
                    drawingInsets = safeDrawing
                    imeInsets = ime
                    gestureInsets = gestures
                    density = localDensity
                }
                Box(Modifier.fillMaxSize().background(marker).testTag("edge-window")) {
                    when (page) {
                        "chat" -> PageScaffold(
                            topBar = { ChatToolbar(state, {}, {}, {}) }, snackbarHost = {}, drawBehindNavigation = true,
                        ) {
                            AgentConversation(state, AgentRole.Chat, Modifier.fillMaxSize().testTag("edge-chat-content"), {}, { false }, {}, showTranscript = false)
                        }
                        "world" -> AgentPanel(AgentRole.World, emptyList(), null, {}, conversation = { modifier ->
                            AgentConversation(state, AgentRole.World, modifier, {}, { false }, {}, showTranscript = false)
                        })
                        else -> SettingsPage("Fixture settings", {}, remember { SnackbarHostState() }) {
                            Box(Modifier.fillMaxSize().testTag("settings-content"))
                        }
                    }
                }
            }
        }
        val frame = compose.onNodeWithTag("edge-window")
        val node = frame.assertIsDisplayed().fetchSemanticsNode()
        val view = (node.root as ViewRootForTest).view
        val decor = compose.activity.window.decorView
        compose.runOnIdle {
            assertEquals(decor.width, view.width)
            assertEquals(decor.height, view.height)
            assertTrue(ViewCompat.getRootWindowInsets(view) != null)
        }
        fun assertBackground() {
            val pixels = frame.captureToImage().toPixelMap()
            for ((x, y) in listOf(0 to 0, pixels.width - 1 to 0, 0 to pixels.height - 1,
                pixels.width - 1 to pixels.height - 1)) {
                assertEquals("The page must paint its entire window", marker.toArgb(), pixels[x, y].toArgb())
            }
        }
        val composer = compose.onNodeWithTag("composer-card")
        assertSafe(compose.onNodeWithContentDescription(compose.activity.getString(R.string.open_menu)))
        assertSafe(compose.onNodeWithContentDescription(compose.activity.getString(R.string.settings)))
        assertSafe(composer)
        assertBackground()
        captureWindow("edge-real-chat")

        compose.onNodeWithTag("composer").performClick()
        try {
            compose.assertComposerAboveIme(compose.activity, "edge-to-edge chat")
        } catch (failure: AssertionError) {
            val content = compose.onNodeWithTag("edge-chat-content").fetchSemanticsNode().boundsInRoot
            val window = frame.fetchSemanticsNode().boundsInRoot
            val clearance = compose.runOnIdle {
                "drawing=${drawingInsets.getBottom(density)}, IME=${imeInsets.getBottom(density)}, " +
                    "gestures=${gestureInsets.getBottom(density)}, content=$content, window=$window"
            }
            captureWindow("edge-real-chat-ime-failure")
            throw AssertionError(clearance, failure)
        }
        assertSafe(composer)
        val field = compose.onNodeWithTag("composer")
        assertSafe(field)
        val fieldHeight = field.fetchSemanticsNode().boundsInRoot.height
        assertTrue("The input must remain usable with the keyboard open: $fieldHeight px",
            fieldHeight >= with(density) { 48.dp.toPx() } - 1)
        assertSafe(compose.onNodeWithTag("composer-add-attachment"))
        assertSafe(compose.onNodeWithTag("send"))
        captureWindow("edge-real-chat-ime")
        compose.runOnIdle { WindowCompat.getInsetsController(compose.activity.window, decor).hide(WindowInsetsCompat.Type.ime()) }
        compose.waitUntil(8_000) { ViewCompat.getRootWindowInsets(decor)?.isVisible(WindowInsetsCompat.Type.ime()) == false }
        assertSafe(composer)
        assertSafe(compose.onNodeWithContentDescription(compose.activity.getString(R.string.open_menu)))

        compose.runOnIdle { page = "world" }
        assertSafe(compose.onNodeWithContentDescription(compose.activity.getString(R.string.back)))
        assertSafe(composer)
        assertBackground()
        captureWindow("edge-real-world")

        compose.runOnIdle { page = "settings" }
        assertSafe(compose.onNodeWithContentDescription(compose.activity.getString(R.string.back)))
        assertSafe(compose.onNodeWithTag("settings-content"))
        assertBackground()
        captureWindow("edge-real-settings")
    }

    @OptIn(ExperimentalMaterial3Api::class)
    @Test fun separatePreviewAndSheetWindowsKeepTheirControlsInsideInsets() {
        configureWindow()
        var surface by mutableStateOf("preview")
        compose.setContent {
            MarkedTheme {
                Box(Modifier.fillMaxSize().background(marker))
                if (surface == "preview") AttachmentPreviewSurface(origin = null, close = {}) {
                    Box(Modifier.fillMaxSize().testTag("preview-controls"))
                }
                else FullSheetFrame(onDismiss = {}) {
                    SheetHeading("Fixture sheet", null, {}, {})
                    Box(Modifier.fillMaxWidth().weight(1f).testTag("sheet-controls"))
                }
            }
        }
        val preview = compose.onNodeWithTag("preview-controls")
        assertSafe(preview)
        assertTransparentDialog(preview)
        captureWindow("edge-real-preview")
        compose.runOnIdle { surface = "sheet" }
        assertSafe(compose.onNodeWithContentDescription(compose.activity.getString(R.string.close)))
        val controls = compose.onNodeWithTag("sheet-controls")
        assertSafe(controls)
        assertTransparentDialog(controls)
        val node = controls.fetchSemanticsNode()
        val view = (node.root as ViewRootForTest).view
        val safe = safeBounds(view)
        val maxWidth = with(Density(view.resources.displayMetrics.density)) { BottomSheetDefaults.SheetMaxWidth.roundToPx() }
        val outside = ((view.width - maxWidth) / 2).coerceAtLeast(0).toFloat()
        assertEquals("Only insets overlapping the sheet need padding", maxOf(safe.left, outside), node.boundsInRoot.left, 2f)
        assertEquals("Only insets overlapping the sheet need padding", minOf(safe.right, view.width - outside), node.boundsInRoot.right, 2f)
        captureWindow("edge-real-sheet")
    }
}
