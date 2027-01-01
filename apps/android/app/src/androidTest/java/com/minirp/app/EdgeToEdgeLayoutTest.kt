package com.minirp.app

import android.content.ContextWrapper
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.test.*
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.minirp.app.data.Preferences
import com.minirp.app.ui.*
import java.io.File
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class EdgeToEdgeLayoutTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    // Pixel dimensions are fixed independently of the owner's display size,
    // rotation lock, keyboard and navigation settings.
    private data class Frame(
        val landscape: Boolean,
        val direction: LayoutDirection,
        val buttons: Boolean,
        val ime: Boolean,
    ) {
        val left = if (landscape) 46 else 7
        val right = if (buttons && landscape) 54 else 13
        val top = if (landscape) 22 else 36
        val navigation = if (buttons && !landscape) 52 else 8
        val gestures = if (buttons) 0 else 28
        val keyboard = if (ime) 148 else 0
        val bottom = maxOf(navigation, gestures, keyboard)
        fun insets() = safeInsets(
            WindowInsets(left, top, if (buttons && landscape) right else 0, navigation)
                .union(WindowInsets(bottom = keyboard)),
            WindowInsets(0, 12, 13, gestures),
        )
        fun safe(bounds: Rect) = Rect(bounds.left + left, bounds.top + top, bounds.right - right, bounds.bottom - bottom)
    }

    private val cases = buildList {
        for (landscape in listOf(false, true))
            for (direction in LayoutDirection.entries)
                for (buttons in listOf(false, true))
                    for (ime in listOf(false, true, false)) add(Frame(landscape, direction, buttons, ime))
    }
    private var frame by mutableStateOf(cases.first())

    private fun show(content: @Composable () -> Unit) {
        compose.setContent {
            MiniRPTheme {
                CompositionLocalProvider(
                    LocalDensity provides Density(1f),
                    LocalLayoutDirection provides frame.direction,
                    LocalAppSafeInsetsOverride provides frame.insets(),
                ) {
                    val size = if (frame.landscape) Modifier.size(660.dp, 420.dp) else Modifier.size(420.dp, 660.dp)
                    Box(size.testTag("viewport")) { content() }
                }
            }
        }
    }

    private fun bounds(tag: String) = compose.onNodeWithTag(tag, useUnmergedTree = true)
        .assertIsDisplayed().fetchSemanticsNode().boundsInRoot

    private fun matrix(assertLayout: (Frame, Rect) -> Unit) {
        for (next in cases) {
            compose.runOnIdle { frame = next }
            compose.waitForIdle()
            val viewport = bounds("viewport")
            assertEquals(next.toString(), next.landscape, viewport.width > viewport.height)
            assertLayout(next, next.safe(viewport))
        }
    }

    @Test fun pageContentConsumesEachEdgeOnceAcrossImeTransitions() {
        show {
            PageScaffold(topBar = {}, snackbarHost = {}) {
                Box(Modifier.fillMaxSize().testTag("page")) {
                    Box(Modifier.fillMaxSize().windowInsetsPadding(appSafeInsets).testTag("nested"))
                }
            }
        }
        matrix { next, safe ->
            assertEquals(next.toString(), safe, bounds("page"))
            assertEquals(next.toString(), safe, bounds("nested"))
        }
    }

    @Test fun conversationBackgroundExtendsBehindNavigationButFooterStaysAboveIt() {
        val state = ChatState(ready = true, preset = "fixture", chatId = "chat")
        show {
            PageScaffold(topBar = {}, snackbarHost = {}, drawBehindNavigation = true) {
                AgentConversation(state, AgentRole.Chat, Modifier.fillMaxSize().testTag("conversation"),
                    onCancel = {}, onSend = { false }, onModels = {}, showTranscript = false, showComposer = false,
                    composerReplacement = { Box(Modifier.fillMaxWidth().height(48.dp).testTag("footer")) })
            }
        }
        matrix { next, safe ->
            assertEquals(next.toString(), bounds("viewport").bottom, bounds("conversation").bottom, 1f)
            assertEquals(next.toString(), Rect(safe.left, safe.bottom - 48f, safe.right, safe.bottom), bounds("footer"))
        }
    }

    @Test fun agentComposersFollowBottomInsetsThroughKeyboardTransitions() {
        var role by mutableStateOf(AgentRole.World)
        val state = ChatState(ready = true, preset = "fixture", chatId = "chat")
        show {
            key(role) {
                AgentPanel(role, emptyList(), null, onClose = {}, conversation = { modifier ->
                    AgentConversation(state, role, modifier, onCancel = {}, onSend = { false }, onModels = {})
                })
            }
        }
        for (agent in listOf(AgentRole.World, AgentRole.Preset)) {
            compose.runOnIdle { role = agent }
            matrix { next, safe ->
                val card = bounds("composer-card")
                assertEquals("$agent $next", safe.left + 16f, card.left, 1f)
                assertEquals("$agent $next", safe.right - 16f, card.right, 1f)
                assertEquals("$agent $next", safe.bottom - 16f, card.bottom, 1f)
            }
        }
    }

    @Test fun landscapeComposerKeepsTheFieldAndActionsReachableWithVeryLittleRoomAboveTheIme() {
        var keyboardBottom by mutableIntStateOf(340)
        var question by mutableStateOf<CopilotQuestion?>(null)
        val chat = ChatState(ready = true, preset = "fixture", chatId = "chat")
        compose.runOnIdle { frame = Frame(true, LayoutDirection.Ltr, false, false) }
        show {
            CompositionLocalProvider(LocalAppSafeInsetsOverride provides WindowInsets(bottom = keyboardBottom)) {
                AgentConversation(chat.copy(copilot = CopilotState(enabled = question != null, question = question)),
                    AgentRole.Chat, Modifier.fillMaxSize(), onCancel = {}, onSend = { false }, onModels = {},
                    composerStatus = { Box(Modifier.fillMaxWidth().height(48.dp)) },
                    showTranscript = false, onCopilotAnswer = { _, _, _ -> true })
            }
        }
        for (direction in LayoutDirection.entries) {
            compose.runOnIdle {
                frame = frame.copy(direction = direction)
                keyboardBottom = 340
                question = null
            }
            for (tight in listOf(false, true)) {
                compose.runOnIdle {
                    keyboardBottom = if (tight) 360 else 340
                    question = if (tight) CopilotQuestion("question", "Where to?", listOf(CopilotChoice("north", "North"))) else null
                }
                val field = bounds("composer")
                val send = bounds("send")
                val attachment = bounds("composer-add-attachment")
                val card = bounds("composer-card")
                val safeBottom = bounds("viewport").bottom - keyboardBottom
                assertTrue("Text field shrank in $direction (tight=$tight): $field", field.height >= 56f)
                assertTrue("Send must keep its full visual size: $send", send.height >= 40f)
                assertEquals(send.size, attachment.size)
                assertEquals(if (tight) 4f else 16f, safeBottom - card.bottom, 1f)
                assertTrue(field.bottom <= card.bottom && send.bottom <= card.bottom && attachment.bottom <= card.bottom)
                if (direction == LayoutDirection.Ltr) assertTrue(field.right <= attachment.left && attachment.right <= send.left)
                else assertTrue(send.right <= attachment.left && attachment.right <= field.left)
            }
        }
    }

    @Test fun fullScreenPreviewKeepsTheBackdropAndProtectsNestedControls() {
        show {
            AttachmentPreviewSurface(origin = null, close = {}) {
                Box(Modifier.fillMaxSize().windowInsetsPadding(appSafeInsets).testTag("preview-controls"))
            }
        }
        matrix { next, _ ->
            // A full-screen Dialog owns a separate root, independent of the page viewport.
            val backdrop = bounds("attachment-preview")
            assertEquals(next.toString(), next.safe(backdrop), bounds("preview-safe-content"))
            assertEquals(next.toString(), next.safe(backdrop), bounds("preview-controls"))
        }
    }

    @Test fun bottomSheetControlsFitWithinTheirOwnWindowWhenTheKeyboardChanges() {
        show {
            AppModalSheet(onDismiss = {}) {
                Box(Modifier.fillMaxWidth().height(72.dp).testTag("sheet-controls"))
            }
        }
        matrix { next, _ ->
            val node = compose.onNodeWithTag("sheet-controls", useUnmergedTree = true)
                .assertIsDisplayed().fetchSemanticsNode()
            val rect = node.boundsInRoot
            val safe = compose.runOnIdle {
                val view = (node.root as ViewRootForTest).view
                next.safe(Rect(0f, 0f, view.width.toFloat(), view.height.toFloat()))
            }
            // ModalBottomSheet also accounts for the real window's navigation
            // bars, which may be larger than our simulated three-button bar.
            assertTrue("$next $rect vs $safe", rect.left >= safe.left && rect.top >= safe.top &&
                rect.right <= safe.right && rect.bottom <= safe.bottom)
        }
    }

    @Test fun dockAndExpandedQuickReplyRespectCutoutsAndImeOnBothSides() {
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        try {
            val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
                directory.resolve("preferences.preferences_pb")
            })
            val model = compose.runOnIdle {
                val app = compose.activity.application
                val context = object : ContextWrapper(app) { override fun getFilesDir(): File = directory }
                ViewModelProvider.create(compose.activity, viewModelFactory {
                    initializer { ChatViewModel(app, context, preferences) }
                })[ChatViewModel::class.java]
            }
            val state = ChatState(ready = true, preset = "fixture", chatId = "chat",
                ensembleChats = listOf("Radio", "Lab").mapIndexed { index, name ->
                    EnsembleChat(name.lowercase(), name, listOf("Ada"), bubbleEligible = true,
                        recentMessages = List(2 + index) { BubbleMessage("$name-$it", "Ada", "$name $it", false) })
                })
            show { WorkspaceBubbles(model, state, visible = true, showing = "bridge") {} }
            matrix { next, safe ->
                val dock = bounds("bubbleDock")
                if (next.direction == LayoutDirection.Rtl)
                    assertEquals(next.toString(), safe.left + 12f, dock.left, 1f)
                else assertEquals(next.toString(), safe.right - 12f, dock.right, 1f)
                assertTrue("$next $dock", dock.top >= safe.top && dock.bottom <= safe.bottom)
            }
            compose.onNodeWithTag("bubbleDock").performClick()
            compose.runOnIdle { frame = cases.first() }
            val initial = bounds("bubbleReply")
            for ((next, previous) in listOf("Lab" to "Radio", "Radio" to "Lab")) {
                compose.onNodeWithText(next).performClick()
                compose.onNodeWithText("$next 1").assertIsDisplayed()
                compose.onNodeWithText("$previous 1").assertDoesNotExist()
                assertEquals("Changing short previews should keep the composer in place",
                    initial.top, bounds("bubbleReply").top, 1f)
            }
            matrix { next, safe ->
                for (tag in listOf("bubblePanel", "bubbleReply")) {
                    val rect = bounds(tag)
                    assertTrue("$next $tag $rect vs $safe", rect.left >= safe.left && rect.top >= safe.top &&
                        rect.right <= safe.right && rect.bottom <= safe.bottom)
                }
            }
        } finally { scope.cancel() }
    }
}
