package com.minirp.app

import android.content.ContextWrapper
import android.graphics.Bitmap
import android.graphics.Color
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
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
import org.junit.Rule
import org.junit.Test
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.rules.TemporaryFolder

class EnsemblePresenceFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun joiningAndLeavingHaveNotesAndViewingDoesNotMoveThePlayer() {
        val application = compose.activity.application
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(application) { override fun getFilesDir() = directory }
        val preset = UUID.randomUUID().toString()
        val avatar = UUID.randomUUID().toString()
        Bitmap.createBitmap(36, 36, Bitmap.Config.ARGB_8888).apply {
            eraseColor(Color.rgb(29, 113, 102))
            directory.resolve("workspace/attachments").apply { mkdirs() }.resolve(avatar).outputStream().use {
                compress(Bitmap.CompressFormat.PNG, 100, it)
            }
            recycle()
        }
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json").writeText("""
            {"name":"Presence fixture","chat_mode":"ensemble","agentic_search":false,
             "appearance":{"character_avatars":{"cedar":{"id":"$avatar","mime":"image/png"}}},
             "ensemble":{
             "agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"},{"id":"cedar","name":"Cedar"},{"id":"dara","name":"Dara"},
                       {"id":"emery","name":"Emery With An Exceptionally Long Character Display Name"},{"id":"finn","name":"Finn"}],
             "groups":[{"id":"locations","name":"Locations","singleThreaded":true},
                       {"id":"channels","name":"Channels","singleThreaded":false}],
             "chats":[{"name":"Bridge","group":"locations","members":["ada","bryn"]},
                      {"name":"Lab","group":"locations","members":["ada","bryn"]},
                      {"name":"Radio","group":"channels","members":["cedar","dara","emery","finn"]}]}}
        """.trimIndent())
        val note = "The player carries a sealed letter."
        val characterSawNote = AtomicBoolean()
        val envSawNote = AtomicBoolean()
        val radioMessage = "Check the radio alignment."
        val releaseRadio = CountDownLatch(1)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val body = checkNotNull(request.body).utf8()
                    if (radioMessage in body && "Your character is " in body)
                        releaseRadio.await(25, TimeUnit.SECONDS)
                    if (note in body && "Room participation changed" in body) {
                        if ("You are EnvAgent" in body) envSawNote.set(true)
                        if ("Your character is Ada" in body) characterSawNote.set(true)
                    }
                    val model = org.json.JSONObject(body)
                    val delta = if ("room_progress" in CodeModeFixture.activeTools(model)) {
                        CodeModeFixture.delta("progress", "room_progress", org.json.JSONObject().put("percent", 100)).toString()
                    } else """{"content":""}"""
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: {\"choices\":[{\"delta\":$delta}]}\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start()
            try {
                val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
                    directory.resolve("presence.preferences_pb")
                })
                runBlocking {
                    preferences.save(JSONArray().put(JSONObject().put("id", "fixture").put("model", "fixture")
                        .put("protocol", "openai").put("url", server.url("/v1").toString())),
                        JSONObject().put("preset", preset).put("preset_home_hint_seen", true))
                }
                val model = compose.runOnIdle {
                    ViewModelProvider.create(compose.activity, viewModelFactory {
                        initializer { ChatViewModel(application, workspace, preferences) }
                    })[ChatViewModel::class.java]
                }
                compose.setContent { MiniRP(model) }
                fun label(id: Int) = compose.activity.getString(id)
                fun waitFor(check: () -> Boolean) = compose.waitUntil(15_000, check)
                fun open(name: String) {
                    val chat = compose.onNodeWithText(name)
                    waitFor { chat.isDisplayed() }
                    chat.performClick()
                }
                fun change(id: Int, text: String = "") {
                    if (text.isNotEmpty()) {
                        compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                        open(label(R.string.ensemble_presence_note))
                        compose.onNodeWithText(label(R.string.ensemble_presence_note)).performTextInput(text)
                        compose.onNode(isDialog()).captureBottomBar("room-join-note")
                        compose.onNodeWithTag("ensemble-confirm-presence").performClick()
                    } else {
                        val tag = if (id == R.string.ensemble_join_chat) "ensemble-join-chat" else "ensemble-leave-chat"
                        val button = compose.onNodeWithTag(tag)
                        waitFor { button.isDisplayed() }
                        button.performClick()
                    }
                }
                val composer = compose.onNodeWithTag("composer")
                val back = compose.onNodeWithContentDescription(label(R.string.back))
                fun cedarAvatarIn(container: String) = compose.onNode(
                    hasTestTag("character-avatar:cedar") and hasAnyAncestor(hasTestTag(container)),
                    useUnmergedTree = true,
                )
                open(label(R.string.new_room))
                waitFor { compose.onNodeWithText("Locations").isDisplayed() && compose.onNodeWithText("Channels").isDisplayed() }
                waitFor { cedarAvatarIn("room-conversation-list").isDisplayed() }
                compose.onRoot().captureBottomBar("room-overview")
                open("Bridge")
                waitFor { compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                compose.onNodeWithText(label(R.string.share_room)).assertDoesNotExist()
                compose.onNodeWithText(label(R.string.export_transcript)).assertDoesNotExist()
                compose.onNodeWithText(label(R.string.settings)).assertIsDisplayed()
                compose.onNodeWithText(label(R.string.settings)).performClick()
                compose.onNodeWithContentDescription(label(R.string.back)).performClick()
                waitFor { compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                composer.assertDoesNotExist()
                compose.onRoot().captureBottomBar("room-single-threaded-absent")
                change(R.string.ensemble_join_chat, note)
                waitFor { composer.isDisplayed() && characterSawNote.get() && envSawNote.get() }
                compose.onRoot().captureBottomBar("room-single-threaded-present")
                back.performClick()
                open("Lab")
                waitFor { compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                waitFor { model.state.value.ensembleChats?.single { it.name == "Bridge" }?.playerJoined == true }
                change(R.string.ensemble_join_chat)
                waitFor { composer.isDisplayed() && model.state.value.ensembleChats?.single { it.name == "Bridge" }?.playerJoined == false }
                change(R.string.ensemble_leave_chat)
                waitFor { !composer.isDisplayed() && compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                back.performClick()
                open("Radio")
                waitFor { composer.isDisplayed() }
                compose.onRoot().captureBottomBar("room-open-channel")
                assertTrue(runBlocking { model.send(radioMessage, emptyList(), AgentRole.Chat) })
                val thinking = compose.onNodeWithTag("ensemble-thinking")
                try {
                    waitFor { model.state.value.ensembleActivity.count { it.conversation == model.state.value.ensembleChatId } == 4 &&
                        thinking.isDisplayed() }
                } catch (timeout: androidx.compose.ui.test.ComposeTimeoutException) {
                    val state = model.state.value
                    throw AssertionError("Radio activity ${state.ensembleActivity.map { it.participant }}. " +
                        "Messages ${state.ensembleBlocks.size}. Error ${state.error}.", timeout)
                }
                waitFor { cedarAvatarIn("ensemble-thinking").isDisplayed() }
                val language = compose.activity.resources.configuration.locales[0].language
                if (language == "zh" || language == "ja") {
                    thinking.assertTextContains("Cedar、Dara、Emery", substring = true)
                }
                assertEquals(compose.onRoot().fetchSemanticsNode().boundsInRoot.center.x,
                    thinking.fetchSemanticsNode().boundsInRoot.center.x, 1f)
                compose.onRoot().captureBottomBar("room-thinking-chat")
                back.performClick()
                waitFor { compose.onNodeWithText("Channels").isDisplayed() && thinking.isDisplayed() }
                assertEquals(compose.onRoot().fetchSemanticsNode().boundsInRoot.center.x,
                    thinking.fetchSemanticsNode().boundsInRoot.center.x, 1f)
                compose.onRoot().captureBottomBar("room-thinking-overview")
                releaseRadio.countDown()
                thinking.performClick()
                compose.onNodeWithTag("room-character-roster").fetchSemanticsNode()
                waitFor { cedarAvatarIn("room-character-roster").isDisplayed() }
                compose.onNodeWithTag("room-debug:ada").assertDoesNotExist()
                compose.onNodeWithText(label(R.string.close)).performClick()
                compose.onNodeWithTag("ensemble-private-fab").assertDoesNotExist()
                compose.onNodeWithText("Bridge").fetchSemanticsNode()
                compose.onRoot().captureBottomBar("room-merged-list")
                compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                compose.onNodeWithText(label(R.string.settings)).performClick()
                compose.onNodeWithText(label(R.string.behavior_settings)).performClick()
                compose.onNodeWithText(label(R.string.professional_mode)).performClick()
                waitFor { model.state.value.professionalMode }
                back.performClick()
                back.performClick()
                thinking.performClick()
                val debugAda = compose.onNodeWithTag("room-debug:ada")
                waitFor { debugAda.isDisplayed() }
                compose.onRoot().captureBottomBar("room-private-list")
                debugAda.performClick()
                waitFor { composer.isDisplayed() && model.state.value.ensemblePrivateParticipant == "ada" }
                waitFor { compose.onNodeWithContentDescription(label(R.string.add_attachment)).isDisplayed() }
                waitFor { compose.onNodeWithText(label(R.string.system_message)).isDisplayed() }
                compose.onRoot().captureBottomBar("room-character-debug")
                val toggle = compose.onNodeWithTag("room-pause-toggle")
                toggle.performClick()
                waitFor { model.state.value.roomPaused }
                compose.onRoot().captureBottomBar("room-manually-paused")
                toggle.performClick()
                waitFor { !model.state.value.roomPaused }
            } finally {
                releaseRadio.countDown()
                compose.runOnIdle { compose.activity.viewModelStore.clear() }
                scope.cancel()
            }
        }
    }
}
