package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.content.res.Configuration
import android.view.View
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.LayoutDirection
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.BackgroundTurnsSettingsScreen
import com.minirp.app.ui.ChatToolbar
import com.minirp.app.core.CoreClient
import com.minirp.app.core.appLocale
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PageScaffold
import com.minirp.app.ui.SettingsPage
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceHeader
import com.minirp.app.ui.TraceHeading
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.WorkspaceTurnEvents
import com.minirp.app.ui.appLanguageTags
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class AndroidLocalizationFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder(ApplicationProvider.getApplicationContext<Context>().cacheDir)

    @Test
    fun spanishTraceUsesSingularAndPlural() {
        val context = localizedContext("es")
        val tools = mutableIntStateOf(1)
        compose.setContent {
            CompositionLocalProvider(LocalContext provides context, LocalConfiguration provides context.resources.configuration) {
                MaterialExpressiveTheme {
                    TraceHeading(TraceHeader("tools", false, tools.intValue, false)) {}
                }
            }
        }
        compose.onNodeWithText("1 acción").assertIsDisplayed()
        compose.runOnIdle { tools.intValue = 2 }
        compose.onNodeWithText("2 acciones").assertIsDisplayed()
    }

    @Test
    fun spanishNativeCommandErrorAppearsInTheConversation() {
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(localizedContext("es")) { override fun getFilesDir() = directory }
        val state = MutableStateFlow(ChatState())
        assertEquals("es", context.appLocale().language)
        val expected = context.getString(R.string.core_error_choose_chat)
        runBlocking(Dispatchers.IO) {
            CoreClient(context, this).use { core ->
                withTimeout(15_000) { core.events.first { it.optString("kind") == "ready" } }
                core.send(JSONObject().put("op", "resume_run").put("agent", "chat"))
                val error = withTimeout(15_000) {
                    core.events.first { it.optString("kind") == "error" && it.optString("agent") == "chat" }
                }
                assertEquals("core_error_choose_chat", error.optString("message_key"))
                WorkspaceTurnEvents(state) { context.getString(R.string.error) }.receive(error)
            }
        }
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(emptyList(), false, replyError = state.value.replyError?.message)
            }
        }
        compose.onNodeWithText(expected).assertIsDisplayed()
    }

    @Test
    fun bundledLanguagesRenderSettingsAndMirrorTheComposerWhenNeeded() {
        val languages = appLanguageTags(compose.activity.resources).map { Locale.forLanguageTag(it).toLanguageTag() }
        val rtlLanguages = setOf("ar", "fa", "he", "ug", "ur")
        val context = mutableStateOf(localizedContext(languages.first()))
        val settings = mutableStateOf(true)
        val english = localizedContext("en")
        val englishFallbacks = mutableListOf<String>()
        compose.runOnIdle { compose.activity.configureMiniRPWindow() }
        compose.setContent {
            val current = context.value
            val config = current.resources.configuration
            val direction = if (config.layoutDirection == View.LAYOUT_DIRECTION_RTL) LayoutDirection.Rtl else LayoutDirection.Ltr
            val snackbars = remember { SnackbarHostState() }
            CompositionLocalProvider(
                LocalContext provides current,
                LocalConfiguration provides config,
                LocalLayoutDirection provides direction,
                LocalActivityResultRegistryOwner provides compose.activity,
            ) {
                MiniRPTheme(darkTheme = !settings.value) {
                    if (settings.value) {
                        SettingsPage(stringResource(R.string.background_turns), {}, snackbars) {
                            BackgroundTurnsSettingsScreen(enabled = true, onChange = {})
                        }
                    } else {
                        val name = stringResource(R.string.background_turns)
                        val state = ChatState(ready = true, preset = "fixture", chatId = "fixture-chat",
                            presetName = "MiniRP", chatName = name, presetChatHintSeen = true,
                            blocks = listOf(TraceBlock("reply", content = stringResource(R.string.background_turns_description))))
                        PageScaffold(topBar = { ChatToolbar(state, {}, {}, {}) }, snackbarHost = {}, drawBehindNavigation = true) {
                            AgentConversation(state, AgentRole.Chat, Modifier.fillMaxSize(), {}, { true }, {})
                        }
                    }
                }
            }
        }
        fun assertUnclipped(resource: Int, direction: LayoutDirection, tag: String) {
            val value = context.value.getString(resource)
            if (tag.substringBefore('-') != "en" && value == english.getString(resource)) englishFallbacks += tag
            val node = compose.onNodeWithText(value, useUnmergedTree = true).assertIsDisplayed().fetchSemanticsNode()
            val layouts = mutableListOf<TextLayoutResult>()
            compose.runOnIdle {
                assertTrue(node.config.getOrNull(SemanticsActions.GetTextLayoutResult)?.action?.invoke(layouts) == true)
            }
            assertTrue("No layouts for $value", layouts.isNotEmpty())
            for (layout in layouts) {
                assertEquals(direction, layout.layoutInput.layoutDirection)
                assertTrue("Text truncated: $value", !layout.multiParagraph.didExceedMaxLines &&
                    (0 until layout.lineCount).none(layout::isLineEllipsized))
            }
        }
        for (tag in languages) {
            compose.runOnIdle { context.value = localizedContext(tag); settings.value = true }
            val direction = if (tag.substringBefore('-') in rtlLanguages) LayoutDirection.Rtl else LayoutDirection.Ltr
            assertUnclipped(R.string.background_turns_description, direction, tag)
            compose.onRoot().captureBottomBar("locale-$tag-background")
            compose.runOnIdle { settings.value = false }
            compose.onNodeWithTag("composer").assertIsDisplayed()
            val attachment = compose.onNodeWithTag("composer-add-attachment").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            val send = compose.onNodeWithTag("send").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
            assertEquals("$tag composer direction", direction == LayoutDirection.Rtl, attachment.center.x > send.center.x)
            compose.onRoot().captureBottomBar("locale-$tag-chat")
        }
        assertTrue("Settings fell back to English for $englishFallbacks", englishFallbacks.isEmpty())
    }

    private fun localizedContext(tag: String): Context {
        val app = ApplicationProvider.getApplicationContext<Context>()
        return app.createConfigurationContext(Configuration(app.resources.configuration).apply { setLocale(Locale.forLanguageTag(tag)) })
    }
}
