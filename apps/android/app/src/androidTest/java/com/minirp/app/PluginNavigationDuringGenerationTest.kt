package com.minirp.app

import android.content.ContextWrapper
import androidx.activity.ComponentActivity
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.io.File
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class PluginNavigationDuringGenerationTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun cleanHomeAndSettingsStayResponsiveWhileTheChatRequestIsPending() {
        val application = compose.activity.application
        val directory = temporary.newFolder()
        val workspace =
            object : ContextWrapper(application) {
                override fun getFilesDir(): File = directory
            }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val received = CountDownLatch(1)
        val release = CountDownLatch(1)
        val message = "Wait for the navigation test"
        val firstQuestion = "What kind of world would you like to create?"
        val interviewPrompt = java.util.concurrent.atomic.AtomicReference<String>()
        val setupChoice = "One character without delegated search."
        fun toolCall(index: Int, name: String, arguments: String = "{}") =
            CodeModeFixture.call("setup-$index", name, JSONObject(arguments)).put("index", index)
        val server = MockWebServer()
        var setupStep = 0
        server.dispatcher =
            object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val body = request.body?.utf8().orEmpty()
                    val chat = body.contains(message)
                    if (chat) {
                        received.countDown()
                        release.await(30, TimeUnit.SECONDS)
                    }
                    val messages = JSONObject(body).getJSONArray("messages")
                    val delta =
                        when {
                            chat -> JSONObject().put("content", "Chat reply after navigating")
                            body.contains(setupChoice) -> when (setupStep++) {
                                0 -> JSONObject().put("tool_calls", JSONArray().put(toolCall(0, "exec",
                                    JSONObject().put("code", CodeModeFixture.editPreset("doc.chat_mode = 'character'; doc.agentic_search = false;")).toString())))
                                1 -> JSONObject().put("tool_calls", JSONArray().put(toolCall(1, "exec",
                                    JSONObject().put("code", CodeModeFixture.editPreset("doc.setup_status = 'complete';")).toString())))
                                else -> JSONObject().put("content", "Preset ready.")
                            }
                            "PresetEditing" in CodeModeFixture.activeSkills(JSONObject(body)) -> {
                                interviewPrompt.set(messages.getJSONObject(messages.length() - 1).getString("content"))
                                JSONObject().put("content", firstQuestion)
                            }
                            else -> JSONObject().put("content", "[]")
                        }
                    val data =
                        JSONObject()
                            .put(
                                "choices",
                                JSONArray()
                                    .put(
                                        JSONObject().put("delta", delta)
                                    ),
                            )
                    return MockResponse.Builder()
                        .setHeader("Content-Type", "text/event-stream")
                        .body("data: $data\n\ndata: [DONE]\n\n")
                        .build()
                }
            }
        server.start()
        try {
            val preferences =
                Preferences(
                    PreferenceDataStoreFactory.create(scope = scope) {
                        directory.resolve("navigation.preferences_pb")
                    }
                )
            runBlocking {
                preferences.save(
                    JSONArray()
                        .put(
                            JSONObject()
                                .put("id", "fixture")
                                .put("name", "Fixture")
                                .put("protocol", "openai")
                                .put("model", "fixture")
                                .put("url", providerEndpoint(server.url("/v1").toString()))
                        ),
                    JSONObject(),
                )
            }
            val model = compose.runOnIdle {
                ViewModelProvider.create(
                        compose.activity,
                        viewModelFactory {
                            initializer { ChatViewModel(application, workspace, preferences) }
                        },
                    )[ChatViewModel::class.java]
            }
            compose.setContent { MiniRP(model) }
            fun label(id: Int) = compose.activity.getString(id)
            val settings = compose.onNodeWithContentDescription(label(R.string.settings))
            val plugins = compose.onNodeWithText(label(R.string.plugins))
            val install = compose.onNodeWithText(label(R.string.install_plugin))
            val create = compose.onNodeWithText(label(R.string.create_preset))
            val editor = compose.onNode(
                hasText(label(R.string.preset)) and
                    SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading) and !hasClickAction()
            )
            fun back() {
                compose.activityRule.scenario.onActivity {
                    it.onBackPressedDispatcher.onBackPressed()
                }
            }
            fun visitPlugins() {
                settings.performClick()
                compose.waitUntil(5_000) { plugins.isDisplayed() }
                plugins.performClick()
                compose.waitUntil(5_000) { install.isDisplayed() }
                back()
                plugins.assertIsDisplayed()
                back()
                settings.assertIsDisplayed()
                install.assertDoesNotExist()
            }
            compose.waitUntil(10_000) { create.isDisplayed() }
            compose.onNodeWithText(label(R.string.no_presets_yet)).assertIsDisplayed()
            visitPlugins()

            create.performClick()
            compose.waitUntil(10_000) { editor.isDisplayed() }
            compose.waitUntil(10_000) {
                !model.state.value.busy &&
                    model.state.value.generating == null &&
                    compose.onAllNodesWithText(firstQuestion).fetchSemanticsNodes().isNotEmpty()
            }
            compose
                .onNodeWithText(checkNotNull(interviewPrompt.get()).take(64), substring = true)
                .assertDoesNotExist()
            compose.runOnIdle {
                model.viewModelScope.launch { model.send(setupChoice, emptyList(), AgentRole.Preset) }
            }
            compose.waitUntil(5_000) {
                !model.state.value.presetExitLocked && !model.state.value.busy
            }
            compose.onNodeWithContentDescription(label(R.string.back)).performClick()
            val heading =
                compose.onNode(
                    SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading) and hasClickAction()
                )
            try {
                compose.waitUntil(5_000) { !editor.isDisplayed() && heading.isDisplayed() }
            } catch (failure: androidx.compose.ui.test.ComposeTimeoutException) {
                val state = model.state.value
                throw AssertionError("Expected preset home after leaving the editor, editor=${state.presetEditor}, " +
                    "selected=${state.preset.isNotBlank()}, named=${state.presetName.isNotBlank()}, room=${state.chatId.isNotBlank()}, " +
                    "busy=${state.busy}, authoringPage=${editor.isDisplayed()}, presetTitle=${heading.isDisplayed()}", failure)
            }
            heading.performClick()
            compose.waitUntil(5_000) { editor.isDisplayed() }
            compose.onNodeWithContentDescription(label(R.string.back)).performClick()
            compose.waitUntil(5_000) { !editor.isDisplayed() }

            compose.runOnIdle {
                model.viewModelScope.launch { model.send(message, emptyList(), AgentRole.Chat) }
            }
            check(received.await(10, TimeUnit.SECONDS)) {
                "Chat request did not arrive at the test server"
            }
            visitPlugins()
            settings.performClick()
            val behavior = compose.onNode(hasText(label(R.string.behavior_settings)) and hasClickAction())
            compose.waitUntil(5_000) { behavior.isDisplayed() }
            behavior.performClick()
            val language = compose.onNode(hasText(label(R.string.language)) and hasClickAction())
            compose.waitUntil(5_000) { language.isDisplayed() }
            assertTrue(model.state.value.busy)
            back()
            behavior.assertIsDisplayed()
            back()
            settings.assertIsDisplayed()
            release.countDown()
            compose.waitUntil(10_000) {
                !model.state.value.busy &&
                    compose
                        .onAllNodesWithText("Chat reply after navigating")
                        .fetchSemanticsNodes()
                        .isNotEmpty()
            }
            install.assertDoesNotExist()
        } finally {
            release.countDown()
            scope.cancel()
            server.close()
        }
    }
}
