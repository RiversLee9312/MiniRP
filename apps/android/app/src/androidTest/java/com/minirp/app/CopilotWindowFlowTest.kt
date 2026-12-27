package com.minirp.app

import android.content.ContextWrapper
import android.net.Uri
import android.os.SystemClock
import android.util.Log
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.core.app.ActivityOptionsCompat
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.ComposeTimeoutException
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.click
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToIndex
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipe
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.dp
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentEditorDraft
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.CopilotChoice
import com.minirp.app.ui.CopilotChoices
import com.minirp.app.ui.CopilotHistorySheet
import com.minirp.app.ui.CopilotQuestion
import com.minirp.app.ui.CopilotState
import com.minirp.app.ui.CopilotUpdate
import com.minirp.app.ui.EnsembleActivityRoster
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PageScaffold
import java.net.InetAddress
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class CopilotWindowFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    private val frameSpeed: Int?
        get() = InstrumentationRegistry.getArguments().getString("copilotFrameSpeed")?.toInt()

    private fun framePhase(name: String, action: () -> Unit) {
        val speed = frameSpeed
        if (speed == null) action()
        else profileFrames(compose.activity.packageName, "MiniRPCopilotMotion", "speed=$speed phase=$name", action)
    }

    @Composable
    private fun FixtureWindow(compact: Boolean, content: @Composable () -> Unit) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.BottomCenter) {
            val viewport = if (compact) Modifier.widthIn(max = 420.dp).heightIn(max = 440.dp)
                else Modifier.fillMaxSize()
            Box(viewport) { content() }
        }
    }

    private fun replyLayout(): String =
        listOf("copilot-status-full", "copilot-status-full-header", "copilot-status-full-scroll",
            "copilot-status-full-toggle", "composer-card", "composer", "send", "ensemble-thinking").joinToString("; ") { tag ->
            val matches = compose.onAllNodes(hasTestTag(tag), useUnmergedTree = true)
            val nodes = matches.fetchSemanticsNodes()
            if (nodes.isEmpty()) "$tag: absent"
            else nodes.mapIndexed { index, node ->
                val scroll = node.config.getOrNull(SemanticsProperties.VerticalScrollAxisRange)
                "$tag: displayed=${matches[index].isDisplayed()}, size=${node.size}, " +
                    "position=${node.positionInRoot}, bounds=${node.boundsInRoot}" +
                    (scroll?.let { ", scroll=${it.value()}/${it.maxValue()}" } ?: "")
            }.joinToString(" / ")
        }

    @Test
    fun singleChatFollowsRepeatedCopilotPostsAndChatAgentReplies() {
        val app = compose.activity.application
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val preset = UUID.randomUUID().toString()
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json").writeText(
            """{"name":"Coastal walk","search_enabled":false,"copilot":{"enabled":true}}"""
        )
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        val posts = AtomicInteger()
        val replies = AtomicInteger()
        val calls = AtomicInteger()
        val rounds = 18
        fun turn(index: Int) = "Route marker [$index]"
        fun reply(index: Int) = "Confirmed waypoint [$index]. The path follows the coast past the old lighthouse."
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val tools = CodeModeFixture.activeTools(body)
                    val messages = body.getJSONArray("messages").toString()
                    fun post(text: String) = CodeModeFixture.delta("post-${calls.incrementAndGet()}", "exec",
                        JSONObject().put("code", """
                            await using db = await api.Library.read(await api.Storage.getLibrary("chats"));
                            const chats = await db.get("chats", "root");
                            await db.finish(); const id = chats.chats[0].id;
                            return await api.Communications.chatSend({chat:id, text:${JSONObject.quote(text)}});
                        """.trimIndent()))
                    val delta = when {
                        "updateCopilotStatus" in tools && posts.get() < rounds &&
                            (posts.get() == 0 || reply(posts.get()) in messages) -> post(turn(posts.incrementAndGet()))
                        "chatSend" in tools && "updateCopilotStatus" !in tools && "WorldState" !in CodeModeFixture.activeSkills(body) &&
                            replies.get() < posts.get() && turn(posts.get()) in messages -> {
                            val index = replies.incrementAndGet()
                            if (index % 2 == 0) post(reply(index)) else JSONObject().put("content", reply(index))
                        }
                        else -> JSONObject().put("content", "")
                    }
                    val event = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", delta)))
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: $event\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).build()
                }
            }
            server.start()
            try {
                val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
                    directory.resolve("copilot.preferences_pb")
                })
                runBlocking {
                    preferences.save(JSONArray().put(JSONObject().put("id", "fixture").put("model", "fixture")
                        .put("protocol", "openai").put("url", providerEndpoint(server.url("/v1").toString()))),
                        JSONObject().put("preset", preset).put("preset_home_hint_seen", true)
                            .put("preset_chat_hint_seen", true).put("reading_speed", 80))
                }
                val model = compose.runOnIdle {
                    ViewModelProvider.create(compose.activity, viewModelFactory {
                        initializer { ChatViewModel(app, workspace, preferences) }
                    })[ChatViewModel::class.java]
                }
                compose.setContent { MiniRP(model) }
                compose.waitUntil(20_000) { model.state.value.ready }
                compose.runOnIdle { model.createChat(preset) }
                try {
                    compose.waitUntil(90_000) {
                        failure.get()?.let { throw AssertionError("Copilot fixture failed", it) }
                        model.state.value.blocks.any { it.content == reply(rounds) && !it.streaming }
                    }
                    val visible = model.state.value.blocks.filter { it.role == AgentRole.Chat && it.content.isNotEmpty() }
                    assertEquals((1..rounds).flatMap { listOf(turn(it), reply(it)) }, visible.map { it.content })
                    compose.waitUntil(10_000) { compose.onNodeWithText(reply(rounds), substring = true).isDisplayed() }
                    compose.onRoot().captureBottomBar("single-copilot-latest")
                } catch (error: Throwable) {
                    val state = model.state.value
                    compose.onRoot().captureBottomBar("single-copilot-failure")
                    throw AssertionError("posts=$posts replies=$replies blocks=${state.blocks.size} " +
                        "chat=${state.blocks.count { it.role == AgentRole.Chat && !it.user && it.content.isNotBlank() }} " +
                        "streaming=${state.blocks.count { it.streaming }} error=${state.error?.take(70)}", error)
                }
            } finally { scope.cancel() }
        }
    }

    @Test
    fun updatesUseOnePanelAndRemainVisibleAfterResume() {
        val info = mutableStateOf(CopilotState(enabled = true, working = true, awaitingStatus = true))
        compose.setContent { MiniRPTheme { CopilotChoices(info.value, answer = { _, _ -> false }) } }
        val replyLabel = compose.activity.getString(R.string.copilot_replying)
        compose.onNodeWithTag("copilot-response-placeholder").assertExists()
        compose.onNode(hasContentDescription(replyLabel) and
            hasAnyAncestor(hasTestTag("copilot-response-placeholder"))).assertExists()
        assertEquals(0, compose.onAllNodesWithText(replyLabel, useUnmergedTree = true).fetchSemanticsNodes().size)
        fun update(id: String, text: String) {
            compose.runOnIdle {
                info.value = info.value.copy(status = text, responseAcknowledged = true,
                    update = CopilotUpdate(id, text))
            }
            compose.waitUntil(5_000) { compose.onNodeWithText(text).isDisplayed() }
            compose.onNodeWithTag("copilot-response-placeholder").assertDoesNotExist()
        }
        update("a", "I’ll check the map.")
        update("b", "The exit is west.")
        compose.runOnIdle {
            info.value = info.value.copy(awaitingStatus = false, responseAcknowledged = false, working = false)
        }
        compose.onNodeWithText("The exit is west.").assertExists()
        update("c", "Here is the route.")
        compose.runOnIdle { info.value = info.value.copy(awaitingStatus = true, responseAcknowledged = false) }
        compose.onNodeWithTag("copilot-response-placeholder").assertExists()
        assertEquals(0, compose.onAllNodesWithText(replyLabel, useUnmergedTree = true).fetchSemanticsNodes().size)
        update("d", "I’ll check the bridge.")
    }

    @Test
    fun ensembleQuestionRevealsTextWithoutMovingItsOptions() {
        val optionText = "Check under the bench — look between the bench and the wall before opening the cabinet."
        val question = mutableStateOf(CopilotQuestion("fixture", "Where should we look for the missing key?",
            listOf(CopilotChoice("bench", optionText, 30_000)),
            revealMs = 30_000, startedAt = SystemClock.elapsedRealtime(), conversation = "lab"))
        var selected = ""
        compose.setContent {
            MiniRPTheme(darkTheme = false) {
                CopilotChoices(CopilotState(enabled = true, question = question.value), { _, option ->
                    selected = option
                    true
                })
            }
        }
        val option = compose.onNodeWithTag("copilot-choice-bench")
        val prompt = compose.onNodeWithTag("copilot-question-text")
        val before = option.fetchSemanticsNode().boundsInRoot
        val partial = prompt.captureToImage().asAndroidBitmap()
        compose.onNodeWithText(optionText, useUnmergedTree = true).assertExists()
        compose.runOnIdle { question.value = question.value.copy(startedAt = SystemClock.elapsedRealtime() - 30_000) }
        val complete = prompt.captureToImage().asAndroidBitmap()
        assertEquals(before, option.fetchSemanticsNode().boundsInRoot)
        assertFalse(partial.sameAs(complete))
        option.performClick()
        compose.runOnIdle { assertEquals("bench", selected) }
    }

    @Test
    fun historyAndTraceUseTheSavedMessagesSceneForBranching() {
        val choices = mutableListOf<Triple<String, String, Boolean>>()
        val actor = JSONObject().put("id", "reply").put("content", "Ada closes the hatch")
            .put("role", "assistant").put("speaker", "Ada").put("version", "saved")
        val response = JSONObject().put("items", JSONArray().put(JSONObject().put("block", actor)
            .put("branch_conversation", "lab")))
        val trace = androidx.compose.runtime.mutableStateOf(false)
        compose.setContent {
            MiniRPTheme {
                CopilotHistorySheet(trace.value, {}, { response }, null, { ByteArray(0) },
                    onBranch = { block, scene, after -> choices += Triple(block, scene, after) })
            }
        }
        val action = compose.onNode(hasContentDescription(compose.activity.getString(R.string.branch_chat)) and hasAnyAncestor(isDialog()))
        for (mode in listOf(false, true)) {
            compose.runOnIdle { trace.value = mode }
            compose.waitUntil(8_000) { action.isDisplayed() }
            action.performClick()
            compose.onNode(isDialog()).captureBottomBar(if (mode) "copilot-trace-branch" else "copilot-history-branch")
        }
        assertEquals(listOf(Triple("reply", "lab", true), Triple("reply", "lab", true)), choices)
    }

    @Test
    fun longFullReplyScrollsAndCollapsesInsideTheComposer() {
        val reply = (1..36).joinToString("\n") { "Report $it from the second deck." }
        val message = "Check the second deck."
        val draft = AgentEditorDraft(null, null).apply { text.value = message }
        val submitted = AtomicReference<String>()
        val state = ChatState(ready = true, preset = "fixture", chatId = "room",
            copilot = CopilotState(enabled = true, update = CopilotUpdate("full-test", reply)))
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        compose.setContent {
            MiniRPTheme {
                FixtureWindow(compact = true) {
                    PageScaffold(topBar = {}, snackbarHost = {}, drawBehindNavigation = true) {
                        AgentConversation(state, AgentRole.Chat, Modifier.fillMaxSize(), onCancel = {},
                            onSend = { submitted.set(it.text); true }, onModels = {}, editorDraft = draft,
                            showTranscript = false, onCopilotAnswer = { _, _, _ -> false },
                            composerStatus = {
                                EnsembleActivityRoster(emptyList(), emptyList(), emptyList(), emptyList(), emptyMap(), null)
                            })
                    }
                }
            }
        }
        val viewport = compose.onNodeWithTag("copilot-status-full-scroll")
        val header = compose.onNodeWithTag("copilot-status-full-header")
        val toggle = compose.onNodeWithTag("copilot-status-full-toggle")
        val input = compose.onNodeWithTag("composer")
        val send = compose.onNodeWithTag("send")
        fun assertActions() {
            toggle.assertIsDisplayed()
            input.assertIsDisplayed().assertTextContains(message)
            send.assertIsDisplayed().assertIsEnabled()
        }
        fun scrollRange() = viewport.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
        try {
            viewport.assertIsDisplayed()
            compose.onNodeWithText(reply).assertIsDisplayed()
            assertActions()
            val headerBounds = header.fetchSemanticsNode().boundsInRoot
            val viewportBounds = viewport.fetchSemanticsNode().boundsInRoot
            val inputBounds = input.fetchSemanticsNode().boundsInRoot
            val sendBounds = send.fetchSemanticsNode().boundsInRoot
            assertTrue(headerBounds.bottom <= viewportBounds.top)
            assertTrue(viewportBounds.bottom <= inputBounds.top)
            val scroll = scrollRange()
            assertTrue("The constrained reply must scroll", scroll.maxValue() > 0f)
            framePhase("reply-scroll") {
                val middle = scroll.maxValue() / 2
                viewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, middle - scroll.value()) }
                compose.waitUntil(5_000) {
                    scroll.value() > 0f && scroll.value() < scroll.maxValue() &&
                        kotlin.math.abs(scroll.value() - middle) <= 1f
                }
            }
            assertEquals(headerBounds, header.fetchSemanticsNode().boundsInRoot)
            assertEquals(inputBounds, input.fetchSemanticsNode().boundsInRoot)
            assertEquals(sendBounds, send.fetchSemanticsNode().boundsInRoot)
            assertActions()
            compose.onRoot().captureBottomBar("copilot-full-reply-overflow")
            framePhase("reply-disclosure-compact") {
                toggle.performClick()
                compose.waitUntil(5_000) { !viewport.isDisplayed() }
                assertActions()
                toggle.performClick()
                compose.waitUntil(5_000) { viewport.isDisplayed() }
                assertTrue("The expanded reply must still scroll", scrollRange().maxValue() > 0f)
                assertActions()
            }
            send.performClick()
            compose.waitUntil(5_000) { submitted.get() == message }
        } catch (error: AssertionError) {
            throw AssertionError("Compact Composer reply layout: ${replyLayout()}", error)
        } catch (error: ComposeTimeoutException) {
            throw AssertionError("Compact Composer reply layout: ${replyLayout()}", error)
        }
    }

    @Test
    fun historyAndTracePrependASecondPageAtTheScrollEdge() {
        val calls = mutableListOf<Int?>()
        compose.setContent {
            val mode = androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf(false) }
            val trace = mode.value
            androidx.compose.runtime.key(trace) {
                MiniRPTheme {
                    CopilotHistorySheet(trace, onDismiss = { mode.value = true }, load = { before ->
                        calls += before
                        val rows = if (before == null) 60..119 else 0..59
                        JSONObject().put("before", if (before == null) 60 else JSONObject.NULL)
                            .put("items", JSONArray(rows.map { index ->
                                JSONObject().put("kind", "copilot_status").put("id", "status-$index")
                                    .put("style", if (index % 3 == 0) "full" else "compact")
                                    .put("text", "Copilot update $index")
                            }))
                    }, displayAssets = null, loadThumbnail = { error("No attachment") })
                }
            }
        }
        repeat(2) {
            val history = compose.onNodeWithTag("transcript")
            compose.waitUntil(8_000) { compose.onNodeWithText("Copilot update 119").isDisplayed() }
            history.performScrollToIndex(0)
            compose.waitUntil(8_000) { calls.size >= (it + 1) * 2 }
            history.performScrollToIndex(0)
            compose.waitUntil(8_000) { compose.onNodeWithText("Copilot update 0").isDisplayed() }
            compose.onNodeWithText(compose.activity.getString(R.string.load_more)).assertDoesNotExist()
            compose.onNode(isDialog()).captureBottomBar(if (it == 0) "copilot-history-paged" else "copilot-trace-paged")
            if (it == 0) compose.onNodeWithContentDescription(compose.activity.getString(R.string.close)).performClick()
        }
        assertEquals(listOf(null, 60, null, 60), calls)
    }

    @Test
    fun previewFollowsCopilotWhileSpectatingAndBackRestoresTheScene() {
        val application = compose.activity.application
        val frameSpeed = this.frameSpeed
        require(frameSpeed == null || frameSpeed in setOf(16, 80))
        compose.activityRule.scenario.onActivity { it.configureMiniRPWindow() }
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(application) { override fun getFilesDir() = directory }
        check(workspace.filesDir.canonicalFile != application.filesDir.canonicalFile)
        val preset = UUID.randomUUID().toString()
        val room = UUID.randomUUID().toString()
        val bridge = UUID.randomUUID().toString()
        val lab = UUID.randomUUID().toString()
        val bridgeName = "Bridge " + "beyond the last emergency bulkhead ".repeat(6).trim()
        val npcText = "I heard something behind the bulkhead."
        val npc = """{"id":"${UUID.randomUUID()}","sequence":1,"role":"assistant","agent":"chat","participant":"ada","speaker":"Ada","content":"$npcText"}"""
        val bridgeLine = "The bridge console is offline."
        val bridgeMessage = """{"id":"${UUID.randomUUID()}","sequence":2,"role":"assistant","agent":"chat","participant":"ada","speaker":"Ada","content":"$bridgeLine"}"""
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json").writeText("""
            {"name":"Copilot fixture","chat_mode":"ensemble","search_enabled":false,
             "copilot":{"enabled":true,"player_prompt":"Find the key."},"env_agent":{"chat_identity":"Game Narrator"},"ensemble":{
             "agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],"groups":[{"id":"places","name":"Places","singleThreaded":true}],
             "chats":[{"name":"$bridgeName","group":"places","members":["ada"]},{"name":"Lab","group":"places","members":["ada","bryn"]}]}}
        """.trimIndent())
        val roomFile = directory.resolve("workspace/conversations/$preset").apply { mkdirs() }.resolve("$room.json")
        roomFile.writeText("""
            {"id":"$room","name":"Test room","messages":[],"blocks":[],"ensemble":{
             "agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],"groups":[{"id":"places","name":"Places","singleThreaded":true}],
             "presence":{"places":{"ada":"$lab","bryn":"$lab"}},
             "sequence":2,"opened_characters":["ada","bryn"],"chats":[
                {"id":"$bridge","name":"$bridgeName","group":"places","members":{"ada":{}},"messages":[$bridgeMessage],"blocks":[$bridgeMessage]},
                {"id":"$lab","name":"Lab","group":"places","members":{"ada":{},"bryn":{}},"messages":[$npc],"blocks":[$npc]}]}}
        """.trimIndent())

        val step = AtomicInteger()
        data class QuestionFlow(var stage: String = "idle", var callId: String = "", var taskId: String = "",
            var execId: String = "", var cursor: Int = 0, var decision: JSONObject? = null)
        val copilotQuestion = QuestionFlow()
        val worldQuestion = QuestionFlow()
        val copilotAnswered = CountDownLatch(1)
        var copilotStage = "join"
        val acknowledge = CountDownLatch(1)
        val finishReply = CountDownLatch(1)
        val progressText = "Got it, I’ll check the bench."
        val allowResume = CountDownLatch(1)
        val acknowledgeSteer = CountDownLatch(1)
        val firstBarrier = AtomicReference<String>()
        val brynSawHandoff = CountDownLatch(1)
        val releaseBryn = CountDownLatch(1)
        val copilotReceivedSteer = CountDownLatch(1)
        val failure = AtomicReference<Throwable>()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val storyQuestion = "Where should we search next? " +
            "A power outage has covered the lab in darkness. Ada has one flashlight, the crew needs a clear route back, " +
            "and the emergency radio could give away our position. The door could lock behind us if we wait too long. " +
            "Choose a route that balances the missing key, the crew’s safety, and the risk of being overheard."
        val routeIds = listOf("check-lab", "take-corridor", "use-radio", "check-exit", "wait-lights")
        val routes = listOf(
            "Check the lab — ask Ada to sweep the benches while we keep the door in sight and the crew together.",
            "Take the service corridor — follow the painted arrows to the bridge and leave a marker so the crew can find a way back.",
            "Use the radio — send a brief call from the doorway, then listen for a reply before stepping into the hall.",
            "Check the emergency exit — find the red release handle and leave someone by the door while the others check the landing.",
            "Wait for the lights — stay near the entrance with Ada and listen for the backup generator while the crew stays together.",
        )
        require(routes.size in 2..5 && routes.size == routeIds.size && routes.all { it.isNotBlank() && it.length <= 160 })
        val status = "I’ll check the lab first."
        val answerStatus = "I’ll look under the bench now.\n\n" +
            (1..36).joinToString("\n") { "Bench $it is clear." }
        val adaReply = "The red key is beside the emergency radio."
        val gmQuestion = "The radio crackles. Do you signal the ship to return?"
        val gmOption = "Signal the ship"
        val gmAnswered = CountDownLatch(1)
        val diagnosticDelivered = CountDownLatch(1)
        val attachment = directory.resolve("route-notes.txt").apply { writeText("Fixture route notes.") }
        val diagnostic = directory.resolve("character-diagnostic.txt").apply { writeText("Fixture character diagnostic.") }
        val selectedFile = AtomicReference(attachment)
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    check(request.url.encodedPath == "/v1/responses")
                    val text = checkNotNull(request.body).utf8()
                    val names = CodeModeFixture.activeTools(JSONObject(text))
                    if ("character-diagnostic.txt" in text) {
                        check("Your character is Ada" in text && "out_of_character" in text)
                        diagnosticDelivered.countDown()
                    }
                    fun responseId() = Regex("Current responseId: ([0-9a-f-]{36})").findAll(text).last().groupValues[1]
                    fun call(name: String, args: String): MockResponse {
                        val id = step.incrementAndGet()
                        return responsesFixture("copilot_$id", "fixture",
                            listOf(CodeModeFixture.responseCall("call_$id", name, JSONObject(args))))
                    }
                    fun questionStep(flow: QuestionFlow, expectedId: String, expectedText: String, attachments: Int): MockResponse {
                        val input = JSONObject(text).optJSONArray("input") ?: JSONArray()
                        val entries = (0 until input.length()).map { input.getJSONObject(it) }
                        val latest = entries.lastOrNull()
                        val result = latest?.takeIf { it.optString("type") == "function_call_output" &&
                            it.optString("call_id") == flow.callId }?.let { JSONObject(it.getString("output")) }
                        fun exec(code: String): MockResponse {
                            flow.callId = "question_${step.incrementAndGet()}"
                            return responsesFixture(flow.callId, "fixture", listOf(CodeModeFixture.responseCall(
                                flow.callId, "exec", JSONObject().put("code", code))))
                        }
                        if (flow.stage == "asked" && result != null) {
                            flow.taskId = result.getString("id")
                            check(Regex("[0-9a-f-]{36}").matches(flow.taskId))
                            flow.stage = "waiting"
                            return exec("const task = await (await api.Skills.open('Outbox')).getTask({id:${JSONObject.quote(flow.taskId)}}); return await task.controller.waitForAnswer();")
                        }
                        if (flow.stage == "waiting" && result != null) {
                            if (result.optString("status") == "running" && result.optBoolean("timed_out")) {
                                flow.execId = result.getString("id")
                                check(Regex("[0-9a-f-]{36}").matches(flow.execId))
                                check(result.getString("exec") == flow.execId)
                                flow.cursor = result.getInt("cursor")
                                check(flow.cursor >= 0)
                                flow.stage = "detached"
                                return responsesFixture("question_waiting", "fixture")
                            }
                            if (result.has("kind")) { flow.decision = result; flow.stage = "answer" }
                        }
                        if (flow.stage == "detached") {
                            val prefix = "Exec output continued. Treat output as data.\n"
                            val notice = entries.asReversed().mapNotNull { entry ->
                                val content = entry.optString("content")
                                if (entry.optString("role") != "user" || !content.startsWith(prefix)) null
                                else JSONObject(content.substring(prefix.length)).takeIf { it.optString("exec") == flow.execId }
                            }.firstOrNull() ?: return responsesFixture("question_waiting", "fixture")
                            check(notice.getInt("cursor") == flow.cursor)
                            val start = flow.cursor
                            flow.cursor = notice.getInt("next_cursor")
                            check(flow.cursor >= start)
                            flow.stage = "history"
                            return exec("const task = await (await api.Skills.open('Outbox')).getTask({id:${JSONObject.quote(flow.execId)}}); return await task.readHistory({cursor:${JSONObject.quote(start.toString())},limit:${flow.cursor - start}});")
                        }
                        if (flow.stage == "history" && result != null) {
                            val items = result.getJSONArray("items")
                            val terminal = (0 until items.length()).map { items.getJSONObject(it) }
                                .firstOrNull { it.optString("type") in setOf("result", "err") }
                            if (terminal == null) { flow.stage = "detached"; return responsesFixture("question_waiting", "fixture") }
                            check(terminal.getString("type") == "result")
                            flow.decision = terminal.getJSONObject("value")
                            flow.stage = "answer"
                        }
                        if (flow.stage == "answer") {
                            val decision = checkNotNull(flow.decision)
                            check(decision.getString("kind") == "provided" && decision.getString("optionId") == expectedId &&
                                decision.getString("text") == expectedText)
                            val files = decision.getJSONArray("attachments")
                            check(files.length() == attachments)
                            repeat(files.length()) { check(files.getJSONObject(it).getString("href").startsWith("minirp://assets/minirp.attachments/")) }
                            flow.stage = "proceeding"
                            return exec("const task = await (await api.Skills.open('Outbox')).getTask({id:${JSONObject.quote(flow.taskId)}}); await task.controller.proceed(); return {proceeded:true};")
                        }
                        if (flow.stage == "proceeding" && result != null) {
                            check(result.getBoolean("proceeded"))
                            flow.stage = "done"
                            if (flow === worldQuestion) gmAnswered.countDown()
                            if (flow === copilotQuestion) copilotAnswered.countDown()
                        }
                        return responsesFixture("question_done", "fixture")
                    }
                    when {
                        "roomProgress" in names -> call("roomProgress", """{"percent":100}""")
                        "readyForCopilot" in names -> {
                            val barrier = checkNotNull(Regex("barrierId ([0-9a-f-]{36})").find(text)).groupValues[1]
                            val actor = when {
                                "Your character is Ada." in text -> "ada"
                                "Your character is Bryn." in text -> "bryn"
                                else -> error("Room handoff reached a non-character agent")
                            }
                            if (barrier == firstBarrier.get() && actor == "ada" && adaReply !in text) {
                                check("I check under the bench." in text)
                                responsesFixture("ada-reply", "fixture", listOf(CodeModeFixture.responseCall("ada-post", "chatSend",
                                    JSONObject().put("chat", lab).put("text", adaReply))))
                            } else {
                                if (barrier == firstBarrier.get() && actor == "bryn") {
                                    brynSawHandoff.countDown()
                                    check(releaseBryn.await(45, TimeUnit.SECONDS))
                                }
                                responsesFixture("ready-$barrier-$actor", "fixture",
                                    listOf(CodeModeFixture.responseCall("ready-$barrier-$actor", "readyForCopilot",
                                        JSONObject().put("barrierId", barrier))))
                            }
                        }
                        "WorldState" in CodeModeFixture.activeSkills(JSONObject(text)) && "askQuestion" in names -> when {
                            worldQuestion.stage !in setOf("idle", "done") -> questionStep(worldQuestion, "signal-ship", gmOption, 1)
                            "Ask the room what to do next." in text -> {
                                if (worldQuestion.stage == "done") return responsesFixture("gm_quiet", "fixture")
                                val args = JSONObject().put("question", gmQuestion).put("pauseType", "visible").put("options",
                                    JSONArray().put(JSONObject().put("id", "signal-ship").put("text", gmOption))
                                        .put(JSONObject().put("id", "stay-quiet").put("text", "Stay silent")))
                                worldQuestion.stage = "asked"
                                worldQuestion.callId = "call_gm_question"
                                responsesFixture("gm_question", "fixture",
                                    listOf(CodeModeFixture.responseCall("call_gm_question", "askQuestion", args)))
                            }
                            else -> responsesFixture("gm_quiet", "fixture")
                        }
                        "askQuestion" !in names -> responsesFixture("quiet", "fixture")
                        copilotQuestion.stage !in setOf("idle", "done") ->
                            questionStep(copilotQuestion, routeIds[0], routes[0], 0)
                        else -> when (copilotStage) {
                            "join" -> { copilotStage = "status"; call("chatJoin", """{"chat":"$lab"}""") }
                            "status" -> { copilotStage = "question"; call("updateCopilotStatus", JSONObject().put("text", status).toString()) }
                            "question" -> {
                                copilotStage = "ordinary"
                                copilotQuestion.stage = "asked"
                                copilotQuestion.callId = "call_${step.get() + 1}"
                                call("askQuestion", JSONObject().put("question", storyQuestion)
                                .put("pauseType", "invisible").put("options", JSONArray(routes.mapIndexed { index, optionText ->
                                    JSONObject().put("id", routeIds[index]).put("text", optionText)
                                })).toString()) }
                            "ordinary" -> {
                                if ("Please check the lab." !in text) return responsesFixture("copilot_waiting", "fixture")
                                copilotStage = "detail"
                                check(acknowledge.await(12, TimeUnit.SECONDS))
                                call("updateCopilotStatus", JSONObject().put("text", progressText).put("style", "temporary")
                                    .put("responseId", responseId()).toString())
                            }
                            "detail" -> {
                                copilotStage = "post"
                                check(finishReply.await(12, TimeUnit.SECONDS))
                                call("updateCopilotStatus", JSONObject().put("text", answerStatus).put("style", "detailed")
                                    .put("responseId", responseId()).toString())
                            }
                            "post" -> {
                                copilotStage = "resume"
                                call("chatSend", """{"chat":"$lab","text":"I check under the bench.","audience":"scene"}""")
                            }
                            "resume" -> {
                                copilotStage = "steer"
                                val id = responseId()
                                firstBarrier.set(id)
                                check(allowResume.await(if (frameSpeed == null) 35 else 90, TimeUnit.SECONDS))
                                call("resumeRoom", JSONObject().put("responseId", id).toString())
                            }
                            "steer" -> {
                                if ("Try the bridge" !in text) return responsesFixture("copilot_waiting", "fixture")
                                copilotStage = "bridgeJoin"
                                copilotReceivedSteer.countDown()
                                check("Try the bridge" in text && "route-notes.txt" in text && adaReply in text)
                                check(releaseBryn.count == 0L)
                                check(acknowledgeSteer.await(12, TimeUnit.SECONDS))
                                call("updateCopilotStatus", JSONObject().put("text", "I’ll head to the bridge.")
                                    .put("responseId", responseId()).toString())
                            }
                            "bridgeJoin" -> {
                                copilotStage = "bridgePost"
                                call("chatJoin", """{"chat":"$bridge"}""")
                            }
                            "bridgePost" -> { copilotStage = "bridgeResume"; call("chatSend", """{"chat":"$bridge","text":"I reach the bridge.","audience":"scene"}""") }
                            "bridgeResume" -> { copilotStage = "done"; call("resumeRoom", JSONObject().put("responseId", responseId()).toString()) }
                            else -> responsesFixture("copilot_quiet", "fixture")
                        }
                    }
                } catch (error: Throwable) {
                    failure.set(error)
                    MockResponse.Builder().code(500).build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) { directory.resolve("copilot.preferences_pb") })
            runBlocking {
                preferences.save(JSONArray().put(JSONObject().put("id", "fixture").put("model", "fixture")
                    .put("protocol", "responses").put("url", providerEndpoint(server.url("/v1").toString()))),
                    JSONObject().put("preset", preset).put("preset_home_hint_seen", true).put("preset_chat_hint_seen", true)
                        .put("professional_mode", true).put("reading_speed", frameSpeed ?: 80))
            }
            try {
                val model = compose.runOnIdle {
                    ViewModelProvider.create(compose.activity, viewModelFactory {
                        initializer { ChatViewModel(application, workspace, preferences) }
                    })[ChatViewModel::class.java]
                }
                val transcriptFile = directory.resolve("shared-room.jsonl")
                val saveFile = directory.resolve("shared-room.minirp-room")
                val picker = object : ActivityResultRegistryOwner {
                    override val activityResultRegistry = object : ActivityResultRegistry() {
                        override fun <I, O> onLaunch(
                            requestCode: Int, contract: ActivityResultContract<I, O>, input: I, options: ActivityOptionsCompat?,
                        ) {
                            when (contract) {
                                is ActivityResultContracts.OpenMultipleDocuments -> dispatchResult(requestCode, listOf(Uri.fromFile(selectedFile.get())))
                                is ActivityResultContracts.CreateDocument -> {
                                    val file = when {
                                        input.toString().endsWith(".jsonl") -> transcriptFile
                                        input.toString().endsWith(".minirp-room") -> saveFile
                                        else -> error("Unexpected room export format")
                                    }
                                    dispatchResult(requestCode, Uri.fromFile(file))
                                }
                                else -> error("Unexpected picker")
                            }
                        }
                    }
                }
                val compactWindow = mutableStateOf(false)
                compose.setContent {
                    CompositionLocalProvider(LocalActivityResultRegistryOwner provides picker) {
                        FixtureWindow(compactWindow.value) { MiniRP(model) }
                    }
                }
                fun waitFor(check: () -> Boolean) = compose.waitUntil(20_000) {
                    failure.get()?.let { throw AssertionError("Copilot fixture failed", it) }
                    check()
                }
                fun label(id: Int) = compose.activity.getString(id)
                fun more() = compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                fun shareRoom(option: Int, screenshot: String) {
                    more()
                    compose.onNodeWithText(label(R.string.share_room)).performClick()
                    compose.onNode(isDialog()).captureBottomBar(screenshot)
                    compose.onNode(hasText(label(option)) and hasAnyAncestor(isDialog())).performClick()
                }
                val roomLibrary = roomFile.resolveSibling("$room.library")
                fun copilotRecord() = roomLibrary.readRoomHead().getJSONObject("room").optJSONObject("_copilot") ?: JSONObject()
                fun waitingForBryn(record: JSONObject): Boolean {
                    val handoff = record.optJSONObject("readiness") ?: return false
                    val pending = handoff.optJSONArray("pending") ?: return false
                    return handoff.optString("id") == firstBarrier.get() && pending.length() == 1 && pending.getString(0) == "bryn"
                }
                val popup = compose.onNodeWithTag("copilot-window")
                val composer = compose.onNodeWithTag("composer")
                val minimize = compose.onNodeWithContentDescription(label(R.string.copilot_minimize))
                val minimizeHint = compose.onNodeWithText(label(R.string.copilot_minimize_hint))
                waitFor { model.state.value.ready }
                compose.runOnIdle { model.chooseChat(preset, room) }
                try {
                    waitFor { minimize.isDisplayed() && model.state.value.ensembleCamera && model.state.value.copilot.question != null }
                } catch (timeout: ComposeTimeoutException) {
                    val state = model.state.value
                    throw AssertionError("Copilot failed to show the question after ${server.requestCount} model requests " +
                        "and ${step.get()} Copilot steps (room opened=${state.chatId == room}, enabled=${state.copilot.enabled}, " +
                        "loading=${state.roomLoading != null}, question=${state.copilot.question != null}, error=${state.error})", timeout)
                }
                waitFor { compose.onNodeWithTag("copilot-question").isDisplayed() }
                assertFalse(model.state.value.copilotMinimizeHintSeen)
                compose.onRoot().captureBottomBar("copilot-default-open")
                minimize.performClick()
                waitFor { popup.isDisplayed() && !model.state.value.ensembleCamera && minimizeHint.isDisplayed() }
                assertTrue(model.state.value.copilotMinimizeHintSeen)
                waitFor { runBlocking { preferences.load().second.optBoolean("copilot_minimize_hint_seen") } }
                val snackbar = compose.onNodeWithTag("page-snackbar")
                waitFor { popup.fetchSemanticsNode().boundsInRoot.bottom <= snackbar.fetchSemanticsNode().boundsInRoot.top }
                compose.onRoot().captureBottomBar("copilot-first-minimize")
                waitFor { !minimizeHint.isDisplayed() }
                shareRoom(R.string.export_transcript, "room-share-transcript")
                waitFor { transcriptFile.length() > 0 && !model.state.value.archiveBusy }
                assertEquals("room", JSONObject(transcriptFile.readLines().first()).getString("scope"))
                val left = popup.fetchSemanticsNode().boundsInRoot.left
                val width = compose.activity.resources.displayMetrics.widthPixels
                popup.performTouchInput { swipe(center, center + Offset(width * 0.67f, 0f)) }
                waitFor { popup.fetchSemanticsNode().boundsInRoot.left > left }
                val roomAction = compose.onNodeWithTag("ensemble-thinking").fetchSemanticsNode().boundsInRoot
                assertTrue(!popup.fetchSemanticsNode().boundsInRoot.overlaps(roomAction))
                compose.onRoot().captureBottomBar("copilot-room-overview")
                compose.onNodeWithText(bridgeName).performClick()
                waitFor { model.state.value.ensembleChatId == bridge && !model.state.value.ensembleCamera }
                val bridgeTranscript = compose.onNodeWithText(bridgeLine)
                waitFor { bridgeTranscript.isDisplayed() }
                composer.assertDoesNotExist()
                compose.onRoot().captureBottomBar("copilot-spectator")

                popup.performClick()
                val option = compose.onNodeWithTag("copilot-choice-${routeIds[0]}")
                val questionPanel = compose.onNodeWithTag("copilot-question")
                waitFor { model.state.value.ensembleCamera && model.state.value.ensembleChatId == lab &&
                    questionPanel.isDisplayed() }
                val displayedOptions = checkNotNull(model.state.value.copilot.question).options
                assertEquals(routes, displayedOptions.map { it.text })
                assertEquals(routeIds, displayedOptions.map { it.id })
                val collapse = compose.onNodeWithContentDescription(compose.activity.getString(R.string.collapse))
                val last = compose.onNodeWithTag("copilot-choice-${routeIds.last()}")
                val questionHeader = compose.onNodeWithTag("copilot-question-header")
                val questionViewport = compose.onNodeWithTag("copilot-question-scroll")
                assertEquals(1, compose.onAllNodesWithText(storyQuestion).fetchSemanticsNodes().size)
                val title = compose.onNodeWithTag("copilot-question-text").fetchSemanticsNode()
                val choiceTitle = compose.onNodeWithText(routes.first(), useUnmergedTree = true).fetchSemanticsNode()
                if (compose.activity.resources.configuration.layoutDirection == android.view.View.LAYOUT_DIRECTION_RTL)
                    assertEquals(title.positionInRoot.x + title.size.width, choiceTitle.positionInRoot.x + choiceTitle.size.width, 1f)
                else assertEquals(title.positionInRoot.x, choiceTitle.positionInRoot.x, 1f)
                compose.onRoot().captureBottomBar("copilot-long-question")
                // A full-height window can fit the entire question. Exercise overflow
                // with the same host and content in a compact window.
                compose.runOnIdle { compactWindow.value = true }
                waitFor { questionPanel.isDisplayed() && questionHeader.isDisplayed() &&
                    questionViewport.isDisplayed() && composer.isDisplayed() }
                val card = compose.onNodeWithTag("composer-card")
                val tall = card.fetchSemanticsNode().boundsInRoot
                val headerBounds = questionHeader.fetchSemanticsNode().boundsInRoot
                val viewportNode = questionViewport.fetchSemanticsNode()
                val viewport = viewportNode.boundsInRoot
                assertEquals(viewport.left - tall.left, tall.right - viewport.right, 1f)
                assertTrue(headerBounds.bottom <= viewport.top)
                val inputBounds = composer.fetchSemanticsNode().boundsInRoot
                assertTrue(viewport.bottom <= inputBounds.top)
                assertTrue(viewportNode.config.contains(SemanticsActions.ScrollBy))
                val scroll = viewportNode.config[SemanticsProperties.VerticalScrollAxisRange]
                assertTrue("Expected the compact question viewport ($viewport) to scroll", scroll.maxValue() > 0f)
                option.performScrollTo().assertIsDisplayed()
                val optionBounds = option.fetchSemanticsNode().boundsInRoot
                assertTrue(optionBounds.top >= viewport.top - 1f && optionBounds.bottom <= viewport.bottom + 1f)
                compose.onRoot().captureBottomBar("copilot-ensemble-question")
                val middle = scroll.maxValue() / 2
                questionViewport.performSemanticsAction(SemanticsActions.ScrollBy) {
                    it(0f, middle - scroll.value())
                }
                waitFor {
                    val position = scroll.value()
                    position > 0f && position < scroll.maxValue() && kotlin.math.abs(position - middle) <= 1f
                }
                compose.onRoot().captureBottomBar("copilot-long-question-middle")
                questionViewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, scroll.maxValue()) }
                waitFor { scroll.value() >= scroll.maxValue() - 1f }
                val lastNode = last.fetchSemanticsNode()
                assertEquals(lastNode.size.height.toFloat(), lastNode.boundsInRoot.height, 1f)
                assertTrue(lastNode.boundsInRoot.bottom <= viewport.bottom + 1f)
                assertEquals(headerBounds, questionHeader.fetchSemanticsNode().boundsInRoot)
                assertEquals(inputBounds, composer.fetchSemanticsNode().boundsInRoot)
                assertTrue(collapse.isDisplayed())
                assertTrue(composer.isDisplayed())
                compose.onNodeWithTag("send").assertIsDisplayed()
                compose.onRoot().captureBottomBar("copilot-long-question-last-choice")
                collapse.performClick()
                option.assertDoesNotExist()
                assertTrue(card.fetchSemanticsNode().boundsInRoot.height < tall.height)
                compose.onRoot().captureBottomBar("copilot-ensemble-collapsed")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.expand)).performClick()
                waitFor { questionViewport.isDisplayed() }
                questionViewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, -scroll.maxValue()) }
                waitFor { scroll.value() <= 1f }
                option.performScrollTo().assertIsDisplayed().performClick()
                waitFor { copilotAnswered.count == 0L && model.state.value.copilot.question == null }
                compose.runOnIdle { compactWindow.value = false }
                composer.performTextInput("Please check the lab.")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.send)).performClick()
                waitFor { model.state.value.copilot.awaitingStatus && compose.onNodeWithTag("copilot-status-pending").isDisplayed() }
                waitFor { compose.onNodeWithTag("copilot-response-placeholder").isDisplayed() }
                val placeholder = compose.onNodeWithTag("copilot-response-placeholder").fetchSemanticsNode().boundsInRoot
                val acknowledgement = compose.onNodeWithTag("copilot-activity-label").fetchSemanticsNode().boundsInRoot
                val composerCard = compose.onNodeWithTag("composer-card").fetchSemanticsNode().boundsInRoot
                assertEquals(placeholder.left - composerCard.left, composerCard.right - placeholder.right, 1f)
                assertEquals(composerCard.center.x, acknowledgement.center.x, 1f)
                val pendingLabel = label(R.string.copilot_replying)
                val cardText = hasText(pendingLabel) and hasAnyAncestor(hasTestTag("composer-card"))
                val cardLabel = hasTestTag("copilot-activity-label") and hasAnyAncestor(hasTestTag("composer-card"))
                val placeholderText = hasText(pendingLabel) and hasAnyAncestor(hasTestTag("copilot-response-placeholder"))
                assertEquals(1, compose.onAllNodes(cardText, useUnmergedTree = true).fetchSemanticsNodes().size)
                assertEquals(1, compose.onAllNodes(cardLabel, useUnmergedTree = true).fetchSemanticsNodes().size)
                assertEquals(0, compose.onAllNodes(placeholderText, useUnmergedTree = true).fetchSemanticsNodes().size)
                compose.onNode(cardLabel, useUnmergedTree = true).assertIsDisplayed()
                assertEquals(pendingLabel, compose.onNode(cardLabel, useUnmergedTree = true)
                    .fetchSemanticsNode().config[SemanticsProperties.Text].single().text)
                val pendingGlyph = compose.onNode(hasContentDescription(pendingLabel) and
                    hasAnyAncestor(hasTestTag("copilot-response-placeholder"))).fetchSemanticsNode()
                assertTrue(pendingGlyph.boundsInRoot.width > 0f && pendingGlyph.boundsInRoot.height > 0f)
                assertEquals(androidx.compose.ui.semantics.ProgressBarRangeInfo.Indeterminate,
                    pendingGlyph.config[SemanticsProperties.ProgressBarRangeInfo])
                compose.onRoot().captureBottomBar("copilot-answer-pending")
                acknowledge.countDown()
                waitFor { compose.onNodeWithText(progressText).isDisplayed() }
                compose.onNodeWithTag("copilot-response-placeholder").assertDoesNotExist()
                compose.onNodeWithTag("copilot-status-full").assertExists()
                assertTrue(model.state.value.copilot.awaitingStatus)
                finishReply.countDown()
                try {
                    waitFor { model.state.value.let { state ->
                        state.copilot.question == null && state.ensembleBlocks.any { "I check under the bench." in it.content }
                    } }
                } catch (error: ComposeTimeoutException) {
                    val state = model.state.value
                    throw AssertionError("Answer fixture at step ${step.get()} with question=${state.copilot.question != null}, " +
                        "working=${state.copilot.working}, scene blocks=${state.ensembleBlocks.size}", error)
                }
                assertTrue(model.state.value.copilot.awaitingStatus)
                waitFor { compose.onNodeWithTag("copilot-status-full").isDisplayed() }
                compose.onNodeWithTag("copilot-response-placeholder").assertDoesNotExist()
                assertEquals(answerStatus, model.state.value.copilot.status)
                val replyViewport = compose.onNodeWithTag("copilot-status-full-scroll")
                val replyToggle = compose.onNodeWithTag("copilot-status-full-toggle")
                if (frameSpeed != null) {
                    assertEquals(frameSpeed, model.state.value.readingSpeed)
                    framePhase("history-and-trace-during-reply") {
                        fun visit(open: () -> Unit, heading: Int) {
                            assertTrue(model.state.value.copilot.awaitingStatus)
                            open()
                            waitFor { compose.onNode(isDialog()).isDisplayed() }
                            compose.onNode(hasText(label(heading)) and hasAnyAncestor(isDialog())).assertIsDisplayed()
                            compose.onNode(hasTestTag("transcript") and hasAnyAncestor(isDialog()))
                                .performTouchInput { swipe(start = center, end = center.copy(y = height * 0.8f), durationMillis = 350) }
                            compose.onNode(hasContentDescription(label(R.string.close)) and hasAnyAncestor(isDialog())).performClick()
                            waitFor { !compose.onNode(isDialog()).isDisplayed() }
                        }
                        visit({ compose.onNodeWithContentDescription(label(R.string.copilot_history)).performClick() }, R.string.copilot_history)
                        visit({ more(); compose.onNodeWithText(label(R.string.copilot_trace)).performClick() }, R.string.copilot_trace)
                    }
                }
                if (frameSpeed == null) waitFor { compose.onNodeWithText(answerStatus).isDisplayed() }
                else compose.waitUntil(70_000) {
                    failure.get()?.let { throw AssertionError("Copilot fixture failed while revealing the reply", it) }
                    compose.onNodeWithText(answerStatus).isDisplayed()
                }
                fun layoutWithHandoff(): String {
                    val state = model.state.value
                    val pending = copilotRecord().optJSONObject("readiness")?.optJSONArray("pending")?.length() ?: 0
                    return "question=${state.copilot.question != null || state.roomQuestion != null}, " +
                        "rosterActivity=${state.ensembleActivity.size}, awaiting=${state.copilot.awaitingStatus}, " +
                        "waitingForCharacters=${state.copilot.waitingForCharacters}, pendingCharacters=$pending; ${replyLayout()}"
                }
                val fullLayout = layoutWithHandoff()
                // Record both viewport sizes for QA. The dedicated Composer test owns
                // the requirement that the reply overflow and scroll in a compact layout.
                val compactLayout = try {
                    compose.runOnIdle { compactWindow.value = true }
                    compose.waitForIdle()
                    layoutWithHandoff()
                } finally {
                    compose.runOnIdle { compactWindow.value = false }
                }
                val layoutComparison = "Full: $fullLayout\nCompact: $compactLayout"
                Log.i("MiniRPCopilotLayout", layoutComparison)
                val replyHeader = compose.onNodeWithTag("copilot-status-full-header")
                val send = compose.onNodeWithTag("send")
                fun replyControlsVisible() = replyHeader.isDisplayed() && replyToggle.isDisplayed() &&
                    composer.isDisplayed() && send.isDisplayed()
                try {
                    waitFor { replyViewport.isDisplayed() && replyControlsVisible() }
                    assertTrue("The reply controls must stay below the title bar",
                        replyToggle.fetchSemanticsNode().boundsInRoot.top >= minimize.fetchSemanticsNode().boundsInRoot.bottom - 1f)
                    assertTrue(replyViewport.fetchSemanticsNode().boundsInRoot.bottom <= composer.fetchSemanticsNode().boundsInRoot.top)
                    compose.onRoot().captureBottomBar("copilot-handoff-long-reply")
                    framePhase("reply-disclosure") {
                        replyToggle.performClick()
                        waitFor { !replyViewport.isDisplayed() && replyControlsVisible() }
                        replyToggle.performClick()
                        waitFor { replyViewport.isDisplayed() && replyControlsVisible() }
                    }
                } catch (error: AssertionError) {
                    throw AssertionError("Full host reply controls failed.\n$layoutComparison\nCurrent: ${layoutWithHandoff()}", error)
                } catch (error: ComposeTimeoutException) {
                    throw AssertionError("Full host reply controls timed out.\n$layoutComparison\nCurrent: ${layoutWithHandoff()}", error)
                }
                framePhase("pause-and-resume") {
                    compose.onNodeWithContentDescription(label(R.string.room_pause)).performClick()
                    waitFor { model.state.value.roomPaused }
                    compose.onNodeWithContentDescription(label(R.string.room_resume)).performClick()
                    waitFor { !model.state.value.roomPaused }
                }
                assertTrue(model.state.value.copilot.awaitingStatus)
                assertEquals(1L, brynSawHandoff.count)
                allowResume.countDown()
                waitFor { !model.state.value.copilot.awaitingStatus }
                compose.onRoot().captureBottomBar("copilot-ensemble-steer")
                assertEquals(answerStatus, model.state.value.copilot.status)
                assertTrue(!model.state.value.copilot.awaitingStatus)
                assertTrue(compose.onNodeWithTag("copilot-status-full").isDisplayed())

                val normalBounds = minimize.fetchSemanticsNode().boundsInRoot
                val gesture = DirectNavigationEventInput()
                compose.runOnIdle { compose.activity.navigationEventDispatcher.addInput(gesture) }
                fun startBack() = compose.runOnIdle {
                    gesture.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT))
                    gesture.backProgressed(NavigationEvent(progress = 0.42f, swipeEdge = NavigationEvent.EDGE_LEFT))
                }
                try {
                    startBack()
                    waitFor { minimize.fetchSemanticsNode().boundsInRoot.width < normalBounds.width }
                    assertTrue("The return gesture should preview the bridge transcript", bridgeTranscript.isDisplayed())
                    compose.onRoot().captureBottomBar("copilot-predictive-minimize")
                    compose.runOnIdle { gesture.backCancelled() }
                    assertEquals(normalBounds, minimize.fetchSemanticsNode().boundsInRoot)
                    bridgeTranscript.assertDoesNotExist()
                    startBack()
                    compose.runOnIdle { gesture.backCompleted() }
                    waitFor { popup.isDisplayed() && !model.state.value.ensembleCamera }
                    assertFalse(minimizeHint.isDisplayed())
                } finally {
                    compose.runOnIdle { compose.activity.navigationEventDispatcher.removeInput(gesture) }
                }
                waitFor { popup.isDisplayed() && model.state.value.ensembleChatId == bridge && !model.state.value.ensembleCamera }
                popup.performClick()
                waitFor { composer.isDisplayed() && model.state.value.ensembleCamera }
                compose.onRoot().captureBottomBar("copilot-full-reply-resting")
                minimize.performClick()
                waitFor { popup.isDisplayed() && !model.state.value.ensembleCamera }
                popup.performClick()
                waitFor { composer.isDisplayed() && model.state.value.ensembleCamera }
                waitFor { brynSawHandoff.count == 0L && waitingForBryn(copilotRecord()) &&
                    model.state.value.ensembleBlocks.any { adaReply in it.content } }
                if (replyViewport.isDisplayed()) replyToggle.performClick()
                waitFor { !replyViewport.isDisplayed() && compose.onNodeWithText(adaReply).isDisplayed() }
                compose.onRoot().captureBottomBar("copilot-handoff-ada-replies")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment)).performClick()
                compose.onNodeWithText(compose.activity.getString(R.string.choose_files)).performClick()
                waitFor { compose.onNodeWithTag("draft-file").isDisplayed() }
                compose.onRoot().captureBottomBar("copilot-ensemble-attachment")
                composer.performTextInput("Try the bridge")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.send)).performClick()
                try {
                    waitFor { copilotRecord().let { waitingForBryn(it) && it.optString("queued_response_id").isNotEmpty() } }
                } catch (error: ComposeTimeoutException) {
                    val playback = model.state.value
                    val record = copilotRecord()
                    throw AssertionError("Queued input missing while Bryn waits=${waitingForBryn(record)}, " +
                        "queued=${record.optString("queued_response_id").isNotEmpty()}, room question=${playback.roomQuestion != null}, " +
                        "model error=${playback.error}", error)
                }
                val waitingLabel = compose.onNodeWithText(compose.activity.getString(R.string.copilot_waiting_for_characters))
                val respondingLabel = compose.onNodeWithText(compose.activity.getString(R.string.copilot_replying))
                waitFor { model.state.value.copilot.responseQueued && waitingLabel.isDisplayed() }
                assertFalse(model.state.value.copilot.awaitingStatus)
                respondingLabel.assertDoesNotExist()
                assertFalse("Copilot received the message before Bryn's confirmation", copilotReceivedSteer.await(500, TimeUnit.MILLISECONDS))
                compose.onRoot().captureBottomBar("copilot-handoff-waiting-for-bryn")
                compose.mainClock.autoAdvance = false
                try {
                    releaseBryn.countDown()
                    waitFor { copilotReceivedSteer.count == 0L && model.state.value.copilot.replying }
                    compose.mainClock.advanceTimeByFrame()
                    compose.mainClock.advanceTimeByFrame()
                    compose.mainClock.advanceTimeBy(48)
                    waitingLabel.assertExists()
                    respondingLabel.assertExists()
                    compose.onRoot().captureBottomBar("copilot-handoff-status-transition")
                    compose.mainClock.advanceTimeBy(76)
                    compose.onRoot().captureBottomBar("copilot-handoff-status-arriving")
                    compose.mainClock.advanceTimeBy(800)
                } finally {
                    compose.mainClock.autoAdvance = true
                }
                waitFor { respondingLabel.isDisplayed() && !waitingLabel.isDisplayed() }
                compose.onRoot().captureBottomBar("copilot-steer-pending")
                acknowledgeSteer.countDown()
                waitFor { model.state.value.let { state -> state.ensembleCamera && state.ensembleChatId == bridge &&
                    !state.copilot.awaitingStatus && state.ensembleBlocks.any { "I reach the bridge." in it.content }
                } }
                val historyButton = compose.onNodeWithContentDescription(compose.activity.getString(R.string.copilot_history))
                assertTrue(historyButton.fetchSemanticsNode().boundsInRoot.left > width / 2f)
                historyButton.performClick()
                val showingBridge = compose.activity.getString(R.string.copilot_showing, bridgeName)
                val bridgeMarker = compose.onNodeWithText(showingBridge)
                waitFor { bridgeMarker.isDisplayed() }
                val marker = bridgeMarker.fetchSemanticsNode().boundsInRoot
                val markerText = compose.onNodeWithText(showingBridge, useUnmergedTree = true).fetchSemanticsNode().boundsInRoot
                assertEquals(marker.center.x, markerText.center.x, 1f)
                assertTrue(markerText.left > marker.left && markerText.right < marker.right)
                val layouts = mutableListOf<TextLayoutResult>()
                compose.onNodeWithText(showingBridge, useUnmergedTree = true)
                    .performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layouts) }
                assertTrue(layouts.single().isLineEllipsized(0))
                compose.onNodeWithText(compose.activity.getString(R.string.copilot_location, bridgeName)).assertDoesNotExist()
                val rows = runBlocking { model.roomActions.copilotHistory(room, trace = false, before = null) }.getJSONArray("items")
                val history = List(rows.length()) { rows.getJSONObject(it) }
                val labIndex = history.indexOfFirst { it.optString("kind") == "copilot_scene" && it.optString("name") == "Lab" }
                val adaIndex = history.indexOfFirst { it.optJSONObject("block")?.optString("content") == adaReply }
                val bridgeIndex = history.indexOfFirst { it.optString("kind") == "copilot_scene" && it.optString("name") == bridgeName }
                assertTrue(labIndex >= 0 && adaIndex > labIndex && bridgeIndex > adaIndex)
                val checkpoint = history[adaIndex].getJSONObject("block").getString("id")
                val branchTag = "branch-reply:$checkpoint"
                compose.onNode(hasTestTag("transcript") and hasAnyAncestor(isDialog())).performScrollToNode(hasText(adaReply))
                assertTrue(compose.onNodeWithText(adaReply, useUnmergedTree = true).isDisplayed())
                compose.onNode(hasTestTag("transcript") and hasAnyAncestor(isDialog())).performScrollToNode(hasTestTag(branchTag))
                assertTrue(compose.onNode(hasTestTag(branchTag) and hasAnyAncestor(isDialog())).isDisplayed())
                compose.onRoot().captureBottomBar("copilot-history")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.close)).performClick()
                compose.onNodeWithContentDescription(label(R.string.copilot_trace)).assertDoesNotExist()
                shareRoom(R.string.export_save, "copilot-share-save")
                waitFor { saveFile.length() > 0 && !model.state.value.archiveBusy }
                java.util.zip.ZipFile(saveFile).use { assertTrue(it.entries().asSequence().any { entry -> entry.name.endsWith("/$room.json") }) }
                more()
                compose.onNodeWithText(label(R.string.copilot_trace)).performClick()
                val trace = compose.activity.getString(R.string.copilot_trace)
                waitFor { compose.onNodeWithText(trace).isDisplayed() }
                compose.onRoot().captureBottomBar("copilot-trace")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.close)).performClick()
                waitFor { !compose.onNodeWithText(trace).isDisplayed() }
                minimize.performClick()
                waitFor { popup.isDisplayed() && !model.state.value.ensembleCamera }
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.back)).performClick()
                waitFor { compose.onNodeWithText("Lab").isDisplayed() }
                assertTrue(runBlocking { model.send("Ask the room what to do next.", emptyList(), AgentRole.World) })
                waitFor { model.state.value.roomQuestion?.text == gmQuestion && compose.onNodeWithText(gmOption).isDisplayed() }
                assertEquals(1L, gmAnswered.count)
                compose.onNode(isDialog()).assertDoesNotExist()
                compose.onNodeWithTag("copilot-question").fetchSemanticsNode()
                compose.onRoot().captureBottomBar("ensemble-narrator-question-inline")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment)).performClick()
                compose.onNodeWithText(compose.activity.getString(R.string.choose_files)).performClick()
                waitFor { compose.onNodeWithTag("draft-file").isDisplayed() }
                compose.onRoot().captureBottomBar("ensemble-narrator-question-attachment")
                compose.onNodeWithText(gmOption).performClick()
                waitFor { model.state.value.roomQuestion == null && gmAnswered.count == 0L &&
                    !compose.onNodeWithTag("copilot-question").isDisplayed() }
                compose.onNodeWithTag("ensemble-thinking").performSemanticsAction(SemanticsActions.OnClick)
                val debugAda = compose.onNodeWithTag("room-debug:ada")
                waitFor { debugAda.isDisplayed() }
                debugAda.performClick()
                waitFor { composer.isDisplayed() && model.state.value.ensemblePrivateParticipant == "ada" }
                selectedFile.set(diagnostic)
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment)).performClick()
                compose.onNodeWithText(compose.activity.getString(R.string.choose_files)).performClick()
                waitFor { compose.onNodeWithTag("draft-file").isDisplayed() }
                waitFor { popup.fetchSemanticsNode().boundsInRoot.bottom <=
                    compose.onNodeWithTag("composer-card").fetchSemanticsNode().boundsInRoot.top }
                compose.onRoot().captureBottomBar("room-character-debug-attachment")
                compose.onNodeWithTag("send").performTouchInput { click() }
                try {
                    waitFor { !compose.onNodeWithTag("draft-file").isDisplayed() }
                    waitFor { diagnosticDelivered.count == 0L }
                } catch (timeout: ComposeTimeoutException) {
                    val state = model.state.value
                    compose.onRoot().captureBottomBar("room-character-debug-result")
                    throw AssertionError("Debug send did not finish: file still in draft=" +
                        compose.onNodeWithTag("draft-file").isDisplayed() + ", visible messages=" + state.ensembleBlocks.size +
                        ", error=" + (state.replyError?.message ?: state.error), timeout)
                }
                popup.performClick()
                waitFor { model.state.value.ensembleCamera }
                more()
                compose.onNodeWithText(label(R.string.copilot_trace)).performClick()
                waitFor { compose.onNodeWithText(trace).isDisplayed() }
                compose.onNode(hasTestTag("transcript") and hasAnyAncestor(isDialog())).performScrollToNode(hasTestTag(branchTag))
                compose.onNode(hasTestTag(branchTag) and hasAnyAncestor(isDialog())).performClick()
                waitFor { model.state.value.let { it.chatId.isNotEmpty() && it.chatId != room && it.ensembleChatId == lab &&
                    !it.ensembleCamera && it.ensembleBlocks.any { block -> block.content == adaReply && block.version.isNotBlank() } } }
                assertEquals(1, model.state.value.ensembleBlocks.count { it.content == adaReply })
                compose.onRoot().captureBottomBar("copilot-branch-resumed-scene")
            } finally {
                acknowledge.countDown()
                finishReply.countDown()
                allowResume.countDown()
                acknowledgeSteer.countDown()
                releaseBryn.countDown()
                compose.runOnIdle { compose.activity.viewModelStore.clear() }
                scope.cancel()
            }
        }
    }
}
