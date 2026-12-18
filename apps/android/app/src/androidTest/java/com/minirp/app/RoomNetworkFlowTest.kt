package com.minirp.app

import android.content.ContextWrapper
import android.view.KeyEvent
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.enableEdgeToEdge
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.ComposeTimeoutException
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import com.minirp.app.ui.RoomNetwork
import java.net.InetAddress
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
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
import org.junit.Assert.assertEquals
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class RoomNetworkFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test fun singleChatRecoversFromItsNetworkCard() = recover(ensemble = false)

    @Test fun singleRoomWorldPanelShowsAndRetriesItsNetworkCard() = recover(ensemble = false, worldPanel = true)

    @Test fun ensembleWorldPanelStaysAccessibleDuringRoomRecovery() = recover(ensemble = true, worldPanel = true)

    @Test fun copilotRoomShowsEnvActivityAndRecoversInPlace() = recover(ensemble = true)

    private fun recover(ensemble: Boolean, worldPanel: Boolean = false) {
        val application = compose.activity.application
        assumeTrue(application.packageName.endsWith(".qa"))
        val measureStop = worldPanel && InstrumentationRegistry.getArguments().getString("profileWorldStop") == "true"
        compose.runOnIdle {
            compose.activity.enableEdgeToEdge()
            compose.activity.window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(application) { override fun getFilesDir() = directory }
        val preset = UUID.randomUUID().toString()
        val room = UUID.randomUUID().toString()
        val scene = UUID.randomUUID().toString()
        val agent = """{"id":"ada","name":"Ada"}"""
        val group = """{"id":"places","name":"Places","singleThreaded":false}"""
        val config = if (ensemble) """
            {"name":"Recovery fixture","chat_mode":"ensemble","agentic_search":false,
             "copilot":{"enabled":true,"player_prompt":"Look around the lab."},
             "ensemble":{"agents":[$agent],"groups":[$group],"chats":[{"name":"Lab","group":"places","members":["ada"]}]}}
        """.trimIndent() else """{"name":"Recovery fixture","chat_mode":"single","agentic_search":false}"""
        val ensembleState = if (ensemble) ""","ensemble":{"agents":[$agent],"groups":[$group],"opened_characters":["ada"],
            "chats":[{"id":"$scene","name":"Lab","group":"places","members":{"ada":{}},"messages":[],"blocks":[]}]}""" else ""
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json").writeText(config)
        directory.resolve("workspace/conversations/$preset").apply { mkdirs() }.resolve("$room.json").writeText(
            """{"id":"$room","name":"Recovery room","messages":[],"blocks":[]$ensembleState}""")
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val networkAttempts = AtomicInteger()
        val readinessAttempts = AtomicInteger()
        val allowEnvReply = CountDownLatch(1)
        val allowNetworkReply = CountDownLatch(1)
        val prompt = "Check the connection to the observatory."
        val answer = "The observatory connection is back."
        val envStarted = CountDownLatch(1)
        val idleFollowUp = CountDownLatch(1)
        val worldRequestStarted = CountDownLatch(1)
        val finishWorldRequest = CountDownLatch(1)
        val stopPrompt = "Watch the observatory until asked to stop."
        val modelActivity = ConcurrentLinkedQueue<String>()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val text = request.body?.utf8().orEmpty()
                    val names = CodeModeFixture.activeTools(JSONObject(text))
                    val role = when {
                        "WorldState" in CodeModeFixture.activeSkills(JSONObject(text)) -> if ("The room is idle." in text) "env-idle" else "env"
                        "showChat" in names -> if ("fixture-camera" in text) "copilot-continuation" else "copilot-camera"
                        "roomProgress" in names -> "opening"
                        else -> "other"
                    }
                    modelActivity.add(if (prompt in text) "$role:player-input" else role)
                    fun responseId() = Regex("Current responseId: ([0-9a-f-]{36})").findAll(text).last().groupValues[1]
                    return when {
                        measureStop && "WorldState" in CodeModeFixture.activeSkills(JSONObject(text)) && stopPrompt in text -> {
                            worldRequestStarted.countDown()
                            finishWorldRequest.await(20, TimeUnit.SECONDS)
                            responsesFixture("stop-fixture", "fixture", text = "The fixture request has ended.")
                        }
                        "WorldState" in CodeModeFixture.activeSkills(JSONObject(text)) && prompt !in text && "The room is still idle after the previous notification." in text -> {
                            idleFollowUp.countDown()
                            responsesFixture("env-idle-follow-up", "fixture")
                        }
                        "WorldState" in CodeModeFixture.activeSkills(JSONObject(text)) && "The room is idle." in text && prompt !in text -> {
                            envStarted.countDown()
                            allowEnvReply.await(16, TimeUnit.SECONDS)
                            responsesFixture("env-idle", "fixture")
                        }
                        "readyForCopilot" in names -> {
                            val barrier = Regex("barrierId ([0-9a-f-]{36})").find(text)?.groupValues?.get(1).orEmpty()
                            if (readinessAttempts.incrementAndGet() <= 2) responsesFixture("missed-confirmation", "fixture")
                            else responsesFixture("ready", "fixture", listOf(CodeModeFixture.responseCall("ready-fixture", "readyForCopilot",
                                    JSONObject().put("barrierId", barrier))))
                        }
                        "roomProgress" in names -> responsesFixture("opening", "fixture", listOf(
                            CodeModeFixture.responseCall("open", "roomProgress", JSONObject().put("percent", 100))))
                        ensemble && !worldPanel && "resumeRoom" in names && "fixture-recovered-status" in text &&
                            "fixture-recovered-resume" !in text ->
                            responsesFixture("recovered-resume", "fixture", listOf(CodeModeFixture.responseCall(
                                "fixture-recovered-resume", "resumeRoom", JSONObject().put("responseId", responseId()))))
                        prompt in text && answer !in text && when {
                            worldPanel -> "WorldState" in CodeModeFixture.activeSkills(JSONObject(text))
                            ensemble -> "updateCopilotStatus" in names
                            else -> "EnsembleChats" in CodeModeFixture.activeSkills(JSONObject(text))
                        } -> {
                            val attempt = networkAttempts.incrementAndGet()
                            if (attempt <= 11) MockResponse.Builder().code(503).build()
                            else {
                                allowNetworkReply.await(12, TimeUnit.SECONDS)
                                if (ensemble && !worldPanel) responsesFixture("recovered", "fixture", listOf(
                                    CodeModeFixture.responseCall("fixture-recovered-status", "updateCopilotStatus", JSONObject()
                                        .put("text", answer).put("style", "detailed").put("responseId", responseId()))))
                                else responsesFixture("recovered", "fixture", text = answer)
                            }
                        }
                        ensemble && "showChat" in names && "fixture-camera" !in text ->
                            responsesFixture("camera", "fixture", listOf(CodeModeFixture.responseCall("fixture-camera", "showChat",
                                JSONObject().put("chat", scene))))
                        else -> responsesFixture("quiet", "fixture")
                    }
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) { directory.resolve("recovery.preferences_pb") })
            runBlocking {
                preferences.save(JSONArray().put(JSONObject().put("id", "fixture").put("model", "fixture")
                    .put("protocol", "responses").put("url", providerEndpoint(server.url("/v1").toString()))),
                    JSONObject().put("preset", preset).put("preset_home_hint_seen", true).put("preset_chat_hint_seen", true)
                        .put("reading_speed", 80))
            }
            try {
                val model = compose.runOnIdle {
                    ViewModelProvider.create(compose.activity, viewModelFactory {
                        initializer { ChatViewModel(application, workspace, preferences) }
                    })[ChatViewModel::class.java]
                }
                compose.setContent { MiniRP(model) }
                compose.waitUntil(10_000) { model.state.value.ready }
                compose.runOnIdle { model.chooseChat(preset, room) }
                if (ensemble) {
                    val minimize = compose.onNodeWithContentDescription(compose.activity.getString(R.string.copilot_minimize))
                    compose.waitUntil(12_000) { minimize.isDisplayed() && model.state.value.ensembleCamera }
                    if (worldPanel) minimize.performClick()
                }
                if (ensemble && !worldPanel) {
                    if (!envStarted.await(12, TimeUnit.SECONDS))
                        throw AssertionError("EnvAgent did not start an idle turn. Model activity: ${modelActivity.take(12)}")
                    val advancing = compose.onNodeWithText(compose.activity.getString(R.string.room_story_advancing))
                    compose.waitUntil(8_000) { advancing.isDisplayed() }
                    compose.onRoot().captureBottomBar("copilot-env-activity")
                    allowEnvReply.countDown()
                    compose.waitUntil(8_000) { idleFollowUp.count == 0L }
                }
                if (worldPanel) {
                    allowEnvReply.countDown()
                    val more = compose.onNodeWithContentDescription(compose.activity.getString(R.string.more_options))
                    compose.waitUntil(10_000) {
                        model.state.value.chatId == room && !model.state.value.ensembleCamera && more.isDisplayed() &&
                            (!ensemble || compose.onNodeWithTag("copilot-window").isDisplayed())
                    }
                    more.performClick()
                    compose.onNodeWithText(compose.activity.getString(R.string.world)).performClick()
                    compose.waitUntil(5_000) { !more.isDisplayed() }
                }
                val composer = compose.onNodeWithTag("composer")
                compose.waitUntil(10_000) { composer.isDisplayed() }
                composer.performTextInput(prompt)
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.send)).performClick()
                if (compose.runOnIdle {
                    ViewCompat.getRootWindowInsets(compose.activity.window.decorView)
                        ?.isVisible(WindowInsetsCompat.Type.ime()) == true
                }) InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
                val roomScreen = ensemble && !worldPanel
                val recovery = compose.onNodeWithTag(if (roomScreen) "room-network-screen" else "chat-network-card")
                val retry = compose.onNodeWithTag("retry-room-network")
                try {
                    compose.waitUntil(50_000) { model.state.value.roomNetwork == RoomNetwork.Disconnected && retry.isDisplayed() }
                } catch (error: ComposeTimeoutException) {
                    throw AssertionError("Recovery did not appear with ${networkAttempts.get()} provider failures, " +
                        "network=${model.state.value.roomNetwork}, retry=${retry.isDisplayed()}, " +
                        "model activity=${modelActivity.toList().takeLast(16)}", error)
                }
                recovery.assertIsDisplayed()
                if (worldPanel) {
                    compose.onNodeWithTag("room-network-screen").assertDoesNotExist()
                    compose.onNodeWithText(compose.activity.getString(R.string.running)).assertDoesNotExist()
                    if (ensemble) compose.onNodeWithText(compose.activity.getString(R.string.room_network_paused)).assertIsDisplayed()
                }
                assertEquals(11, networkAttempts.get())
                if (roomScreen) compose.onNode(isDialog()).captureBottomBar("room-network-disconnected")
                else compose.onRoot().captureBottomBar(if (worldPanel) "world-network-card" else "single-network-card")
                retry.performClick()
                compose.waitUntil(5_000) { model.state.value.roomNetwork == RoomNetwork.Reconnecting }
                retry.assertIsNotEnabled()
                if (roomScreen) compose.onNode(isDialog()).captureBottomBar("room-network-reconnecting")
                allowNetworkReply.countDown()
                compose.waitUntil(10_000) { model.state.value.roomNetwork == RoomNetwork.Connected && !recovery.isDisplayed() }
                compose.waitUntil(8_000) { compose.onNodeWithText(answer).isDisplayed() }
                assertEquals(room, model.state.value.chatId)
                assertEquals(12, networkAttempts.get())
                if (roomScreen) assertEquals(scene, model.state.value.ensembleChatId)
                compose.onRoot().captureBottomBar(when {
                    worldPanel -> "world-network-resumed"
                    roomScreen -> "room-network-resumed"
                    else -> "single-network-resumed"
                })
                if (measureStop) {
                    composer.performTextInput(stopPrompt)
                    compose.onNodeWithContentDescription(compose.activity.getString(R.string.send)).performClick()
                    val stop = compose.onNodeWithContentDescription(compose.activity.getString(R.string.stop))
                    compose.waitUntil(12_000) { worldRequestStarted.count == 0L && stop.isDisplayed() }
                    profileFrames(application.packageName, "MiniRPCopilotMotion", "phase=world-agent-stop") {
                        stop.performClick()
                        compose.waitUntil(5_000) { !model.state.value.isGenerating(AgentRole.World) && !stop.isDisplayed() }
                    }
                    finishWorldRequest.countDown()
                }
                if (roomScreen) {
                    val retryReadiness = compose.onNodeWithTag("retry-copilot-readiness")
                    try {
                        compose.waitUntil(12_000) { model.state.value.copilot.waitingForCharacters && retryReadiness.isDisplayed() }
                    } catch (error: ComposeTimeoutException) {
                        throw AssertionError(
                            "Readiness attempts=${readinessAttempts.get()}, waiting=${model.state.value.copilot.waitingForCharacters}, " +
                                "retryVisible=${retryReadiness.isDisplayed()}, fixture model activity=${modelActivity.toList()}",
                            error,
                        )
                    }
                    assertEquals(2, readinessAttempts.get())
                    compose.onRoot().captureBottomBar("copilot-character-readiness-retry")
                    retryReadiness.performClick()
                    compose.waitUntil(12_000) {
                        readinessAttempts.get() >= 3 && !model.state.value.copilot.waitingForCharacters && !retryReadiness.isDisplayed()
                    }
                }
            } finally {
                allowEnvReply.countDown()
                allowNetworkReply.countDown()
                finishWorldRequest.countDown()
                scope.cancel()
            }
        }
    }
}
