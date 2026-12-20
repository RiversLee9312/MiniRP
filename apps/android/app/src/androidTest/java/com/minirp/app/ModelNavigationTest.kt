package com.minirp.app

import android.graphics.Bitmap
import android.os.ParcelFileDescriptor
import android.view.KeyEvent
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.isPopup
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToKey
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextReplacement
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.lifecycle.viewModelScope
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.AgentModelMode
import com.minirp.app.ui.AgentModelTier
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.Choice
import com.minirp.app.ui.ProviderConfig
import com.minirp.app.ui.SavedModel
import com.minirp.app.ui.objects
import com.minirp.app.ui.runtimeConfiguration
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Test

class ModelNavigationTest : NavigationFixture() {
    @Test
    fun descriptionModelsAreAssignedIndependentlyInModelSettings() {
        MockWebServer().use { server ->
            server.enqueue(MockResponse.Builder().setHeader("Content-Type", "application/json").body("""{"data":[]}""").build())
            server.start()
            val provider = ProviderConfig(id = "media-fixture", name = "Media fixture", url = providerUrl(server.url("/v1").toString()))
            compose.runOnIdle {
                model.saveProvider(provider)
                model.enableModel(SavedModel(provider.id, Choice("text", "Text fixture", inputModalities = listOf("text"))), true)
                model.enableModel(SavedModel(provider.id, Choice("vision", "Vision fixture", inputModalities = listOf("image"))), true)
                model.enableModel(SavedModel(provider.id, Choice("audio", "Audio fixture", inputModalities = listOf("audio"))), true)
            }
            fun label(resource: Int) = compose.activity.getString(resource)
            openSettingsCategory(R.string.agents_settings)
            compose.onRoot().captureBottomBar("model-settings-assignments")
            fun select(role: AgentRole) {
                compose.onNodeWithTag("models-list").performScrollToKey("assignment:${role.id}")
                settingRow(role.label).performClick()
            }
            fun choice(name: String) = compose.onNode(hasText(name) and hasClickAction() and hasAnyAncestor(isDialog()))
            select(AgentRole.ImageDescription)
            compose.onNodeWithText(label(R.string.image_description_help)).assertIsDisplayed()
            compose.onNode(isDialog()).captureBottomBar("model-settings-assignment-picker")
            InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
            settingRow(AgentRole.ImageDescription.label).assertIsDisplayed()
            compose.onNodeWithText(label(R.string.image_description_help)).assertDoesNotExist()
            select(AgentRole.ImageDescription)
            choice("Text fixture").assertDoesNotExist()
            choice("Audio fixture").assertDoesNotExist()
            choice("Vision fixture").performClick()
            select(AgentRole.AudioDescription)
            compose.onNodeWithText(label(R.string.audio_description_help)).assertIsDisplayed()
            choice("Audio fixture").performClick()
            assertEquals("vision", model.state.value.assigned(AgentRole.ImageDescription)?.choice?.id)
            assertEquals("audio", model.state.value.assigned(AgentRole.AudioDescription)?.choice?.id)
            select(AgentRole.ImageDescription)
            choice(label(R.string.media_description_off)).performClick()
            assertEquals(null, model.state.value.assigned(AgentRole.ImageDescription))
            assertEquals("audio", model.state.value.assigned(AgentRole.AudioDescription)?.choice?.id)
            assertEquals(null, model.state.value.assigned(AgentRole.Embedding))
            select(AgentRole.Embedding)
            choice("Text fixture").performClick()
            assertEquals("text", model.state.value.assigned(AgentRole.Embedding)?.choice?.id)
            select(AgentRole.Embedding)
            choice(label(R.string.media_description_off)).performClick()
            assertEquals(null, model.state.value.assigned(AgentRole.Embedding))
        }
    }

