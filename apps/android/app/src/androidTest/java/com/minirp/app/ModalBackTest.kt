package com.minirp.app

import android.os.ParcelFileDescriptor
import android.os.SystemClock
import android.provider.Settings
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent
import androidx.activity.ComponentActivity
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.Button
import androidx.compose.material3.Text
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToKey
import androidx.compose.ui.test.performTextInput
import androidx.test.filters.SdkSuppress
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.AddModelByIdDialog
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ArchivedChatPicker
import com.minirp.app.ui.AssignmentSheet
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.Choice
import com.minirp.app.ui.CopilotHistorySheet
import com.minirp.app.ui.EnsembleActivity
import com.minirp.app.ui.EnsembleActivityRoster
import com.minirp.app.ui.EnsembleChat
import com.minirp.app.ui.EnsemblePresenceNote
import com.minirp.app.ui.FullSheet
import com.minirp.app.ui.LegacyLanguageSheet
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PluginPicker
import com.minirp.app.ui.PluginPickerHost
import com.minirp.app.ui.ProviderConfig
import com.minirp.app.ui.ProviderEditor
import com.minirp.app.ui.QuoteAttachment
import com.minirp.app.ui.QuoteAttachmentCard
import com.minirp.app.ui.RoomLoading
import com.minirp.app.ui.RoomLoadingScreen
import com.minirp.app.ui.SavedModel
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test

