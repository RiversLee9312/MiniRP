package com.minirp.app

import android.content.ContextWrapper
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onRoot
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.net.InetAddress
import java.util.UUID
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
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class EnvNarratorFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun configuredNarratorAppearsInTheLiveChatAndAfterReload() {
        val application = compose.activity.application
        assumeTrue(application.packageName.endsWith(".qa"))
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(application) { override fun getFilesDir() = directory }
        val preset = UUID.randomUUID().toString()
        val room = UUID.randomUUID().toString()
        val identity = "Game Narrator"
        val announcement = "The tower bell rings."
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json").writeText("""
            {"name":"Narrator fixture","chat_mode":"tabletop","agentic_search":false,"env_agent":{"chat_identity":"$identity"}}
        """.trimIndent())
        directory.resolve("workspace/conversations/$preset").apply { mkdirs() }.resolve("$room.json")
            .writeText("""{"id":"$room","name":"Game room","messages":[],"blocks":[]}""")
        val failure = AtomicReference<Throwable>()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val tools = body.optJSONArray("tools") ?: JSONArray()
                    val names = (0 until tools.length()).map { tools.getJSONObject(it).getString("name") }
                    val input = body.getJSONArray("input")
                    val hasReceipt = (0 until input.length()).any { input.getJSONObject(it).optString("call_id") == "call_announce" &&
                        input.getJSONObject(it).optString("type") == "function_call_output" }
                    when {
                        "inspect_world" !in names -> responsesFixture("no_reply", "fixture")
                        hasReceipt -> responsesFixture("announced", "fixture", text = "Announced.")
                        else -> {
                            assertTrue("chat_send" in names)
                            val args = JSONObject().put("chat", room).put("text", announcement)
                            responsesFixture("post", "fixture", listOf(MockFunctionCall("call_announce", "chat_send", args.toString())))
                        }
                    }
                } catch (error: Throwable) {
                    failure.set(error)
                    MockResponse.Builder().code(500).build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) { directory.resolve("narrator.preferences_pb") })
            runBlocking {
                preferences.save(JSONArray().put(JSONObject().put("id", "fixture").put("model", "fixture")
                    .put("protocol", "responses").put("url", server.url("/v1").toString())),
                    JSONObject().put("preset", preset).put("preset_home_hint_seen", true))
            }
            try {
                val model = compose.runOnIdle {
                    ViewModelProvider.create(compose.activity, viewModelFactory {
                        initializer { ChatViewModel(application, workspace, preferences) }
                    })[ChatViewModel::class.java]
                }
                compose.setContent { MiniRP(model) }
                fun waitFor(check: () -> Boolean) = compose.waitUntil(15_000) {
                    failure.get()?.let { throw AssertionError("Narrator fixture failed", it) }
                    check()
                }
                waitFor { model.state.value.ready && model.state.value.preset == preset }
                compose.runOnIdle { model.chooseChat(preset, room) }
                waitFor { model.state.value.chatId == room && !model.state.value.busy }
                assertTrue(runBlocking { model.send("Make the announcement.", emptyList(), AgentRole.World) })
                val speaker = compose.onNodeWithText(identity)
                val message = compose.onNodeWithText(announcement)
                waitFor { speaker.isDisplayed() && message.isDisplayed() && !model.state.value.busy }
                waitFor { compose.onNodeWithTag("room-narration").isDisplayed() }
                compose.onRoot().captureBottomBar("room-narration-card")
                compose.runOnIdle { model.chooseChat(preset) }
                waitFor { model.state.value.chatId.isEmpty() }
                compose.runOnIdle { model.chooseChat(preset, room) }
                waitFor { model.state.value.chatId == room && speaker.isDisplayed() && message.isDisplayed() }
                waitFor { compose.onNodeWithTag("room-narration").isDisplayed() }
            } finally {
                compose.runOnIdle { compose.activity.viewModelStore.clear() }
                scope.cancel()
            }
        }
    }
}
