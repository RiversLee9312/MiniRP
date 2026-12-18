package com.minirp.app

import android.content.res.Configuration
import android.view.ContextThemeWrapper
import android.view.View
import androidx.compose.foundation.layout.*
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.*
import androidx.compose.ui.viewinterop.AndroidView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.*
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import com.minirp.app.ui.*
import java.util.Locale
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertTrue
import org.junit.Assert.assertEquals
import org.junit.Test

class SettingsLayoutTest : NavigationFixture() {
    @Test fun narrowLargeText() = inspect("de", 2f)
    @Test fun narrowRtl() = inspect("ar", 1.6f)
    @Test fun normalText() = inspect("zh-CN", 1f)

    @Test fun providerActionsStayVisibleAsFieldsScroll() {
        compose.runOnIdle {
            settingsPreview = {
                Column(Modifier.fillMaxWidth().height(230.dp)) {
                    ProviderEditor(
                        ProviderConfig(name = "Fixture", url = providerUrl("https://fixture.invalid")),
                        emptyList(), onSave = {}, onDelete = null, onDismiss = {}, asPage = true,
                    )
                }
            }
        }
        val actions = compose.onNodeWithTag("provider-editor-actions")
        val before = actions.assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val fields = compose.onNodeWithTag("provider-editor-fields")
        fields.performScrollToIndex(3)
        actions.assertIsDisplayed()
        assertEquals(before, actions.fetchSemanticsNode().boundsInRoot)
    }

    @Test fun dialogUsesWindowConfiguration() {
        val provider = ProviderConfig(name = "Fixture provider", url = providerUrl("https://models.example.invalid/v1"))
        val choice = Choice("fixture-model", "Fixture model")
        val plugin = PluginInfo("demo", "Fixture plugin", false, false, emptyList(), emptyList(), emptyList())
        val state = model.state.value.copy(installedPlugins = listOf(plugin))
        for ((language, scale) in listOf("de" to 2f, "ar" to 1.6f, "zh-CN" to 1f)) {
            val locale = Locale.forLanguageTag(language)
            val pixels = compose.activity.resources.displayMetrics.widthPixels
            val dpi = pixels * 160 / 320
            val config = Configuration(compose.activity.resources.configuration).apply {
                setLocale(locale)
                setLayoutDirection(locale)
                densityDpi = dpi
                screenWidthDp = 320
                fontScale = scale
            }
            val localized = compose.activity.createConfigurationContext(config)
            var actualLanguage = ""
            var actualScale = 0f
            var actualDpi = 0
            var actualDirection = LayoutDirection.Ltr
            val stage = mutableIntStateOf(0)
            compose.runOnIdle {
                settingsPreview = {
                    key(language) {
                    AndroidView(factory = { activityContext ->
                        val wrapped = ContextThemeWrapper(activityContext, 0).apply { applyOverrideConfiguration(config) }
                        ComposeView(wrapped).apply {
                            layoutDirection = if (language == "ar") View.LAYOUT_DIRECTION_RTL else View.LAYOUT_DIRECTION_LTR
                            setContent {
                                val view = LocalView.current
                                val density = LocalDensity.current
                                val direction = LocalLayoutDirection.current
                                SideEffect {
                                    actualLanguage = view.context.resources.configuration.locales[0].toLanguageTag()
                                    actualScale = density.fontScale
                                    actualDpi = view.context.resources.configuration.densityDpi
                                    actualDirection = direction
                                }
                                MiniRPTheme(darkTheme = language == "ar") {
                                    when (stage.intValue) {
                                        0 -> ModelSettingsSheet(SavedModel(provider.id, choice), provider, false,
                                            { _, _ -> listOf("low", "high") }, {}, { _, _, _, _, _ -> })
                                        1 -> SetupHelpDialog(close = {})
                                        else -> PluginDetailsScreen(plugin, state, model, {}, {}, {})
                                    }
                                }
                            }
                        }
                    }, modifier = Modifier.fillMaxSize())
                    }
                }
            }
            compose.waitForIdle()
            fun assertTitleVisible(resource: Int) {
                val node = compose.onNodeWithText(localized.getString(resource), useUnmergedTree = true).fetchSemanticsNode()
                compose.runOnIdle {
                    val layouts = mutableListOf<TextLayoutResult>()
                    assertTrue("Title has text layout", node.config.getOrNull(SemanticsActions.GetTextLayoutResult)?.action?.invoke(layouts) == true)
                    assertTrue("Title must not be truncated", layouts.isNotEmpty() && layouts.all { result ->
                        !result.multiParagraph.didExceedMaxLines && (0 until result.lineCount).none(result::isLineEllipsized)
                    })
                    for (layout in layouts) {
                        assertEquals(scale, layout.layoutInput.density.fontScale, 0.01f)
                        assertEquals(if (language == "ar") LayoutDirection.Rtl else LayoutDirection.Ltr,
                            layout.layoutInput.layoutDirection)
                    }
                }
            }
            val dialog = compose.onNode(isDialog())
            dialog.assertIsDisplayed()
            compose.onNodeWithText(localized.getString(R.string.model_settings)).assertIsDisplayed()
            assertTitleVisible(R.string.model_settings)
            compose.runOnIdle {
                assertEquals(locale.language, Locale.forLanguageTag(actualLanguage).language)
                assertEquals(scale, actualScale, 0.01f)
                assertEquals(dpi, actualDpi)
                assertEquals(if (language == "ar") LayoutDirection.Rtl else LayoutDirection.Ltr, actualDirection)
            }
            fun assertDialogWidth() {
                val width = compose.onNode(isDialog()).fetchSemanticsNode().boundsInRoot.width / (dpi / 160f)
                assertTrue("Dialog width in dp: $width", width in 315f..325f)
            }
            assertDialogWidth()
            dialog.captureBottomBar("settings-window-$language-model")
            compose.runOnIdle { stage.intValue = 1 }
            compose.onNodeWithText(localized.getString(R.string.setup_help_title)).assertIsDisplayed()
            assertTitleVisible(R.string.setup_help_title)
            val webChoice = compose.onNode(hasText(localized.getString(R.string.setup_help_web)) and hasClickAction())
            webChoice.performScrollTo().assertIsDisplayed()
            assertTitleVisible(R.string.setup_help_web)
            assertDialogWidth()
            compose.onNode(isDialog()).captureBottomBar("settings-window-$language-help")
            webChoice.performClick().assertIsSelected()
            compose.runOnIdle { stage.intValue = 2 }
            compose.onNodeWithText(localized.getString(R.string.plugin_scope)).performClick()
            compose.onNode(hasText(localized.getString(R.string.plugin_scope)) and hasAnyAncestor(isDialog())).assertIsDisplayed()
            assertDialogWidth()
            val scopeTitle = compose.onNode(hasText(localized.getString(R.string.plugin_scope)) and hasAnyAncestor(isDialog()),
                useUnmergedTree = true).fetchSemanticsNode()
            compose.runOnIdle {
                val layouts = mutableListOf<TextLayoutResult>()
                assertTrue(scopeTitle.config.getOrNull(SemanticsActions.GetTextLayoutResult)?.action?.invoke(layouts) == true)
                assertTrue("Scope title must not be truncated", layouts.isNotEmpty() && layouts.all { result ->
                    !result.multiParagraph.didExceedMaxLines && (0 until result.lineCount).none(result::isLineEllipsized)
                })
            }
            compose.onNode(isDialog()).captureBottomBar("settings-window-$language-scope")
        }
    }

