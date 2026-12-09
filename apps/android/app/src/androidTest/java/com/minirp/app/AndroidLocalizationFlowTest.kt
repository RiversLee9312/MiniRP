package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.content.res.Configuration
import androidx.activity.ComponentActivity
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.core.CoreClient
import com.minirp.app.core.appLocale
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.TraceHeader
import com.minirp.app.ui.TraceHeading
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.WorkspaceTurnEvents
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class AndroidLocalizationFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder(ApplicationProvider.getApplicationContext<Context>().cacheDir)

    @Test
    fun spanishTraceUsesSingularAndPlural() {
        val context = spanishContext()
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
        val context = object : ContextWrapper(spanishContext()) { override fun getFilesDir() = directory }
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
                WorkspaceTurnEvents(state, null) { context.getString(R.string.error) }.receive(error)
            }
        }
        compose.setContent {
            MaterialExpressiveTheme {
                TraceLog(emptyList(), false, replyError = state.value.replyError?.message)
            }
        }
        compose.onNodeWithText(expected).assertIsDisplayed()
    }

    private fun spanishContext(): Context {
        val app = ApplicationProvider.getApplicationContext<Context>()
        return app.createConfigurationContext(Configuration(app.resources.configuration).apply { setLocale(Locale.forLanguageTag("es")) })
    }
}
