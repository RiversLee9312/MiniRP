package com.minirp.app

import android.content.ContextWrapper
import android.app.Activity
import android.content.Intent
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.Rect
import android.graphics.pdf.PdfDocument
import android.net.Uri
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup
import android.view.inspector.WindowInspector
import android.webkit.WebView
import androidx.core.view.ViewCompat
import android.view.WindowManager
import androidx.activity.enableEdgeToEdge
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.click
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isRoot
import androidx.compose.ui.test.printToString
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToKey
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.printToString
import androidx.compose.ui.test.swipeDown
import androidx.core.app.ActivityOptionsCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.core.CoreClient
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.io.File
import java.security.MessageDigest
import java.util.Base64
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import java.util.zip.ZipFile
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
import org.junit.Assert.*
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class PlatformToolFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun newPresetDelegatesFirstSigningDebuggingAndPublishingThenRollsDiceWithPlugin() = checkPluginFlow(steer = false)

    @Test
    fun pluginResultSteersPresetAfterTheFinalWait() = checkPluginFlow(steer = true)

    private fun checkPluginFlow(steer: Boolean) {
        val app = compose.activity.application
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) {
            override fun getFilesDir(): File = directory
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val fixture = ToolModel(directory.resolve("workspace"), steer)
        MockWebServer().use { server ->
            server.dispatcher = fixture
            server.start()
            try {
                val preferences = Preferences(
                    PreferenceDataStoreFactory.create(scope = scope) {
                        directory.resolve("flow.preferences_pb")
                    }
                )
                runBlocking {
                    preferences.save(
                        JSONArray().put(json(
                            "id" to "fixture",
                            "name" to "Fixture",
                            "protocol" to "openai",
                            "model" to "fixture",
                            "url" to providerEndpoint(server.url("/v1").toString()),
                        )),
                        json("professional_mode" to true, "models" to JSONArray()
                            .put(json("provider" to "fixture", "id" to "fixture", "name" to "Parent model",
                                "input_modalities" to JSONArray().put("text").put("image/jpeg")))
                            .put(json("provider" to "fixture", "id" to "plugin-fixture", "name" to "Worker model",
                                "input_modalities" to JSONArray().put("text").put("image/png")))),
                    )
                }
                val model = compose.runOnIdle {
                    ViewModelProvider.create(
                        compose.activity,
                        viewModelFactory { initializer { ChatViewModel(app, context, preferences) } },
                    )[ChatViewModel::class.java]
                }
                val document = AtomicReference<File>()
                val registry = object : ActivityResultRegistry(), ActivityResultRegistryOwner {
                    override val activityResultRegistry: ActivityResultRegistry get() = this

                    override fun <I, O> onLaunch(
                        requestCode: Int, contract: ActivityResultContract<I, O>, input: I,
                        options: ActivityOptionsCompat?,
                    ) {
                        val selected = checkNotNull(document.getAndSet(null))
                        val chooser = contract.createIntent(compose.activity, input)
                        if (chooser.action == Intent.ACTION_CREATE_DOCUMENT) {
                            assertEquals(selected.extension, chooser.getStringExtra(Intent.EXTRA_TITLE)?.substringAfterLast('.'))
                            if (selected.extension == "jsonl") assertEquals("application/x-ndjson", chooser.type)
                        } else {
                            assertEquals(Intent.ACTION_OPEN_DOCUMENT, chooser.action)
                            assertEquals("*/*", chooser.type)
                            assertTrue(chooser.getStringArrayExtra(Intent.EXTRA_MIME_TYPES)?.all { it == "*/*" } != false)
                        }
                        dispatchResult(requestCode, Activity.RESULT_OK, Intent().setData(Uri.fromFile(selected)))
                    }
                }
                compose.activityRule.scenario.onActivity {
                    it.enableEdgeToEdge()
                    it.window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
                }
                compose.setContent {
                    CompositionLocalProvider(LocalActivityResultRegistryOwner provides registry) { MiniRP(model) }
                }
                fun label(id: Int) = compose.activity.getString(id)
                fun waitFor(condition: () -> Boolean) {
                    try {
                        compose.waitUntil(90_000) {
                            fixture.failure.get()?.let { throw AssertionError("Tool flow failed", it) }
                            condition()
                        }
                    } catch (timeout: androidx.compose.ui.test.ComposeTimeoutException) {
                        val state = model.state.value
                        throw AssertionError("Timed out at ${fixture.progress()}, busy=${state.busy}, " +
                            "editor=${state.presetEditorOpen}, generation=${state.generating?.id}, " +
                            "workers=${state.blocks.mapNotNull { it.pluginStatus.takeIf(String::isNotEmpty) }.distinct()}", timeout)
                    }
                }
                fun waitForPanel(condition: () -> Boolean) {
                    try {
                        waitFor(condition)
                    } catch (failure: Throwable) {
                        throw AssertionError(compose.onAllNodes(isRoot()).printToString(maxDepth = 12), failure)
                    }
                }
                fun exportTranscript(scope: String, button: SemanticsNodeInteraction): List<JSONObject> {
                    val file = directory.resolve("$scope-transcript.jsonl")
                    document.set(file)
                    button.assertIsEnabled().performClick()
                    waitFor { file.isFile && file.length() > 0 && !model.state.value.archiveBusy }
                    compose.waitForIdle()
                    return file.readLines().map(::JSONObject).also {
                        assertEquals(scope, it.first().getString("scope"))
                    }
                }
                fun hideKeyboard() {
                    val decor = compose.activity.window.decorView
                    compose.runOnIdle {
                        WindowCompat.getInsetsController(compose.activity.window, decor).hide(WindowInsetsCompat.Type.ime())
                    }
                    waitFor { ViewCompat.getRootWindowInsets(decor)?.isVisible(WindowInsetsCompat.Type.ime()) == false }
                }
                fun send(message: String) {
                    val field = compose.onNodeWithTag("composer")
                    field.performTextInput(message)
                    field.performImeAction()
                }

                val create = compose.onNodeWithText(label(R.string.create_preset))
                waitFor { model.state.value.ready && create.isDisplayed() }
                assertEquals("", model.state.value.preset)
                create.performClick()
                waitFor {
                    model.state.value.presetEditorOpen && !model.state.value.busy &&
                        model.state.value.blocks.any { it.content == Interview }
                }
                val savedPreset = directory.resolve("workspace/presets/${model.state.value.preset}.library")
                assertEquals("real", savedPreset.readPresetLibrary().getString("date_mode"))
                fun pressedBack() = InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
                val inAgentPage = hasAnyAncestor(hasTestTag("agent-page"))
                fun pageIcon(id: Int) = compose.onNode(hasContentDescription(label(id)) and inAgentPage)
                fun pageExport(): SemanticsNodeInteraction {
                    val inline = pageIcon(R.string.export_transcript)
                    val overflow = pageIcon(R.string.more_options)
                    waitFor { inline.isDisplayed() || overflow.isDisplayed() }
                    if (inline.isDisplayed()) return inline
                    overflow.performClick()
                    val item = compose.onNodeWithText(label(R.string.export_transcript))
                    waitFor { item.isDisplayed() }
                    return item
                }
                if (!steer) {
                    pageIcon(R.string.back).assertDoesNotExist()
                    compose.onNode(hasTestTag("transcript"))
                        .performTouchInput { swipeDown() }
                    assertTrue(model.state.value.presetEditorOpen)
                    pressedBack()
                    waitFor { pageIcon(R.string.settings).isDisplayed() }
                    assertTrue(model.state.value.presetEditorOpen)
                    pageIcon(R.string.settings).performClick()
                    val settingsTitle = compose.onNodeWithText(label(R.string.settings))
                    waitFor { settingsTitle.isDisplayed() }
                    assertTrue(model.state.value.presetSetupPending && model.state.value.presetEditorOpen)
                    compose.onNodeWithContentDescription(label(R.string.back)).performClick()
                    waitFor { pageIcon(R.string.open_menu).isDisplayed() }
                    pageIcon(R.string.open_menu).performClick()
                    val presetLibrary = compose.onNode(hasText(label(R.string.choose_preset)) and inAgentPage)
                    waitFor { presetLibrary.isDisplayed() }
                    pressedBack()
                    waitFor { !presetLibrary.isDisplayed() }
                    assertTrue(model.state.value.presetEditorOpen)
                }
                val activity = compose.onNodeWithTag("subagents-action")
                activity.assertDoesNotExist()
                val pluginModels = compose.onNodeWithTag("agent-model:plugin")
                pluginModels.assertTextContains("Parent model").performScrollTo().assertIsDisplayed().performClick()
                val workerModel = compose.onNodeWithText("Worker model")
                waitForPanel { workerModel.isDisplayed() }
                workerModel.performClick()
                waitFor { pluginModels.isDisplayed() }
                pluginModels.assertTextContains("Worker model")
                send(SetupRequest)
                hideKeyboard()
                waitFor { activity.isDisplayed() }
                activity.performClick()
                val running = model.state.value.blocks.single { it.pluginStatus == "running" }
                assertTrue(running.pluginAgentId.isNotBlank())
                val workerRow = compose.onNodeWithTag("plugin-agent:${running.pluginAgentId}")
                waitForPanel { workerRow.isDisplayed() }
                workerRow.assertTextContains(ProjectName)
                    .assertTextContains(label(R.string.running)).performClick()
                val trace = compose.onNodeWithTag("plugin-agent-trace")
                waitFor { trace.isDisplayed() }
                val exportRun = compose.onNode(hasContentDescription(label(R.string.export_transcript)) and
                    hasAnyAncestor(hasTestTag("plugin-agent-trace")))
                exportRun.assertIsNotEnabled()
                waitFor {
                    if (steer) fixture.parentAnswerStarted.count == 0L && model.state.value.generating?.id == "preset"
                    else !model.state.value.busy && model.state.value.blocks.any { it.content == WaitingForWorker }
                }
                fixture.continueWorker.countDown()
                waitFor {
                    !model.state.value.busy && model.state.value.blocks.any { it.content == SetupReply } &&
                        model.state.value.installedPlugins.any { it.name == ProjectName }
                }
                if (steer) assertFalse(model.state.value.blocks.any { it.content == WaitingForWorker })
                val workerReply = compose.onNodeWithText("Plugin published.")
                val finishedStatus = compose.onNodeWithText(label(R.string.plugin_run_finished))
                try {
                    waitFor { workerReply.isDisplayed() && finishedStatus.isDisplayed() }
                } catch (failure: androidx.compose.ui.test.ComposeTimeoutException) {
                    val latest = compose.onNodeWithContentDescription(label(R.string.latest_message))
                    throw AssertionError(
                        "Worker transcript after completion. Reply visible=${workerReply.isDisplayed()}, " +
                            "status visible=${finishedStatus.isDisplayed()}, return-to-latest visible=${latest.isDisplayed()}",
                        failure,
                    )
                }
                val transcriptRecords = exportTranscript("plugin", exportRun)
                assertEquals(running.pluginRun, transcriptRecords.first().getString("run"))
                assertTrue(transcriptRecords.drop(1).any { it.optString("content") == "Plugin published." })
                assertTrue(transcriptRecords.drop(1).all { it.optString("plugin_run") == running.pluginRun })
                pressedBack()
                try {
                    compose.waitUntil(5_000) { workerRow.isDisplayed() }
                } catch (failure: androidx.compose.ui.test.ComposeTimeoutException) {
                    throw AssertionError(
                        "Back from worker trace. Editor open=${model.state.value.presetEditorOpen}, " +
                            "trace visible=${trace.isDisplayed()}, setup pending=${model.state.value.presetSetupPending}",
                        failure,
                    )
                }
                workerRow.assertTextContains(label(R.string.plugin_run_finished))
                val closeWorkers = compose.onNode(hasContentDescription(label(R.string.close)) and hasAnyAncestor(isDialog()))
                closeWorkers.performClick()
                try {
                    compose.waitUntil(5_000) { !workerRow.isDisplayed() && activity.isDisplayed() }
                } catch (failure: androidx.compose.ui.test.ComposeTimeoutException) {
                    throw AssertionError(
                        "Back from the worker list. Editor open=${model.state.value.presetEditorOpen}, " +
                            "list visible=${workerRow.isDisplayed()}, close visible=${closeWorkers.isDisplayed()}",
                        failure,
                    )
                }
                val calendar = savedPreset.readPresetLibrary()
                assertEquals("plugin", calendar.getString("date_mode"))
                assertEquals("2032-02-29", calendar.getString("sim_date"))
                val worker = model.state.value.blocks.single { it.pluginStatus == "finished" }
                assertEquals(ProjectName, worker.pluginAgentName)
                assertTrue(model.state.value.blocks.any { it.pluginRun == worker.pluginRun && it.content == "Plugin published." })
                waitFor { pageIcon(R.string.back).isDisplayed() }
                pageIcon(R.string.open_menu).assertDoesNotExist()
                pageIcon(R.string.settings).assertIsDisplayed()
                if (!steer) {
                    val card = model.state.value.blocks.single { it.openUiHostAction == "preset-home" }
                    fun findCard(view: View): WebView? = when (view) {
                        is WebView -> view.takeIf {
                            it.tag == card.id && it.isShown && it.isAttachedToWindow && it.getGlobalVisibleRect(Rect())
                        }
                        is ViewGroup -> (0 until view.childCount).firstNotNullOfOrNull { findCard(view.getChildAt(it)) }
                        else -> null
                    }
                    fun cardButton(click: Boolean): Boolean {
                        val complete = CountDownLatch(1)
                        val result = AtomicReference<String>()
                        val expected = JSONObject.quote(label(R.string.preset_return_home))
                        compose.activityRule.scenario.onActivity {
                            val view = WindowInspector.getGlobalWindowViews().firstNotNullOfOrNull(::findCard)
                            if (view == null) complete.countDown()
                            else view.evaluateJavascript(
                                "(() => { const b = document.querySelector('button'); " +
                                    "if (b?.textContent.trim() !== $expected) return false; " +
                                    (if (click) "b.click(); " else "") + "return true; })()"
                            ) { value -> result.set(value); complete.countDown() }
                        }
                        return complete.await(3, TimeUnit.SECONDS) && result.get() == "true"
                    }
                    val transcript = compose.onNode(hasTestTag("transcript"))
                    transcript.performScrollToKey("open-ui:${card.id}")
                    waitFor { cardButton(click = false) }
                    send(PresetLockRequest)
                    waitFor { fixture.presetLockStarted.count == 0L && model.state.value.generating?.id == "preset" }
                    pageIcon(R.string.back).assertDoesNotExist()
                    pressedBack()
                    transcript.performScrollToKey("open-ui:${card.id}")
                    waitFor { cardButton(click = true) }
                    compose.waitForIdle()
                    assertTrue(model.state.value.presetEditorOpen)
                    fixture.releasePresetLock.countDown()

                    waitFor { !model.state.value.busy && model.state.value.generating == null &&
                        model.state.value.blocks.any { it.pluginStatus == "running" } && !model.state.value.presetExitLocked }
                    // The worker and its subscribed report outlive the current
                    // parent Execution and may finish while the editor is closed.
                    pageIcon(R.string.back).assertIsDisplayed()
                    transcript.performScrollToKey("open-ui:${card.id}")
                    waitFor { cardButton(click = false) }
                    val editorPage = compose.onNodeWithTag("agent-page")
                    val fullPage = editorPage.fetchSemanticsNode().boundsInRoot
                    compose.mainClock.autoAdvance = false
                    try {
                        assertTrue(cardButton(click = true))
                        compose.waitUntil(5_000) {
                            compose.mainClock.advanceTimeByFrame()
                            val bounds = editorPage.fetchSemanticsNode().boundsInRoot
                            bounds.width < fullPage.width && bounds.height < fullPage.height
                        }
                        val closingPage = editorPage.fetchSemanticsNode().boundsInRoot
                        assertTrue("Completing setup should shrink the editor towards the home title",
                            closingPage.width > 0f && closingPage.height > 0f && closingPage.top > fullPage.top)
                        assertTrue("The editor must remain open during the closing animation", model.state.value.presetEditorOpen)
                    } finally {
                        compose.mainClock.autoAdvance = true
                    }
                    waitFor { !model.state.value.presetEditorOpen }
                    waitFor { compose.onNodeWithText(label(R.string.preset_home_hint)).isDisplayed() }
                    compose.onNode(
                        hasText(model.state.value.presetName) and hasClickAction() and
                            SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading)
                    ).performClick()
                    waitFor { model.state.value.presetEditorOpen && pageIcon(R.string.back).isDisplayed() }
                    assertTrue(model.state.value.presetHomeHintSeen)
                    assertTrue(model.state.value.blocks.any { it.pluginStatus == "running" })
                    fixture.releaseWorkerLock.countDown()
                    waitFor { model.state.value.blocks.any { it.content == PresetLockReply } &&
                        !model.state.value.presetExitLocked }
                    transcript.performScrollToKey("open-ui:${card.id}")
                    waitFor { compose.onNodeWithTag("open-ui-rendered:${card.id}").isDisplayed() && cardButton(click = false) }
                    waitFor { cardButton(click = true) }
                    waitFor { !model.state.value.presetEditorOpen }
                    compose.onNodeWithTag("preset-home-heading").assertExists()
                } else pageIcon(R.string.back).performClick()
                waitFor { !model.state.value.presetEditorOpen }
                if (!steer) {
                    compose.onNodeWithText(label(R.string.preset_home_hint)).assertDoesNotExist()
                    compose.onNode(
                        hasText(model.state.value.presetName) and hasClickAction() and
                            SemanticsMatcher.keyIsDefined(SemanticsProperties.Heading)
                    ).performClick()
                    waitFor { pageIcon(R.string.back).isDisplayed() }
                    pageIcon(R.string.back).performClick()
                    waitFor { !model.state.value.presetEditorOpen }
                    assertTrue(model.state.value.presetHomeHintSeen)

                    val finishedPreset = model.state.value.preset
                    compose.onNodeWithContentDescription(label(R.string.open_menu)).performClick()
                    val library = compose.onNodeWithTag("library-presets")
                    waitFor { library.isDisplayed() }
                    library.performClick()
                    val createDraft = compose.onNodeWithContentDescription(label(R.string.create_preset))
                    waitFor { createDraft.isDisplayed() }
                    createDraft.performClick()
                    waitFor {
                        model.state.value.preset != finishedPreset && model.state.value.presetSetupPending &&
                            model.state.value.presetEditorOpen && !model.state.value.busy
                    }
                    pageIcon(R.string.open_menu).performClick()
                    val previousPreset = compose.onNode(
                        hasText(FinishedPresetName) and inAgentPage and hasClickAction()
                    )
                    waitFor { previousPreset.isDisplayed() }
                    previousPreset.performClick()
                    waitFor { model.state.value.preset == finishedPreset && !model.state.value.presetEditorOpen }
                }
                send(DiceRequest)
                waitFor {
                    !model.state.value.busy && model.state.value.blocks.any { it.content == DiceReply }
                }
                if (!steer) {
                    waitFor { compose.onNodeWithText(label(R.string.preset_chat_hint)).isDisplayed() }
                    compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                    compose.onNodeWithText(label(R.string.preset)).performClick()
                    waitFor { pageIcon(R.string.back).isDisplayed() }
                    val presetTranscript = exportTranscript("preset", pageExport())
                    assertTrue(presetTranscript.any { it.optString("content") == SetupReply })
                    assertFalse(presetTranscript.any { it.optString("content") == DiceReply })
                    pageIcon(R.string.back).performClick()
                    waitFor { !model.state.value.presetEditorOpen }
                    assertTrue(model.state.value.presetChatHintSeen)
                    compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                    compose.onNodeWithText(label(R.string.world)).performClick()
                    waitFor { pageIcon(R.string.back).isDisplayed() }
                    send(EnvLockRequest)
                    waitFor { fixture.envStarted.count == 0L && model.state.value.generating?.id == "env" }
                    pageExport().assertIsNotEnabled()
                    if (compose.onNodeWithText(label(R.string.export_transcript)).isDisplayed()) pressedBack()
                    pageIcon(R.string.back).performClick()
                    waitFor { !pageIcon(R.string.back).isDisplayed() }
                    assertEquals("env", model.state.value.generating?.id)
                    fixture.releaseEnv.countDown()
                    waitFor { !model.state.value.busy && model.state.value.blocks.any { it.content == EnvLockReply } }
                    compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                    compose.onNodeWithText(label(R.string.world)).performClick()
                    waitFor { pageIcon(R.string.back).isDisplayed() }
                    val worldTranscript = exportTranscript("env", pageExport())
                    assertTrue(worldTranscript.any { it.optString("content") == EnvLockReply })
                    assertFalse(worldTranscript.any { it.optString("content") == DiceReply })
                    pageIcon(R.string.back).performClick()
                    waitFor { !pageIcon(R.string.back).isDisplayed() }
                }
                val pdf = directory.resolve("asset-probe.pdf")
                val fixturePdf = PdfDocument()
                try {
                    val page = fixturePdf.startPage(PdfDocument.PageInfo.Builder(100, 200, 1).create())
                    page.canvas.drawColor(Color.RED)
                    fixturePdf.finishPage(page)
                    pdf.outputStream().use(fixturePdf::writeTo)
                } finally { fixturePdf.close() }
                document.set(pdf)
                val addAttachment = compose.onNodeWithContentDescription(label(R.string.add_attachment))
                addAttachment.assertIsEnabled().performSemanticsAction(SemanticsActions.OnClick)
                val chooseFiles = compose.onNodeWithText(label(R.string.choose_files))
                waitFor { chooseFiles.isDisplayed() }
                chooseFiles.performClick()
                waitFor { compose.onNodeWithText(pdf.name).isDisplayed() }
                send(AssetRequest)
                waitFor {
                    !model.state.value.busy && model.state.value.blocks.any { it.content == AssetReply }
                }
                compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                compose.onNodeWithText(label(R.string.share_room)).performClick()
                val chatTranscript = exportTranscript("chat", compose.onNodeWithText(label(R.string.export_transcript)))
                assertTrue(chatTranscript.any { it.optString("content") == AssetReply })
                val attachment = chatTranscript.single { it.has("attachments") }.getJSONArray("attachments").getJSONObject(0)
                assertEquals(pdf.name, attachment.getString("name"))
                assertEquals("application/pdf", attachment.getString("mime"))
                assertEquals(2, attachment.length())
                assertTrue(model.state.value.chatId.isNotBlank())
                val preset = model.state.value.preset
                val room = model.state.value.chatId
                val plugin = model.state.value.installedPlugins.single { it.name == ProjectName }
                val menu = compose.onNodeWithContentDescription(label(R.string.open_menu))
                val presetSelector = compose.onNodeWithTag("library-presets")
                val choosePreset = label(R.string.choose_preset)
                val importMenu = compose.onNodeWithContentDescription(label(R.string.import_menu))
                val importPreset = compose.onNodeWithText(label(R.string.import_preset))
                fun openLibrary() {
                    try {
                        compose.runOnIdle {
                            val window = compose.activity.window
                            WindowCompat.getInsetsController(window, window.decorView)
                                .hide(WindowInsetsCompat.Type.ime())
                        }
                        compose.waitForIdle()
                        if (presetSelector.isDisplayed()) return
                        waitFor { menu.isDisplayed() }
                        menu.performTouchInput { click() }
                        waitFor { presetSelector.isDisplayed() }
                    } catch (error: Throwable) {
                        throw AssertionError(compose.onRoot(useUnmergedTree = true).printToString(), error)
                    }
                }
                fun openPresetList() {
                    openLibrary()
                    if (!importMenu.isDisplayed()) presetSelector.performClick()
                    waitFor { importMenu.isDisplayed() }
                    presetSelector.assertTextContains(choosePreset)
                    importPreset.assertDoesNotExist()
                }
                fun pickFromLibrary(id: String, option: Int, file: File) {
                    val row = compose.onNodeWithTag("library-choice-$id")
                    waitFor { row.isDisplayed() }
                    row.performTouchInput { longClick() }
                    document.set(file)
                    compose.onNodeWithText(label(option)).performClick()
                    waitFor { !model.state.value.archiveBusy && file.isFile && file.length() > 0 }
                }
                val exportedRoom = directory.resolve("portable.minirp-room")
                openLibrary()
                pickFromLibrary(room, R.string.export_save, exportedRoom)
                ZipFile(exportedRoom).use { assertNotNull(it.getEntry("conversations/$preset/$room.json")) }
                val exported = directory.resolve("portable.minirp-preset")
                openPresetList()
                pickFromLibrary(preset, R.string.export_preset, exported)
                val saved = directory.resolve("portable.minirp-save")
                openPresetList()
                pickFromLibrary(preset, R.string.export_save, saved)
                val overlay = "plugins/writable-assets/${plugin.packageName}.${plugin.signer}/$preset/notes"
                ZipFile(saved).use { archive ->
                    val edited = archive.getInputStream(archive.getEntry(overlay)).reader().use { it.readText() }
                    assertEquals("Intro\n中文 TOKEN-44\nClosing\n", edited.removePrefix("\uFEFF"))
                }
                openPresetList()
                document.set(exported)
                importMenu.performClick()
                waitFor { importPreset.isDisplayed() }
                importPreset.performClick()
                waitFor { document.get() == null && !model.state.value.archiveBusy }
                assertTrue(model.state.value.error, model.state.value.error == null)
                assertEquals(preset, model.state.value.preset)
                assertEquals(room, model.state.value.chatId)
                val standalone = directory.resolve("standalone.plugin")
                val fixtureSettings = compose.onNodeWithText(PluginSettingsTitle)
                waitFor {
                    model.state.value.pluginSettings.any { it.plugin == plugin.id && it.key == "fixture-settings" }
                }
                compose.onNodeWithContentDescription(label(R.string.settings)).performClick()
                val plugins = compose.onNodeWithText(label(R.string.plugins))
                waitFor { plugins.isDisplayed() }
                fixtureSettings.assertDoesNotExist()
                plugins.performClick()
                val baseRow = compose.onNodeWithTag("plugin:base")
                waitFor { baseRow.isDisplayed() }
                baseRow.performClick()
                compose.onNodeWithTag("plugin-export:base").assertDoesNotExist()
                compose.onNodeWithTag("plugin-enabled:base").assertDoesNotExist()
                compose.onNodeWithTag("plugin-uninstall:base").assertDoesNotExist()
                val back = compose.onNodeWithContentDescription(label(R.string.back))
                back.performClick()
                val row = compose.onNodeWithTag("plugin:${plugin.id}")
                waitFor { row.isDisplayed() }
                val externalExport = compose.onNodeWithTag("plugin-export:${plugin.id}")
                externalExport.assertDoesNotExist()
                row.performClick()
                val details = compose.onNodeWithTag("plugin-details:${plugin.id}")
                details.performScrollToKey("${plugin.id}/fixture-settings")
                fixtureSettings.assertIsDisplayed().performClick()
                val diagnostic = compose.onNodeWithText(PluginSettingsToggle)
                waitFor { diagnostic.isDisplayed() }
                back.performClick()
                details.performScrollToKey("identity")
                val enabled = compose.onNodeWithTag("plugin-enabled:${plugin.id}")
                waitFor { enabled.isDisplayed() }
                enabled.assertIsOn().performClick()
                waitFor { model.state.value.installedPlugins.any { it.id == plugin.id && !it.enabled } }
                enabled.assertIsOff()
                waitFor { externalExport.isDisplayed() }
                document.set(standalone)
                externalExport.performClick()
                waitFor { !model.state.value.archiveBusy && standalone.isFile && standalone.length() > 0 }
                assertArrayEquals(directory.resolve("workspace/plugins/${plugin.id}.plugin").readBytes(), standalone.readBytes())
                enabled.performClick()
                waitFor { model.state.value.installedPlugins.any { it.id == plugin.id && it.enabled } }
                enabled.assertIsOn()
                val uninstall = compose.onNodeWithTag("plugin-uninstall:${plugin.id}")
                uninstall.performClick()
                compose.onNode(hasText(label(R.string.cancel)) and hasAnyAncestor(isDialog())).performClick()
                uninstall.performClick()
                compose.onNode(hasText(label(R.string.remove_plugin)) and hasAnyAncestor(isDialog())).performClick()
                waitFor { baseRow.isDisplayed() && model.state.value.installedPlugins.none { it.id == plugin.id } }
                row.assertDoesNotExist()
                val restored = CoreClient(object : ContextWrapper(app) {
                    override fun getFilesDir() = directory.resolve("restored").apply { mkdirs() }
                }, scope)
                try {
                    val imported = runBlocking {
                        restored.query(json("op" to "archive_import", "type" to "save", "path" to saved.path))
                    }
                    assertEquals(preset, imported.getString("preset"))
                    assertArrayEquals(standalone.readBytes(),
                        directory.resolve("restored/workspace/plugins/${plugin.id}.plugin").readBytes())
                    val restoredRoom = directory.resolve("restored/workspace/conversations/$preset/$room.library")
                    assertEquals(room, restoredRoom.readRoomHead().getJSONObject("room").getString("id"))
                    assertTrue(directory.resolve("restored/workspace/$overlay").readText().contains("TOKEN-44"))
                } finally {
                    restored.close()
                }
                assertNull(fixture.failure.get())
            } finally {
                fixture.continueWorker.countDown()
                fixture.releaseParentAnswer.countDown()
                fixture.releasePresetLock.countDown()
                fixture.releaseWorkerLock.countDown()
                fixture.releaseEnv.countDown()
                scope.cancel()
            }
        }
    }

    private class ToolModel(private val workspace: File, private val steer: Boolean) : Dispatcher() {
        val failure = AtomicReference<Throwable>()
        val continueWorker = CountDownLatch(1)
        val parentAnswerStarted = CountDownLatch(1)
        val releaseParentAnswer = CountDownLatch(1)
        val presetLockStarted = CountDownLatch(1)
        val releasePresetLock = CountDownLatch(1)
        val releaseWorkerLock = CountDownLatch(1)
        val envStarted = CountDownLatch(1)
        val releaseEnv = CountDownLatch(1)
        private val presetRound = AtomicInteger()
        private val workerRound = AtomicInteger()
        fun progress() = "parent ${presetRound.get()}, worker ${workerRound.get()}"
        private val presetLockRound = AtomicInteger()
        private lateinit var workerId: String
        private lateinit var workerRun: String
        private val diceRound = AtomicInteger()
        private val assetRound = AtomicInteger()
        private var pageSample = ""
        private val callId = AtomicInteger()
        private lateinit var draft: File
        private lateinit var manifest: JSONObject
        private lateinit var manifestUrl: String
        private lateinit var indexUrl: String
        private lateinit var signer: String
        private lateinit var fixtureHandler: String

        override fun dispatch(request: RecordedRequest): MockResponse = try {
            val body = JSONObject(request.body?.utf8().orEmpty())
            val messages = body.getJSONArray("messages")
            val system = messages.getJSONObject(0).getString("content")
            val history = (0 until messages.length()).map(messages::getJSONObject)
            val result = history.latestToolResult()
            val userText = history.lastOrNull { it.optString("role") == "user" }?.optString("content")
            val delta = when {
                result == null -> json("content" to "Waiting for the tool result.")
                system.startsWith("You are PluginAgent working on") -> {
                    assertEquals("plugin-fixture", body.getString("model"))
                    if (userText?.contains(PluginLockRequest) == true) {
                        assertTrue("The plugin lock probe was never released", releaseWorkerLock.await(30, TimeUnit.SECONDS))
                        json("content" to "Worker lock probe completed.")
                    } else {
                        if (workerRound.get() == 0)
                            assertTrue("The PluginAgent trace did not open", continueWorker.await(30, TimeUnit.SECONDS))
                        workerReply(result, history)
                    }
                }
                system.startsWith("You are EnvAgent") && userText == EnvLockRequest -> {
                    envStarted.countDown()
                    assertTrue("The environment request was never released", releaseEnv.await(30, TimeUnit.SECONDS))
                    json("content" to EnvLockReply)
                }
                system.startsWith("You are PresetAgent") && history.any { it.optString("content") == PresetLockRequest } -> when (presetLockRound.getAndIncrement()) {
                    0 -> {
                        presetLockStarted.countDown()
                        assertTrue("The preset lock probe was never released", releasePresetLock.await(30, TimeUnit.SECONDS))
                        tools(tool("exec", "code" to """
                            const workers = await api.Skills.open("Subagents");
                            await api.Communications.sendMessage({to:${JSONObject.quote(workerId)}, text:${JSONObject.quote(PluginLockRequest)}});
                            const worker = (await workers.subagentList()).find(item => item.id === ${JSONObject.quote(workerId)});
                            if (worker?.status !== "running" || worker.run === ${JSONObject.quote(workerRun)}) throw new Error("Missing new worker run");
                            const receipt = await api.Communications.subscribeFlow({flow:workers.watchRun({run:worker.run})});
                            return {run:worker.run, subscription:receipt.id};
                        """.trimIndent()))
                    }
                    1 -> {
                        val receipt = JSONObject(result)
                        assertTrue("The new worker run was not subscribed: $result", receipt.has("subscription"))
                        json("content" to "The worker lock probe is running.")
                    }
                    2 -> json("content" to PresetLockReply)
                    else -> error("Unexpected lock probe request")
                }
                !body.has("tools") -> json("content" to "Tabletop test")
                history.any { it.optString("content").startsWith(AssetRequest) } -> assetReply(result, history)
                history.any { it.optString("content") == DiceRequest } -> {
                    val offered = CodeModeFixture.activeTools(body)
                    assertFalse("The built-in tabletop Skill was offered", system.contains("- tabletop:"))
                    assertFalse("The built-in roll_dice was offered", "roll_dice" in offered)
                    diceReply(result, offered)
                }
                history.any { it.optString("content") == SetupRequest } -> {
                    assertEquals("fixture", body.getString("model"))
                    presetReply(result, history)
                }
                else -> json("content" to Interview)
            }
            val data = json("choices" to JSONArray().put(json("delta" to delta)))
            MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                .body("data: $data\n\ndata: [DONE]\n\n").build()
        } catch (problem: Throwable) {
            failure.compareAndSet(null, problem)
            MockResponse.Builder().code(500).body("Unexpected tool flow").build()
        }

        private fun presetReply(result: String, history: List<JSONObject>): JSONObject = when (presetRound.getAndIncrement() - 1) {
            -1 -> tools(tool("activateSkill", "name" to "Library"))
            0 -> tools(tool("exec", "code" to CodeModeFixture.editPreset("doc.chat_mode = 'tabletop'; doc.agentic_search = false;")))
            1 -> {
                assertTrue("Chat mode edit failed: $result", JSONObject(result).optBoolean("committed"))
                tools(tool("exec", "code" to CodeModeFixture.editPreset("doc.date_mode = 'plugin'; doc.sim_date = '2032-02-29';")))
            }
            2 -> {
                assertTrue("Date edit failed: $result", JSONObject(result).optBoolean("committed"))
                tools(tool("activateSkill", "name" to "Subagents"))
            }
            3 -> tools(tool("subagentSpawn", "template" to assetUrl("minirp://assets/minirp.base/agent-plugin"), "name" to ProjectName, "message" to "Debug the draft, iterate on its card, then publish it."))
            4 -> {
                val spawned = JSONObject(result)
                workerId = spawned.getString("id")
                workerRun = spawned.getString("run")
                tools(tool("exec", "code" to """
                    const workers = await api.Skills.open("Subagents");
                    const flow = workers.watchRun({run:${JSONObject.quote(workerRun)}});
                    await api.Communications.subscribeFlow({flow});
                    return await workers.subagentList();
                """.trimIndent()))
            }
            5 -> {
                val child = JSONArray(result).getJSONObject(0)
                assertEquals("running", child.getString("status"))
                if (steer) {
                    parentAnswerStarted.countDown()
                    if (!releaseParentAnswer.await(90, TimeUnit.SECONDS))
                        error("Worker did not steer the pending request (worker round ${workerRound.get()}).")
                }
                json("content" to WaitingForWorker)
            }
            6 -> {
                val notice = history.single {
                    val content = it.optString("content")
                    content.startsWith("Flow notification.") && runCatching {
                        val report = JSONObject(content.substringAfter('\n'))
                        report.getJSONObject("source").getString("id") == workerRun &&
                            report.getJSONObject("value").getString("status") == "finished"
                    }.getOrDefault(false)
                }
                assertEquals("user", notice.getString("role"))
                val child = JSONObject(notice.getString("content").substringAfter('\n')).getJSONObject("value")
                assertEquals("finished", child.getString("status"))
                assertEquals("Plugin published.", child.getString("result"))
                releaseParentAnswer.countDown()
                tools(tool("exec", "code" to CodeModeFixture.editPreset("doc.name = ${JSONObject.quote(FinishedPresetName)}; doc.setup_status = 'complete';")))
            }
            7 -> {
                assertTrue(JSONObject(result).getBoolean("committed"))
                json("content" to SetupReply)
            }
            else -> error("Unexpected PresetAgent round")
        }

        private fun workerReply(result: String, history: List<JSONObject>): JSONObject = when (workerRound.getAndIncrement()) {
            0 -> tools(tool("activateSkill", "names" to JSONArray(listOf("PluginDev", "Assets", "Library"))))
            1 -> tools(tool("exec", "code" to "return await api.ContainerFS.entries(await api.Storage.getContainer('pluginDraft'));"))
            2 -> {
                val listed = JSONArray(result)
                val files = (0 until listed.length()).map(listed::getJSONObject).associateBy { it.getString("path") }
                for (path in listOf("manifest.library", "index.ts")) {
                    assertEquals("file", files.getValue(path).getString("kind"))
                }
                tools(tool("exec", "code" to """
                    const container = await api.Storage.getContainer("pluginDraft");
                    const fs = api.ContainerFS;
                    const open = async path => fs.open(await fs.getFile(container,path),["read","write"]);
                    return await Promise.all([open("manifest.library"), open("index.ts")]);
                """.trimIndent()))
            }
            3 -> {
                val opened = JSONArray(result)
                manifestUrl = CodeModeFixture.assetHref(opened.getJSONObject(0))
                indexUrl = CodeModeFixture.assetHref(opened.getJSONObject(1))
                assertTrue(manifestUrl.startsWith("minirp://assets/minirp.draft/file-"))
                assertTrue(indexUrl.startsWith("minirp://assets/minirp.draft/file-") && indexUrl != manifestUrl)
                tools(tool("exec", "code" to CodeModeFixture.libraryTransaction(manifestUrl, "manifest",
                    JSONArray().put(json("op" to "get", "key" to "root"))).getString("code")))
            }
            4 -> {
                manifest = JSONObject(result).getJSONArray("results").getJSONObject(0)
                fixtureHandler = "minirp://hooks/${manifest.getString("packageName")}/probe"
                val owner = manifest.getString("packageName")
                manifest.put("actions", json("handlers" to json("probe" to "probe"),
                    "services" to json("session" to json("source" to "index.mts", "interface" to "Session"))))
                    .put("entry", "index.mts")
                    .put("permissions", (manifest.optJSONArray("permissions") ?: JSONArray()).put("harness.read").put("workspace.execute"))
                    .put("assets", JSONArray().put(json(
                        "id" to "notes", "type" to "file", "path" to "notes.txt", "mimeType" to "application/octet-stream", "writable" to true,
                    )).put(json("id" to "guide", "type" to "file", "path" to "guide.library",
                        "mimeType" to "application/vnd.sqlite3", "accessibility" to "public")))
                    .put("skills", JSONArray().put(json(
                        "name" to "Session", "description" to "Read session information and use the fixture dice.",
                        "access" to json("agents" to JSONArray().put("chat")),
                        "documentation" to assetUrl("minirp://assets/$owner/guide"),
                        "service" to json("type" to "action", "href" to "minirp://actions/$owner/session"),
                        "assetResults" to JSONArray().put("notes"),
                    )))
                    .put("stateEntries", JSONArray().put(json(
                        "key" to "gate", "scope" to "room", "description" to "Gate display",
                        "initial" to json("line" to "Gate open.", "steps" to 1),
                    )))
                    .put("settings", JSONArray().put(json(
                        "key" to "fixture-settings", "type" to "page", "title" to PluginSettingsTitle,
                        "items" to JSONArray().put(json(
                            "key" to "fixture-diagnostics", "type" to "boolean",
                            "title" to PluginSettingsToggle, "default" to false,
                        )),
                    )))
                    .put("cards", JSONArray().put(json(
                        "id" to "gate", "title" to "Gate", "state" to "gate",
                        "program" to CardProgram.replace("Title(", "WrongTitle("),
                    )))
                tools(
                    tool("exec", "code" to CodeModeFixture.libraryTransaction(manifestUrl, "manifest",
                        JSONArray().put(json("op" to "put", "key" to "root", "value" to manifest)), write = true).getString("code")),
                    tool("exec", "code" to CodeModeFixture.replace(indexUrl, "globalThis.handlers = {};", """
                            import { defineHandlers } from "./lib/minirp-sdk.mjs";
                            import type { AssetURL, HookField } from "./lib/minirp-sdk.mjs";
                            interface Session {
                                /** Latest number of dice rolled. */
                                readonly rollCount: HookField<number>
                                /** Return session model and context usage. */
                                sessionInfo(): Promise<{model:string,provider:string,contextWindow:number,usedTokens:number,remainingTokens:number}>
                                /** Return the text fixture. */
                                notes(): Promise<AssetURL>
                                /** Roll bounded dice with an optional modifier. */
                                rollDice(input: {count:number,sides:number,modifier?:number}): Promise<{rolls:number[],total:number}>
                            }
                            globalThis.services = {session: {
                                async sessionInfo(_,api) { return await api.Sessions.getSessionInfo(); },
                                async notes(_,api) { return await api.Assets.url("notes"); },
                                async rollDice(input, api) {
                                    const { count, sides, modifier = 0 } = input;
                                    if (!Number.isInteger(count) || count < 1 || count > 30 ||
                                            !Number.isInteger(sides) || sides < 2 || sides > 1000) {
                                        throw new RangeError("Invalid dice limits.");
                                    }
                                    const draw = new Uint32Array(1);
                                    const limit = 2 ** 32 - (2 ** 32 % sides);
                                    const rolls = Array.from({ length: count }, () => {
                                        do { crypto.getRandomValues(draw); } while (draw[0] >= limit);
                                        return draw[0] % sides + 1;
                                    });
                                    const container = await api.Storage.getContainer("workspace");
                                    const fs = api.ContainerFS;
                                    const file = await fs.getFile(container, "dice.library", {create:true});
                                    const url = await fs.open(file, ["read", "write"]);
                                    await using library = await api.Library.transform(url);
                                    if (library.version === 0) await (await library.upgrade(1)).createStore("dice");
                                    await library.put("dice", rolls.length, "count"); await library.finish();
                                    await fs.close(url);
                                    const check = await api.Workspace.shell({command:
                                        "sqlite3 dice.library 'SELECT value FROM records' && printf ready > status"});
                                    if (check.exitCode !== 0) throw new Error("Workspace command failed");
                                    if (check.output.trim() !== "30") throw new Error("Workspace commit missing");
                                    const entry = (await fs.entries(container)).find(item => item.name === "status");
                                    const status = await fs.open(entry.url, ["read", "write"]);
                                    if (await api.Text.decode((await api.Assets.read(status)).bytes) !== "ready") throw new Error("Guest file not visible");
                                    await api.Assets.write(status, await api.Text.encode("done"));
                                    const result = await api.Workspace.shell({command:"cat status; printf changed > status"});
                                    if (result.exitCode !== 0) throw new Error("Workspace command failed");
                                    if (result.output !== "done") throw new Error("Workspace write missing");
                                    let conflict = false;
                                    try { await api.Assets.write(status, await api.Text.encode("stale")); } catch { conflict = true; }
                                    await fs.close(status);
                                    if (!conflict) throw new Error("Overwrote a newer shell edit");
                                    const source = api.Hooks.source(parseURL("minirp://actions/$owner/session", "action"));
                                    await source.rollCount.emit(rolls.length);
                                    return { rolls, total: rolls.reduce((sum, roll) => sum + roll, modifier) };
                                }
                            }};
                            globalThis.handlers = defineHandlers({ probe: async (event, api) => {
                                if (event.line) {
                                    const container = await api.Storage.getContainer("plugin", "room");
                                    const file = await api.ContainerFS.getFile(container, "state.library");
                                    const url = await api.ContainerFS.open(file, ["read", "write"]);
                                    await using db = await api.Library.transform(url);
                                    const current = await db.get("state", "gate");
                                    await db.put("state", {revision:current.revision, value:{line:event.line,steps:1}}, "gate");
                                    await db.finish();
                                    await api.ContainerFS.close(url);
                                }
                                return { echoed: event.message };
                            } });
                        """.trimIndent()).getString("code")),
                    tool("exec", "code" to CodeModeFixture.createFile("notes.txt", "text/plain", "Intro\n中文 TOKEN-42\nClosing\n")),
                )
            }
            5 -> {
                val notes = CodeModeFixture.assetHref(JSONObject(result).getJSONObject("url"))
                tools(tool("exec", "code" to """
                    const container = await api.Storage.getContainer("pluginDraft");
                    const fs = api.ContainerFS;
                    const copy = async (path,source) => { const file=await fs.getFile(container,path,{create:true}); const out=await fs.open(file,["read","write"]); const input=await api.Assets.open(source); try { await api.Assets.write(out,input.body); } finally { await input.close(); await fs.close(out); } };
                    const guide = await fs.getFile(container,"guide.library",{create:true});
                    const url = await fs.open(guide,["read","write"]);
                    await using guideDb = await api.Library.transform(url);
                    await (await guideDb.upgrade(1)).createStore("documentation");
                    await guideDb.put("documentation", {body:"Roll dice and inspect the current session."}, "root"); await guideDb.finish();
                    await fs.close(url);
                    await copy("index.mts", parseURL(${JSONObject.quote(indexUrl)}, "asset"));
                    await copy("lib/minirp-sdk.mjs", parseURL("minirp://assets/minirp.library/sdk-runtime", "asset"));
                    await copy("lib/minirp-sdk.d.mts", parseURL("minirp://assets/minirp.library/sdk-types", "asset"));
                    await copy("notes.txt", parseURL(${JSONObject.quote(notes)}, "asset"));
                    return await fs.entries(container);
                """.trimIndent()))
            }
            6 -> {
                val entries = JSONArray(result)
                assertTrue((0 until entries.length()).any { entries.getJSONObject(it).getString("path") == "notes.txt" })
                draft = workspace.resolve("preset_sessions").listFiles()!!.single()
                    .resolve("plugin_agents").listFiles()!!.single()
                assertFalse(draft.resolve("signer.json").exists())
                val handler = json("type" to "hook", "href" to fixtureHandler).toString()
                tools(tool("exec", "code" to """
                    const draft = (await api.Skills.open('PluginDev'));
                    let blocked;
                    try { await draft.pluginDebug({handler: $handler, event: {message: "debug fixture"}}); }
                    catch (error) { blocked = error.toolResult; }
                    const files=blocked.diagnostic.details.open_files; for(const item of files) await api.ContainerFS.close(item.url);
                    return {blocked, closed: files};
                """.trimIndent()))
            }
            7 -> {
                val closure = JSONObject(result)
                val diagnostic = closure.getJSONObject("blocked").getJSONObject("diagnostic")
                assertEquals("draft_files_open", diagnostic.getString("code"))
                val files = diagnostic.getJSONObject("details").getJSONArray("open_files")
                assertEquals(2, files.length())
                val closed = closure.getJSONArray("closed")
                val urls = (0 until closed.length()).map { CodeModeFixture.assetHref(closed.getJSONObject(it).getJSONObject("url")) }.toSet()
                assertEquals((0 until files.length()).map { CodeModeFixture.assetHref(files.getJSONObject(it).getJSONObject("url")) }.toSet(), urls)
                tools(tool("pluginDebug", "handler" to json("type" to "hook", "href" to fixtureHandler), "event" to json("message" to "debug fixture")))
            }
            8 -> {
                val debug = JSONObject(result)
                assertTrue(result, debug.getBoolean("ok"))
                assertEquals("debug fixture", debug.getJSONObject("result").getString("echoed"))
                val certificate = JSONObject(draft.resolve("signer.json").readText()).getString("certificate")
                signer = MessageDigest.getInstance("SHA-256").digest(Base64.getDecoder().decode(certificate))
                    .joinToString("") { "%02X".format(it) }
                tools(tool("exec", "code" to """
                    const info = await api.Skills.inspect("OpenUI");
                    await using db = await api.Library.read(info.catalog);
                    const catalog = await db.get("catalog", "root");
                    const match = catalog.text.indexOf("Button(label:");
                    return {available:catalog.available, text:match < 0 ? "" : catalog.text.slice(match, match + 800)};
                """.trimIndent()))
            }
            9 -> {
                val catalog = JSONObject(result)
                assertTrue(catalog.getBoolean("available"))
                assertTrue(result, catalog.getString("text").contains("Button(label:"))
                tools(preview("id" to "gate"))
            }
            10 -> {
                val invalid = JSONObject(result)
                assertTrue(result, invalid.getBoolean("available"))
                assertFalse(result, invalid.getBoolean("ok"))
                val errors = invalid.getJSONArray("diagnostics")
                assertTrue(result, (0 until errors.length()).map(errors::getJSONObject).any {
                    it.getString("code") == "unknown-component" && it.getString("component") == "WrongTitle"
                })
                assertFalse(workspace.resolve("plugins/${manifest.getString("id")}.plugin").exists())
                tools(tool("exec", "code" to """
                    const draft = (await api.Skills.open('PluginDev'));
                    const container = await api.Storage.getContainer("pluginDraft");
                    const file = await api.ContainerFS.getFile(container,"manifest.library");
                    const url = await api.ContainerFS.open(file,["read","write"]);
                    const store = "manifest";
                    await using manifestDb = await api.Library.transform(url);
                    const value = await manifestDb.get(store, "root");
                    value.cards[0].program = value.cards[0].program.replace("WrongTitle(", "Title(");
                    const saved = await manifestDb.put(store, value, "root"); await manifestDb.finish();
                    await api.ContainerFS.close(url);
                    return saved;
                """.trimIndent()))
            }
            11 -> {
                assertEquals("root", result)
                tools(preview(
                    "id" to "gate", "handler" to json("type" to "hook", "href" to fixtureHandler), "ensemble" to true, "screenshot" to true,
                    "event" to json("message" to "room fixture", "line" to "Gate closed."), "width" to 320,
                    "steps" to JSONArray().put(json("control" to "Step count", "value" to "5"))
                        .put(json("control" to "Add step")).put(json("control" to "Inspect gate"))
                        .put(json("control" to "Manual"))))
            }
            12 -> {
                val preview = JSONObject(result)
                assertTrue(result, preview.getBoolean("ok"))
                assertEquals("room fixture", preview.getJSONObject("handlerResult").getString("echoed"))
                assertTrue(result, preview.getJSONObject("initial").getString("text").contains("Gate closed."))
                val view = preview.getJSONObject("view")
                assertTrue(result, view.getString("text").contains("Steps 6"))
                assertEquals(320, view.getInt("width"))
                val actions = preview.getJSONArray("actions")
                assertEquals(2, actions.length())
                val action = actions.getJSONObject(0)
                assertEquals("reply", action.getString("type"))
                assertEquals("Check the gate", action.getString("text"))
                assertEquals(6, action.getJSONObject("context").getInt("steps"))
                val link = actions.getJSONObject(1)
                assertEquals("link", link.getString("type"))
                assertEquals("https://example.invalid/manual", link.getJSONObject("url").getString("href"))
                assertEquals("web", link.getJSONObject("url").getString("type"))
                val screenshot = preview.getJSONObject("screenshot")
                assertTrue(result, screenshot.getBoolean("captured"))
                val media = history.last().getJSONArray("content")
                val imageUrl = (0 until media.length()).map(media::getJSONObject)
                    .single { it.getString("type") == "image_url" }.getJSONObject("image_url").getString("url")
                assertTrue(imageUrl.startsWith("data:image/png;base64,"))
                val png = Base64.getDecoder().decode(imageUrl.substringAfter(','))
                val image = assertNotNullImage(png)
                try {
                    assertEquals(screenshot.getInt("width"), image.width)
                    assertEquals(screenshot.getInt("height"), image.height)
                    val colors = mutableSetOf<Int>()
                    for (y in 0 until image.height step 4) {
                        for (x in 0 until image.width step 4) colors.add(image.getPixel(x, y))
                    }
                    assertTrue("The renderer returned a blank screenshot.", colors.size > 10)
                } finally { image.recycle() }
                tools(preview("id" to "gate", "ensemble" to true,
                    "viewport" to json("x" to 0, "y" to 0, "width" to 128, "height" to 80)))
            }
            13 -> {
                val clean = JSONObject(result)
                assertTrue(result, clean.getBoolean("ok"))
                val text = clean.getJSONObject("view").getString("text")
                assertTrue(result, text.contains("Gate open.") && text.contains("Steps 1"))
                assertEquals(0, clean.getJSONArray("actions").length())
                val screenshot = clean.getJSONObject("screenshot")
                assertTrue(result, screenshot.getBoolean("captured") && screenshot.getBoolean("cropped"))
                assertEquals(128, screenshot.getInt("width"))
                assertEquals(80, screenshot.getInt("height"))
                assertTrue(draft.listFiles()!!.none { it.name.startsWith(".build-") })
                tools(tool("pluginPublish"))
            }
            14 -> {
                val published = JSONObject(result)
                assertTrue(result, published.getJSONObject("verification").getBoolean("ok"))
                assertEquals(result, manifest.getString("id"), published.getString("id"))
                assertEquals(signer, published.getString("signer"))
                assertEquals("include", published.getJSONObject("scope").getString("mode"))
                assertEquals(manifest.getString("presetId"), published.getString("presetId"))
                assertEquals(manifest.getString("presetId"),
                    published.getJSONObject("scope").getJSONArray("presets").getString(0))
                assertEquals(signer, JSONObject(draft.resolve("deployment.json").readText()).getString("signer"))
                assertTrue(workspace.resolve("plugins/${manifest.getString("id")}.plugin").isFile)
                json("content" to "Plugin published.")
            }
            else -> error("Unexpected PluginAgent round")
        }

        private fun assertNotNullImage(bytes: ByteArray) =
            checkNotNull(BitmapFactory.decodeByteArray(bytes, 0, bytes.size)) { "The model received an invalid image." }

        private fun assetReply(result: String, history: List<JSONObject>): JSONObject {
            val input = history.single { it.optString("content").startsWith(AssetRequest) }.getString("content")
            val url = checkNotNull(Regex("minirp://assets/minirp.attachments/[a-f0-9-]+").find(input)).value
            return when (assetRound.getAndIncrement()) {
                0 -> tools(tool("activateSkill", "name" to "Assets"))
                1 -> {
                    val info = JSONObject(result).getJSONArray("skills").getJSONObject(0)
                    assertFalse(info.has("methods") || info.has("tools"))
                    assertTrue(CodeModeFixture.assetHref(info.getJSONObject("documentation")).startsWith("minirp://assets/"))
                    tools(tool("viewUrlMetadata", "url" to assetUrl(url)))
                }
                2 -> {
                    val metadata = JSONObject(result)
                    assertEquals("application/pdf", metadata.getString("mime"))
                    assertEquals("asset-probe.pdf", metadata.getString("name"))
                    tools(tool("exec", "code" to """
                        const source = parseURL(${JSONObject.quote(url)}, "asset");
                        const root = await api.Storage.getContainer("session");
                        const create = async (name,mime,bytes) => {
                            const file=await api.ContainerFS.getFile(root,name,{create:true,mime});
                            const url=await api.ContainerFS.open(file,["read","write"]);
                            await api.Assets.write(url,bytes);
                            return {url};
                        };
                        const copy = await create("copy.bin","application/octet-stream",(await api.Assets.open(source)).body);
                        const pdf = await (await api.Skills.open('Assets')).viewPdfMetadata({url:copy.url, mime:"application/pdf"});
                        const original = await (await api.Skills.open('Assets')).viewUrlMetadata({url:copy.url});
                        if (original.mime !== "application/octet-stream") throw new Error("MIME override leaked");
                        const text = "欢迎来到图书馆。这里有很多有趣的故事和小说，大家可以慢慢阅读。";
                        const file = await create("legacy.bin","image/png",await api.Text.encode(text,{encoding:"gb18030"}));
                        const search = await api.Ripgrep.search({asset:file.url, pattern:"图书馆"});
                        if (search.matches[0].match !== "图书馆") throw new Error("Legacy encoding not detected");
                        await api.Ripgrep.replace({asset:file.url, encoding:"gb18030", edits:[{find:"图书馆", replace:"书店"}]});
                        const check = await api.Ripgrep.search({asset:file.url, encoding:"gb18030", pattern:"书店"});
                        if (check.matches[0].match !== "书店") throw new Error("Legacy encoding lost");
                        return pdf;
                    """.trimIndent()))
                }
                3 -> {
                    val metadata = JSONObject(result).getJSONObject("metadata")
                    assertEquals(1, metadata.getInt("pageCount"))
                    assertEquals(100, metadata.getInt("firstPageWidthPoints"))
                    tools(tool("viewPdfPage", "url" to assetUrl(url), "page" to 1))
                }
                4 -> {
                    val part = history.last().getJSONArray("content").getJSONObject(1)
                    val data = part.getJSONObject("image_url").getString("url")
                    assertTrue(data.startsWith("data:image/jpeg;base64,"))
                    val bitmap = assertNotNullImage(Base64.getDecoder().decode(data.substringAfter(',')))
                    try {
                        val pixel = bitmap.getPixel(bitmap.width / 2, bitmap.height / 2)
                        assertTrue(Color.red(pixel) >= 250 && Color.green(pixel) <= 5 && Color.blue(pixel) <= 5)
                    }
                    finally { bitmap.recycle() }
                    pageSample = CodeModeFixture.assetHref(JSONObject(result).getJSONObject("sampleUrl"))
                    tools(tool("viewImageMetadata", "url" to assetUrl(pageSample)))
                }
                5 -> {
                    val metadata = JSONObject(result).getJSONObject("metadata")
                    assertEquals(700, metadata.getInt("width"))
                    assertEquals(1400, metadata.getInt("height"))
                    tools(tool("viewImage", "url" to assetUrl(pageSample),
                        "viewport" to json("x" to 50, "y" to 100, "width" to 80, "height" to 120)))
                }
                6 -> {
                    val crop = JSONObject(result)
                    assertEquals(80, crop.getInt("width"))
                    assertEquals(120, crop.getInt("height"))
                    tools(tool("exec", "code" to """
                        const found = await api.Ripgrep.search({asset:parseURL(${JSONObject.quote(url)}, "asset"), pattern:new Uint8Array([37,80,68,70,45])});
                        return {total:found.total, start:found.matches[0]?.start, end:found.matches[0]?.end};
                    """.trimIndent()))
                }
                7 -> {
                    val row = JSONObject(result)
                    assertEquals(1, row.getInt("total"))
                    assertEquals(0, row.getInt("start"))
                    assertEquals(5, row.getInt("end"))
                    json("content" to AssetReply)
                }
                else -> error("Unexpected Asset preview round")
            }
        }

        private fun diceReply(result: String, offered: Set<String>): JSONObject = when (diceRound.getAndIncrement()) {
            0 -> tools(tool("activateSkill", "name" to "minirp://skills/${manifest.getString("packageName")}/Session"))
            1 -> tools(tool("roll_dice", "count" to 1, "sides" to 6))
            2 -> {
                val failure = JSONObject(result)
                assertTrue(result, failure.has("error"))
                val diagnostic = failure.getJSONObject("diagnostic")
                assertEquals("exec", diagnostic.getString("tool"))
                assertEquals("script_error", diagnostic.getString("code"))
                val pluginTool = "rollDice"
                assertTrue("The plugin rollDice was not offered", pluginTool in offered)
                tools(tool("exec", "code" to """
                    const client = api.Actions.stub((await api.Skills.inspect(parseURL("minirp://skills/${manifest.getString("packageName")}/Session", "skill"))).service);
                    if (await client.rollCount.current() !== undefined) throw new Error("Unexpected initial state");
                    const count = client.rollCount.next();
                    const result = await client.rollDice({count:30, sides:1000, modifier:-7});
                    if ((await count) !== result.rolls.length) throw new Error("Missing emission");
                    for await (const latest of api.Hooks.stateFlow(client.rollCount)) {
                        if (latest !== 30) throw new Error("Incorrect replay");
                        break;
                    }
                    return result;
                """.trimIndent()))
            }
            3 -> {
                val outcome = JSONObject(result)
                assertTrue("Workspace RPC returned " + outcome.optString("error").take(170), !outcome.has("error"))
                val rolls = outcome.getJSONArray("rolls")
                assertEquals(30, rolls.length())
                val values = (0 until rolls.length()).map(rolls::getInt)
                assertTrue(values.all { it in 1..1000 })
                assertEquals(values.sum() - 7, outcome.getInt("total"))
                tools(tool("sessionInfo"))
            }
            4 -> {
                val info = JSONObject(result)
                assertFalse("Session info RPC failed: $result", info.has("error"))
                assertEquals("fixture", info.getString("model"))
                assertEquals("fixture", info.getString("provider"))
                assertTrue(info.getInt("usedTokens") > 0)
                assertEquals(info.getInt("contextWindow") - info.getInt("usedTokens"), info.getInt("remainingTokens"))
                tools(tool("notes"))
            }
            5 -> tools(tool("activateSkill", "name" to "Assets"))
            6 -> {
                val url = "minirp://assets/${manifest.getString("packageName")}/notes"
                tools(tool("exec", "code" to CodeModeFixture.search(url, "[A-Z]+-[0-9]+", regex = true, before = 1, after = 1).getString("code")))
            }
            7 -> {
                val match = JSONObject(result).getJSONArray("matches").getJSONObject(0)
                assertEquals("Intro", match.getJSONArray("before").getString(0))
                assertEquals("TOKEN-42", match.getString("match"))
                assertEquals(4, match.getInt("column"))
                assertEquals("Closing", match.getJSONArray("after").getString(0))
                tools(tool("exec", "code" to CodeModeFixture.replace(notesUrl(), "TOKEN-42", "TOKEN-43").getString("code")))
            }
            8 -> {
                assertEquals(result, 1, JSONObject(result).optInt("changes"))
                tools(tool("exec", "code" to """
                    const found = await api.Ripgrep.search({asset:parseURL(${JSONObject.quote(notesUrl())}, "asset"), pattern:new Uint8Array([52,51])});
                    return {total:found.total, start:found.matches[0]?.start};
                """.trimIndent()))
            }
            9 -> {
                val found = JSONObject(result)
                assertEquals(1, found.getInt("total"))
                val offset = found.getInt("start")
                tools(tool("exec", "code" to "return await api.Ripgrep.replace({asset:parseURL(${JSONObject.quote(notesUrl())}, 'asset'), edits:[{start:$offset,end:${offset + 2},expect:new Uint8Array([52,51]),replace:new Uint8Array([52,52])}]});"))
            }
            10 -> {
                assertEquals(result, 1, JSONObject(result).optInt("changes"))
                tools(tool("exec", "code" to CodeModeFixture.search(notesUrl(), "TOKEN-44").getString("code")))
            }
            11 -> {
                assertEquals("TOKEN-44", JSONObject(result).getJSONArray("matches").getJSONObject(0).getString("match"))
                json("content" to DiceReply)
            }
            else -> error("Unexpected ChatAgent round")
        }

        private fun assetUrl(href: String) = json("type" to "asset", "href" to href)

        private fun notesUrl() = "minirp://assets/${manifest.getString("packageName")}/notes"

        private fun preview(vararg arguments: Pair<String, Any>) =
            tool("exec", "code" to "return await api.OpenUI.preview(${json(*arguments)});")

        private fun tools(vararg calls: JSONObject) =
            json("tool_calls" to JSONArray().apply { calls.forEachIndexed { i, call -> put(call.put("index", i)) } })

        private fun tool(name: String, vararg arguments: Pair<String, Any>) =
            CodeModeFixture.call("call-${callId.incrementAndGet()}", name, json(*arguments))
    }

    private companion object {
        const val Interview = "What should your tabletop preset do?"
        const val ProjectName = "Signing flow fixture"
        const val FinishedPresetName = "Fixture tabletop"
        const val SetupRequest = "Create a tabletop preset whose plugin-managed calendar starts on 2032-02-29. Delegate, debug, and publish a small plugin."
        const val WaitingForWorker = "The plugin is still being built."
        const val SetupReply = "The tabletop preset and plugin are ready."
        const val PresetLockRequest = "Verify the preset navigation lock."
        const val PluginLockRequest = "Hold the worker navigation lock."
        const val PresetLockReply = "The navigation lock probe completed."
        const val EnvLockRequest = "Continue this work when the world panel closes."
        const val EnvLockReply = "The world work completed."
        const val DiceRequest = "Roll thirty dice with a modifier of minus seven."
        const val DiceReply = "The dice results were checked."
        const val AssetRequest = "Inspect the attached PDF using its Asset URL."
        const val AssetReply = "The PDF asset and page sample were checked."
        const val PluginSettingsTitle = "Station choices"
        const val PluginSettingsToggle = "Show diagnostic notes"
        val CardProgram = """
            root = Col([Title("Gate monitor", "md"), Text(%line), Text("Steps " + %steps), slider, add, inspect, manual])
            slider = Slider(%steps, 0, 10, 1, "Step count")
            add = Button("Add step", @Set(%steps, %steps + 1))
            inspect = Button("Inspect gate", @ToAssistant("Check the gate", {steps: %steps}))
            manual = Link("Manual", "https://example.invalid/manual")
            %line = "Missing fixture"
            %steps = 0
        """.trimIndent().replace('%', '$')

        fun json(vararg pairs: Pair<String, Any>) = JSONObject().apply { pairs.forEach { (key, value) -> put(key, value) } }
    }
}
