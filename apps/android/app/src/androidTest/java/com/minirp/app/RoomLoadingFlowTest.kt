package com.minirp.app

import android.content.ContextWrapper
import android.graphics.Bitmap
import android.graphics.Paint
import android.view.View
import android.view.WindowManager
import androidx.activity.enableEdgeToEdge
import androidx.activity.ComponentActivity
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import androidx.core.content.res.ResourcesCompat
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.io.ByteArrayOutputStream
import java.io.File
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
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
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

// Local Android QA can package the last built native core while compiling the current Kotlin tests.
internal fun fixtureChatDirectory(code: String, write: Boolean = false): JSONObject {
    val scope = if (write) "manage" else "directory"
    val open = if (write) "legacy ? api.Library.transform(url) : api.Library.modify(url)" else "api.Library.read(url)"
    return JSONObject().put("code", """
        const legacy = typeof api.Storage.getLibraryAssetURL !== "function";
        const url = legacy ? await api.Storage.getLibrary("chats")
            : await api.Storage.getLibraryAssetURL("chats", {view:"$scope"});
        await using db = await ($open);
        const selected = legacy ? null : Selector.where(Selector.key().eq("root")).select(db.tables.chats);
        const doc = legacy ? await db.get("chats", "root") : (await selected.result())[0];
        $code
    """.trimIndent())
}

class RoomLoadingFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun newRoomWaitsForConcurrentPreparationAndEachCharacterOpening() = runRoom(usePluginProgress = false)

    @Test
    fun pluginProgressTracksTheDeclaredWeightsThroughRoomOpening() = runRoom(usePluginProgress = true)

    private fun runRoom(usePluginProgress: Boolean) {
        val application = compose.activity.application
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(application) {
            override fun getFilesDir() = directory
        }
        val preset = UUID.randomUUID().toString()
        val first = "Navigation lights drift past the window."
        val second = "The next shift checks the gate."
        val publicInput = "Check the movement outside."
        val privateInput = "Please confirm the motion outside the story."
        val archiveInput = "Archive the lab after the crew leaves."
        val stopInput = "Ask Bryn to stop."
        val startInput = "Ask Bryn to start."
        val inspectInput = "Inspect the availability of the crew."
        val coordinateInput = "Ask Bryn about the equipment."
        val agentRequest = "EnvAgent asks Bryn to check the equipment."
        val agentReply = "Bryn reports that the equipment is ready."
        val resumedInput = "Check the bridge instruments after returning."
        val activationNote = "The new shift is now on watch."
        val traceReason = "Checking the station readings."
        val backgroundUrl = if (usePluginProgress) "minirp://assets/test.loadingfixture/station" else ""
        directory.resolve("workspace").writePresetLibrary(preset, """
            {"name":"Station", "chat_mode":"ensemble", "search_enabled":false,
             "appearance":{"background_url":"$backgroundUrl"},
             "chat_agent":{"greeting_system_message":"Open the watch in both scenes."}, "ensemble":{
             "agents":[{"id":"ada", "name":"Ada"},{"id":"bryn", "name":"Bryn"}],
             "chats":[{"name":"Bridge", "members":["ada","bryn"]},{"name":"Lab", "members":["bryn"]}],
             "direct_messages_in_story":false,
             "loading_messages":["$first","$second"]}}
        """.trimIndent())
        if (usePluginProgress) writeProgressPlugin(directory.resolve("workspace"), preset)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val requests = AtomicInteger()
        val failure = AtomicReference<Throwable>()
        val adaReady = CountDownLatch(1)
        val brynReady = CountDownLatch(1)
        val brynStarted = CountDownLatch(1)
        val labOpening = CountDownLatch(1)
        val publicReply = CountDownLatch(1)
        val openingCount = AtomicInteger()
        val labScene = AtomicReference<String>()
        val brynAvailability = AtomicReference<String>()
        val confirmations = AtomicInteger()
        val receivedAgentReply = AtomicBoolean()
        val lastFixtureRequest = AtomicReference("")
        val resumedRequest = AtomicBoolean()
        val resumedCharacterRequest = AtomicBoolean()
        val resumedReplyCall = AtomicBoolean()
        val resumedReplyCallId = AtomicReference("")
        val resumedReplyReceipt = AtomicBoolean()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val order = requests.incrementAndGet()
                    val names = CodeModeFixture.activeTools(body)
                    val messages = body.getJSONArray("messages")
                    val prompt = messages.toString()
                    val last = messages.getJSONObject(messages.length() - 1)
                    val scene = Regex("The triggering chat is (Bridge|Lab) \\(([0-9a-f-]+)\\)")
                    val direct = Regex("The triggering chat is Bryn \\(([0-9a-f-]+)\\)")
                    val entries = (0 until messages.length()).map(messages::getJSONObject)
                    val inbox = entries.drop(entries.indexOfLast { it.optString("content").startsWith("Process the messages in your inbox.") } + 1)
                        .joinToString("\n") { it.optString("content") }
                    if (resumedInput in inbox) {
                        resumedRequest.set(true)
                        if ("Your character is Bryn" in prompt) resumedCharacterRequest.set(true)
                    }
                    if (resumedReplyCall.get() && last.optString("tool_call_id") == resumedReplyCallId.get())
                        resumedReplyReceipt.set(true)
                    fun post(chat: String, text: String): String = JSONObject()
                        .put("name", "chatSend").put("arguments", JSONObject()
                            .put("chat", chat).put("text", text).toString()).toString()
                    fun tool(name: String, args: JSONObject = JSONObject()) = JSONObject()
                        .put("name", name).put("arguments", args.toString()).toString()
                    fun progress(points: Int) = tool("roomProgress", JSONObject().put(if (usePluginProgress) "progress" else "percent", points))
                    var reasoning = ""
                    val call = when {
                        "WorldState" in CodeModeFixture.activeSkills(body) && agentReply in last.optString("content") -> {
                            receivedAgentReply.set(true)
                            null
                        }
                        "disableChatAgent" in names && last.getString("role") == "tool" -> {
                            val result = JSONObject(last.getString("content"))
                            when (last.getString("tool_call_id").substringBefore(':')) {
                                "disableChatAgent", "enableChatAgent" -> assertTrue(result.getBoolean("accepted"))
                                "inspect_chats" -> {
                                    val agents = result.getJSONArray("agents")
                                    val bryn = (0 until agents.length()).map(agents::getJSONObject)
                                        .single { it.getString("id") == "bryn" }
                                    brynAvailability.set(bryn.getString("lifecycle"))
                                }
                            }
                            null
                        }
                        "disableChatAgent" in names && stopInput in last.optString("content") ->
                            tool("disableChatAgent", JSONObject().put("participant", "bryn"))
                        "enableChatAgent" in names && startInput in last.optString("content") ->
                            tool("enableChatAgent", JSONObject().put("participant", "bryn").put("message", activationNote))
                        "EnsembleManagement" in CodeModeFixture.activeSkills(body) && inspectInput in last.optString("content") -> tool("inspect_chats")
                        "WorldState" in CodeModeFixture.activeSkills(body) && coordinateInput in last.optString("content") ->
                            tool("sendMessage", JSONObject().put("to", "bryn").put("text", agentRequest))
                        "EnsembleManagement" in CodeModeFixture.activeSkills(body) && archiveInput in prompt -> {
                            if (last.getString("role") == "tool") null
                            else JSONObject().put("name", "delete_ensemble_chat")
                                .put("arguments", JSONObject().put("chat", checkNotNull(labScene.get())).toString())
                                .toString()
                        }
                        "confirmChatAgentStopped" in names -> {
                            assertTrue("Pending replies: []" in prompt)
                            confirmations.incrementAndGet()
                            tool("confirmChatAgentStopped")
                        }
                        "confirmChatAgentEnabled" in names -> {
                            assertTrue("no queued replies" in prompt)
                            assertTrue(activationNote !in prompt)
                            confirmations.incrementAndGet()
                            tool("confirmChatAgentEnabled")
                        }
                        resumedInput in inbox -> {
                            if (last.getString("role") == "tool" || "Your character is Bryn" !in prompt) null
                            else {
                                assertTrue(activationNote in prompt)
                                val conversation = checkNotNull(scene.findAll(prompt).lastOrNull())
                                resumedReplyCallId.set("chatSend:$order")
                                resumedReplyCall.set(true)
                                post(conversation.groupValues[2], "Bryn confirmed the new shift.")
                            }
                        }
                        "roomProgress" in names -> {
                            assertTrue("This is your room opening." in prompt)
                            assertTrue("Report full progress only after you finish the opening." in prompt)
                            assertTrue("room_ready" !in names)
                            val name = if ("Your character is Ada" in prompt) "Ada" else "Bryn"
                            val desired = if (name == "Ada") "Bridge" else "Lab"
                            val maximum = if (!usePluginProgress) 100 else if (name == "Ada") 7 else 10
                            val field = if (usePluginProgress) "progress" else "percent"
                            when (last.optString("tool_call_id").substringBefore(':')) {
                                "" -> {
                                    val code = "const info = await api.Skills.inspect('RoomLoading'); " +
                                        "return info.actions.roomProgress.argTypes.properties.$field.maximum;"
                                    tool("exec", JSONObject().put("code", code))
                                }
                                "exec" -> {
                                    assertEquals(maximum, last.getString("content").toInt())
                                    if (name == "Ada") {
                                        assertTrue(brynStarted.await(10, TimeUnit.SECONDS))
                                        progress(if (usePluginProgress) 3 else 50)
                                    } else {
                                        brynStarted.countDown()
                                        assertTrue(brynReady.await(15, TimeUnit.SECONDS))
                                        openingCount.incrementAndGet()
                                        tool("my_chats")
                                    }
                                }
                                "my_chats" -> {
                                    val chats = JSONArray(last.getString("content"))
                                    val chat = (0 until chats.length()).map(chats::getJSONObject)
                                        .single { it.getString("name") == desired }
                                    if (desired == "Lab") {
                                        labScene.set(chat.getString("id"))
                                        assertTrue(labOpening.await(15, TimeUnit.SECONDS))
                                    }
                                    post(chat.getString("id"), "$name opened the $desired.")
                                }
                                "chatSend" -> progress(maximum)
                                else -> {
                                    assertTrue(adaReady.await(15, TimeUnit.SECONDS))
                                    openingCount.incrementAndGet()
                                    tool("my_chats")
                                }
                            }
                        }
                        last.getString("role") == "tool" -> null
                        privateInput in inbox -> {
                            val notice = (0 until messages.length()).map { messages.getJSONObject(it) }
                                .single { privateInput in it.optString("content") }
                            assertEquals("system", notice.getString("role"))
                            assertTrue(notice.getString("content").contains("\"group\":\"private:messages\""))
                            assertTrue(notice.getString("content").contains("\"visibility\":\"out_of_character\""))
                            assertTrue(publicInput in prompt)
                            val conversation = checkNotNull(direct.findAll(prompt).lastOrNull())
                            post(conversation.groupValues[1], "Private confirmation.")
                        }
                        publicInput in inbox -> {
                            assertTrue(publicReply.await(15, TimeUnit.SECONDS))
                            reasoning = traceReason
                            val conversation = checkNotNull(scene.findAll(prompt).lastOrNull())
                            post(conversation.groupValues[2], "Public confirmation.")
                        }
                        agentRequest in inbox ->
                            tool("sendMessage", JSONObject().put("to", "EnvAgent").put("text", agentReply))
                        else -> null
                    }
                    val delta = when {
                        call != null -> {
                            val function = JSONObject(call)
                            val name = function.getString("name")
                            val args = JSONObject(function.getString("arguments"))
                            val directoryCall = when (name) {
                                "my_chats" -> fixtureChatDirectory("return doc.chats;")
                                "inspect_chats" -> fixtureChatDirectory("return doc.directory;")
                                "delete_ensemble_chat" -> fixtureChatDirectory("""
                                    doc.directory.chats = doc.directory.chats.filter(chat => chat.id !== ${JSONObject.quote(args.getString("chat"))});
                                    if (legacy) await db.put("chats", doc, "root");
                                    else await Transform.set(Selector.value(), doc).apply(selected);
                                    await db.finish();
                                    return {updated:true};
                                """.trimIndent(), write = true)
                                else -> null
                            }
                            CodeModeFixture.delta("$name:$order", if (directoryCall == null) name else "exec", directoryCall ?: args)
                                .put("reasoning_content", reasoning).toString()
                        }
                        else -> "{}"
                    }
                    lastFixtureRequest.set("request $order, tool=${call?.let(::JSONObject)?.optString("name")}, " +
                        "private=${privateInput in inbox}, agentRequest=${agentRequest in inbox}, agentReply=${agentReply in prompt}")
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("""data: {"choices":[{"delta":$delta}]}""" + "\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).build()
                }
            }
            server.start()
            try {
                val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
                    directory.resolve("room-loading.preferences_pb")
                })
                runBlocking {
                    preferences.save(
                        JSONArray().put(JSONObject().put("id", "fixture").put("model", "fixture")
                            .put("protocol", "openai").put("url", providerEndpoint(server.url("/v1").toString()))),
                        JSONObject().put("preset", preset).put("preset_home_hint_seen", true).put("professional_mode", true),
                    )
                }
                val model = compose.runOnIdle {
                    ViewModelProvider.create(compose.activity, viewModelFactory {
                        initializer { ChatViewModel(application, workspace, preferences) }
                    })[ChatViewModel::class.java]
                }
                compose.activityRule.scenario.onActivity {
                    it.enableEdgeToEdge()
                    it.window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
                }
                compose.setContent { MiniRP(model) }
                fun waitFor(condition: () -> Boolean) {
                    try {
                        compose.waitUntil(12_000) {
                            failure.get()?.let { throw AssertionError("Room model fixture failed", it) }
                            condition()
                        }
                    } catch (timeout: androidx.compose.ui.test.ComposeTimeoutException) {
                        throw AssertionError("${lastFixtureRequest.get()}; error=${model.state.value.error}; reply=${model.state.value.replyError}", timeout)
                    }
                }
                val newRoom = compose.onNodeWithText(compose.activity.getString(R.string.new_room))
                waitFor { model.state.value.preset == preset && newRoom.isDisplayed() }
                newRoom.performClick()
                waitFor {
                    model.state.value.roomLoading?.let {
                        it.declaredProgress == usePluginProgress && it.progress == (if (usePluginProgress) 3f / 17f else 0.25f)
                    } == true
                }
                val bridge = compose.onNodeWithText("Bridge")
                bridge.assertDoesNotExist()
                compose.onNodeWithText("0/2").assertDoesNotExist()
                waitFor { compose.onNodeWithContentDescription(second).isDisplayed() }
                val opening = if (usePluginProgress) "room-opening-weighted" else "room-opening-default"
                compose.onNode(isDialog()).captureBottomBar("$opening-preparing")
                adaReady.countDown()
                waitFor { model.state.value.roomLoading?.ready == 1 }
                bridge.assertDoesNotExist()
                compose.onNodeWithText("1/2").assertDoesNotExist()
                compose.onNode(isDialog()).captureBottomBar("$opening-member-ready")
                brynReady.countDown()
                val openingProgress = if (usePluginProgress) 7f / 17f else 0.5f
                waitFor {
                    model.state.value.roomLoading?.progress == openingProgress && openingCount.get() == 2
                }
                compose.onNode(SemanticsMatcher.expectValue(SemanticsProperties.ProgressBarRangeInfo,
                    ProgressBarRangeInfo(openingProgress, 0f..1f))).assertIsDisplayed()
                bridge.assertDoesNotExist()
                compose.onNode(isDialog()).captureBottomBar("$opening-scenes-opening")
                labOpening.countDown()
                waitFor { model.state.value.roomLoading == null && bridge.isDisplayed() }
                val backdrop = compose.onNodeWithTag("preset-background")
                if (usePluginProgress) waitFor { backdrop.isDisplayed() } else backdrop.assertDoesNotExist()
                compose.onRoot().captureBottomBar("$opening-ready")
                compose.onNodeWithText("Lab").performClick()
                waitFor {
                    compose.onNodeWithText("Bryn opened the Lab.").isDisplayed() &&
                        compose.onNodeWithTag("composer").isDisplayed()
                }
                if (usePluginProgress) {
                    waitFor { backdrop.isDisplayed() }
                    for (agent in listOf(R.string.world, R.string.preset)) {
                        compose.onNodeWithContentDescription(compose.activity.getString(R.string.more_options)).performClick()
                        compose.onNodeWithText(compose.activity.getString(agent)).performClick()
                        waitFor { compose.onNodeWithTag("agent-page").isDisplayed() && !backdrop.isDisplayed() }
                        compose.onNodeWithTag("composer").assertIsDisplayed()
                        compose.onNodeWithContentDescription(compose.activity.getString(R.string.back)).performClick()
                        waitFor { backdrop.isDisplayed() && compose.onNodeWithText("Bryn opened the Lab.").isDisplayed() }
                    }
                }
                assertEquals(2, openingCount.get())
                val composer = compose.onNodeWithTag("composer")
                val send = compose.onNodeWithTag("send")
                composer.performTextInput(publicInput)
                send.performClick()
                val thinking = compose.onNodeWithText(compose.activity.getString(R.string.ensemble_member_thinking, "Bryn"))
                waitFor { thinking.isDisplayed() }
                compose.onNodeWithText(traceReason).assertDoesNotExist()
                publicReply.countDown()
                waitFor { compose.onNodeWithText("Public confirmation.").isDisplayed() && !thinking.isDisplayed() }
                compose.onNodeWithText(traceReason).assertDoesNotExist()

                val back = compose.onNodeWithContentDescription(compose.activity.getString(R.string.back))
                back.performClick()
                val roster = compose.onNodeWithTag("ensemble-thinking")
                waitFor { roster.isDisplayed() }
                val location = roster.fetchSemanticsNode().boundsInRoot.center
                val center = compose.onRoot().fetchSemanticsNode().boundsInRoot.center
                assertTrue(location.y > center.y && kotlin.math.abs(location.x - center.x) <= 1f)
                roster.performClick()
                val member = compose.onNodeWithTag("room-debug:bryn")
                waitFor { member.isDisplayed() }
                member.performClick()
                waitFor { model.state.value.ensemblePrivateParticipant == "bryn" && composer.isDisplayed() }
                member.assertDoesNotExist()
                waitFor { compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment)).isDisplayed() }
                compose.onNodeWithText("Public confirmation.").assertDoesNotExist()
                composer.performTextInput(privateInput)
                send.performClick()
                val privateReply = compose.onNodeWithText("Private confirmation.")
                waitFor { privateReply.isDisplayed() }

                compose.onNodeWithContentDescription(compose.activity.getString(R.string.ensemble_member_trace)).performClick()
                waitFor { compose.onNodeWithText(traceReason).isDisplayed() }
                if (usePluginProgress) compose.onRoot().captureBottomBar("room-private-agent-trace")
                back.performClick()
                waitFor { privateReply.isDisplayed() && composer.isDisplayed() }
                member.assertDoesNotExist()

                back.performClick()
                waitFor { roster.isDisplayed() && model.state.value.ensemblePrivateParticipant.isBlank() }
                roster.performClick()
                member.performClick()
                waitFor { privateReply.isDisplayed() && model.state.value.ensemblePrivateParticipant == "bryn" }
                if (usePluginProgress) {
                    val input = DirectNavigationEventInput()
                    compose.runOnIdle { compose.activity.navigationEventDispatcher.addInput(input) }
                    fun startBackGesture() = compose.runOnIdle {
                        input.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT))
                        input.backProgressed(NavigationEvent(progress = 0.4f, swipeEdge = NavigationEvent.EDGE_LEFT))
                    }
                    try {
                        startBackGesture()
                        waitFor { bridge.isDisplayed() }
                        compose.runOnIdle { input.backCancelled() }
                        waitFor { privateReply.isDisplayed() && !bridge.isDisplayed() }
                        member.assertDoesNotExist()
                        startBackGesture()
                        waitFor { bridge.isDisplayed() }
                        compose.runOnIdle { input.backCompleted() }
                        waitFor { roster.isDisplayed() && bridge.isDisplayed() && model.state.value.ensemblePrivateParticipant.isBlank() }
                    } finally {
                        compose.runOnIdle { compose.activity.navigationEventDispatcher.removeInput(input) }
                    }
                } else {
                    compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
                    waitFor { roster.isDisplayed() && bridge.isDisplayed() && model.state.value.ensemblePrivateParticipant.isBlank() }
                }
                member.assertDoesNotExist()
                if (usePluginProgress) {
                    assertTrue(runBlocking { model.send(coordinateInput, emptyList(), AgentRole.World) })
                    waitFor { receivedAgentReply.get() && !model.state.value.busy }
                    val lab = compose.onNodeWithText("Lab")
                    lab.performClick()
                    waitFor { composer.isDisplayed() }
                    assertTrue(runBlocking { model.send(archiveInput, emptyList(), AgentRole.World) })
                    waitFor { !composer.isDisplayed() && bridge.isDisplayed() && !lab.isDisplayed() }
                    compose.onNodeWithContentDescription(compose.activity.getString(R.string.more_options)).performClick()
                    val archiveTitle = compose.onNodeWithText(compose.activity.getString(R.string.ensemble_archived_chats))
                    val symbols = Paint().apply {
                        typeface = ResourcesCompat.getFont(compose.activity, R.font.material_symbols_rounded)
                    }
                    val names = androidx.test.platform.app.InstrumentationRegistry.getArguments()
                        .getString("materialSymbols").orEmpty().split(',').filter(String::isNotBlank)
                    for (name in names.ifEmpty { listOf("archive", "groups", "reply") }) {
                        assertTrue("Missing Material Symbol: $name", symbols.hasGlyph(name))
                    }
                    archiveTitle.performClick()
                    waitFor { archiveTitle.isDisplayed() && lab.isDisplayed() }
                    compose.onNode(isDialog()).captureBottomBar("room-archived-chats")
                    lab.performClick()
                    val savedMessage = compose.onNodeWithText("Public confirmation.")
                    waitFor { savedMessage.isDisplayed() }
                    composer.assertDoesNotExist()
                    compose.onRoot().captureBottomBar("room-archived-history")
                    back.performClick()
                    waitFor { archiveTitle.isDisplayed() && lab.isDisplayed() }
                    lab.performClick()
                    waitFor { savedMessage.isDisplayed() }
                    compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
                    waitFor { archiveTitle.isDisplayed() && lab.isDisplayed() }
                    compose.onNodeWithContentDescription(compose.activity.getString(R.string.close)).performClick()
                    waitFor { bridge.isDisplayed() && !lab.isDisplayed() }

                    fun requestLifecycle(input: String, state: String, confirmationCount: Int) {
                        assertTrue(runBlocking { model.send(input, emptyList(), AgentRole.World) })
                        waitFor { confirmations.get() == confirmationCount && !model.state.value.busy }
                        repeat(5) {
                            brynAvailability.set(null)
                            assertTrue(runBlocking { model.send(inspectInput, emptyList(), AgentRole.World) })
                            waitFor { brynAvailability.get() != null && !model.state.value.busy }
                            if (brynAvailability.get() == state) return
                        }
                        assertEquals(state, brynAvailability.get())
                    }
                    requestLifecycle(stopInput, "disabled", 1)
                    requestLifecycle(startInput, "enabled", 2)
                    bridge.performClick()
                    waitFor { composer.isDisplayed() }
                    composer.performTextInput(resumedInput)
                    val requestBeforeSubmit = requests.get()
                    send.performClick()
                    var inputObserved = false
                    var replyObserved = false
                    var activityObserved = false
                    try {
                        waitFor {
                            val state = model.state.value
                            val blocks = state.blocks + state.ensembleBlocks
                            val recent = state.ensembleChats.orEmpty().flatMap { it.recentMessages }
                            inputObserved = inputObserved || blocks.any { it.user && it.content == resumedInput } ||
                                recent.any { it.mine && it.content == resumedInput }
                            replyObserved = replyObserved || blocks.any { it.content == "Bryn confirmed the new shift." } ||
                                recent.any { it.content == "Bryn confirmed the new shift." }
                            activityObserved = activityObserved || state.ensembleActivity.isNotEmpty()
                            compose.onNodeWithText("Bryn confirmed the new shift.").isDisplayed()
                        }
                    } catch (error: AssertionError) {
                        val state = model.state.value
                        throw AssertionError("Resumed turn stages: inputObserved=$inputObserved, " +
                            "activityObserved=$activityObserved, requestsAfterSubmit=${requests.get() - requestBeforeSubmit}, " +
                            "inputInModelInbox=${resumedRequest.get()}, characterRequest=${resumedCharacterRequest.get()}, " +
                            "replyCall=${resumedReplyCall.get()}, replyReceipt=${resumedReplyReceipt.get()}, " +
                            "replyInState=$replyObserved, paused=${state.roomPaused}, busy=${state.busy}, " +
                            "submitting=${state.submitting != null}, uiReplyVisible=false", error)
                    }
                }
            } finally {
                adaReady.countDown()
                brynReady.countDown()
                labOpening.countDown()
                publicReply.countDown()
                compose.runOnIdle { compose.activity.viewModelStore.clear() }
                scope.cancel()
            }
        }
    }

    private fun writeProgressPlugin(workspace: File, preset: String) {
        val pixels = Bitmap.createBitmap(32, 32, Bitmap.Config.ARGB_8888)
        pixels.eraseColor(android.graphics.Color.BLUE)
        val background = ByteArrayOutputStream().apply { pixels.compress(Bitmap.CompressFormat.PNG, 100, this) }
        pixels.recycle()
        val files = mapOf(
            "index.js" to "globalThis.handlers = {};".toByteArray(),
            "station.png" to background.toByteArray(),
            "manifest.library" to fixtureManifest(workspace, """
                {"id":"loading-fixture","packageName":"test.loadingfixture","name":"Loading fixture",
                 "apiVersion":2,"entry":"index.js","presetId":"$preset","roomLoading":{"progress":{"ada":7,"bryn":10}},
                 "assets":[{"id":"station","type":"file","path":"station.png","mimeType":"image/png"}]}
            """.trimIndent()),
        )
        writeSignedPlugin(workspace, preset, "loading-fixture", files)
    }
}