    private fun inspect(language: String, scale: Float) {
        val config = Configuration(compose.activity.resources.configuration).apply {
            setLocale(Locale.forLanguageTag(language))
            fontScale = scale
        }
        val context = compose.activity.createConfigurationContext(config)
        val provider = ProviderConfig(name = "North Coast Language Services", url = providerUrl("https://models.example.invalid/v1"))
        val choice = Choice("large-context-model-2026", "Multilingual reasoning and creative writing")
        val plugin = PluginInfo("demo", "World clock and location updates", false, false, emptyList(), emptyList(), emptyList())
        compose.waitUntil(15000) { model.state.value.pluginSettings.isNotEmpty() }
        val state = model.state.value.copy(providers = listOf(provider), installedPlugins = listOf(plugin),
            savedModels = listOf(SavedModel(provider.id, choice)), modelCatalogs = mapOf(provider.id to ModelCatalog(listOf(choice))))
        val issues = mutableListOf<String>()
        fun page(id: String, title: Int, caption: (@Composable () -> String)? = null, body: @Composable () -> Unit) {
            compose.runOnIdle {
                settingsPreview = {
                    val density = LocalDensity.current
                    CompositionLocalProvider(
                        LocalConfiguration provides config,
                        LocalContext provides context,
                        LocalDensity provides Density(density.density, scale),
                        LocalLayoutDirection provides if (language == "ar") LayoutDirection.Rtl else LayoutDirection.Ltr,
                    ) {
                        MiniRPTheme(darkTheme = language == "ar") {
                            Box(Modifier.size(if (scale > 1f) 320.dp else 400.dp, 680.dp).testTag("preview")) {
                                key(id) {
                                    SettingsPage(caption?.invoke() ?: stringResource(title), {}, remember { SnackbarHostState() },
                                        actions = { if (id == "models" || id == "providers" || id in AgentModelMode.entries.map { it.id }) HelpIconButton {} },
                                        content = body)
                                }
                            }
                        }
                    }
                }
            }
            compose.waitForIdle()
            fun verify(position: String) {
                compose.onNodeWithTag("preview").captureBottomBar("settings-$language-$id-$position")
                val nodes = compose.onAllNodes(SemanticsMatcher.keyIsDefined(SemanticsActions.GetTextLayoutResult),
                    useUnmergedTree = true).fetchSemanticsNodes()
                compose.runOnIdle {
                    for (node in nodes) {
                        // The collapsed prompt is intentionally a three-line preview.
                        if (node.config.getOrNull(SemanticsProperties.TestTag) == "setup-prompt-preview") continue
                        val layouts = mutableListOf<TextLayoutResult>()
                        node.config.getOrNull(SemanticsActions.GetTextLayoutResult)?.action?.invoke(layouts)
                        for (result in layouts) if (result.multiParagraph.didExceedMaxLines || (0 until result.lineCount).any(result::isLineEllipsized) ||
                            result.multiParagraph.height > result.size.height + 1f) {
                            issues += "$id: " + result.layoutInput.text.text.take(46)
                        }
                    }
                }
            }
            verify("start")
            val lists = compose.onAllNodes(hasScrollToIndexAction())
            if (lists.fetchSemanticsNodes().isNotEmpty()) {
                lists[0].performTouchInput { swipeUp() }
                compose.waitForIdle()
                verify("end")
            }
        }
        page("home", R.string.settings) {
            DeclaredSettingsScreen(state.pluginSettings.filter { it.plugin == "base" }, state, model, onPage = {}, onLink = {})
        }
        for (entry in state.pluginSettings.filter { it.plugin == "base" && it.type == "page" }) {
            val section = runBlocking { model.plugins.page(entry.plugin, entry.key) }
            page("section-" + entry.key, R.string.settings, { SettingTitle(section) }) {
                DeclaredSettingsScreen(
                    if (section.markdown.isBlank() && section.localizedMarkdown.isBlank() && section.assetUrl == null) section.children
                    else listOf(section.copy(type = "markdown", children = emptyList())) + section.children,
                    state, model, licenseIndex = entry.key == "notices", onPage = {}, onLink = {})
            }
        }
        page("background", R.string.background_turns) { BackgroundTurnsSettingsScreen(true, {}, model.bubbles) }
        page("providers", R.string.providers) { ProvidersScreen(state, Modifier.fillMaxSize()) {} }
        page("provider", R.string.edit_provider) { ProviderEditor(provider, state.catalog, {}, {}, {}, asPage = true) }
        page("research", R.string.research_apis) { ResearchSettingsScreen(state.research, state.fetchMode, {}) {} }
        page("plugins", R.string.plugins) { PluginsScreen(state, model, Modifier.fillMaxSize()) {} }
        page("plugin", R.string.plugins, { plugin.name }) { PluginDetailsScreen(plugin, state, model, {}, {}, {}) }
        page("models-empty", R.string.models) { ModelsScreen(state.copy(providers = emptyList()), model, Modifier.fillMaxSize()) {} }
        page("models", R.string.models) { ModelsScreen(state, model, Modifier.fillMaxSize()) {} }
        for (mode in AgentModelMode.entries) page(mode.id, R.string.agents_settings) {
            AgentModelsScreen(state.copy(modelAssignmentMode = mode), model, Modifier.fillMaxSize(), {}, {})
        }
        page("model-editor", R.string.models) {
            ModelSettingsSheet(SavedModel(provider.id, choice), provider, false, { _, _ -> listOf("low", "high") }, {}, { _, _, _, _, _ -> })
        }
        compose.onNode(isDialog()).captureBottomBar("settings-$language-model-editor-dialog")
        compose.onNodeWithText("high").performClick()
        compose.onNodeWithText("low").assertIsDisplayed().captureBottomBar("settings-$language-effort-menu")
        compose.onNodeWithText("low").performClick()
        page("help", R.string.providers) { SetupHelpDialog(close = {}) }
        compose.onNode(isDialog()).captureBottomBar("settings-$language-help-dialog")
        compose.onNodeWithText(compose.activity.getString(R.string.setup_prompt_preview)).performClick()
        compose.waitForIdle()
        compose.onNode(isDialog()).captureBottomBar("settings-$language-help-expanded")
        page("scope", R.string.plugins, { plugin.name }) { PluginDetailsScreen(plugin, state, model, {}, {}, {}) }
        compose.onNodeWithText(context.getString(R.string.plugin_scope)).performClick()
        compose.waitForIdle()
        compose.onNode(isDialog()).captureBottomBar("settings-$language-plugin-scope")
        assertTrue(issues.distinct().joinToString(), issues.isEmpty())
    }
}