    @Test
    fun pluginSubagentModelCanBeSetIndependentlyAndRevertedToThePresetModel() {
        MockWebServer().use { server ->
            server.enqueue(MockResponse.Builder().setHeader("Content-Type", "application/json")
                .body("""{"data":[{"id":"preset-model","name":"Preset fixture"},{"id":"plugin-model","name":"Plugin fixture"}]}""")
                .build())
            server.start()
            val provider = ProviderConfig(id = "plugin-fixture", name = "Model provider fixture", url = providerUrl(server.url("/v1").toString()))
            val presetModel = SavedModel(provider.id, Choice("preset-model", "Preset fixture"))
            val pluginModel = SavedModel(provider.id, Choice("plugin-model", "Plugin fixture"))
            compose.runOnIdle {
                model.saveProvider(provider)
                model.enableModel(presetModel, true)
                model.enableModel(pluginModel, true)
                model.assign(AgentRole.Preset, presetModel)
            }
            openSettingsCategory(R.string.agents_settings)
            val plugins = settingRow(R.string.plugin_agent)
            val inherit = compose.activity.getString(R.string.use_preset_model)
            fun option(name: String) = compose.onNode(hasText(name) and hasClickAction() and hasAnyAncestor(isDialog()))

            plugins.assertTextContains(presetModel.choice.name)
            compose.onRoot().captureBottomBar("plugin-subagent-model-settings")
            plugins.performClick()
            option(inherit).assertIsSelected()
            compose.onNode(isDialog()).captureBottomBar("plugin-subagent-model-picker")
            option(pluginModel.choice.name).performClick()
            plugins.assertTextContains(pluginModel.choice.name)
            assertEquals(presetModel.choice.id, model.state.value.assigned(AgentRole.Preset)?.choice?.id)
            compose.waitUntil(5_000) {
                runBlocking { preferences.load().second.optJSONObject("assignments")?.optJSONObject("plugin")?.optString("id") } == pluginModel.choice.id
            }

            plugins.performClick()
            option(pluginModel.choice.name).assertIsSelected()
            option(inherit).performClick()
            plugins.assertTextContains(presetModel.choice.name)
            compose.waitUntil(5_000) {
                runBlocking { preferences.load().second.optJSONObject("assignments")?.has("plugin") } == false
            }
        }
    }

