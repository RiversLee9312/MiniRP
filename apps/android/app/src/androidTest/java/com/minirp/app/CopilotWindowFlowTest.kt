package com.minirp.app

import android.content.ContextWrapper
import android.net.Uri
import android.os.SystemClock
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.material3.Text
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableStateOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.core.app.ActivityOptionsCompat
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.ComposeTimeoutException
import androidx.compose.ui.test.assertIsDisplayed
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
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.CopilotChoice
import com.minirp.app.ui.CopilotChoices
import com.minirp.app.ui.CopilotHistorySheet
import com.minirp.app.ui.CopilotQuestion
import com.minirp.app.ui.CopilotState
import com.minirp.app.ui.CopilotUpdate
import com.minirp.app.ui.MiniRPTheme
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

    @Test
    fun singleChatFollowsRepeatedCopilotPostsAndChatAgentReplies() {
        val app = compose.activity.application
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val preset = UUID.randomUUID().toString()
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json").writeText(
            """{"name":"Coastal walk","agentic_search":false,"copilot":{"enabled":true}}"""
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
                            const db = await api.Library.openDB(await api.Storage.getLibrary("chats"));
                            const tx = db.transaction("chats"); const chats = await tx.store.get("root");
                            await tx.done; await db.close(); const id = chats.chats[0].id;
                            return await api.Communications.chatSend({chat:id, text:${JSONObject.quote(text)}});
                        """.trimIndent()))
                    val delta = when {
                        "updateCopilotStatus" in tools && posts.get() < rounds &&
                            (posts.get() == 0 || reply(posts.get()) in messages) -> post(turn(posts.incrementAndGet()))
                        "chatSend" in tools && "updateCopilotStatus" !in tools && "world-state" !in CodeModeFixture.activeSkills(body) &&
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
                        .put("protocol", "openai").put("url", server.url("/v1").toString())),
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
        compose.onNodeWithTag("copilot-response-placeholder").assertExists()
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
        update("d", "I’ll check the bridge.")
    }

    @Test
    fun ensembleQuestionRevealsTextWithoutMovingItsOptions() {
        val label = "Check under the bench"
        val question = mutableStateOf(CopilotQuestion("fixture", "Where should we look for the missing key?",
            listOf(CopilotChoice(label, "Look between the bench and the wall before opening the cabinet.", 30_000, 30_000)),
            revealMs = 30_000, startedAt = SystemClock.elapsedRealtime()))
        var selected = -1
        compose.setContent {
            MiniRPTheme(darkTheme = false) {
                CopilotChoices(CopilotState(enabled = true, question = question.value), { _, option ->
                    selected = option
                    true
                })
            }
        }
        val option = compose.onNodeWithTag("copilot-choice-0")
        val prompt = compose.onNodeWithTag("copilot-question-text")
        val before = option.fetchSemanticsNode().boundsInRoot
        val partial = prompt.captureToImage().asAndroidBitmap()
        compose.onNodeWithText(label, useUnmergedTree = true).assertExists()
        compose.runOnIdle { question.value = question.value.copy(startedAt = SystemClock.elapsedRealtime() - 30_000) }
        val complete = prompt.captureToImage().asAndroidBitmap()
        assertEquals(before, option.fetchSemanticsNode().boundsInRoot)
        assertFalse(partial.sameAs(complete))
        option.performClick()
        compose.runOnIdle { assertEquals(0, selected) }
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
        compose.setContent {
            MiniRPTheme {
                Box(Modifier.fillMaxSize()) {
                    Column(Modifier.align(Alignment.BottomCenter).fillMaxWidth().heightIn(max = 420.dp)) {
                        CopilotChoices(CopilotState(update = CopilotUpdate("full-test", reply)),
                            answer = { _, _ -> false }, modifier = Modifier.weight(1f, fill = false))
                        Text("Composer remains accessible")
                    }
                }
            }
        }
        val viewport = compose.onNodeWithTag("copilot-status-full-scroll")
        val toggle = compose.onNodeWithTag("copilot-status-full-toggle")
        assertTrue(viewport.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].maxValue() > 0f)
        viewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, 240f) }
        assertTrue(viewport.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].value() > 0f)
        compose.onRoot().captureBottomBar("copilot-full-reply-overflow")
        toggle.performClick()
        compose.waitUntil(5_000) { !viewport.isDisplayed() }
        compose.onNodeWithText("Composer remains accessible").assertExists()
        toggle.performClick()
        compose.waitUntil(5_000) { viewport.isDisplayed() }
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
        val frameSpeed = InstrumentationRegistry.getArguments().getString("copilotFrameSpeed")?.toInt()
        require(frameSpeed == null || frameSpeed in setOf(16, 80))
        fun framePhase(name: String, action: () -> Unit) {
            if (frameSpeed == null) action()
            else profileFrames(application.packageName, "MiniRPCopilotMotion", "speed=$frameSpeed phase=$name", action)
        }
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
            {"name":"Copilot fixture","chat_mode":"ensemble","agentic_search":false,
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
        val routes = listOf(
            "Check the lab" to "Ask Ada to sweep the benches while we keep the door in sight. The crew can stay together, " +
                "and we may find the key without calling attention to ourselves. If the emergency lights come back on, we can still reach the bridge.",
            "Take the service corridor" to "Follow the painted arrows to the bridge. The route keeps us out of sight " +
                "from the main stairwell, but the fire door could lock behind us. Leave a marker so the crew can find a way back.",
            "Use the radio" to "Send a brief call from the doorway and listen for a reply before stepping into the hall. " +
                "A familiar voice could save time, but anyone near the stairwell will know which floor we are on.",
            "Check the emergency exit" to "Look for the red release handle next to the storage cabinet. " +
                "If the exit opens, leave someone by the door while the others check the landing for signs of the missing key.",
            "Wait for the lights" to "Stay near the entrance with Ada and listen for the backup generator. " +
                "Keeping everyone together reduces the risk of getting separated, but the extra time could give whoever took the key a head start.",
        )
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
                    fun call(name: String, args: String) =
                        responsesFixture("copilot_${step.get()}", "fixture",
                            listOf(CodeModeFixture.responseCall("call_${step.get()}", name, JSONObject(args))))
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
                        "world-state" in CodeModeFixture.activeSkills(JSONObject(text)) && "askQuestion" in names -> when {
                            "The player answered your story question." in text -> {
                                check(gmOption in text && "route-notes.txt" in text)
                                gmAnswered.countDown()
                                responsesFixture("gm_answer", "fixture", text = "The signal is sent.")
                            }
                            "call_gm_question" in text -> responsesFixture("gm_waiting", "fixture")
                            "Ask the room what to do next." in text -> {
                                val args = JSONObject().put("question", gmQuestion).put("options",
                                    JSONArray().put(JSONObject().put("label", gmOption))
                                        .put(JSONObject().put("label", "Stay silent")))
                                responsesFixture("gm_question", "fixture",
                                    listOf(CodeModeFixture.responseCall("call_gm_question", "askQuestion", args)))
                            }
                            else -> responsesFixture("gm_quiet", "fixture")
                        }
                        "askQuestion" !in names -> responsesFixture("quiet", "fixture")
                        else -> when (step.getAndIncrement()) {
                            0 -> call("chatJoin", """{"chat":"$lab"}""")
                            1 -> call("updateCopilotStatus", JSONObject().put("text", status).toString())
                            2 -> call("askQuestion", JSONObject().put("question", storyQuestion).put(
                                "options", JSONArray(routes.map { (title, description) ->
                                    JSONObject().put("label", title).put("description", description)
                                }),
                            ).toString())
                            3 -> {
                                check("Look under the bench" in text)
                                check("updateCopilotStatus" in text)
                                check(acknowledge.await(12, TimeUnit.SECONDS))
                                call("updateCopilotStatus", JSONObject().put("text", progressText).put("style", "temporary")
                                    .put("responseId", responseId()).toString())
                            }
                            4 -> {
                                check(finishReply.await(12, TimeUnit.SECONDS))
                                call("updateCopilotStatus", JSONObject().put("text", answerStatus).put("style", "detailed")
                                    .put("responseId", responseId()).toString())
                            }
                            5 -> {
                                call("chatSend", """{"chat":"$lab","text":"I check under the bench.","audience":"scene"}""")
                            }
                            6 -> {
                                val id = responseId()
                                firstBarrier.set(id)
                                check(allowResume.await(if (frameSpeed == null) 35 else 90, TimeUnit.SECONDS))
                                call("resumeRoom", JSONObject().put("responseId", id).toString())
                            }
                            7 -> {
                                copilotReceivedSteer.countDown()
                                check("Try the bridge" in text && "route-notes.txt" in text && adaReply in text)
                                check(releaseBryn.count == 0L)
                                check(acknowledgeSteer.await(12, TimeUnit.SECONDS))
                                call("updateCopilotStatus", JSONObject().put("text", "I’ll head to the bridge.")
                                    .put("responseId", responseId()).toString())
                            }
                            8 -> {
                                call("chatJoin", """{"chat":"$bridge"}""")
                            }
                            9 -> call("chatSend", """{"chat":"$bridge","text":"I reach the bridge.","audience":"scene"}""")
                            10 -> call("resumeRoom", JSONObject().put("responseId", responseId()).toString())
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
                    .put("protocol", "responses").put("url", server.url("/v1").toString())),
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
                compose.setContent { CompositionLocalProvider(LocalActivityResultRegistryOwner provides picker) { MiniRP(model) } }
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
                val option = compose.onNodeWithTag("copilot-choice-0")
                waitFor { model.state.value.ensembleCamera && model.state.value.ensembleChatId == lab &&
                    compose.onNodeWithTag("copilot-question").isDisplayed() }
                val collapse = compose.onNodeWithContentDescription(compose.activity.getString(R.string.collapse))
                val last = compose.onNodeWithTag("copilot-choice-4")
                val questionHeader = compose.onNodeWithTag("copilot-question-header")
                val questionViewport = compose.onNodeWithTag("copilot-question-scroll")
                assertEquals(1, compose.onAllNodesWithText(storyQuestion).fetchSemanticsNodes().size)
                compose.onRoot().captureBottomBar("copilot-long-question")
                waitFor { option.isDisplayed() }
                val card = compose.onNodeWithTag("composer-card")
                val tall = card.fetchSemanticsNode().boundsInRoot
                val optionBounds = option.fetchSemanticsNode().boundsInRoot
                val headerBounds = questionHeader.fetchSemanticsNode().boundsInRoot
                val viewport = questionViewport.fetchSemanticsNode().boundsInRoot
                val titleBounds = compose.onNodeWithTag("copilot-question-text").fetchSemanticsNode().boundsInRoot
                val choiceTitle = compose.onNodeWithText(routes.first().first, useUnmergedTree = true)
                    .fetchSemanticsNode().boundsInRoot
                assertEquals(titleBounds.left, choiceTitle.left, 1f)
                assertEquals(viewport.left - tall.left, tall.right - viewport.right, 1f)
                assertTrue(headerBounds.bottom <= viewport.top)
                assertTrue(optionBounds.top >= tall.top && optionBounds.bottom < composer.fetchSemanticsNode().boundsInRoot.top)
                compose.onRoot().captureBottomBar("copilot-ensemble-question")
                val scroll = questionViewport.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
                assertTrue(scroll.maxValue() > 0f)
                questionViewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, scroll.maxValue() / 2) }
                waitFor { scroll.value() > 0f && scroll.value() < scroll.maxValue() }
                compose.onRoot().captureBottomBar("copilot-long-question-middle")
                questionViewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, scroll.maxValue()) }
                waitFor { scroll.value() >= scroll.maxValue() - 1f }
                val lastNode = last.fetchSemanticsNode()
                assertEquals(lastNode.size.height.toFloat(), lastNode.boundsInRoot.height, 1f)
                assertTrue(lastNode.boundsInRoot.bottom <= viewport.bottom + 1f)
                assertEquals(headerBounds, questionHeader.fetchSemanticsNode().boundsInRoot)
                assertTrue(collapse.isDisplayed())
                assertTrue(composer.isDisplayed())
                compose.onRoot().captureBottomBar("copilot-long-question-last-choice")
                collapse.performClick()
                option.assertDoesNotExist()
                assertTrue(card.fetchSemanticsNode().boundsInRoot.height < tall.height)
                compose.onRoot().captureBottomBar("copilot-ensemble-collapsed")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.expand)).performClick()
                waitFor { last.isDisplayed() }
                composer.performTextInput("Look under the bench")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.send)).performClick()
                waitFor { model.state.value.copilot.awaitingStatus && compose.onNodeWithTag("copilot-status-pending").isDisplayed() }
                waitFor { compose.onNodeWithTag("copilot-response-placeholder").isDisplayed() }
                val placeholder = compose.onNodeWithTag("copilot-response-placeholder").fetchSemanticsNode().boundsInRoot
                val acknowledgement = compose.onNodeWithTag("copilot-activity-label").fetchSemanticsNode().boundsInRoot
                val composerCard = compose.onNodeWithTag("composer-card").fetchSemanticsNode().boundsInRoot
                assertEquals(placeholder.left - composerCard.left, composerCard.right - placeholder.right, 1f)
                assertEquals(composerCard.center.x, acknowledgement.center.x, 1f)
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
                val replyScroll = replyViewport.fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange]
                assertTrue(replyScroll.maxValue() > 0f)
                framePhase("reply-scroll") {
                    replyViewport.performSemanticsAction(SemanticsActions.ScrollBy) { it(0f, replyScroll.maxValue() / 2) }
                    waitFor { replyScroll.value() > 0f && replyScroll.value() < replyScroll.maxValue() }
                }
                assertTrue("The reply controls must stay below the title bar",
                    replyToggle.fetchSemanticsNode().boundsInRoot.top >= minimize.fetchSemanticsNode().boundsInRoot.bottom - 1f)
                compose.onRoot().captureBottomBar("copilot-handoff-long-reply")
                framePhase("reply-disclosure") {
                    replyToggle.performClick()
                    waitFor { !replyViewport.isDisplayed() && composer.isDisplayed() }
                    replyToggle.performClick()
                    waitFor { replyViewport.isDisplayed() }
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
