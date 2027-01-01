package com.minirp.app

import android.app.Activity
import android.content.ContextWrapper
import android.content.Intent
import android.graphics.Color
import android.graphics.Rect
import android.graphics.pdf.PdfDocument
import android.net.Uri
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup
import android.view.WindowManager
import android.view.inspector.WindowInspector
import android.webkit.WebView
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.semantics.SemanticsActions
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
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.isRoot
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performImeAction
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performScrollToKey
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.printToString
import androidx.compose.ui.test.swipeDown
import androidx.core.app.ActivityOptionsCompat
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.PlatformToolScenario.AssetReply
import com.minirp.app.PlatformToolScenario.AssetRequest
import com.minirp.app.PlatformToolScenario.DiceReply
import com.minirp.app.PlatformToolScenario.DiceRequest
import com.minirp.app.PlatformToolScenario.EnvLockReply
import com.minirp.app.PlatformToolScenario.EnvLockRequest
import com.minirp.app.PlatformToolScenario.FinishedPresetName
import com.minirp.app.PlatformToolScenario.Interview
import com.minirp.app.PlatformToolScenario.PluginSettingsTitle
import com.minirp.app.PlatformToolScenario.PluginSettingsToggle
import com.minirp.app.PlatformToolScenario.PresetLockReply
import com.minirp.app.PlatformToolScenario.PresetLockRequest
import com.minirp.app.PlatformToolScenario.ProjectName
import com.minirp.app.PlatformToolScenario.SetupReply
import com.minirp.app.PlatformToolScenario.SetupRequest
import com.minirp.app.PlatformToolScenario.json
import com.minirp.app.core.CoreClient
import com.minirp.app.data.Preferences
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.io.File
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicReference
import java.util.zip.ZipFile
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import mockwebserver3.MockWebServer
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
    fun newPresetDevelopsPublishesPluginAndReturnsHomeFromSetupCard() = checkPluginFlow(cardFlow = true)

    @Test
    fun publishedPluginWorksAfterLeavingTheSetupEditorWithBack() = checkPluginFlow(cardFlow = false)

    private fun checkPluginFlow(cardFlow: Boolean) {
        val app = compose.activity.application
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) {
            override fun getFilesDir(): File = directory
        }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val fixture = PlatformToolModel(directory.resolve("workspace"))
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
                                "input_modalities" to JSONArray().put("text").put("image/jpeg").put("image/png")))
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
                if (cardFlow) {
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
                compose.onNodeWithTag("plugin-project-picker").assertDoesNotExist()
                val pluginModels = compose.onNodeWithTag("agent-model:plugin")
                pluginModels.assertTextContains("Parent model").performScrollTo().assertIsDisplayed().performClick()
                val workerModel = compose.onNodeWithText("Worker model")
                waitForPanel { workerModel.isDisplayed() }
                workerModel.performClick()
                waitFor { pluginModels.isDisplayed() }
                pluginModels.assertTextContains("Worker model")
                send(SetupRequest)
                hideKeyboard()
                waitFor {
                    !model.state.value.busy && model.state.value.blocks.any { it.content == SetupReply } &&
                        model.state.value.installedPlugins.any { it.name == ProjectName }
                }
                val calendar = savedPreset.readPresetLibrary()
                assertEquals("plugin", calendar.getString("date_mode"))
                assertEquals("2032-02-29", calendar.getString("sim_date"))
                val publishedPlugin = model.state.value.installedPlugins.single { it.name == ProjectName }
                assertTrue(publishedPlugin.id.startsWith("draft-"))
                assertTrue(model.state.value.blocks.any { it.tool == "pluginPublish" })
                assertTrue(model.state.value.blocks.none { it.pluginStatus.isNotBlank() })
                waitFor { pageIcon(R.string.back).isDisplayed() }
                pageIcon(R.string.open_menu).assertDoesNotExist()
                pageIcon(R.string.settings).assertIsDisplayed()
                if (cardFlow) {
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
                        model.state.value.blocks.any { it.content == PresetLockReply } && !model.state.value.presetExitLocked }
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
                    assertTrue(model.state.value.blocks.any { it.content == PresetLockReply })
                    transcript.performScrollToKey("open-ui:${card.id}")
                    waitFor { compose.onNodeWithTag("open-ui-rendered:${card.id}").isDisplayed() && cardButton(click = false) }
                    waitFor { cardButton(click = true) }
                    waitFor { !model.state.value.presetEditorOpen }
                    compose.onNodeWithTag("preset-home-heading").assertExists()
                } else pageIcon(R.string.back).performClick()
                waitFor { !model.state.value.presetEditorOpen }
                if (cardFlow) {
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
                if (cardFlow) {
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
                waitFor {
                    model.state.value.installedPlugins.any { it.id == plugin.id && it.enabled } &&
                        model.state.value.pluginSettings.any { it.plugin == plugin.id && it.key == "fixture-settings" } &&
                        !model.state.value.archiveSaved
                }
                enabled.assertIsOn()
                details.performScrollToKey("uninstall")
                val uninstall = compose.onNodeWithTag("plugin-uninstall:${plugin.id}")
                val removalTitle = compose.onNodeWithText(compose.activity.getString(R.string.uninstall_plugin_title, plugin.name))
                val cancelRemoval = compose.onNodeWithText(label(R.string.cancel))
                uninstall.assertIsDisplayed().assertIsEnabled().performClick()
                compose.waitUntil(8_000) { removalTitle.isDisplayed() }
                cancelRemoval.performClick()
                compose.waitUntil(8_000) { !removalTitle.isDisplayed() }
                uninstall.assertIsDisplayed().assertIsEnabled().performClick()
                compose.waitUntil(8_000) { removalTitle.isDisplayed() }
                val confirmRemoval = compose.onNode(hasText(label(R.string.remove_plugin)) and hasAnyAncestor(isDialog()))
                confirmRemoval.assertIsDisplayed().performSemanticsAction(SemanticsActions.OnClick)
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
                fixture.releasePresetLock.countDown()
                fixture.releaseEnv.countDown()
                scope.cancel()
            }
        }
    }
}
