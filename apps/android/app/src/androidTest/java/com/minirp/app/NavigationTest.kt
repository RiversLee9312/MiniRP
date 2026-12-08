package com.minirp.app

import android.app.Activity
import android.content.ClipData
import android.content.ContextWrapper
import android.content.Intent
import android.graphics.Bitmap
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.view.KeyEvent
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.SemanticsNodeInteraction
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
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToKey
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.core.app.ActivityOptionsCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentModelMode
import com.minirp.app.ui.AgentModelTier
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.Choice
import com.minirp.app.ui.FullSheet
import com.minirp.app.ui.MiniRP
import com.minirp.app.ui.ProviderConfig
import com.minirp.app.ui.SavedModel
import com.minirp.app.ui.objects
import java.io.File
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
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
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class NavigationTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()
    private val preferencesScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    private val preset = UUID.randomUUID().toString()
    private val otherPreset = UUID.randomUUID().toString()
    private lateinit var presetFile: File
    private lateinit var preferences: Preferences
    private lateinit var model: ChatViewModel
    private var documentPicker by mutableStateOf<ActivityResultRegistryOwner?>(null)
    private var settingsAppearance by mutableStateOf<SettingsAppearance?>(null)

    private data class SettingsAppearance(val dark: Boolean, val largeRtl: Boolean = false)

    @Before
    fun launchPresetHome() {
        val activity = compose.activity
        compose.runOnIdle { activity.configureMiniRPWindow() }
        val app = activity.application
        val directory = temporary.newFolder()
        val context =
            object : ContextWrapper(app) {
                override fun getFilesDir(): File = directory
            }
        presetFile =
            directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json")
        presetFile.writeText("""{"name":"Navigation fixture"}""")
        presetFile.parentFile!!
            .resolve("$otherPreset.json")
            .writeText("""{"name":"Switch target"}""")
        preferences =
            Preferences(
                PreferenceDataStoreFactory.create(scope = preferencesScope) {
                    directory.resolve("preferences.preferences_pb")
                }
            )
        model = compose.runOnIdle {
            ViewModelProvider.create(
                    compose.activity,
                    viewModelFactory { initializer { ChatViewModel(app, context, preferences) } },
                )[ChatViewModel::class.java]
        }
        compose.setContent {
            val picker = documentPicker
            val appearance = settingsAppearance
            val density = LocalDensity.current
            val layout = LocalLayoutDirection.current
            val largeRtl = appearance?.largeRtl == true
            CompositionLocalProvider(
                LocalDensity provides if (largeRtl) Density(density.density, fontScale = 1.6f) else density,
                LocalLayoutDirection provides if (largeRtl) LayoutDirection.Rtl else layout,
                LocalActivityResultRegistryOwner provides (picker ?: activity),
            ) {
                MiniRP(model, darkTheme = appearance?.dark ?: isSystemInDarkTheme())
            }
        }
        compose.waitUntil(10_000) { model.state.value.ready }
        val previous = model.state.value
        compose.runOnIdle { model.chooseChat(preset) }
        compose.waitUntil(10_000) {
            val current = model.state.value
            current.preset == preset &&
                (previous.preset != preset || current.conversationViewKey != previous.conversationViewKey)
        }
    }

    @After
    fun stopFixture() {
        preferencesScope.cancel()
    }

    @Test
    fun presetGreetingUsesTheCenteredCreationActionInsteadOfTheComposer() {
        presetFile.writeText(
            """{"name":"Navigation fixture","chat_agent":{"greeting_system_message":"Open with a warm welcome."}}"""
        )
        compose.runOnIdle { model.chooseChat(preset) }
        val create = compose.onNodeWithText(compose.activity.getString(R.string.new_chat))
        compose.waitUntil(10_000) { model.state.value.chatGreeting && create.isDisplayed() }
        compose.onNodeWithTag("composer").assertDoesNotExist()
        create.performClick()
        compose.waitUntil(10_000) { model.state.value.chatId.isNotBlank() }
        compose.onNodeWithTag("composer").assertIsDisplayed()
    }

    @Test
    fun switchingPresetsFromAConversationReturnsToTheSelectedHome() {
        presetFile.writeText(
            """{"name":"Navigation fixture","chat_agent":{"greeting_system_message":"Welcome the player."}}"""
        )
        switchFromCreatedConversation(R.string.new_chat)
    }

    @Test
    fun switchingPresetsFromARoomReturnsToTheSelectedHome() {
        presetFile.writeText(
            """{"name":"Navigation fixture","chat_mode":"ensemble",
               "ensemble":{"agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"}],
                 "chats":[{"name":"Bridge","members":["ada","bryn"]}]}}"""
        )
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.method == "GET")
                        return MockResponse.Builder().setHeader("Content-Type", "application/json")
                            .body("""{"data":[{"id":"fixture"}]}""").build()
                    val ready = """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"ready","type":"function","function":{"name":"room_progress","arguments":"{\"percent\":100}"}}]}}]}"""
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: $ready\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start()
            compose.runOnIdle {
                val provider = ProviderConfig(id = "room-fixture", name = "Room fixture", url = server.url("/v1").toString())
                model.saveProvider(provider)
                model.enableModel(SavedModel(provider.id, Choice("fixture", "Fixture")), true)
            }
            switchFromCreatedConversation(R.string.new_room)
        }
    }

    private fun switchFromCreatedConversation(createLabel: Int) {
        fun label(resource: Int) = compose.activity.getString(resource)
        compose.runOnIdle { model.chooseChat(preset) }
        val create = compose.onNodeWithText(label(createLabel))
        compose.waitUntil(10_000) { create.isDisplayed() }
        create.performClick()
        compose.waitUntil(10_000) {
            model.state.value.chatId.isNotBlank() && !model.state.value.busy
        }
        compose.onNodeWithContentDescription(label(R.string.open_menu)).performClick()
        compose.onNodeWithText("Navigation fixture").performClick()
        val target = compose.onNodeWithText("Switch target")
        compose.waitUntil(10_000) { target.isDisplayed() }
        target.performClick()
        compose.waitUntil(10_000) {
            model.state.value.preset == otherPreset &&
                model.state.value.chatId.isBlank() &&
                model.state.value.ensembleChats == null
        }
        compose
            .onNode(SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading) and hasText("Switch target"))
            .assertIsDisplayed()
        compose.onNodeWithText("Bridge").assertDoesNotExist()
        // Reopen immediately after the new home arrives. Paging may deliver the new list mid-animation.
        compose.mainClock.autoAdvance = false
        try {
            compose.onNodeWithContentDescription(label(R.string.open_menu)).performClick()
            val header = compose.onNodeWithTag("library-presets")
            val positions = List(28) {
                compose.mainClock.advanceTimeByFrame()
                header.fetchSemanticsNode().positionInRoot.x
            }
            val end = positions.last()
            val distances = positions.map { kotlin.math.abs(it - end) }
            assertTrue(positions.toString(), distances.first() > 5f)
            assertTrue(positions.toString(), distances.zipWithNext().all { (before, after) -> after <= before + 1f })
            header.assertIsDisplayed()
        } finally {
            compose.mainClock.autoAdvance = true
        }
    }

    @Test
    fun settingsActionAndPluginPageReturnToTheirParent() {
        fun label(resource: Int) = compose.activity.getString(resource)
        val providerName = "Navigation provider fixture"
        compose.runOnIdle { model.saveProvider(ProviderConfig(id = "navigation-provider", name = providerName, url = "http://127.0.0.1:1/v1")) }
        compose.onNodeWithContentDescription(label(R.string.settings)).performClick()
        val categories = listOf(
            R.string.model_provider_settings, R.string.agents_settings, R.string.behavior_settings, R.string.research_apis,
            R.string.plugins, R.string.about,
        )
        compose.waitUntil(10_000) { settingRow(categories.first()).isDisplayed() }
        val positions = categories.map { settingRow(it).fetchSemanticsNode().boundsInRoot.top }
        assertTrue(positions.zipWithNext().all { (first, next) -> first < next })
        settingRow(R.string.providers).assertDoesNotExist()
        settingRow(R.string.models).assertDoesNotExist()
        settingRow(R.string.model_provider_settings).performClick()
        settingRow(R.string.providers).performClick()
        compose.waitUntil(10_000) { compose.onNodeWithText(label(R.string.add_provider)).isDisplayed() }
        compose.onNodeWithText(providerName).performClick()
        compose.waitUntil(10_000) { compose.onNodeWithText(label(R.string.api_key)).isDisplayed() }
        compose.onRoot().captureBottomBar("provider-editor-back")
        val providerBack = DirectNavigationEventInput()
        compose.runOnIdle { compose.activity.navigationEventDispatcher.addInput(providerBack) }
        try {
            compose.runOnIdle {
                providerBack.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT))
                providerBack.backProgressed(NavigationEvent(progress = 0.42f, swipeEdge = NavigationEvent.EDGE_LEFT))
                providerBack.backCancelled()
            }
            compose.onNodeWithText(label(R.string.api_key)).assertIsDisplayed()
            compose.runOnIdle { providerBack.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_LEFT)) }
            compose.runOnIdle { providerBack.backCompleted() }
            compose.waitUntil(10_000) { !compose.onNodeWithText(label(R.string.api_key)).isDisplayed() }
        } finally {
            compose.runOnIdle { compose.activity.navigationEventDispatcher.removeInput(providerBack) }
        }
        compose.onNodeWithText(providerName).performClick()
        val leaveEditor = checkNotNull(compose.onNodeWithContentDescription(label(R.string.back))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        compose.runOnIdle { leaveEditor(); leaveEditor() }
        compose.onNodeWithText(providerName).assertIsDisplayed()
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        settingRow(R.string.providers).assertIsDisplayed()
        compose.onNodeWithText(label(R.string.system_prompt)).assertDoesNotExist()
        settingRow(R.string.models).performClick()
        compose.waitUntil(10_000) { compose.onNodeWithText(label(R.string.models)).isDisplayed() }
        settingRow(R.string.title_model).assertDoesNotExist()
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        settingRow(R.string.providers).assertIsDisplayed()
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }

        settingRow(R.string.agents_settings).performClick()
        settingRow(R.string.title_model).assertIsDisplayed()
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }

        val about = runBlocking { model.pluginPage("base", "about") }
        val notices = about.children.single { it.key == "notices" }
        val noticesTitle = notices.localized(compose.activity.resources.configuration.locales[0])
        val noticesLink = compose.onNode(hasText(noticesTitle) and hasClickAction())
        settingRow(R.string.about).performClick()
        compose.waitUntil(10_000) { compose.onNodeWithTag("open-ui-rendered:base/app-info", useUnmergedTree = true).isDisplayed() }
        compose.onRoot().captureBottomBar("about-github")
        noticesLink.performClick()
        compose.waitUntil(10_000) { compose.onNodeWithText(noticesTitle).isDisplayed() }
        val component = compose.onNode(hasText(".NET") and hasClickAction())
        compose.waitUntil(10_000) { component.isDisplayed() }
        component.performClick()
        compose.waitUntil(10_000) { compose.onNodeWithText("Permission is hereby granted", substring = true).isDisplayed() }
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        compose.waitUntil(10_000) { component.isDisplayed() }
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        compose.waitUntil(10_000) { noticesLink.isDisplayed() }
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        settingRow(R.string.about).assertIsDisplayed()
    }

    @Test
    fun descriptionModelsAreAssignedIndependentlyInModelSettings() {
        MockWebServer().use { server ->
            server.enqueue(MockResponse.Builder().setHeader("Content-Type", "application/json").body("""{"data":[]}""").build())
            server.start()
            val provider = ProviderConfig(id = "media-fixture", name = "Media fixture", url = server.url("/v1").toString())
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
        }
    }

    @Test
    fun pluginSubagentModelCanBeSetIndependentlyAndRevertedToThePresetModel() {
        MockWebServer().use { server ->
            server.enqueue(MockResponse.Builder().setHeader("Content-Type", "application/json")
                .body("""{"data":[{"id":"preset-model","name":"Preset fixture"},{"id":"plugin-model","name":"Plugin fixture"}]}""")
                .build())
            server.start()
            val provider = ProviderConfig(id = "plugin-fixture", name = "Model provider fixture", url = server.url("/v1").toString())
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
            val provider = ProviderConfig(id = "agent-fixture", name = "Agent fixture", url = server.url("/v1").toString())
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
            val provider = ProviderConfig(id = "help-fixture", name = "Help fixture", url = server.url("/v1").toString())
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
            assertTrue(second.optJSONArray("tools")?.length() in listOf(null, 0))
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
            val studio = ProviderConfig(id = "studio", name = "Studio Gateway", url = server.url("/v1").toString())
            val secondary = ProviderConfig(id = "archive", name = "Archive Provider", url = server.url("/archive").toString())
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
            openEditor()
            compose.onNode(isDialog()).captureBottomBar("model-settings-editor-light")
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
    fun behaviorContainsSharedSettingsAndOpensAndroidBackgroundReplies() {
        fun label(resource: Int) = compose.activity.getString(resource)
        fun text(resource: Int) = compose.onNodeWithText(label(resource))
        compose.onNodeWithContentDescription(label(R.string.settings)).performClick()
        compose.waitUntil(10_000) { settingRow(R.string.behavior_settings).isDisplayed() }
        settingRow(R.string.background_turns).assertDoesNotExist()
        settingRow(R.string.behavior_settings).performClick()
        settingRow(R.string.language).assertIsDisplayed()
        text(R.string.appearance).assertDoesNotExist()
        val expanded = model.state.value.expandThoughts
        compose.onNode(hasText(label(R.string.expand_thoughts)) and
            SemanticsMatcher.keyIsDefined(SemanticsProperties.ToggleableState)).performClick()
        compose.waitUntil(5_000) { model.state.value.expandThoughts != expanded }
        val background = settingRow(R.string.background_turns)
        background.performClick()
        text(R.string.background_turns_description).assertIsDisplayed()
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        background.assertIsDisplayed()
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        settingRow(R.string.behavior_settings).assertIsDisplayed()
    }

    private fun settingRow(id: Int): SemanticsNodeInteraction =
        compose.onNode(hasText(compose.activity.getString(id)) and hasClickAction())

    private fun openSettingsCategory(id: Int) {
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.settings)).performClick()
        val category = settingRow(id)
        compose.waitUntil(10_000) { category.isDisplayed() }
        category.performClick()
    }

    @Test
    fun webResearchChoosesIndependentServicesAndEncryptsTheirKeys() {
        fun label(resource: Int) = compose.activity.getString(resource)
        fun text(resource: Int) = compose.onNodeWithText(label(resource))
        openSettingsCategory(R.string.research_apis)
        settingRow(R.string.fetch_mode).performClick()
        text(R.string.fetch_browser).performClick()
        compose.waitUntil(5_000) { model.state.value.fetchMode == "local" }
        settingRow(R.string.providers).performClick()
        text(R.string.research_search_provider).performClick()
        compose.onNodeWithText("Brave Search").performClick()
        text(R.string.research_fetch_provider).performClick()
        compose.onNodeWithText("Exa").performClick()
        compose.onNodeWithText("Brave Search · ${label(R.string.api_key)}").performTextInput("mock-brave-key")
        compose.onNodeWithText("Exa · ${label(R.string.api_key)}").performTextInput("mock-exa-key")
        text(R.string.save).performClick()
        compose.waitUntil(5_000) {
            val options = runBlocking { preferences.load().second }
            options.optString("search_provider") == "brave" && options.optString("fetch_provider") == "exa" &&
                options.optJSONObject("research_keys")?.optString("exa") == "mock-exa-key"
        }
        val stored = presetFile.parentFile!!.parentFile!!.parentFile!!
            .resolve("preferences.preferences_pb").readBytes().toString(Charsets.ISO_8859_1)
        assertFalse(stored.contains("mock-brave-key"))
        assertFalse(stored.contains("mock-exa-key"))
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
            val provider = ProviderConfig(id = "fixture", name = "Fixture", url = server.url("/v1").toString())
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
            compose.onNode(androidx.compose.ui.test.isDialog()).captureBottomBar("model-effort-settings")
            compose.onNodeWithTag("model-thinking-effort").assertTextContains(defaultEffort).performClick()
            compose.onNodeWithText("high").assertDoesNotExist()
            compose.onNodeWithText(selectedEffort).performClick()
            compose.onNodeWithText(compose.activity.getString(R.string.compaction_model_context, 65536)).assertIsDisplayed()
            compose.onNodeWithText("80").assertIsDisplayed()
            compose.onNodeWithText("70").performScrollTo().assertIsDisplayed()
            compose.onNodeWithText(label(R.string.compaction_context_percentage)).performTextReplacement("85")
            compose.onNodeWithText(label(R.string.background_compaction_threshold)).performTextReplacement("75")
            compose.onNodeWithText(label(R.string.save)).performClick()
            val updated = model.state.value.assigned(AgentRole.Chat)!!.compaction
            assertEquals(85, updated.threshold)
            assertEquals(true, updated.background)
            assertEquals(75, updated.backgroundThreshold)
            runBlocking {
                withTimeout(5_000) {
                    while (true) {
                        val saved = preferences.load().second.optJSONArray("models")?.optJSONObject(0)
                        if (saved?.optInt("compact_at_percent") == 85 &&
                            saved.optString("reasoning_effort") == selectedEffort) break
                        delay(10)
                    }
                }
            }
            openModelSettings()
            compose.onNodeWithText("85").assertIsDisplayed()
            compose.onNodeWithText("75").performScrollTo().assertIsDisplayed()
            compose.onNodeWithTag("model-thinking-effort").performScrollTo().assertTextContains(selectedEffort)
            compose.onNodeWithText(label(R.string.cancel)).performClick()
            compose.runOnIdle {
                model.viewModelScope.launch { model.send("Verify my model effort", emptyList(), AgentRole.Chat) }
            }
            assertEquals(selectedEffort, chatRequest.poll(10, TimeUnit.SECONDS)?.optString("reasoning_effort"))
        }
    }

    @Test
    fun sendsPickedImageAndDocumentAndAcceptsAFollowUp() {
        val chatId = UUID.randomUUID().toString()
        checkNotNull(presetFile.parentFile?.parentFile).resolve("conversations/$preset").apply { mkdirs() }
            .resolve("$chatId.json").writeText("""{"id":"$chatId","name":"Attachment fixture","messages":[],"blocks":[]}""")
        val files = temporary.newFolder()
        val note = files.resolve("attachment-fixture.txt").apply { writeText("Synthetic attachment contents.") }
        val image = files.resolve("attachment-fixture.png")
        val bitmap = Bitmap.createBitmap(4, 4, Bitmap.Config.ARGB_8888)
        try {
            image.outputStream().use { check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it)) }
        } finally {
            bitmap.recycle()
        }
        val outbound = LinkedBlockingQueue<JSONObject>()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.url.encodedPath == "/v1/models")
                        return MockResponse.Builder().body("""{"data":[{"id":"fixture"}]}""").build()
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    outbound.offer(body)
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: {\"choices\":[{\"delta\":{\"content\":\"Attachment fixture reply.\"}}]}\n\ndata: [DONE]\n\n")
                        .build()
                }
            }
            server.start()
            val provider = ProviderConfig(id = "fixture", name = "Fixture", url = server.url("/v1").toString())
            compose.runOnIdle {
                setDocumentPicker(note, image)
                model.saveProvider(provider)
                model.enableModel(SavedModel(provider.id, Choice("fixture", "Fixture")), true)
            }
            compose.waitUntil(10_000) { model.state.value.modelCatalogs[provider.id]?.loading == false }
            compose.runOnIdle { model.chooseChat(preset, chatId) }
            compose.waitUntil(10_000) {
                val state = model.state.value
                state.chatId == chatId && !state.busy && !state.preparing && state.generating == null
            }
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment)).performClick()
            compose.onNodeWithText(compose.activity.getString(R.string.choose_files)).performClick()
            compose.waitUntil(5_000) {
                compose.onNodeWithText(note.name).isDisplayed() && compose.onNodeWithText(image.name).isDisplayed()
            }
            compose.onNodeWithTag("send").assertIsEnabled().performClick()
            compose.waitUntil(15_000) {
                val state = model.state.value
                (state.replyError?.message ?: state.error)?.let { throw AssertionError("Attachment send failed: $it") }
                outbound.isNotEmpty()
            }
            val request = checkNotNull(outbound.poll())
            val body = request.getJSONArray("messages").objects().last { it.optString("role") == "user" }
                .getString("content")
            assertTrue(body.contains(note.name))
            assertTrue(body.contains(image.name))
            assertTrue(body.contains("minirp://assets/minirp.attachments/"))
            compose.waitUntil(10_000) {
                val state = model.state.value
                !state.busy && !state.preparing && state.generating == null &&
                    state.blocks.any { it.attachments.map { file -> file.name }.containsAll(listOf(note.name, image.name)) } &&
                    state.blocks.any { it.content.contains("Attachment fixture reply.") }
            }
            compose.onNodeWithTag("draft-file").assertDoesNotExist()
            val followUp = "Verify attachment follow-up"
            val input = compose.onNodeWithTag("composer")
            input.performTextInput(followUp)
            input.assertTextContains(followUp)
            compose.onNodeWithTag("send").assertIsEnabled().performClick()
            compose.waitUntil(15_000) {
                model.state.value.error?.let { throw AssertionError("Follow-up failed: $it") }
                outbound.any { it.toString().contains(followUp) }
            }
        }
    }

    @Test
    fun sendsJpegDuringPresetSetupWithTextOnlyResponsesModel() {
        val image = temporary.newFolder().resolve("preset-picture.jpg")
        val bitmap = Bitmap.createBitmap(1400, 2600, Bitmap.Config.ARGB_8888)
        try {
            image.outputStream().use { check(bitmap.compress(Bitmap.CompressFormat.JPEG, 90, it)) }
        } finally {
            bitmap.recycle()
        }
        val prompt = "Describe this preset picture"
        val firstQuestion = "What kind of world would you like to create?"
        val received = LinkedBlockingQueue<JSONObject>()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.url.encodedPath == "/v1/models") return MockResponse.Builder()
                        .body("""{"data":[{"id":"glm-5.3","input_modalities":["text"],"effort_levels":["low","high","max"]}]}""").build()
                    if (request.url.encodedPath != "/v1/responses") return MockResponse.Builder().code(404).build()
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val input = body.getJSONArray("input").toString()
                    if (prompt in input) {
                        received.offer(body)
                        return responsesFixture("picture", "glm-5.3", text = "Preset picture received.")
                    }
                    return responsesFixture("interview", "glm-5.3", text = firstQuestion)
                }
            }
            server.start()
            val provider = ProviderConfig(id = "go-fixture", name = "OpenCode Go (Responses)", protocol = "responses",
                url = server.url("/v1").toString())
            val chosen = SavedModel(provider.id, Choice("glm-5.3", "GLM-5.3", inputModalities = listOf("text"),
                effortLevels = listOf("low", "high", "max")))
            compose.runOnIdle {
                setDocumentPicker(image)
                model.saveProvider(provider)
                model.enableModel(chosen, true)
                model.assign(AgentRole.Preset, chosen)
                model.assign(AgentRole.Plugin, chosen)
            }
            compose.waitUntil(10_000) { model.state.value.modelCatalogs[provider.id]?.loading == false }
            compose.runOnIdle { model.openPresetEditor(create = true) }
            compose.waitUntil(15_000) {
                val state = model.state.value
                state.presetEditorOpen && state.presetSetupPending && !state.busy && state.generating == null &&
                    compose.onNodeWithText(firstQuestion).isDisplayed()
            }
            compose.onNodeWithTag("composer").performTextInput(prompt)
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment))
                .assertIsEnabled().performSemanticsAction(SemanticsActions.OnClick)
            val fileMenu = compose.onNodeWithText(compose.activity.getString(R.string.choose_files))
            compose.waitUntil(5_000) { fileMenu.isDisplayed() }
            fileMenu.performClick()
            compose.waitUntil(5_000) { compose.onNodeWithText(image.name).isDisplayed() }
            compose.onNodeWithTag("composer").assertTextContains(prompt)
            compose.onNodeWithTag("send").assertIsEnabled().performSemanticsAction(SemanticsActions.OnClick)
            compose.waitUntil(25_000) {
                val state = model.state.value
                (state.replyError?.message ?: state.error)?.let { throw AssertionError("Preset send failed: $it") }
                received.isNotEmpty() && compose.onNodeWithText("Preset picture received.").isDisplayed()
            }
            val request = checkNotNull(received.poll())
            assertEquals("glm-5.3", request.getString("model"))
            assertEquals("max", request.getJSONObject("reasoning").getString("effort"))
            val message = request.getJSONArray("input").objects().last { it.optString("role") == "user" }.getString("content")
            assertTrue(message.contains(image.name))
            assertTrue(message.contains("minirp://assets/minirp.attachments/"))
            assertFalse(request.getJSONArray("input").toString().contains("data:image/"))
            compose.onNodeWithTag("draft-file").assertDoesNotExist()
        }
    }

    private fun setDocumentPicker(vararg files: File) {
        val registry = object : ActivityResultRegistry() {
            override fun <I, O> onLaunch(requestCode: Int, contract: ActivityResultContract<I, O>, input: I,
                options: ActivityOptionsCompat?) {
                check(contract.createIntent(compose.activity, input).action == Intent.ACTION_OPEN_DOCUMENT)
                val selected = ClipData.newRawUri("Fixture attachments", Uri.fromFile(files.first()))
                files.drop(1).forEach { selected.addItem(ClipData.Item(Uri.fromFile(it))) }
                dispatchResult(requestCode, Activity.RESULT_OK, Intent().apply {
                    data = Uri.fromFile(files.first())
                    clipData = selected
                })
            }
        }
        documentPicker = object : ActivityResultRegistryOwner { override val activityResultRegistry = registry }
    }

    @Test
    fun openCodeGoPublicCatalogShowsEffortInModelSettings() {
        assumeTrue(InstrumentationRegistry.getArguments().getString("liveProviderCatalog") == "true")
        val provider = ProviderConfig(id = "go-catalog", name = "OpenCode Go (Responses)", protocol = "responses",
            url = "https://opencode.ai/inference/go/openai/v1")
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
    fun pluginsOpensAboveSettingsAndDoesNotReappearAfterReturningToChat() {
        fun label(resource: Int) = compose.activity.getString(resource)
        val settings = compose.onNodeWithContentDescription(label(R.string.settings))
        val plugins = compose.onNodeWithText(label(R.string.plugins))
        val install = compose.onNodeWithText(label(R.string.install_plugin))
        fun back() {
            compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        }
        repeat(2) {
            settings.performClick()
            compose.waitUntil(10_000) { plugins.isDisplayed() }
            plugins.performClick()
            compose.waitUntil(10_000) { install.isDisplayed() }
            back()
            plugins.assertIsDisplayed()
            install.assertDoesNotExist()
            back()
            settings.assertIsDisplayed()
            plugins.assertDoesNotExist()
            install.assertDoesNotExist()
        }
    }

    @Test
    fun pluginScopeAndUninstallBackReturnWithoutChangingThePlugin() {
        fun label(id: Int) = compose.activity.getString(id)
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val assets = instrumentation.context.assets
        val files = listOf("manifest.json", "index.js").associateWith { name ->
            assets.open("asset-watch/$name").use { it.readBytes() }
        }
        val archive = writeSignedPlugin(presetFile.parentFile!!.parentFile!!, preset, "asset-watch-probe", files,
            temporary.newFolder().resolve("scope-fixture.plugin"))
        compose.runOnIdle { setDocumentPicker(archive) }
        fun plugin() = model.state.value.installedPlugins.firstOrNull { it.name == "Asset watch fixture" }
        compose.onNodeWithContentDescription(label(R.string.settings)).performClick()
        settingRow(R.string.plugins).performClick()
        val install = settingRow(R.string.install_plugin)
        val pluginName = compose.onNodeWithText("Asset watch fixture")
        install.performClick()
        compose.waitUntil(10_000) { pluginName.isDisplayed() }
        instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        pluginName.assertDoesNotExist()
        assertTrue(plugin() == null)
        install.performClick()
        compose.waitUntil(10_000) { pluginName.isDisplayed() }
        compose.onNode(hasText(label(R.string.install_plugin)) and hasClickAction() and hasAnyAncestor(isDialog())).performClick()
        compose.waitUntil(10_000) { plugin() != null }
        pluginName.performClick()
        val scope = settingRow(R.string.plugin_scope)
        scope.performClick()
        val exclude = compose.onNodeWithText(label(R.string.plugin_scope_exclude))
        exclude.performClick()
        instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        compose.waitUntil(5_000) { !exclude.isDisplayed() }
        scope.assertIsDisplayed()
        assertEquals("global", plugin()?.scope?.mode?.id)
        compose.onNodeWithTag("plugin-uninstall:${checkNotNull(plugin()).id}").performClick()
        val confirmation = compose.onNodeWithText(compose.activity.getString(R.string.uninstall_plugin_title, "Asset watch fixture"))
        confirmation.assertIsDisplayed()
        instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        confirmation.assertDoesNotExist()
        scope.assertIsDisplayed()
        assertTrue(plugin() != null)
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
                model.saveProvider(ProviderConfig(id = "paged", name = "Paged catalog", url = server.url("/v1").toString()))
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
                url = server.url("/former/v1").toString())
            compose.runOnIdle { model.saveProvider(provider) }
            compose.waitUntil(10_000) {
                model.state.value.modelCatalogs[provider.id]?.choices?.singleOrNull()?.id == "old-provider-model"
            }
            compose.runOnIdle { model.saveProvider(provider.copy(url = server.url("/updated/v1").toString())) }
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

    @Test
    fun predictiveBackFinishesItsTransitionAfterReleaseAndRestoresOnCancel() {
        val recording = InstrumentationRegistry.getArguments().getString("recordPredictiveBack") == "true"
        fun hold(ms: Long = 350) {
            if (recording) android.os.SystemClock.sleep(ms)
        }
        val settings = compose.activity.getString(R.string.settings)
        val modelsAndProviders = compose.activity.getString(R.string.model_provider_settings)
        val gear = compose.onNodeWithContentDescription(settings)
        val composer = compose.onNodeWithTag("composer")
        compose.waitUntil(10_000) { composer.isDisplayed() }
        composer.performClick()
        composer.performTextInput("Predictive back draft")
        compose.assertComposerAboveIme(compose.activity, "predictive back")
        val chatX = gear.xInRoot()
        hold(500)
        gear.performClick()
        val toolbar = compose.onNodeWithText(settings)
        val original = toolbar.fetchSemanticsNode().boundsInRoot
        val input = DirectNavigationEventInput()
        compose.runOnIdle {
            compose.activity.navigationEventDispatcher.addInput(input)
        }
        fun drag(edge: Int, progress: Float) {
            compose.runOnIdle { input.backProgressed(NavigationEvent(progress = progress, swipeEdge = edge)) }
        }
        fun startGesture(edge: Int, progress: Float = 0.35f) {
            compose.runOnIdle {
                input.backStarted(NavigationEvent(swipeEdge = edge))
                input.backProgressed(NavigationEvent(progress = progress, swipeEdge = edge))
            }
        }
        try {
            hold(650)
            startGesture(NavigationEvent.EDGE_LEFT, 0.2f)
            compose.waitUntil(5_000) { gear.isDisplayed() }
            toolbar.assertIsDisplayed()
            assertTrue(toolbar.xInRoot() > original.left)
            assertTrue(gear.xInRoot() < chatX)
            hold()
            val outgoingWhileHeld = mutableListOf(toolbar.xInRoot())
            val incomingWhileHeld = mutableListOf(gear.xInRoot())
            for (progress in listOf(0.4f, 0.6f)) {
                drag(NavigationEvent.EDGE_LEFT, progress)
                outgoingWhileHeld += toolbar.xInRoot()
                incomingWhileHeld += gear.xInRoot()
                hold()
            }
            for (positions in listOf(outgoingWhileHeld, incomingWhileHeld)) {
                val travel = positions.zipWithNext { first, next -> next - first }
                assertTrue("Equal gesture increments should travel equal distances: $positions",
                    travel[0] > 0 && kotlin.math.abs(travel[1] - travel[0]) <= 2f)
            }
            compose.runOnIdle { input.backCancelled() }
            compose.onNodeWithText(modelsAndProviders).assertIsDisplayed()
            assertEquals(original, toolbar.fetchSemanticsNode().boundsInRoot)
            gear.assertDoesNotExist()
            hold(750)
            startGesture(NavigationEvent.EDGE_RIGHT, 0.2f)
            compose.waitUntil(5_000) { gear.isDisplayed() }
            toolbar.assertIsDisplayed()
            val outgoingAtRelease = toolbar.xInRoot()
            val incomingAtRelease = gear.xInRoot()
            hold(500)
            compose.mainClock.autoAdvance = false
            compose.runOnUiThread { input.backCompleted() }
            compose.mainClock.advanceTimeByFrame()
            compose.mainClock.advanceTimeByFrame()
            toolbar.assertIsDisplayed()
            gear.assertIsDisplayed()
            val outgoing = listOf(outgoingAtRelease, toolbar.xInRoot()).toMutableList()
            val incoming = listOf(incomingAtRelease, gear.xInRoot()).toMutableList()
            repeat(2) {
                compose.mainClock.advanceTimeByFrame()
                outgoing += toolbar.xInRoot()
                incoming += gear.xInRoot()
                hold(80)
            }
            val exitTravel = outgoing.zipWithNext { first, next -> next - first }
            val enterTravel = incoming.zipWithNext { first, next -> next - first }
            assertTrue("Outgoing page reversed after release: $outgoing", exitTravel.all { it >= 0 })
            assertTrue("Incoming page reversed after release: $incoming", enterTravel.all { it >= 0 })
            assertTrue("The release should already be moving on its first interval: $outgoing",
                exitTravel[1] > (outgoingAtRelease - original.left) * 0.15f)
            assertTrue("Outgoing page should speed up: $outgoing ($exitTravel)", exitTravel[2] > exitTravel[1])
            assertTrue("Incoming page should slow down: $enterTravel", enterTravel[1] > enterTravel[2] && enterTravel[2] > 0)
            compose.mainClock.advanceTimeBy(112)
            assertEquals(chatX, gear.xInRoot(), 1f)
            compose.mainClock.autoAdvance = true
            gear.assertIsDisplayed()
            toolbar.assertDoesNotExist()
            composer.assertTextContains("Predictive back draft")
            hold(750)
        } finally {
            compose.mainClock.autoAdvance = true
            compose.runOnIdle { compose.activity.navigationEventDispatcher.removeInput(input) }
        }
    }

    @Test
    fun openingSettingsSlidesBothPagesLeftWithOppositeEasing() {
        val settings = compose.activity.getString(R.string.settings)
        val gear = compose.onNodeWithContentDescription(settings)
        val toolbar = compose.onNodeWithText(settings)
        compose.waitUntil(10_000) { gear.isDisplayed() }
        val chatX = gear.xInRoot()
        compose.mainClock.autoAdvance = false
        try {
            gear.performClick()
            compose.mainClock.advanceTimeBy(48)
            val outgoing = mutableListOf(gear.xInRoot())
            val incoming = mutableListOf(toolbar.xInRoot())
            repeat(2) {
                compose.mainClock.advanceTimeBy(48)
                outgoing += gear.xInRoot()
                incoming += toolbar.xInRoot()
            }
            val exitTravel = outgoing.zipWithNext { first, next -> first - next }
            val enterTravel = incoming.zipWithNext { first, next -> first - next }
            assertTrue("Outgoing page should move left: $outgoing", outgoing.first() <= chatX && exitTravel.all { it > 0 })
            assertTrue("Outgoing page should speed up: $exitTravel", exitTravel[1] > exitTravel[0])
            assertTrue("Incoming page should move left and slow down: $enterTravel", enterTravel[0] > enterTravel[1] && enterTravel[1] > 0)
        } finally {
            compose.mainClock.autoAdvance = true
        }
        toolbar.assertIsDisplayed()
        gear.assertDoesNotExist()
    }

    private fun SemanticsNodeInteraction.xInRoot(): Float = fetchSemanticsNode().positionInRoot.x

    @Test
    fun settingsRoundTripPreservesTheComposerDraft() {
        val input = compose.onNodeWithTag("composer")
        val gear =
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.settings))
        compose.waitUntil(10_000) { input.isDisplayed() }
        input.performTextInput("A draft to keep")
        gear.performClick()
        compose
            .onNodeWithContentDescription(compose.activity.getString(R.string.back))
            .performClick()
        input.assertTextContains("A draft to keep")
    }

    @Test
    fun homePresetContainerFollowsBackAndRestoresOnCancel() {
        val heading = compose.onNode(SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading) and hasClickAction())
        val page = compose.onNodeWithTag("agent-page")
        val home = compose.onNodeWithTag("preset-home-heading")
        val homeNode = home.fetchSemanticsNode().id
        val source = heading.fetchSemanticsNode().boundsInRoot
        compose.mainClock.autoAdvance = false
        try {
            heading.performClick()
            compose.waitUntil(5_000) {
                compose.mainClock.advanceTimeByFrame()
                page.isDisplayed()
            }
            val start = page.fetchSemanticsNode().boundsInRoot
            assertTrue("The surface should expand from the title: $source -> $start",
                kotlin.math.abs(start.left - source.left) < source.width / 4 &&
                    kotlin.math.abs(start.top - source.top) < source.height)
            compose.mainClock.advanceTimeBy(96)
            val early = page.fetchSemanticsNode().boundsInRoot
            compose.onRoot().captureBottomBar("home-preset-expanding")
            compose.mainClock.advanceTimeBy(96)
            val late = page.fetchSemanticsNode().boundsInRoot
            assertTrue("Expected intermediate expansion: $start -> $early -> $late",
                start.width < early.width && early.width < late.width && early.top > late.top)
        } finally {
            compose.mainClock.autoAdvance = true
        }
        compose.waitForIdle()
        val full = page.fetchSemanticsNode().boundsInRoot
        val input = DirectNavigationEventInput()
        compose.runOnIdle { compose.activity.navigationEventDispatcher.addInput(input) }
        fun drag(progress: Float, start: Boolean = false) = compose.runOnIdle {
            val event = NavigationEvent(progress = progress, swipeEdge = NavigationEvent.EDGE_LEFT)
            if (start) input.backStarted(event)
            input.backProgressed(event)
        }
        try {
            drag(0.25f, start = true)
            compose.waitUntil(5_000) { heading.isDisplayed() && page.fetchSemanticsNode().boundsInRoot.width < full.width }
            assertEquals(homeNode, home.fetchSemanticsNode().id)
            val quarter = page.fetchSemanticsNode().boundsInRoot.width
            drag(0.45f)
            compose.waitUntil(5_000) { page.fetchSemanticsNode().boundsInRoot.width < quarter }
            val halfway = page.fetchSemanticsNode().boundsInRoot.width
            drag(0.65f)
            compose.waitUntil(5_000) { page.fetchSemanticsNode().boundsInRoot.width < halfway }
            val last = page.fetchSemanticsNode().boundsInRoot.width
            assertEquals("Equal drag increments must move the container equally", quarter - halfway, halfway - last, 3f)
            compose.runOnIdle { input.backCancelled() }
            compose.waitUntil(5_000) { page.fetchSemanticsNode().boundsInRoot == full }
            assertTrue(model.state.value.presetEditorOpen)
            drag(0.45f, start = true)
            compose.waitUntil(5_000) { heading.isDisplayed() }
            compose.runOnIdle { input.backCompleted() }
            compose.waitUntil(5_000) { !model.state.value.presetEditorOpen && !page.isDisplayed() && heading.isDisplayed() }
        } finally {
            compose.runOnIdle { compose.activity.navigationEventDispatcher.removeInput(input) }
        }
    }

    @Test
    fun homePresetTitleOpensItsAgentAndReturnsToHome() {
        val attachment = temporary.newFolder().resolve("unsent-preset.txt").apply { writeText("Fixture draft attachment.") }
        compose.runOnIdle { setDocumentPicker(attachment) }
        val heading =
            compose.onNode(
                SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading) and hasClickAction()
            )
        val presetTitle = compose.onNode(
            SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading) and
                hasText(compose.activity.getString(R.string.preset))
        )
        val chatMenu =
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.more_options))
        compose.waitUntil(10_000) { heading.isDisplayed() }
        heading.performClick()
        compose.waitUntil(10_000) { presetTitle.isDisplayed() }
        compose
            .onNodeWithText(compose.activity.getString(R.string.agentic_search))
            .assertDoesNotExist()
        compose.onNodeWithTag("composer").performTextInput("Unsaved preset draft")
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.add_attachment)).performClick()
        compose.onNodeWithText(compose.activity.getString(R.string.choose_files)).performClick()
        compose.waitUntil(5_000) { compose.onNodeWithText(attachment.name).isDisplayed() }
        chatMenu.assertDoesNotExist()
        compose
            .onNodeWithContentDescription(compose.activity.getString(R.string.back))
            .performClick()
        compose.waitUntil(5_000) { !presetTitle.isDisplayed() }
        heading.assertIsDisplayed()
        heading.performClick()
        compose.waitUntil(5_000) { model.state.value.presetEditorOpen && presetTitle.isDisplayed() }
        compose.onNodeWithTag("composer").assertTextContains("Unsaved preset draft")
        compose.waitUntil(5_000) { compose.onNodeWithText(attachment.name).isDisplayed() }
        chatMenu.assertDoesNotExist()
    }
}

class EmptyHomeTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    @Test
    fun emptyHomeOnlyOffersToCreateAPresetInItsContent() {
        var created = false
        compose.setContent {
            MaterialExpressiveTheme {
                AgentConversation(
                    state = ChatState(ready = true),
                    agent = AgentRole.Chat,
                    modifier = Modifier.fillMaxSize(),
                    onCancel = {},
                    onSend = { error("An empty home must not send a message") },
                    onModels = {},
                    onCreatePreset = { created = true },
                )
            }
        }
        compose
            .onNodeWithText(compose.activity.getString(R.string.no_presets_yet))
            .assertIsDisplayed()
        compose.onNodeWithTag("composer").assertDoesNotExist()
        compose.onNodeWithText(compose.activity.getString(R.string.create_preset)).performClick()
        compose.runOnIdle { assertEquals(true, created) }
    }
}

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
        val setupChoice = "One character without delegated search."
        fun toolCall(index: Int, name: String, arguments: String = "{}") =
            JSONObject().put("index", index).put("id", "setup-$index").put("type", "function")
                .put("function", JSONObject().put("name", name).put("arguments", arguments))
        val server = MockWebServer()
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
                    val lastRole = messages.getJSONObject(messages.length() - 1).getString("role")
                    val delta =
                        when {
                            chat -> JSONObject().put("content", "Chat reply after navigating")
                            body.contains(setupChoice) && lastRole != "tool" ->
                                JSONObject().put(
                                    "tool_calls",
                                    JSONArray()
                                        .put(toolCall(0, "configure_experience", """{"mode":"character","agentic_search":false}"""))
                                        .put(toolCall(1, "finish_preset_setup")),
                                )
                            body.contains(setupChoice) -> JSONObject().put("content", "Preset ready.")
                            body.contains("Start the preset setup interview now") -> JSONObject().put("content", firstQuestion)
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
                                .put("url", server.url("/v1").toString())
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
                .onNodeWithText("Start the preset setup interview now", substring = true)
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
