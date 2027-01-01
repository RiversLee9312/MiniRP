package com.minirp.app

import android.content.ContextWrapper
import android.view.KeyEvent
import android.view.View
import androidx.activity.ComponentActivity
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.Clipboard
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertTextEquals
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isPopup
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextReplacement
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.compose.ui.platform.ViewRootForTest
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.core.TurnProtection
import com.minirp.app.ui.AgentModelMode
import com.minirp.app.ui.AgentModelTier
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import com.minirp.app.ui.modelLabel
import com.minirp.app.ui.usesMainlandChina
import java.io.File
import java.util.Locale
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
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class FirstRunGuideTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun freshInstallCanCopyBothModelPromptsAndConfigureThreeTiers() {
        val root = temporary.newFolder()
        val app = compose.activity.application
        val workspace = object : ContextWrapper(app) {
            override fun getFilesDir(): File = root
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val auth = AtomicReference<String>()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val body = when (request.url.encodedPath) {
                        "/v1/models" -> {
                            auth.set(request.headers["Authorization"])
                            """{"data":[{"id":"guide-model","displayName":"Guide model"},
                                {"id":"aux-model","name":"Auxiliary fixture"},
                                {"id":"utility-model","name":"Routine fixture"},
                                {"id":"image-model","name":"Image fixture","input_modalities":["text","image"]},
                                {"id":"audio-model","name":"Audio fixture","input_modalities":["text","audio"]}]}"""
                        }
                        "/v1/models/guide-model" -> """{"reasoning":{"supported_efforts":["low","max","medium"]}}"""
                        else -> return MockResponse.Builder().code(404).build()
                    }
                    return MockResponse.Builder().setHeader("Content-Type", "application/json")
                        .body(body).build()
                }
            }
            server.start()
            try {
                val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
                    root.resolve("onboarding.preferences_pb")
                })
                val protection = TurnProtection(app, preferences)
                runBlocking { protection.initialize() }
                val model = compose.runOnIdle {
                    ViewModelProvider.create(compose.activity, viewModelFactory {
                        initializer { ChatViewModel(app, workspace, preferences, protection) }
                    })[ChatViewModel::class.java]
                }
                var copied = ""
                compose.runOnIdle { compose.activity.configureMiniRPWindow() }
                compose.setContent {
                    val clipboard = LocalClipboard.current
                    val testClipboard = remember(clipboard) {
                        object : Clipboard by clipboard {
                            override suspend fun setClipEntry(clipEntry: ClipEntry?) {
                                copied = clipEntry?.clipData?.getItemAt(0)?.text?.toString().orEmpty()
                            }
                        }
                    }
                    CompositionLocalProvider(LocalClipboard provides testClipboard) { MiniRP(model) }
                }
                fun label(id: Int) = compose.activity.getString(id)
                fun text(id: Int) = compose.onNodeWithText(label(id))
                fun topBarTitle(id: Int) {
                    compose.onNodeWithTag("setup-title").assertTextEquals(label(id)).assertIsDisplayed()
                    assertEquals(1, compose.onAllNodesWithText(label(id)).fetchSemanticsNodes().size)
                }
                fun captureModelSelection(name: String) {
                    compose.mainClock.advanceTimeBy(320)
                    compose.onRoot().captureBottomBar(name)
                }
                fun waitForWindow(node: androidx.compose.ui.test.SemanticsNodeInteraction) {
                    node.assertIsDisplayed()
                    val view = (node.fetchSemanticsNode().root as ViewRootForTest).view
                    compose.waitUntil(5_000) { view.hasWindowFocus() }
                }
                fun assertSetupGuidance() {
                    val harness = label(R.string.setup_help_harness)
                    assertTrue(copied.startsWith("$harness\n\n"))
                    assertTrue(harness.contains("Agentic RP Harness", ignoreCase = true))
                    assertTrue(harness.contains("HarnessCore"))
                    assertTrue(harness.contains("SillyTavern"))
                    assertTrue(copied.contains(label(R.string.setup_help_coaching)))
                    assertTrue(copied.contains(label(R.string.setup_help_privacy)))
                    assertTrue(copied.contains(label(R.string.setup_help_research)))
                }
                compose.waitUntil(10_000) {
                    compose.onAllNodesWithText(label(R.string.setup_welcome))
                        .fetchSemanticsNodes(atLeastOneRootRequired = false).isNotEmpty()
                }
                topBarTitle(R.string.setup_welcome)
                compose.onRoot().captureBottomBar("onboarding-single-title-welcome")
                text(R.string.setup_begin).performClick()
                topBarTitle(R.string.setup_connect_provider)
                val input = DirectNavigationEventInput()
                val back = compose.activity.navigationEventDispatcher
                compose.runOnIdle { back.addInput(input) }
                try {
                    val title = text(R.string.setup_connect_provider)
                    val initialX = title.fetchSemanticsNode().positionInRoot.x
                    val rtl = compose.activity.resources.configuration.layoutDirection == View.LAYOUT_DIRECTION_RTL
                    val edge = if (rtl) NavigationEvent.EDGE_RIGHT else NavigationEvent.EDGE_LEFT
                    compose.runOnIdle {
                        input.backStarted(NavigationEvent(swipeEdge = edge))
                        input.backProgressed(NavigationEvent(progress = 0.3f, swipeEdge = edge))
                    }
                    text(R.string.setup_welcome).assertIsDisplayed()
                    val progressX = title.fetchSemanticsNode().positionInRoot.x
                    assertTrue(if (rtl) progressX < initialX else progressX > initialX)
                    compose.runOnIdle { input.backCancelled() }
                    assertEquals(initialX, title.fetchSemanticsNode().positionInRoot.x, 1f)
                    text(R.string.setup_welcome).assertDoesNotExist()
                } finally {
                    compose.runOnIdle { back.removeInput(input) }
                }
                text(R.string.setup_per_request_warning).assertIsDisplayed()
                compose.onRoot().captureBottomBar("onboarding-provider-warning")
                compose.onNodeWithContentDescription(label(R.string.model_help_title)).performClick()
                text(R.string.setup_help_title).assertIsDisplayed()
                compose.onNodeWithTag("setup-prompt-preview").assertTextEquals(label(R.string.setup_provider_detail))
                compose.onNode(isDialog()).captureBottomBar("onboarding-provider-help")
                text(R.string.setup_prompt_preview).performClick()
                compose.onNodeWithTag("setup-prompt-preview")
                    .assertTextContains(label(R.string.setup_provider_detail), substring = true)
                    .assert(!hasText(label(R.string.setup_help_research), substring = true))
                compose.onNode(isDialog()).captureBottomBar("onboarding-provider-help-expanded")
                text(R.string.setup_copy_prompt).performClick()
                text(R.string.copied).assertIsDisplayed()
                compose.runOnIdle {
                    assertTrue(copied.contains("MiniRP") && copied.contains("Base URL"))
                    assertTrue(copied.contains(label(R.string.setup_help_no_per_request_rp)))
                    assertTrue(copied.contains(label(R.string.setup_help_research)))
                    assertTrue(copied.contains("https://github.com/RiversLee9312/MiniRP/blob/main/README.md"))
                    assertSetupGuidance()
                }
                text(R.string.setup_help_web).performClick()
                compose.onNodeWithTag("setup-prompt-preview")
                    .assertTextContains(label(R.string.research_apis), substring = true)
                compose.onNode(isDialog()).captureBottomBar("onboarding-web-help")
                text(R.string.setup_copy_prompt).performClick()
                text(R.string.copied).assertIsDisplayed()
                compose.runOnIdle {
                    assertTrue(copied.contains("Mwmbl") && copied.contains("DeepSeek"))
                    assertTrue(listOf("Tavily", "Exa", "Brave Search").all(copied::contains))
                    assertSetupGuidance()
                }
                val systemBack = { InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK) }
                systemBack()
                text(R.string.setup_connect_provider).assertIsDisplayed()
                text(R.string.setup_help_title).assertDoesNotExist()
                text(R.string.add_provider).performClick()
                text(R.string.provider_name).assertIsDisplayed()
                compose.onNode(isDialog()).captureBottomBar("onboarding-provider-form")
                text(R.string.provider_type).performClick()
                val templates = compose.onNode(isPopup())
                waitForWindow(templates)
                templates.captureBottomBar("onboarding-provider-templates")
                systemBack()
                compose.onNode(isPopup()).assertDoesNotExist()
                text(R.string.provider_name).assertIsDisplayed()
                systemBack()
                text(R.string.setup_connect_provider).assertIsDisplayed()
                text(R.string.provider_name).assertDoesNotExist()
                text(R.string.add_provider).performClick()
                compose.runOnIdle {
                    assertTrue(model.state.value.catalog.any { it.name == "OpenCode Go" })
                    assertTrue(model.state.value.catalog.any { it.name == "Command Code Provider API · GOAT" })
                }
                val providerUrl = server.url("/v1").toString()
                text(R.string.provider_name).performTextReplacement("Guide provider")
                text(R.string.provider_name).assertTextContains("Guide provider")
                text(R.string.base_url).performTextReplacement(providerUrl)
                text(R.string.base_url).assertTextContains(providerUrl)
                text(R.string.api_key).performTextReplacement("guide-key")
                text(R.string.save).assertIsEnabled().performClick()

                val choice = compose.onNodeWithText("Guide model")
                compose.waitUntil(5_000) { model.state.value.providers.any { it.name == "Guide provider" } }
                val providerId = model.state.value.providers.single().id
                compose.waitUntil(10_000) { model.state.value.modelCatalogs[providerId]?.loading == false }
                assertEquals(null, model.state.value.modelCatalogs[providerId]?.error)
                compose.waitUntil(10_000) { choice.isDisplayed() }
                assertEquals("Bearer guide-key", auth.get())
                topBarTitle(R.string.primary_agents)
                compose.onNodeWithContentDescription(label(R.string.model_help_title)).performClick()
                compose.onNode(isDialog()).captureBottomBar("onboarding-model-help")
                text(R.string.setup_copy_prompt).performClick()
                text(R.string.copied).assertIsDisplayed()
                compose.runOnIdle {
                    assertTrue(copied.contains(label(R.string.setup_help_tier_prompt)))
                    assertTrue(copied.contains(label(R.string.setup_help_no_per_request_rp)))
                    assertSetupGuidance()
                }
                systemBack()
                text(R.string.setup_next).assertIsNotEnabled()
                text(R.string.add_model_by_id).performClick()
                val modelIdDialog = compose.onNode(isDialog())
                waitForWindow(modelIdDialog)
                modelIdDialog.captureBottomBar("onboarding-add-model-by-id")
                // Back may dismiss only the IME while the dialog still owns focus.
                text(R.string.cancel).performClick()
                compose.waitUntil(5_000) { compose.onAllNodes(isDialog()).fetchSemanticsNodes().isEmpty() }
                waitForWindow(choice)
                captureModelSelection("onboarding-model-no-selection")
                choice.performClick()
                captureModelSelection("onboarding-model-selected")
                text(R.string.search_models).performClick()
                val window = compose.activity.window
                compose.waitUntil(8_000) {
                    val insets = ViewCompat.getRootWindowInsets(window.decorView) ?: return@waitUntil false
                    if (!insets.isVisible(WindowInsetsCompat.Type.ime())) return@waitUntil false
                    val keyboard = insets.getInsets(WindowInsetsCompat.Type.ime()).bottom
                    val footer = compose.onNodeWithTag("setup-footer").fetchSemanticsNode().boundsInRoot
                    val next = text(R.string.setup_next).fetchSemanticsNode().boundsInRoot
                    next.height > 0 && footer.contains(next.center) &&
                        next.bottom <= compose.activity.windowManager.currentWindowMetrics.bounds.height() - keyboard + 1
                }
                compose.onRoot().captureBottomBar("onboarding-model-keyboard")
                compose.runOnIdle { WindowInsetsControllerCompat(window, window.decorView).hide(WindowInsetsCompat.Type.ime()) }
                compose.waitUntil(8_000) {
                    ViewCompat.getRootWindowInsets(window.decorView)?.isVisible(WindowInsetsCompat.Type.ime()) == false
                }
                text(R.string.setup_next).performClick()
                topBarTitle(R.string.auxiliary_agents)
                text(R.string.setup_next).assertIsNotEnabled()
                compose.onNodeWithText("Auxiliary fixture").performClick()
                captureModelSelection("onboarding-auxiliary-model")
                text(R.string.setup_next).performClick()
                topBarTitle(R.string.utility_agents)
                compose.onNodeWithText("Routine fixture").performClick()
                captureModelSelection("onboarding-utility-model")
                text(R.string.setup_next).performClick()
                topBarTitle(R.string.setup_media_title)
                fun chooseMedia(role: AgentRole, name: String) {
                    text(role.modelLabel).performClick()
                    val row = compose.onNode(hasText(name) and hasClickAction() and hasAnyAncestor(isDialog()))
                    compose.waitUntil(8_000) { row.isDisplayed() }
                    row.performClick()
                    compose.waitUntil(8_000) { compose.onAllNodes(isDialog()).fetchSemanticsNodes().isEmpty() }
                }
                chooseMedia(AgentRole.ImageDescription, "Image fixture")
                chooseMedia(AgentRole.AudioDescription, "Audio fixture")
                compose.onRoot().captureBottomBar("onboarding-media")
                text(R.string.setup_next).performClick()
                compose.waitUntil(8_000) { text(R.string.setup_effort_detail).isDisplayed() }
                topBarTitle(R.string.setup_effort_title)
                systemBack()
                compose.onNodeWithText("Image fixture").assertIsDisplayed()
                text(R.string.setup_next).assertIsEnabled().performClick()
                val effort = compose.onNodeWithTag("model-thinking-effort")
                compose.waitUntil(10_000) { effort.isDisplayed() }
                compose.waitUntil(8_000) { text(R.string.room_reading_sample).isDisplayed() }
                compose.onRoot().captureBottomBar("onboarding-effort")
                effort.assertTextContains("max").performClick()
                compose.onNode(isPopup()).captureBottomBar("onboarding-effort-options")
                compose.onNodeWithText("low").performClick()
                text(R.string.setup_next).performClick()
                topBarTitle(R.string.settings)
                text(R.string.background_turns).assertIsDisplayed()
                text(R.string.professional_mode).performClick()
                compose.onRoot().captureBottomBar("onboarding-preferences")
                text(R.string.setup_done).performClick()

                compose.waitUntil(10_000) { text(R.string.create_preset).isDisplayed() }
                compose.onRoot().captureBottomBar("home-no-preset")
                assertEquals("guide-model", model.state.value.assigned(AgentRole.Chat)?.choice?.id)
                assertEquals("low", model.state.value.assigned(AgentRole.Chat)?.reasoningEffort)
                assertEquals(AgentModelMode.Tiers, model.state.value.modelAssignmentMode)
                assertEquals("guide-model", model.state.value.assigned(AgentRole.Preset)?.choice?.id)
                assertEquals("aux-model", model.state.value.assigned(AgentRole.Plugin)?.choice?.id)
                assertEquals("utility-model", model.state.value.tierAssignments[AgentModelTier.Utility]?.choice?.id)
                assertEquals("image-model", model.state.value.assigned(AgentRole.ImageDescription)?.choice?.id)
                assertEquals("audio-model", model.state.value.assigned(AgentRole.AudioDescription)?.choice?.id)
                assertTrue(model.state.value.professionalMode)
                assertFalse(protection.state.value.enabled)
                compose.waitUntil(5_000) { runBlocking { preferences.loadTurnProtection().asked } }
                assertEquals("", model.state.value.chatId)
                compose.waitUntil(5_000) { runBlocking { preferences.load().second.optBoolean("onboarding_complete") } }
            } finally {
                scope.cancel()
            }
        }
    }

    @Test
    fun assistantSuggestionsUseTheDeviceRegionAndFallBackToLanguage() {
        fun locale(tag: String) = Locale.forLanguageTag(tag)
        assertTrue(usesMainlandChina(locale("en"), locale("en-CN")))
        assertTrue(usesMainlandChina(locale("en-US"), locale("en-US-u-rg-cnzzzz")))
        assertTrue(usesMainlandChina(locale("zh-Hans"), locale("zh")))
        assertFalse(usesMainlandChina(locale("zh-Hans"), locale("en-US")))
        assertFalse(usesMainlandChina(locale("zh-Hant"), locale("zh-TW")))
        assertFalse(usesMainlandChina(locale("en"), locale("en")))
    }
}
