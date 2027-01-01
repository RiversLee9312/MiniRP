package com.minirp.app

import android.view.KeyEvent
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTextInput
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.ArchivedChatHistory
import com.minirp.app.ui.ArchivedChatPicker
import com.minirp.app.ui.ArchivedHistoryPage
import com.minirp.app.ui.Choice
import com.minirp.app.ui.DisplayAssets
import com.minirp.app.ui.EnsembleChat
import com.minirp.app.ui.EnsembleMemberToolbar
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PageScaffold
import com.minirp.app.ui.ProviderConfig
import com.minirp.app.ui.SavedModel
import com.minirp.app.ui.TraceBlock
import kotlinx.coroutines.runBlocking
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class NavigationTest : NavigationFixture() {
    @Test
    fun ensembleReadingAnimationControlsReadingSpeedAndPersists() {
        openSettingsCategory(R.string.behavior_settings)
        val list = compose.onNodeWithTag("declared-settings-list")
        val label = compose.activity.getString(R.string.ensemble_reading_animation)
        val toggle = settingRow(R.string.ensemble_reading_animation)
        val slider = compose.onNodeWithTag("reading-speed-slider")
        compose.waitUntil(10_000) {
            compose.onAllNodesWithTag("declared-settings-list").fetchSemanticsNodes().size == 1 && list.isDisplayed()
        }
        list.performScrollToNode(hasText(label))
        assertTrue(model.state.value.ensembleReadingAnimation)
        toggle.performClick()
        compose.waitUntil(8_000) { !model.state.value.ensembleReadingAnimation &&
            !runBlocking { preferences.load().second.optBoolean("ensemble_reading_animation", true) } }
        slider.assertDoesNotExist()
        toggle.performClick()
        compose.waitUntil(8_000) { model.state.value.ensembleReadingAnimation &&
            runBlocking { preferences.load().second.optBoolean("ensemble_reading_animation", false) } }
        list.performScrollToNode(SemanticsMatcher.expectValue(SemanticsProperties.TestTag, "reading-speed-slider"))
        slider.assertIsDisplayed()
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
                    val delta = CodeModeFixture.delta("ready", "roomProgress", org.json.JSONObject().put("percent", 100))
                    val ready = """{"choices":[{"delta":$delta}]}"""
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: $ready\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start()
            compose.runOnIdle {
                val provider = ProviderConfig(id = "room-fixture", name = "Room fixture", url = providerUrl(server.url("/v1").toString()))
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
    fun workspaceDrawerShowsThePresetAndImportControls() {
        fun label(resource: Int) = compose.activity.getString(resource)
        compose.onNodeWithContentDescription(label(R.string.open_menu)).performClick()
        val title = compose.onNodeWithTag("library-presets").assertIsDisplayed()
        compose.onRoot().captureBottomBar("drawer-workspace-single")
        title.performClick()
        val import = compose.onNodeWithContentDescription(label(R.string.import_menu))
        import.assertIsDisplayed()
        compose.onRoot().captureBottomBar("drawer-workspace-single-presets")
        import.performClick()
        compose.onNodeWithText(label(R.string.import_preset)).assertIsDisplayed()
        compose.onRoot().captureBottomBar("drawer-workspace-import-menu")
    }

    @Test
    fun archivedRoomShowsReadOnlyHistory() {
        val scene = EnsembleChat("lighthouse", "旧灯塔", listOf("guard"))
        val line = "潮水退了，旧灯塔的门还开着。"
        val history = ArchivedHistoryPage(listOf(TraceBlock("archive-note", speaker = "守夜人", content = line)), null)
        val assets = DisplayAssets({}, "fixture-preset", "fixture-room", scene.id) { _, _ -> null }
        compose.runOnIdle {
            settingsPreview = {
                MiniRPTheme(darkTheme = false) {
                    var archived by remember { mutableStateOf<EnsembleChat?>(null) }
                    PageScaffold(
                        topBar = { EnsembleMemberToolbar(archived?.name ?: "雾港巡夜", back = { archived = null }) },
                        snackbarHost = {},
                        drawBehindNavigation = true,
                    ) {
                        if (archived != null) {
                            ArchivedChatHistory({ history }, { byteArrayOf() }, assets, null)
                        }
                    }
                    if (archived == null) ArchivedChatPicker({ listOf(scene) }, {}, { archived = it }, rememberLazyListState())
                }
            }
        }
        val entry = compose.onNodeWithText(scene.name)
        compose.waitUntil(5_000) { entry.isDisplayed() }
        compose.onNode(isDialog()).captureBottomBar("room-archived-chats")
        entry.performClick()
        compose.onNodeWithText(line).assertIsDisplayed()
        compose.onNodeWithTag("composer").assertDoesNotExist()
        compose.onRoot().captureBottomBar("room-archived-history")
    }

    @Test
    fun settingsActionAndPluginPageReturnToTheirParent() {
        fun label(resource: Int) = compose.activity.getString(resource)
        val settingsList = compose.onNodeWithTag("declared-settings-list")
        fun showCategory(resource: Int) = settingsList.performScrollToNode(hasText(label(resource)) and hasClickAction())
        val providerName = "Navigation provider fixture"
        compose.runOnIdle { model.saveProvider(ProviderConfig(id = "navigation-provider", name = providerName, url = providerUrl("http://127.0.0.1:1/v1"))) }
        compose.onNodeWithContentDescription(label(R.string.settings)).performClick()
        val categories = listOf(
            R.string.model_provider_settings to "model-group", R.string.agents_settings to "agents",
            R.string.behavior_settings to "behavior", R.string.research_apis to "research",
            R.string.plugins to "plugins", R.string.about to "about",
        )
        compose.waitUntil(10_000) { settingRow(categories.first().first).isDisplayed() }
        val indexForKey = settingsList.fetchSemanticsNode().config[SemanticsProperties.IndexForKey]
        assertEquals(-1, indexForKey("device-settings"))
        compose.onNodeWithTag("workspace-runtime-setting").assertDoesNotExist()
        val positions = categories.map { (_, key) -> indexForKey("base/$key") }
        assertTrue(positions.all { it >= 0 })
        assertTrue(positions.zipWithNext().all { (first, next) -> first < next })
        for ((resource, _) in categories) {
            showCategory(resource)
            settingRow(resource).assertIsDisplayed()
        }
        showCategory(R.string.model_provider_settings)
        settingRow(R.string.providers).assertDoesNotExist()
        settingRow(R.string.models).assertDoesNotExist()
        settingRow(R.string.model_provider_settings).performClick()
        settingRow(R.string.providers).performClick()
        compose.waitUntil(10_000) { compose.onNodeWithText(label(R.string.add_provider)).isDisplayed() }
        compose.onNodeWithText(providerName).performClick()
        val providerFields = compose.onNodeWithTag("provider-editor-fields")
        compose.waitUntil(10_000) { providerFields.isDisplayed() }
        providerFields.performScrollToNode(hasText(label(R.string.api_key)))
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
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }
        settingRow(R.string.providers).assertIsDisplayed()
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }

        showCategory(R.string.agents_settings)
        settingRow(R.string.agents_settings).performClick()
        compose.onNodeWithTag("agent-models-by-role").performClick()
        val modelList = compose.onNodeWithTag("models-list")
        modelList.performScrollToNode(hasText(label(R.string.chat)) and hasClickAction())
        settingRow(R.string.chat).assertIsDisplayed()
        modelList.performScrollToNode(hasText(label(R.string.world)) and hasClickAction())
        settingRow(R.string.world).assertIsDisplayed()
        val assignmentIndex = modelList.fetchSemanticsNode().config[SemanticsProperties.IndexForKey]
        assertTrue(assignmentIndex("assignment:env") >= 0)
        assertEquals(-1, assignmentIndex("assignment:title"))
        compose.activityRule.scenario.onActivity { it.onBackPressedDispatcher.onBackPressed() }

        val about = runBlocking { model.plugins.page("base", "about") }
        val notices = about.children.single { it.key == "notices" }
        val noticesTitle = notices.localized(compose.activity.resources.configuration.locales[0])
        val noticesLink = compose.onNode(hasText(noticesTitle) and hasClickAction())
        showCategory(R.string.about)
        settingRow(R.string.about).performClick()
        compose.waitUntil(10_000) { compose.onNodeWithTag("open-ui-rendered:base/app-info", useUnmergedTree = true).isDisplayed() }
        compose.onRoot().captureBottomBar("about-github")
        settingsList.performScrollToNode(hasText(noticesTitle) and hasClickAction())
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
        showCategory(R.string.about)
        settingRow(R.string.about).assertIsDisplayed()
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

    @Test
    fun webResearchChoosesIndependentServicesAndEncryptsTheirKeys() {
        fun label(resource: Int) = compose.activity.getString(resource)
        fun text(resource: Int) = compose.onNodeWithText(label(resource))
        openSettingsCategory(R.string.research_apis)
        settingRow(R.string.fetch_mode).performClick()
        text(R.string.fetch_browser).assertDoesNotExist()
        text(R.string.fetch_api).performClick()
        compose.waitUntil(5_000) { model.state.value.fetchMode == "api" }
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
        val files = assetWatchFixtureFiles(assets)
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
