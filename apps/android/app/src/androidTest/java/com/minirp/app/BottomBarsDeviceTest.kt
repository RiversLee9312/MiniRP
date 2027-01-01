package com.minirp.app

import android.graphics.Bitmap
import android.net.Uri
import android.view.KeyEvent
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.*
import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsFocused
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.click
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.*
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.launch
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

internal fun SemanticsNodeInteraction.captureBottomBar(name: String) {
    val instrumentation = InstrumentationRegistry.getInstrumentation()
    if (InstrumentationRegistry.getArguments().getString("captureBottomBars") != "true") return
    val directory = instrumentation.targetContext.cacheDir.resolve("bottom-bars").apply { mkdirs() }
    val bitmap = captureToImage().asAndroidBitmap()
    directory.resolve("$name.png").outputStream().use { check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)) }
}

class BottomBarsDeviceTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    private val model = SavedModel("fixture", Choice("fixture", "DeepSeek V4.1 Flash · Workspace"))
    private val chat = ChatState(
        professionalMode = true,
        ready = true, preset = "fixture", chatId = "fixture-room",
        presetName = "雾港巡夜", chatName = "雾港巡夜", presetHomeHintSeen = true, presetChatHintSeen = true,
        assignments = AgentRole.entries.associateWith { model },
        blocks = listOf(TraceBlock("reply", content = "港口的灯塔刚亮起来。你可以去码头问问守夜人，也可以先查看仓库的记录。")),
    )

    private fun bounds(tag: String): Rect = compose.onNodeWithTag(tag).fetchSemanticsNode().boundsInRoot
    private fun input() = compose.onNodeWithTag("composer")
    private fun snapshot(name: String) = compose.onRoot().captureBottomBar(name)

    private fun focusComposerAndShowIme() {
        input().assertIsDisplayed().assertIsEnabled().performTouchInput { click() }
        input().assertIsFocused()
        compose.runOnIdle {
            val window = compose.activity.window
            WindowInsetsControllerCompat(window, window.decorView).show(WindowInsetsCompat.Type.ime())
        }
    }

    private fun assertReplyContrast(text: String) {
        val reply = compose.onNodeWithText(text).assertIsDisplayed()
        val pixels = reply.captureToImage().toPixelMap()
        var darkest = 1f
        var lightest = 0f
        for (y in 0 until pixels.height) {
            for (x in 0 until pixels.width) {
                val luminance = pixels[x, y].luminance()
                darkest = minOf(darkest, luminance)
                lightest = maxOf(lightest, luminance)
            }
        }
        assertTrue("The Agent reply must have readable text contrast", (lightest + .05f) / (darkest + .05f) >= 4.5f)
    }

    private fun assertComposerLayout(withModels: Boolean = true, allowInlineActions: Boolean = false) {
        val tags = setOf("composer-card", "composer", "composer-actions", "send", "agent-models", "composer-add-attachment")
        val nodes = compose.onAllNodes(SemanticsMatcher("Composer layout") {
            it.config.getOrNull(SemanticsProperties.TestTag) in tags
        }).fetchSemanticsNodes()
        // The system IME can move between separate synchronized queries. Measure all controls together.
        val layout = compose.runOnIdle {
            nodes.associate { it.config[SemanticsProperties.TestTag] to it.boundsInRoot }
        }
        val card = layout.getValue("composer-card")
        val field = layout.getValue("composer")
        val actions = layout.getValue("composer-actions")
        val send = layout.getValue("send")
        val attachment = layout.getValue("composer-add-attachment")
        val (sendTarget, attachmentTarget) = compose.runOnIdle {
            val targets = nodes.associate { it.config[SemanticsProperties.TestTag] to it.touchBoundsInRoot }
            targets.getValue("send") to targets.getValue("composer-add-attachment")
        }
        val minimumTouchSize = with(compose.density) { 48.dp.toPx() }
        assertTrue("The message field and action row must stay separate: $field / $actions",
            field.bottom <= actions.top + 1 || allowInlineActions && !field.overlaps(actions))
        assertTrue("Send button must remain inside the card: $send / $card",
            send.left >= card.left && send.right <= card.right && send.bottom <= card.bottom)
        assertTrue("Attachment and Send need matching visible sizes: $attachment / $send", send.size == attachment.size)
        assertTrue("Attachment and Send need matching accessible targets: $attachmentTarget / $sendTarget",
            kotlin.math.abs(sendTarget.width - attachmentTarget.width) <= 1f &&
                kotlin.math.abs(sendTarget.height - attachmentTarget.height) <= 1f &&
                minOf(sendTarget.width, sendTarget.height, attachmentTarget.width, attachmentTarget.height) >= minimumTouchSize - 1)
        assertTrue("Message field must have a usable height: $field", field.height >= with(compose.density) { 40.dp.toPx() })
        if (withModels) {
            val models = layout.getValue("agent-models")
            assertTrue("Model pickers must not overlap the input field", models.top >= field.bottom - 1)
            assertTrue("Model pickers must share the buttons' row without overlapping Send",
                kotlin.math.abs(models.center.y - send.center.y) <= 1 && !models.overlaps(send))
        }
    }

    @Test
    fun conversationBottomBarsKeepTheFieldAttachmentsAndActionsSeparate() {
        var role by mutableStateOf(AgentRole.Chat)
        var state by mutableStateOf(chat.copy(chatId = ""))
        var systemOnly by mutableStateOf<Boolean?>(null)
        var compact by mutableStateOf(false)
        var darkTheme by mutableStateOf(true)
        val snackbar = SnackbarHostState()
        lateinit var scope: CoroutineScope
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        compose.setContent {
            scope = rememberCoroutineScope()
            val density = LocalDensity.current
            CompositionLocalProvider(
                LocalDensity provides if (compact) Density(density.density, 1.6f) else density,
                LocalLayoutDirection provides if (compact) LayoutDirection.Rtl else LayoutDirection.Ltr,
            ) {
                MiniRPTheme(darkTheme = darkTheme) {
                    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
                        val frame = if (compact) Modifier.width(280.dp).fillMaxHeight() else Modifier.fillMaxSize()
                        Box(frame) {
                            key(role, state.chatId, state.branchDraft, systemOnly) {
                                val screen: @Composable (Modifier) -> Unit = { modifier ->
                                    AgentConversation(
                                        state, role, modifier, {}, { true }, {},
                                        systemMessageMode = systemOnly,
                                        onRetryRun = {},
                                    )
                                }
                                if (role == AgentRole.Chat) PageScaffold(
                                    topBar = { ChatToolbar(state, {}, {}, {}) },
                                    snackbarHost = { SnackbarHost(snackbar) },
                                    drawBehindNavigation = true,
                                ) { screen(Modifier.fillMaxSize()) }
                                else AgentPanel(
                                    role, state.blocks, null, {},
                                    locked = state.presetSetupPending,
                                    snackbarHost = { SnackbarHost(snackbar) },
                                    conversation = screen,
                                )
                            }
                        }
                    }
                }
            }
        }
        assertComposerLayout()
        snapshot("home")
        compose.runOnIdle { state = chat }
        assertComposerLayout()
        snapshot("chat-idle")

        val modelError = "模型暂时无法完成回复。"
        compose.runOnIdle {
            state = chat.copy(
                replyError = ReplyError(AgentRole.Chat, modelError),
                recoverableRuns = setOf(AgentRole.Chat),
            )
        }
        compose.onNodeWithText(modelError).assertIsDisplayed()
        compose.onNodeWithText(compose.activity.getString(R.string.continue_generation)).assertIsDisplayed().assertIsEnabled()
        assertComposerLayout()
        snapshot("chat-model-error")

        compose.runOnIdle {
            state = chat
            scope.launch { snackbar.showSnackbar("请检查网络连接", duration = SnackbarDuration.Indefinite) }
        }
        val message = compose.onNodeWithText("请检查网络连接")
        message.assertIsDisplayed()
        assertTrue("Snackbar must be above the composer", message.fetchSemanticsNode().boundsInRoot.bottom < bounds("composer-card").top)
        snapshot("chat-snackbar")
        compose.runOnIdle { snackbar.currentSnackbarData?.dismiss() }

        compose.runOnIdle { state = chat.copy(generating = AgentRole.Chat, busy = true) }
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.stop)).assertIsDisplayed()
        assertComposerLayout()
        snapshot("chat-generating-stop")
        input().performTextReplacement("先查看仓库。")
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.steer)).assertIsDisplayed()
        snapshot("chat-generating-steer")

        compose.runOnIdle { state = chat.copy(submitting = AgentRole.Chat, branchDraft = BranchDraft("", emptyMap(), null)) }
        assertComposerLayout()
        snapshot("chat-submitting")

        compose.runOnIdle {
            state = chat.copy(branchDraft = BranchDraft("查看这段记录。", emptyMap(), null,
                listOf(QuoteAttachment("quote", "最后一次巡夜是在午夜。"))))
        }
        assertComposerLayout()
        val controlGap = with(compose.density) { 8.dp.toPx() }
        assertTrue(bounds("composer").top - bounds("composer-attachments").bottom >= controlGap - 1)
        snapshot("chat-quote")
        val file = compose.activity.cacheDir.resolve("fixture-note.txt").apply { writeText("Synthetic attachment.") }
        compose.runOnIdle { state = chat.copy(branchDraft =
            BranchDraft("", mapOf(Uri.fromFile(file).toString() to org.json.JSONObject().put("name", file.name)), null)) }
        compose.onNodeWithTag("draft-file").assertIsDisplayed()
        assertComposerLayout()
        assertTrue(bounds("composer").top - bounds("composer-attachments").bottom >= controlGap - 1)
        snapshot("chat-file")

        val presetReply = "你好，我会帮你搭建这个预设。先聊一聊你想创造怎样的世界？"
        val preset = chat.copy(blocks = listOf(TraceBlock("preset-reply", agent = "preset", content = presetReply)))
        compose.runOnIdle { role = AgentRole.Preset; state = preset.copy(presetSetupPending = true) }
        assertComposerLayout()
        assertReplyContrast(presetReply)
        snapshot("preset-setup")
        compose.runOnIdle { state = preset }
        assertComposerLayout()
        assertReplyContrast(presetReply)
        snapshot("preset-editor")

        val worldReply = "世界状态已更新。"
        compose.runOnIdle {
            role = AgentRole.World
            state = chat.copy(blocks = listOf(TraceBlock("world-reply", agent = "env", content = worldReply)))
        }
        assertComposerLayout()
        assertReplyContrast(worldReply)
        snapshot("world-agent")
        compose.runOnIdle { darkTheme = false }
        assertReplyContrast(worldReply)
        snapshot("world-agent-light")
        compose.runOnIdle { darkTheme = true }

        compose.runOnIdle { role = AgentRole.Chat; state = chat; systemOnly = true }
        assertComposerLayout()
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment)).assertIsDisplayed()
        snapshot("private-system-message")

        compose.runOnIdle { systemOnly = null; compact = true }
        assertComposerLayout()
        compose.onNodeWithTag("agent-model:chat").assertIsDisplayed()
        snapshot("compact-large-font-rtl")
    }

    @Test
    fun keyboardAndLongAnswersKeepCopilotActionsVisible() {
        val question = CopilotQuestion("choice", "接下来要去哪儿？", (1..5).map {
            CopilotChoice("choice-$it", "选项 $it — 沿着街道寻找线索，检查附近的房屋和路口，" +
                "与同伴保持联系，留意周围动静，并记下返回的路线。")
        })
        var state by mutableStateOf(chat.copy(copilot = CopilotState(enabled = true)))
        var direction by mutableStateOf(LayoutDirection.Ltr)
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        compose.setContent {
            MiniRPTheme(darkTheme = true) {
                CompositionLocalProvider(LocalLayoutDirection provides direction) {
                    PageScaffold(
                        topBar = { ChatToolbar(state, {}, {}, {}) },
                        snackbarHost = {},
                        drawBehindNavigation = true,
                    ) {
                        AgentConversation(state, AgentRole.Chat, Modifier.fillMaxSize(), {}, { true }, {},
                            onCopilotAnswer = { _, _, _ -> true })
                    }
                }
            }
        }
        fun assertCenteredActivity() {
            val offset = bounds("copilot-activity-label").center.x - bounds("composer-card").center.x
            assertTrue("The activity label is offset by $offset px in $direction", kotlin.math.abs(offset) < 1.5f)
        }
        assertComposerLayout(withModels = false)
        assertCenteredActivity()
        snapshot("copilot-single-steer")
        compose.runOnIdle {
            state = state.copy(copilot = state.copilot.copy(working = true,
                update = CopilotUpdate("working", "我先查看灯塔。")))
        }
        compose.onNodeWithTag("copilot-status-full").assertIsDisplayed()
        assertCenteredActivity()
        snapshot("copilot-single-working")
        compose.runOnIdle { direction = LayoutDirection.Rtl }
        assertCenteredActivity()
        compose.runOnIdle { direction = LayoutDirection.Ltr }
        if (InstrumentationRegistry.getArguments().getString("captureBottomBars") == "true") {
            compose.runOnIdle {
                state = state.copy(copilot = CopilotState(enabled = true, awaitingStatus = true))
            }
            compose.onNodeWithTag("copilot-response-placeholder").assertIsDisplayed()
            snapshot("copilot-single-response-pending")
            val reply = "我找到了通往码头的路线。我们可以先去问守夜人。"
            compose.runOnIdle {
                state = state.copy(copilot = CopilotState(enabled = true, update = CopilotUpdate("full-answer", reply)))
            }
            compose.onNodeWithTag("copilot-status-full").assertIsDisplayed()
            compose.onNodeWithText(reply).assertIsDisplayed()
            snapshot("copilot-single-response-completed")
        }
        compose.runOnIdle { state = state.copy(copilot = state.copilot.copy(question = question)) }
        assertComposerLayout(withModels = false)
        assertCenteredActivity()
        fun assertQuestionInsideCard() {
            val panel = compose.onNodeWithTag("copilot-question").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val card = bounds("composer-card")
            val field = bounds("composer")
            val gap = with(compose.density) { 8.dp.toPx() }
            assertTrue("Choices must stay inside the card and clear of its message field",
                panel.top >= card.top && panel.bottom <= card.bottom &&
                    maxOf(field.top - panel.bottom, field.left - panel.right, panel.left - field.right) >= gap - 1)
        }
        assertQuestionInsideCard()
        snapshot("copilot-single-question")
        val baseline = bounds("composer-card").bottom
        focusComposerAndShowIme()
        val decor = compose.activity.window.decorView
        val ime = WindowInsetsCompat.Type.ime()
        val draft = (1..18).joinToString("\n") { "新线索 $it" }
        compose.assertComposerAboveIme(compose.activity, "Copilot answer")
        input().performTextReplacement(draft)
        for (next in LayoutDirection.entries) {
            compose.runOnIdle { direction = next }
            compose.assertComposerAboveIme(compose.activity, "Copilot answer $next")
            assertComposerLayout(withModels = false, allowInlineActions = true)
            assertQuestionInsideCard()
            compose.onNodeWithTag("copilot-question-scroll").assertIsDisplayed()
            input().assertIsFocused().assertTextContains(draft)
            compose.onNodeWithTag("send").assertIsDisplayed().assertIsEnabled()
            if (next == LayoutDirection.Ltr) snapshot("copilot-keyboard-long-answer")
        }
        InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        compose.waitUntil(8_000) {
            ViewCompat.getRootWindowInsets(decor)?.isVisible(ime) == false &&
                kotlin.math.abs(bounds("composer-card").bottom - baseline) <= 2f
        }
        assertComposerLayout(withModels = false)
        assertQuestionInsideCard()
        input().assertTextContains(draft)
    }

    @Test
    fun editorComposerUsesExactlyOneKeyboardInset() {
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        compose.setContent {
            MiniRPTheme {
                PageScaffold(topBar = {}, snackbarHost = {}, drawBehindNavigation = false) {
                    AgentConversation(chat, AgentRole.Preset, Modifier.fillMaxSize(), {}, { true }, {})
                }
            }
        }
        focusComposerAndShowIme()
        input().performTextReplacement("Editing a preset")
        compose.assertComposerAboveIme(compose.activity, "preset editor")
        snapshot("preset-editor-keyboard")
    }

    @Test
    fun roomQuestionUsesTheSharedComposerKeyboardInset() {
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        val question = CopilotQuestion("room", "Which door?", listOf(CopilotChoice("side-door", "The side door")))
        val note = compose.activity.cacheDir.resolve("regular-draft.txt").apply { writeText("A separate draft.") }
        val regularDraft = chat.copy(branchDraft = BranchDraft("", mapOf(Uri.fromFile(note).toString() to
            org.json.JSONObject().put("name", note.name)), null))
        var asking by mutableStateOf(false)
        compose.setContent {
            MiniRPTheme {
                PageScaffold(topBar = {}, snackbarHost = {}, drawBehindNavigation = true) {
                    AgentConversation(regularDraft, AgentRole.Chat, Modifier.fillMaxSize(), {}, { false }, {},
                        environmentQuestion = RoomQuestionPrompt(question, "Narrator") { _, _ -> true }.takeIf { asking })
                }
            }
        }
        compose.onNodeWithTag("draft-file").assertIsDisplayed()
        compose.runOnIdle { asking = true }
        compose.onNodeWithTag("draft-file").assertDoesNotExist()
        val field = compose.onNodeWithText(compose.activity.getString(R.string.copilot_answer_hint))
        field.performClick()
        field.performTextReplacement("I knock first.")
        compose.assertComposerAboveIme(compose.activity, "room question")
        compose.runOnIdle { asking = false }
        compose.onNodeWithTag("draft-file").assertIsDisplayed()
    }

    @Test
    fun roomJoinAndLeaveKeepTheFooterWhileItAnimates() {
        var joined by mutableStateOf(false)
        var joining by mutableStateOf(false)
        compose.setContent {
            MiniRPTheme(darkTheme = true) {
                PageScaffold(
                    topBar = { ChatToolbar(chat, {}, {}, {}, onLeave = { joined = false }.takeIf { joined }) },
                    snackbarHost = {},
                    drawBehindNavigation = true,
                ) {
                    AgentConversation(
                        chat, AgentRole.Chat, Modifier.fillMaxSize(), {}, { true }, {}, showComposer = joined,
                        composerReplacement = {
                            androidx.compose.material3.Button(onClick = { joined = true }, enabled = !joining,
                                modifier = Modifier.fillMaxWidth().padding(16.dp).testTag("ensemble-join-chat")) {
                                Text("加入群聊")
                            }
                        },
                    )
                }
            }
        }
        val join = compose.onNodeWithTag("ensemble-join-chat")
        join.assertIsDisplayed()
        snapshot("room-join-only")
        compose.runOnIdle { joining = true }
        snapshot("room-join-pending")
        compose.runOnIdle { joining = false }
        compose.mainClock.autoAdvance = false
        try {
            join.performClick()
            compose.mainClock.advanceTimeBy(160)
            snapshot("room-join-transition")
        } finally {
            compose.mainClock.autoAdvance = true
        }
        assertComposerLayout()
        snapshot("room-joined")
        compose.mainClock.autoAdvance = false
        try {
            compose.onNodeWithTag("ensemble-leave-chat").performClick()
            compose.mainClock.advanceTimeBy(160)
            snapshot("room-leave-transition")
        } finally {
            compose.mainClock.autoAdvance = true
        }
        join.assertIsDisplayed()
        input().assertDoesNotExist()
        snapshot("room-after-leave")
    }

    @Test
    fun editorSheetsAndLoadingActionsRemainReachable() {
        var screen by mutableIntStateOf(0)
        val provider = ProviderConfig(id = "fixture", name = "QA provider", url = providerUrl("https://fixture.invalid/v1"))
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        compose.setContent {
            MiniRPTheme(darkTheme = true) {
                when (screen) {
                    0 -> ProviderEditor(provider, emptyList(), {}, {}, {})
                    1 -> AssignmentSheet(AgentRole.Chat, chat.copy(savedModels = listOf(model)), {}, {}, {})
                    2 -> RoomLoadingScreen(RoomLoading("fixture", 1, 3, .48f, emptyList()), {})
                }
            }
        }
        val label: (Int) -> String = compose.activity::getString
        compose.onNodeWithText(label(R.string.save)).assertIsDisplayed()
        compose.onNode(isDialog()).captureBottomBar("provider-editor")
        compose.runOnIdle { screen = 1 }
        val search = compose.onNodeWithText(label(R.string.search_models))
        search.assertIsDisplayed()
        compose.onNode(isDialog()).captureBottomBar("model-assignment")
        compose.runOnIdle { screen = 2 }
        compose.onNodeWithText(label(R.string.stop)).assertIsDisplayed()
        compose.onNode(isDialog()).captureBottomBar("room-loading")
    }
}