@SdkSuppress(minSdkVersion = 34)
class ModalBackTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    private val instrumentation get() = InstrumentationRegistry.getInstrumentation()

    @Test
    fun activityRosterVirtualizesLongCastAndReturnsToItsCapsule() {
        val cast = (1..40).map { Choice("actor-$it", "Character $it") }
        val direct = EnsembleChat("direct", "Debug", emptyList(), privateParticipant = cast[0].id)
        val lab = EnsembleChat("lab", "Night lab", cast.map(Choice::id))
        var activity by mutableStateOf(listOf(EnsembleActivity(lab.id, cast[0].id, cast[0].name)))
        compose.setContent {
            MiniRPTheme {
                Box(Modifier.fillMaxSize(), contentAlignment = Alignment.BottomCenter) {
                    EnsembleActivityRoster(activity, cast, listOf(lab, direct), activity, emptyMap(), null, debug = {})
                }
            }
        }
        val capsule = compose.onNodeWithTag("ensemble-thinking")
        val dialog = compose.onNode(isDialog())
        capsule.performClick()
        text(R.string.room_character_activity).assertIsDisplayed()
        val wrench = compose.onNodeWithTag("room-debug:actor-1", useUnmergedTree = true)
        val spinner = compose.onNodeWithTag("room-active:actor-1", useUnmergedTree = true)
        assertTrue(wrench.fetchSemanticsNode().boundsInRoot.right <= spinner.fetchSemanticsNode().boundsInRoot.left)
        dialog.captureBottomBar("activity-roster-start")
        compose.runOnIdle { activity = emptyList() }
        spinner.assertDoesNotExist()
        compose.runOnIdle { activity = listOf(EnsembleActivity(lab.id, cast[0].id, cast[0].name)) }
        spinner.assertIsDisplayed()
        val roster = compose.onNodeWithTag("room-character-roster")
        roster.performScrollToKey("actor-20")
        compose.onNodeWithText("Character 20").assertIsDisplayed()
        dialog.captureBottomBar("activity-roster-middle")
        roster.performScrollToKey("actor-40")
        compose.onNodeWithText("Character 40").assertIsDisplayed()
        text(R.string.close).assertIsDisplayed()
        dialog.captureBottomBar("activity-roster-end")
        edgeBack(commit = false)
        compose.onNodeWithText("Character 40").assertIsDisplayed()
        edgeBack(commit = true)
        compose.waitUntil(8_000) { !dialog.isDisplayed() }
        capsule.assertIsDisplayed()
    }

    @Test
    fun assignmentPickerBackDismissesKeyboardFirstAndThenTheSheet() {
        val saved = SavedModel("fixture", Choice("fixture-model", "Fixture model"))
        var visible by mutableStateOf(true)
        var dismissals = 0
        compose.runOnIdle { compose.activity.enableEdgeToEdge() }
        compose.setContent {
            MiniRPTheme {
                Text("Model picker parent")
                if (visible) AssignmentSheet(AgentRole.Chat, ChatState(savedModels = listOf(saved)), {
                    dismissals++
                    visible = false
                }, { error("Back selected a model") }, { error("Back opened settings") })
            }
        }
        val search = text(R.string.search_models)
        search.performClick()
        search.performTextInput("Fixture")
        compose.waitUntil(8_000) { imeShown() }
        backKey()
        compose.waitUntil(8_000) { !imeShown() }
        search.assertTextContains("Fixture")
        compose.runOnIdle { assertEquals(0, dismissals) }
        edgeBack(commit = false)
        search.assertIsDisplayed()
        compose.runOnIdle { assertEquals(0, dismissals) }
        edgeBack(commit = true)
        compose.waitUntil(5_000) { !search.isDisplayed() }
        compose.onNodeWithText("Model picker parent").assertIsDisplayed()
        compose.runOnIdle { assertEquals(1, dismissals) }
    }

    @Test
    fun providerEditorBackClosesDropdownAndDeleteDialogBeforeTheSheet() {
        val provider = ProviderConfig(id = "fixture", name = "Provider fixture", url = "https://fixture.invalid/v1")
        var visible by mutableStateOf(true)
        var deleted = 0
        compose.setContent {
            MiniRPTheme {
                Text("Provider editor parent")
                if (visible) ProviderEditor(provider, emptyList(), {},
                    onDelete = { deleted++ }, onDismiss = { visible = false })
            }
        }
        compose.onNodeWithText("OpenAI Chat Completions", substring = true).performClick()
        compose.onNodeWithText("Anthropic Messages").assertIsDisplayed()
        backKey()
        compose.onNodeWithText("Anthropic Messages").assertDoesNotExist()
        text(R.string.save).assertIsDisplayed()
        text(R.string.delete_provider).performClick()
        val confirmation = compose.onNodeWithText(compose.activity.getString(R.string.delete_provider_question, provider.name))
        confirmation.assertIsDisplayed()
        edgeBack(commit = false)
        confirmation.assertIsDisplayed()
        backKey()
        confirmation.assertDoesNotExist()
        text(R.string.save).assertIsDisplayed()
        backKey()
        compose.waitUntil(5_000) { !text(R.string.save).isDisplayed() }
        compose.onNodeWithText("Provider editor parent").assertIsDisplayed()
        compose.runOnIdle { assertEquals(0, deleted) }
    }

    @Test
    fun historyArchiveLanguageAndQuoteSheetsReturnToTheirCaller() {
        var sheet by mutableStateOf<Int?>(null)
        val names = listOf("Open fixture history", "Open fixture trace", "Open fixture archive", "Open fixture languages")
        val titles = listOf(R.string.copilot_history, R.string.copilot_trace, R.string.ensemble_archived_chats, R.string.language)
        compose.setContent {
            MiniRPTheme {
                Column {
                    names.forEachIndexed { index, name ->
                        Button(onClick = { sheet = index }) { Text(name) }
                    }
                    QuoteAttachmentCard(QuoteAttachment("fixture", "Quoted fixture"))
                }
                val close = { sheet = null }
                when (sheet) {
                    0, 1 -> CopilotHistorySheet(sheet == 1, close,
                        { JSONObject().put("items", JSONArray()) }, null, { byteArrayOf() })
                    2 -> ArchivedChatPicker({ listOf(EnsembleChat("archived", "Archived fixture", emptyList())) },
                        close, { error("Back opened an archived conversation") }, rememberLazyListState())
                    3 -> LegacyLanguageSheet(close)
                }
            }
        }
        names.zip(titles).forEach { (name, title) ->
            val opener = compose.onNodeWithText(name)
            opener.performClick()
            text(title).assertIsDisplayed()
            edgeBack(commit = false)
            text(title).assertIsDisplayed()
            backKey()
            compose.waitUntil(5_000) { !text(title).isDisplayed() }
            opener.assertIsDisplayed()
        }
        compose.onNodeWithTag("sent-quote:fixture").performClick()
        text(R.string.quote_reply).assertIsDisplayed()
        backKey()
        compose.waitUntil(5_000) { !text(R.string.quote_reply).isDisplayed() }
        compose.onNodeWithTag("sent-quote:fixture").assertIsDisplayed()
    }

    @Test
    fun addModelAndRoomLoadingKeepTheirStateOnCancelledBack() {
        var modal by mutableStateOf("model")
        var stops = 0
        compose.setContent {
            MiniRPTheme {
                Button(onClick = { modal = "loading" }) { Text("Open fixture room") }
                when (modal) {
                    "model" -> AddModelByIdDialog({ modal = "" }) { error("Back added a model") }
                    "loading" -> RoomLoadingScreen(RoomLoading("fixture", 1, 3, .48f, emptyList())) {
                        stops++
                        modal = ""
                    }
                }
            }
        }
        text(R.string.add_model_by_id).assertIsDisplayed()
        edgeBack(commit = false)
        text(R.string.add_model_by_id).assertIsDisplayed()
        backKey()
        text(R.string.add_model_by_id).assertDoesNotExist()
        compose.onNodeWithText("Open fixture room").performClick()
        text(R.string.stop).assertIsDisplayed()
        edgeBack(commit = false)
        text(R.string.stop).assertIsDisplayed()
        compose.runOnIdle { assertEquals(0, stops) }
        backKey()
        text(R.string.stop).assertDoesNotExist()
        compose.runOnIdle { assertEquals(1, stops) }
    }

    @Test
    fun backClosesOnlyTheTopSheetWhenAQuotedMessageOpensAnother() {
        var historyVisible by mutableStateOf(true)
        compose.setContent {
            MiniRPTheme {
                Text("Conversation fixture")
                if (historyVisible) FullSheet("History fixture", { historyVisible = false }) {
                    QuoteAttachmentCard(QuoteAttachment("nested", "Nested quoted text"))
                }
            }
        }
        compose.onNodeWithTag("sent-quote:nested").performClick()
        text(R.string.quote_reply).assertIsDisplayed()
        edgeBack(commit = false, heightFraction = .75f)
        text(R.string.quote_reply).assertIsDisplayed()
        edgeBack(commit = true, heightFraction = .75f)
        compose.waitUntil(5_000) { !text(R.string.quote_reply).isDisplayed() }
        compose.onNodeWithTag("sent-quote:nested").assertIsDisplayed()
        backKey()
        compose.waitUntil(5_000) { !historyVisible }
        compose.onNodeWithText("Conversation fixture").assertIsDisplayed()
    }

    @Test
    fun dialogBackKeepsAnUnsubmittedPresenceNoteAndReleasesAPluginPicker() {
        var noteOpen by mutableStateOf(true)
        val picker = PluginPicker()
        val caller = CoroutineScope(Dispatchers.Default)
        try {
            compose.setContent {
                MiniRPTheme {
                    Text("Room fixture")
                    if (noteOpen) EnsemblePresenceNote(EnsembleChat("scene", "Fixture scene", emptyList()),
                        { noteOpen = false }) { _, _ -> error("Back submitted the presence note") }
                    PluginPickerHost(picker)
                }
            }
            val note = text(R.string.ensemble_presence_note)
            note.performClick()
            note.performTextInput("Unsubmitted fixture")
            compose.waitUntil(8_000) { imeShown() }
            backKey()
            compose.waitUntil(8_000) { !imeShown() }
            note.assertTextContains("Unsubmitted fixture")
            backKey()
            note.assertDoesNotExist()
            repeat(2) {
                val request = caller.async {
                    picker.request(JSONObject().put("name", "Picker fixture").put("picker", "file"))
                }
                val consent = compose.onNodeWithText(compose.activity.getString(R.string.plugin_resource_request, "Picker fixture"))
                compose.waitUntil(5_000) { consent.isDisplayed() }
                backKey()
                assertEquals(0, runBlocking { withTimeout(5_000) { request.await() } }.getJSONArray("files").length())
                consent.assertDoesNotExist()
            }
            compose.onNodeWithText("Room fixture").assertIsDisplayed()
        } finally { caller.cancel() }
    }

    private fun text(id: Int) = compose.onNodeWithText(compose.activity.getString(id))

    private fun backKey() {
        instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
        compose.waitForIdle()
    }

    private fun imeShown() = ParcelFileDescriptor.AutoCloseInputStream(
        instrumentation.uiAutomation.executeShellCommand("dumpsys input_method"),
    ).bufferedReader().use { output -> output.lineSequence().any { it.trim() == "mInputShown=true" } }

    private fun edgeBack(commit: Boolean, heightFraction: Float = .5f) {
        val context = instrumentation.targetContext
        assumeTrue(Settings.Secure.getInt(context.contentResolver, "navigation_mode", 0) == 2)
        val bounds = compose.activity.windowManager.currentWindowMetrics.bounds
        val y = bounds.top + bounds.height() * heightFraction
        val start = SystemClock.uptimeMillis()
        fun pointer(action: Int, x: Float) {
            val event = MotionEvent.obtain(start, SystemClock.uptimeMillis(), action, x, y, 0)
            try {
                event.source = InputDevice.SOURCE_TOUCHSCREEN
                assertTrue(instrumentation.uiAutomation.injectInputEvent(event, true))
            } finally { event.recycle() }
        }
        pointer(MotionEvent.ACTION_DOWN, 1f)
        for (step in 1..8) {
            SystemClock.sleep(24L)
            pointer(MotionEvent.ACTION_MOVE, bounds.width() * step * .04f)
        }
        pointer(if (commit) MotionEvent.ACTION_UP else MotionEvent.ACTION_CANCEL, bounds.width() * .32f)
        compose.waitForIdle()
    }
}