    @Test
    fun agentSettingsKeepSeparateRoleAndTierModelsAndRouteHelpToTheActiveDefault() {
        val requests = LinkedBlockingQueue<JSONObject>()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.url.encodedPath == "/v1/models") return MockResponse.Builder()
                        .setHeader("Content-Type", "application/json").body("""{"data":[]}""").build()
                    requests.offer(JSONObject(checkNotNull(request.body).utf8()))
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: {\"choices\":[{\"delta\":{\"content\":\"Verified tier reply.\"}}]}\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start()
            val provider = ProviderConfig(id = "agent-fixture", name = "Agent fixture", url = providerUrl(server.url("/v1").toString()))
            val roleChat = SavedModel(provider.id, Choice("role-chat", "Role chat"))
            val primary = SavedModel(provider.id, Choice("tier-primary", "Tier primary"))
            val auxiliary = SavedModel(provider.id, Choice("tier-auxiliary", "Tier auxiliary"))
            val utility = SavedModel(provider.id, Choice("tier-utility", "Tier utility", inputModalities = listOf("text", "image")))
            val image = SavedModel(provider.id, Choice("tier-image", "Separate image", inputModalities = listOf("image")))
            val audio = SavedModel(provider.id, Choice("tier-audio", "Separate audio", inputModalities = listOf("audio")))
            compose.runOnIdle {
                model.saveProvider(provider)
                listOf(roleChat, primary, auxiliary, utility, image, audio).forEach { model.enableModel(it, true) }
                model.assign(AgentRole.Search, roleChat)
            }
            openSettingsCategory(R.string.agents_settings)
            val byTier = compose.onNodeWithTag("agent-models-by-tier")
            val byRole = compose.onNodeWithTag("agent-models-by-role")
            byRole.assertIsSelected()
            compose.onRoot().captureBottomBar("agent-settings-by-role")
            byTier.performClick().assertIsSelected()
            val root = compose.onRoot()
            fun choose(tier: String, name: String) {
                compose.onNodeWithTag("agent-tier-$tier").performClick()
                if (tier == "utility") compose.onNode(isDialog()).captureBottomBar("agent-settings-utility-picker")
                compose.onNode(hasText(name) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
            }
            choose("primary", primary.choice.name)
            choose("auxiliary", auxiliary.choice.name)
            choose("utility", utility.choice.name)
            root.captureBottomBar("agent-settings-by-tier")
            val active = model.state.value
            listOf(AgentRole.Chat, AgentRole.World, AgentRole.Preset).forEach { assertEquals(primary, active.assigned(it)) }
            listOf(AgentRole.Search, AgentRole.Browser, AgentRole.Plugin).forEach { assertEquals(auxiliary, active.assigned(it)) }
            assertEquals(utility, active.tierAssignments[AgentModelTier.Utility])
            assertEquals(utility, active.assigned(AgentRole.ImageDescription))
            assertEquals(null, active.assigned(AgentRole.AudioDescription))
            fun mediaOption(label: String) = compose.onNode(hasText(label) and hasClickAction() and hasAnyAncestor(isDialog()))
            val follow = compose.activity.getString(R.string.use_utility_model)
            val off = compose.activity.getString(R.string.media_description_off)
            val imageSetting = settingRow(R.string.image_description_model)
            val audioSetting = settingRow(R.string.audio_description_model)
            imageSetting.performClick()
            mediaOption(follow).assertIsSelected()
            mediaOption(audio.choice.name).assertDoesNotExist()
            compose.onNode(isDialog()).captureBottomBar("agent-settings-tier-image-picker")
            mediaOption(image.choice.name).performClick()
            audioSetting.performClick()
            mediaOption(image.choice.name).assertDoesNotExist()
            compose.onNode(isDialog()).captureBottomBar("agent-settings-tier-audio-picker")
            mediaOption(audio.choice.name).performClick()
            imageSetting.assertTextContains(image.choice.name)
            audioSetting.assertTextContains(audio.choice.name)
            root.captureBottomBar("agent-settings-tier-media-selected")
            imageSetting.performClick()
            mediaOption(off).performClick()
            assertEquals(null, model.state.value.assigned(AgentRole.ImageDescription))
            assertEquals(audio, model.state.value.assigned(AgentRole.AudioDescription))
            assertEquals(utility, model.state.value.tierAssignments[AgentModelTier.Utility])
            compose.waitUntil(5_000) {
                val media = runBlocking { preferences.load().second.optJSONObject("tier_media_assignments") }
                media?.has("image_description") == true && media.isNull("image_description") &&
                    media.optJSONObject("audio_description")?.optString("id") == audio.choice.id
            }
            imageSetting.performClick()
            mediaOption(off).assertIsSelected()
            mediaOption(follow).performClick()
            assertEquals(utility, model.state.value.assigned(AgentRole.ImageDescription))
            imageSetting.performClick()
            mediaOption(image.choice.name).performClick()
            compose.waitUntil(5_000) {
                val options = runBlocking { preferences.load().second }
                options.optString("model_assignment_mode") == "tiers" && options.optJSONObject("model_tiers")?.length() == 3 &&
                    options.optJSONObject("tier_media_assignments")?.optJSONObject("image_description")?.optString("id") == image.choice.id
            }
            val help = compose.onNodeWithContentDescription(compose.activity.getString(R.string.model_help_title))
            help.performClick()
            compose.onNodeWithTag("composer").performTextReplacement("Explain model tiers for this fixture.")
            compose.onNodeWithTag("send").performClick()
            compose.waitUntil(10_000) { compose.onNodeWithText("Verified tier reply.").isDisplayed() }
            val request = checkNotNull(requests.poll(5, TimeUnit.SECONDS))
            assertEquals(primary.choice.id, request.getString("model"))
            compose.onNode(hasAnyAncestor(isDialog()) and androidx.compose.ui.test.hasContentDescription(
                compose.activity.getString(R.string.close))).performClick()
            byRole.performClick().assertIsSelected()
            assertEquals(AgentModelMode.Roles, model.state.value.modelAssignmentMode)
            assertEquals(roleChat, model.state.value.assigned(AgentRole.Search))
            assertEquals(roleChat, model.state.value.assigned(AgentRole.Chat))
            assertEquals(null, model.state.value.assigned(AgentRole.ImageDescription))
            assertEquals(null, model.state.value.assigned(AgentRole.AudioDescription))
            byTier.performClick()
            assertEquals(auxiliary, model.state.value.assigned(AgentRole.Plugin))
            assertEquals(image, model.state.value.assigned(AgentRole.ImageDescription))
            assertEquals(audio, model.state.value.assigned(AgentRole.AudioDescription))
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.back)).performClick()
            settingRow(R.string.agents_settings).assertIsDisplayed()
            compose.onRoot().captureBottomBar("agent-settings-home")
        }
    }

    @Test
    fun modelSettingsHelpUsesTheDefaultChatModelAndClearsWhenClosed() {
        val requests = LinkedBlockingQueue<JSONObject>()
        val releaseClosedTurn = CountDownLatch(1)
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.url.encodedPath == "/v1/models") return MockResponse.Builder()
                        .setHeader("Content-Type", "application/json")
                        .body("""{"data":[{"id":"help-default"},{"id":"preset-only"}]}""").build()
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val messages = body.getJSONArray("messages").objects()
                    val latest = messages.last().getString("content")
                    if (messages.any { it.optString("content").contains("temporary guide to Settings > Models") }) requests.offer(body)
                    val text = when {
                        latest.contains("And if I leave it unset") -> "It uses the preset agent's model."
                        latest == "Let me close this while you answer." -> {
                            releaseClosedTurn.await(10, TimeUnit.SECONDS)
                            "Answer from the closed sheet."
                        }
                        latest == "What is thinking effort?" -> "It controls how much work the model puts into reasoning."
                        else -> "The plugin subagent can build and test plugins."
                    }
                    val delta = JSONObject().put("choices", JSONArray().put(JSONObject().put("delta", JSONObject().put("content", text))))
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: $delta\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start()
            openSettingsCategory(R.string.model_provider_settings)
            settingRow(R.string.models).performClick()
            val title = compose.activity.getString(R.string.model_help_title)
            val help = compose.onNodeWithContentDescription(title)
            help.performClick()
            compose.onNodeWithText(compose.activity.getString(R.string.model_help_no_model)).assertIsDisplayed()
            compose.onNode(isDialog()).captureBottomBar("model-help-no-default")
            compose.onNodeWithTag("composer").assertDoesNotExist()
            InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)

            val stateBefore = model.state.value
            val provider = ProviderConfig(id = "help-fixture", name = "Help fixture", url = providerUrl(server.url("/v1").toString()))
            val default = SavedModel(provider.id, Choice("help-default", "Default fixture"))
            val presetOnly = SavedModel(provider.id, Choice("preset-only", "Preset fixture"))
            compose.runOnIdle {
                model.saveProvider(provider)
                model.enableModel(default, true)
                model.enableModel(presetOnly, true)
                model.assign(AgentRole.Preset, presetOnly)
            }
            compose.onRoot().captureBottomBar("model-help-settings-entry")
            help.performClick()
            val composer = compose.onNodeWithTag("composer")
            val send = compose.onNodeWithTag("send")
            val instrumentation = InstrumentationRegistry.getInstrumentation()
            val firstQuestion = "What does the plugin subagent do?"
            fun ask(text: String) {
                composer.performTextReplacement(text)
                send.assertIsEnabled().performClick()
            }
            fun hideKeyboard() {
                if (!keyboardIsVisible()) return
                instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
                compose.waitUntil(5_000) { !keyboardIsVisible() }
                composer.assertIsDisplayed()
            }
            fun closeSheet() {
                hideKeyboard()
                instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
                compose.waitUntil(5_000) { model.modelHelp.value == null }
                compose.onNode(isDialog()).assertDoesNotExist()
            }
            composer.performClick()
            compose.waitUntil(5_000) { keyboardIsVisible() }
            ask(firstQuestion)
            val firstReply = "The plugin subagent can build and test plugins."
            compose.waitUntil(10_000) { compose.onNodeWithText(firstReply).isDisplayed() && model.modelHelp.value?.turn == null }
            captureWithKeyboard("model-help-keyboard")
            hideKeyboard()
            compose.onNode(isDialog()).captureBottomBar("model-help-chat")
            assertEquals("help-default", requests.poll(5, TimeUnit.SECONDS)?.optString("model"))
            ask("And if I leave it unset?")
            compose.waitUntil(10_000) { compose.onNodeWithText("It uses the preset agent's model.").isDisplayed() && model.modelHelp.value?.turn == null }
            val second = checkNotNull(requests.poll(5, TimeUnit.SECONDS))
            assertEquals("help-default", second.getString("model"))
            assertTrue(second.getJSONArray("messages").objects().any { it.optString("content") == firstQuestion })
            assertTrue(second.getJSONArray("messages").objects().any { it.optString("content") == firstReply })
            assertEquals(listOf("activateSkill", "exec", "reset"), second.getJSONArray("tools").objects().map {
                it.getJSONObject("function").getString("name")
            })
            assertTrue(CodeModeFixture.activeTools(second).isEmpty())
            assertEquals(stateBefore.chatId, model.state.value.chatId)
            assertEquals(stateBefore.blocks, model.state.value.blocks)

            ask("Let me close this while you answer.")
            try {
                checkNotNull(requests.poll(5, TimeUnit.SECONDS))
                closeSheet()
                help.performClick()
                composer.assertIsDisplayed()
                compose.onNodeWithText(firstReply).assertDoesNotExist()
                ask("What is thinking effort?")
                val reopened = checkNotNull(requests.poll(8, TimeUnit.SECONDS))
                assertFalse(reopened.getJSONArray("messages").objects().any { it.optString("content") == firstQuestion })
                compose.waitUntil(5_000) {
                    compose.onNodeWithText("It controls how much work the model puts into reasoning.").isDisplayed()
                }
                compose.onNodeWithText("Answer from the closed sheet.").assertDoesNotExist()
            } finally {
                releaseClosedTurn.countDown()
            }
            closeSheet()
        }
    }

    @Test
    fun modelCatalogAndEditorStayUsableAcrossThemesAndLargeRtl() {
        MockWebServer().use { server ->
            val catalog = """{"data":[
                {"id":"studio","name":"Studio Reasoning","context_length":131072,"capabilities":{"reasoning":{"supported":true,"effort":["low","medium","high"]}}},
                {"id":"multilingual","name":"Multilingual Model with a Deliberately Long Display Name for Narrow Screens"},
                {"id":"narrative","name":"Narrative Model"}
            ]}"""
            val archive = """{"data":[{"id":"archive","name":"Archive Model"}]}"""
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = MockResponse.Builder()
                    .setHeader("Content-Type", "application/json")
                    .body(if (request.url.encodedPath == "/archive/models") archive else catalog)
                    .build()
            }
            server.start()
            compose.runOnIdle { settingsAppearance = SettingsAppearance(dark = false) }
            openSettingsCategory(R.string.model_provider_settings)
            settingRow(R.string.models).performClick()
            val text = { id: Int -> compose.onNodeWithText(compose.activity.getString(id)) }
            text(R.string.no_provider_configured).assertIsDisplayed()
            compose.onRoot().captureBottomBar("model-settings-no-provider")
            val studio = ProviderConfig(id = "studio", name = "Studio Gateway", url = providerUrl(server.url("/v1").toString()))
            val secondary = ProviderConfig(id = "archive", name = "Archive Provider", url = providerUrl(server.url("/archive").toString()))
            compose.runOnIdle {
                model.saveProvider(studio)
                model.saveProvider(secondary)
                model.enableModel(SavedModel(studio.id, Choice("studio", "Studio Reasoning")), true)
            }
            val studioRow = compose.onNodeWithTag("models-list")
            compose.waitUntil(10_000) { model.state.value.modelCatalogs[studio.id]?.choices?.size == 3 }
            compose.onRoot().captureBottomBar("model-settings-catalog-light")
            val narrative = compose.onNode(hasText("Narrative Model") and
                SemanticsMatcher.keyIsDefined(SemanticsProperties.ToggleableState))
            narrative.assertIsOff().performClick().assertIsOn().performClick().assertIsOff()
            val picker = compose.onNodeWithTag("model-provider-picker")
            picker.performClick()
            compose.onNode(isPopup()).captureBottomBar("model-settings-providers")
            compose.onNodeWithText(secondary.name).performClick()
            compose.waitUntil(10_000) { model.state.value.modelCatalogs[secondary.id]?.choices?.size == 1 }
            compose.onNodeWithText("Archive Model").assertIsDisplayed()
            picker.performClick()
            compose.waitUntil(5_000) {
                compose.onAllNodesWithText(studio.name)
                    .fetchSemanticsNodes(atLeastOneRootRequired = false).isNotEmpty()
            }
            compose.onNodeWithText(studio.name).performClick()
            text(R.string.search_models).performClick().performTextReplacement("unlisted")
            text(R.string.no_models).assertIsDisplayed()
            compose.onRoot().captureBottomBar("model-settings-search-empty")
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.reset)).performClick()
            text(R.string.no_models).assertDoesNotExist()
            InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
            text(R.string.add_model_by_id).performClick()
            val save = text(R.string.save)
            save.assertIsNotEnabled()
            compose.onNode(isDialog()).captureBottomBar("model-settings-add-by-id")
            text(R.string.model_id).performTextReplacement("manual-model")
            save.assertIsEnabled()
            text(R.string.cancel).performClick()

            fun openEditor() {
                studioRow.performScrollToKey("model:studio:studio")
                compose.onNodeWithContentDescription(compose.activity.getString(R.string.model_settings)).performClick()
            }
            fun verifyOffSetting(name: String) {
                val imageSetting = compose.onNode(
                    hasText(compose.activity.getString(R.string.describe_images_for_model)) and
                        SemanticsMatcher.keyIsDefined(SemanticsProperties.ToggleableState) and hasAnyAncestor(isDialog()),
                )
                imageSetting.performScrollTo().assertIsOn().performClick().assertIsOff()
                compose.onNode(isDialog()).captureBottomBar(name)
                imageSetting.performClick().assertIsOn()
            }
            openEditor()
            compose.onNode(isDialog()).captureBottomBar("model-settings-editor-light")
            verifyOffSetting("model-settings-editor-off-light")
            compose.onNodeWithTag("model-thinking-effort").performClick()
            compose.onNode(isPopup()).captureBottomBar("model-settings-effort-options")
            compose.onNodeWithText("low").performClick()
            val context = text(R.string.compaction_context_percentage)
            context.performScrollTo().performClick().performTextReplacement("0")
            save.assertIsNotEnabled().assertIsDisplayed()
            captureWithKeyboard("model-settings-editor-validation")
            context.performTextReplacement("85")
            save.assertIsEnabled().assertIsDisplayed()
            text(R.string.cancel).performClick()
            assertEquals(80, model.state.value.savedModels.single().compaction.threshold)

            compose.runOnIdle { settingsAppearance = SettingsAppearance(dark = true, largeRtl = true) }
            studioRow.performScrollToKey("catalog-controls")
            text(R.string.models).assertIsDisplayed()
            compose.onRoot().captureBottomBar("model-settings-catalog-dark-large-rtl")
            openEditor()
            save.assertIsEnabled().assertIsDisplayed()
            compose.onNode(isDialog()).captureBottomBar("model-settings-editor-dark-large-rtl")
            verifyOffSetting("model-settings-editor-off-dark-large-rtl")
            InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
            compose.onNode(isDialog()).assertDoesNotExist()
            studioRow.performScrollToKey("catalog-controls")
            picker.assertIsDisplayed()
        }
    }

    private fun keyboardIsVisible(): Boolean = ParcelFileDescriptor.AutoCloseInputStream(
        InstrumentationRegistry.getInstrumentation().uiAutomation.executeShellCommand("dumpsys input_method"),
    ).bufferedReader().use { output -> output.lineSequence().any { it.trim() == "mInputShown=true" } }

    private fun captureWithKeyboard(name: String) {
        if (InstrumentationRegistry.getArguments().getString("captureBottomBars") != "true") return
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val automation = instrumentation.uiAutomation
        compose.waitUntil(5_000) { keyboardIsVisible() }
        compose.waitForIdle()
        val top = compose.runOnIdle {
            ViewCompat.getRootWindowInsets(compose.activity.window.decorView)
                ?.getInsets(WindowInsetsCompat.Type.statusBars())?.top ?: 0
        }
        val screenshot = checkNotNull(automation.takeScreenshot())
        try {
            val cropped = Bitmap.createBitmap(screenshot, 0, top, screenshot.width, screenshot.height - top)
            try {
                val directory = instrumentation.targetContext.cacheDir.resolve("bottom-bars").apply { mkdirs() }
                directory.resolve("$name.png").outputStream().use {
                    check(cropped.compress(Bitmap.CompressFormat.PNG, 100, it))
                }
            } finally {
                if (cropped !== screenshot) cropped.recycle()
            }
        } finally {
            screenshot.recycle()
        }
    }

    @Test
    fun savedModelUsesDiscoveredWindowAndEffortLevels() {
        MockWebServer().use { server ->
            val defaultEffort = "fixture-deliberate"
            val selectedEffort = "fixture-quick"
            val chatRequest = LinkedBlockingQueue<JSONObject>()
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.url.encodedPath == "/v1/models") {
                        return MockResponse.Builder()
                            .setHeader("Content-Type", "application/json")
                            .body("""{"data":[{"id":"fixture","name":"Fixture model","context_length":65536,"capabilities":{"reasoning":{"supported":true,"effort":["$selectedEffort","$defaultEffort"]}}}]}""")
                            .build()
                    }
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    if (body.toString().contains("Verify my model effort")) chatRequest.offer(body)
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: {\"choices\":[{\"delta\":{\"content\":\"Model fixture reply\"}}]}\n\ndata: [DONE]\n\n")
                        .build()
                }
            }
            server.start()
            val provider = ProviderConfig(id = "fixture", name = "Fixture", url = providerUrl(server.url("/v1").toString()))
            compose.runOnIdle {
                model.saveProvider(provider)
                model.enableModel(SavedModel(provider.id, Choice("fixture", "Fixture model")), true)
            }
            compose.waitUntil(10_000) { model.state.value.assigned(AgentRole.Chat)?.choice?.contextWindow == 65536 }
            fun label(resource: Int) = compose.activity.getString(resource)
            openSettingsCategory(R.string.model_provider_settings)
            settingRow(R.string.models).performClick()
            fun openModelSettings() {
                compose.onNodeWithTag("models-list").performScrollToKey("model:fixture:fixture")
                compose.onNodeWithContentDescription(label(R.string.model_settings)).performClick()
            }
            openModelSettings()
            val contextWindow = compose.onNodeWithTag("model-context-window")
            contextWindow.performScrollTo().assertIsDisplayed()
            compose.onNodeWithText(compose.activity.getString(R.string.compaction_model_context, 65536)).assertIsDisplayed()
            compose.onNode(isDialog()).captureBottomBar("model-effort-settings")
            contextWindow.performTextReplacement("65537")
            compose.onNodeWithText(compose.activity.getString(R.string.context_size_range, 2048, 65536)).assertIsDisplayed()
            compose.onNodeWithText(label(R.string.save)).assertIsNotEnabled()
            compose.onNode(isDialog()).captureBottomBar("model-context-window-error")
            contextWindow.performTextReplacement("32768")
            compose.onNode(isDialog()).captureBottomBar("model-context-window-custom")
            compose.onNodeWithTag("model-thinking-effort").performScrollTo().assertTextContains(defaultEffort).performClick()
            compose.onNodeWithText("high").assertDoesNotExist()
            compose.onNodeWithText(selectedEffort).performClick()
            compose.onNodeWithText("80").performScrollTo().assertIsDisplayed()
            compose.onNodeWithText("70").performScrollTo().assertIsDisplayed()
            compose.onNodeWithText(label(R.string.compaction_context_percentage)).performTextReplacement("85")
            compose.onNodeWithText(label(R.string.background_compaction_threshold)).performTextReplacement("75")
            compose.onNodeWithText(label(R.string.save)).performClick()
            val updated = model.state.value.assigned(AgentRole.Chat)!!.compaction
            assertEquals(85, updated.threshold)
            assertEquals(true, updated.background)
            assertEquals(75, updated.backgroundThreshold)
            val configured = runtimeConfiguration(model.state.value, false, "").getJSONObject("provider")
            assertEquals(65536, configured.getInt("context_window"))
            assertEquals(32768, configured.getInt("context_window_override"))
            runBlocking {
                withTimeout(5_000) {
                    while (true) {
                        val saved = preferences.load().second.optJSONArray("models")?.optJSONObject(0)
                        if (saved?.optInt("context_window_override") == 32768 && saved.optInt("compact_at_percent") == 85 &&
                            saved.optString("reasoning_effort") == selectedEffort) break
                        delay(10)
                    }
                }
            }
            openModelSettings()
            contextWindow.performScrollTo().assertTextContains("32768")
            compose.onNodeWithText("85").performScrollTo().assertIsDisplayed()
            compose.onNodeWithText("75").performScrollTo().assertIsDisplayed()
            compose.onNodeWithTag("model-thinking-effort").performScrollTo().assertTextContains(selectedEffort)
            compose.onNodeWithText(label(R.string.cancel)).performClick()
            compose.runOnIdle {
                model.viewModelScope.launch { model.send("Verify my model effort", emptyList(), AgentRole.Chat) }
            }
            assertEquals(selectedEffort, chatRequest.poll(10, TimeUnit.SECONDS)?.optString("reasoning_effort"))
            openModelSettings()
            contextWindow.performScrollTo()
            compose.onNodeWithContentDescription(label(R.string.reset)).performClick()
            compose.onNodeWithText(label(R.string.save)).performClick()
            val reset = runtimeConfiguration(model.state.value, false, "").getJSONObject("provider")
            assertEquals(65536, reset.getInt("context_window"))
            assertFalse(reset.has("context_window_override"))
            assertEquals(85, reset.getInt("compact_at_percent"))
            assertEquals(selectedEffort, reset.getString("reasoning_effort"))
        }
    }

    @Test
    fun openCodeGoPublicCatalogShowsEffortInModelSettings() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("liveProviderCatalog") == "true")
        val provider = ProviderConfig(id = "go-catalog", name = "OpenCode Go (Responses)", protocol = "responses",
            url = providerUrl("https://opencode.ai/inference/go/openai/v1"))
        val id = "deepseek-v4.1-flash"
        val modelName = "DeepSeek V4.1 Flash 1017"
        compose.runOnIdle {
            model.saveProvider(provider)
            model.enableModel(SavedModel(provider.id, Choice(id, modelName)), true)
        }
        compose.waitUntil(25_000) { model.state.value.modelCatalogs[provider.id]?.loading == false }
        val catalog = model.state.value.modelCatalogs.getValue(provider.id)
        assertEquals(null, catalog.error)
        assertEquals(listOf("low", "high", "max"), catalog.choices.first { it.id == id }.effortLevels)
        openSettingsCategory(R.string.model_provider_settings)
        settingRow(R.string.models).performClick()
        compose.onNodeWithTag("models-list").performScrollToKey("model:${provider.id}:$id")
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.model_settings)).performClick()
        compose.onNode(isDialog()).captureBottomBar("opencode-go-model-effort")
        val effort = compose.onNodeWithTag("model-thinking-effort")
        effort.assertTextContains("max").performClick()
        compose.onNodeWithText("low", substring = false).assertIsDisplayed()
        compose.onNodeWithText("high", substring = false).performClick()
        compose.onNodeWithText(compose.activity.getString(R.string.save)).performClick()
        assertEquals("high", model.state.value.assigned(AgentRole.Chat)?.reasoningEffort)
    }

    @Test
    fun refreshingModelsReplacesTheCatalogWithAllPages() {
        val refreshed = AtomicBoolean(false)
        val finishRefresh = CountDownLatch(1)
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val body = when (request.url.encodedPath) {
                        "/v1/models" -> when (request.url.queryParameter("after")) {
                            "first" -> {
                                check(finishRefresh.await(10, TimeUnit.SECONDS))
                                """[{"id":"first"},{"id":"vendor/models/last","display_name":"Last page model"}]"""
                            }
                            null -> if (refreshed.get()) """{"data":[{"id":"first"}],"has_more":true,"last_id":"first"}"""
                                    else """{"data":[{"id":"old"}]}"""
                            else -> return MockResponse.Builder().code(404).build()
                        }
                        else -> return MockResponse.Builder().code(404).build()
                    }
                    return MockResponse.Builder().setHeader("Content-Type", "application/json").body(body).build()
                }
            }
            server.start()
            compose.runOnIdle {
                model.saveProvider(ProviderConfig(id = "paged", name = "Paged catalog", url = providerUrl(server.url("/v1").toString())))
            }
            compose.waitUntil(10_000) { model.state.value.modelCatalogs["paged"]?.loading == false }
            fun label(id: Int) = compose.activity.getString(id)
            compose.onNodeWithContentDescription(label(R.string.settings)).performClick()
            compose.onNodeWithText(label(R.string.model_provider_settings)).performClick()
            compose.onNodeWithText(label(R.string.models)).performClick()
            val list = compose.onNodeWithTag("models-list")
            list.performScrollToKey("model:paged:old")
            refreshed.set(true)
            val refresh = label(R.string.refresh_models)
            list.performScrollToNode(hasText(refresh))
            val refreshButton = compose.onNodeWithText(refresh)
            refreshButton.performClick()
            try {
                compose.onNodeWithTag("model-catalog-loading").assertIsDisplayed()
                compose.onNodeWithText("old").assertDoesNotExist()
                val title = compose.onNodeWithText(label(R.string.running)).fetchSemanticsNode().boundsInRoot
                val listBounds = list.fetchSemanticsNode().boundsInRoot
                assertEquals(listBounds.center.x, title.center.x, 2f)
                refreshButton.assertIsNotEnabled()
                compose.onRoot().captureBottomBar("model-settings-refreshing")
            } finally {
                finishRefresh.countDown()
            }
            compose.waitUntil(10_000) {
                model.state.value.modelCatalogs["paged"]?.choices?.any { it.id == "vendor/models/last" } == true
            }
            list.performScrollToKey("model:paged:vendor/models/last")
            compose.onNodeWithText("Last page model").assertIsDisplayed()
            assertEquals(listOf("first", "vendor/models/last"), model.state.value.modelCatalogs["paged"]?.choices?.map { it.id })
        }
    }

    @Test
    fun failedRefreshAfterChangingProviderDoesNotShowTheOldCatalog() {
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse =
                    when (request.url.encodedPath) {
                        "/former/v1/models" -> MockResponse.Builder().setHeader("Content-Type", "application/json")
                            .body("""{"data":[{"id":"old-provider-model"}]}""").build()
                        "/updated/v1/models" -> MockResponse.Builder().code(503).body("Fixture unavailable").build()
                        else -> MockResponse.Builder().code(404).build()
                    }
            }
            server.start()
            val provider = ProviderConfig(id = "edited", name = "Provider",
                url = providerUrl(server.url("/former/v1").toString()))
            compose.runOnIdle { model.saveProvider(provider) }
            compose.waitUntil(10_000) {
                model.state.value.modelCatalogs[provider.id]?.choices?.singleOrNull()?.id == "old-provider-model"
            }
            compose.runOnIdle { model.saveProvider(provider.copy(url = providerUrl(server.url("/updated/v1").toString()))) }
            compose.waitUntil(10_000) { model.state.value.modelCatalogs[provider.id]?.error?.contains("503") == true }
            val catalog = model.state.value.modelCatalogs.getValue(provider.id)
            assertFalse(catalog.loading)
            assertTrue(catalog.choices.isEmpty())
            openSettingsCategory(R.string.model_provider_settings)
            settingRow(R.string.models).performClick()
            compose.onNodeWithText(checkNotNull(catalog.error)).assertIsDisplayed()
            settingRow(R.string.refresh_models).assertIsEnabled()
            compose.onRoot().captureBottomBar("model-settings-refresh-error")
        }
    }
}
