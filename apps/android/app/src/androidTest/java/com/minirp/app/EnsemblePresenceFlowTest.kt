package com.minirp.app

import android.content.ContentProvider
import android.content.ContentResolver
import android.content.ContentValues
import android.content.ContextWrapper
import android.net.Uri
import android.os.ParcelFileDescriptor
import android.graphics.Bitmap
import android.graphics.Color
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTextReplacement
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Density
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipe
import androidx.compose.ui.geometry.Offset
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.minirp.app.data.Preferences
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.BubbleTarget
import com.minirp.app.ui.bubbleFeed
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.MiniRP
import java.util.UUID
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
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
import org.junit.Rule
import org.junit.Test
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.rules.TemporaryFolder

class EnsemblePresenceFlowTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    // Capture only the synthetic MiniRP window. System screenshots redact FLAG_SECURE.
    private fun captureOverlay(name: String) {
        if (android.os.Build.VERSION.SDK_INT < 29 ||
            InstrumentationRegistry.getArguments().getString("captureOverlay") != "true") return
        compose.waitForIdle()
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val directory = instrumentation.targetContext.cacheDir.resolve("bottom-bars").apply { mkdirs() }
        val image = compose.runOnIdle {
            val root = android.view.inspector.WindowInspector.getGlobalWindowViews().single {
                val params = it.layoutParams as? android.view.WindowManager.LayoutParams
                params?.type == android.view.WindowManager.LayoutParams.TYPE_APPLICATION_OVERLAY &&
                    params.flags and android.view.WindowManager.LayoutParams.FLAG_SECURE != 0 && it.isShown
            }
            Bitmap.createBitmap(root.width, root.height, Bitmap.Config.ARGB_8888).also {
                root.draw(android.graphics.Canvas(it))
            }
        }
        directory.resolve("bubble-external-$name.png").outputStream().use {
            check(image.compress(Bitmap.CompressFormat.PNG, 100, it))
        }
        image.recycle()
    }
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun joiningAndLeavingHaveNotesAndViewingDoesNotMoveThePlayer() {
        val application = compose.activity.application as MiniRPApplication
        val owner = compose.activity.viewModelStore
        val directory = temporary.newFolder()
        val preset = UUID.randomUUID().toString()
        val avatar = UUID.randomUUID().toString()
        Bitmap.createBitmap(36, 36, Bitmap.Config.ARGB_8888).apply {
            eraseColor(Color.rgb(29, 113, 102))
            directory.resolve("workspace/attachments").apply { mkdirs() }.resolve(avatar).outputStream().use {
                compress(Bitmap.CompressFormat.PNG, 100, it)
            }
            recycle()
        }
        val pictureUri = Uri.parse("content://fixture.invalid/room-picture.png")
        val picture = object : ContentProvider() {
            override fun onCreate() = true
            override fun getType(uri: Uri) = "image/png"
            override fun openFile(uri: Uri, mode: String): ParcelFileDescriptor {
                check(uri == pictureUri && mode == "r")
                return ParcelFileDescriptor.open(directory.resolve("workspace/attachments/$avatar"),
                    ParcelFileDescriptor.MODE_READ_ONLY)
            }
            override fun query(uri: Uri, projection: Array<out String>?, selection: String?,
                selectionArgs: Array<out String>?, sortOrder: String?) = null
            override fun insert(uri: Uri, values: ContentValues?) = null
            override fun update(uri: Uri, values: ContentValues?, selection: String?, args: Array<out String>?) = 0
            override fun delete(uri: Uri, selection: String?, args: Array<out String>?) = 0
        }
        val resolver = if (android.os.Build.VERSION.SDK_INT >= 29) {
            picture.attachInfo(application, null)
            ContentResolver.wrap(picture)
        } else application.contentResolver
        val workspace = object : ContextWrapper(application) {
            override fun getFilesDir() = directory
            override fun getContentResolver(): ContentResolver = resolver
        }
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json").writeText("""
            {"name":"Presence fixture","chat_mode":"ensemble","search_enabled":false,
             "appearance":{"character_avatars":{"cedar":{"id":"$avatar","mime":"image/png"}}},
             "ensemble":{
             "agents":[{"id":"ada","name":"Ada"},{"id":"bryn","name":"Bryn"},{"id":"cedar","name":"Cedar"},{"id":"dara","name":"Dara"},
                       {"id":"emery","name":"Emery With An Exceptionally Long Character Display Name"},{"id":"finn","name":"Finn"}],
             "groups":[{"id":"locations","name":"Locations","singleThreaded":true},
                       {"id":"channels","name":"Channels","singleThreaded":false}],
             "chats":[{"name":"Bridge","group":"locations","members":["ada","bryn"]},
                      {"name":"Lab","group":"locations","members":["ada","bryn"]},
                      {"name":"Radio","group":"channels","members":["cedar","dara","emery","finn"]}]}}
        """.trimIndent())
        val note = "The player carries a sealed letter."
        val characterSawNote = AtomicBoolean()
        val envSawNote = AtomicBoolean()
        val radioMessage = "Check the radio alignment."
        val releaseRadio = CountDownLatch(1)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    val body = checkNotNull(request.body).utf8()
                    if (radioMessage in body && "Your character is " in body)
                        releaseRadio.await(25, TimeUnit.SECONDS)
                    if (note in body && "Room participation changed" in body) {
                        if ("You are EnvAgent" in body) envSawNote.set(true)
                        if ("Your character is Ada" in body) characterSawNote.set(true)
                    }
                    val model = org.json.JSONObject(body)
                    val delta = if ("roomProgress" in CodeModeFixture.activeTools(model)) {
                        CodeModeFixture.delta("progress", "roomProgress", org.json.JSONObject().put("percent", 100)).toString()
                    } else """{"content":""}"""
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: {\"choices\":[{\"delta\":$delta}]}\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start()
            try {
                val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) {
                    directory.resolve("presence.preferences_pb")
                })
                runBlocking {
                    preferences.save(JSONArray().put(JSONObject().put("id", "fixture").put("model", "fixture")
                        .put("protocol", "openai").put("url", providerEndpoint(server.url("/v1").toString()))),
                        JSONObject().put("preset", preset).put("preset_home_hint_seen", true))
                }
                val model = compose.runOnIdle {
                    ViewModelProvider.create(owner, viewModelFactory {
                        initializer { ChatViewModel(application, workspace, preferences) }
                    })[ChatViewModel::class.java]
                }
                val enlarged = androidx.compose.runtime.mutableStateOf(false)
                compose.setContent {
                    val density = LocalDensity.current
                    CompositionLocalProvider(LocalDensity provides
                        if (enlarged.value) Density(density.density, 1.8f) else density) {
                        MiniRP(model)
                    }
                }
                fun label(id: Int) = compose.activity.getString(id)
                fun waitFor(check: () -> Boolean) = compose.waitUntil(15_000, check)
                fun open(name: String) {
                    val chat = compose.onNodeWithText(name)
                    waitFor { chat.isDisplayed() }
                    chat.performClick()
                }
                fun change(id: Int, text: String = "") {
                    if (text.isNotEmpty()) {
                        compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                        open(label(R.string.ensemble_presence_note))
                        compose.onNodeWithText(label(R.string.ensemble_presence_note)).performTextInput(text)
                        compose.onNode(isDialog()).captureBottomBar("room-join-note")
                        compose.onNodeWithTag("ensemble-confirm-presence").performClick()
                    } else {
                        val tag = if (id == R.string.ensemble_join_chat) "ensemble-join-chat" else "ensemble-leave-chat"
                        val button = compose.onNodeWithTag(tag)
                        waitFor { button.isDisplayed() }
                        button.performClick()
                    }
                }
                val composer = compose.onNodeWithTag("composer")
                val back = compose.onNodeWithContentDescription(label(R.string.back))
                fun cedarAvatarIn(container: String) = compose.onNode(
                    hasTestTag("character-avatar:cedar") and hasAnyAncestor(hasTestTag(container)),
                    useUnmergedTree = true,
                )
                open(label(R.string.new_room))
                waitFor { compose.onNodeWithText("Locations").isDisplayed() && compose.onNodeWithText("Channels").isDisplayed() }
                waitFor { cedarAvatarIn("room-conversation-list").isDisplayed() }
                compose.onRoot().captureBottomBar("room-overview")
                open("Bridge")
                waitFor { compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                compose.onNodeWithContentDescription(label(R.string.chat_avatar)).assertDoesNotExist()
                compose.onRoot().captureBottomBar("chat-title-only")
                compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                compose.onNodeWithText(label(R.string.chat_settings)).performClick()
                compose.onNodeWithText(label(R.string.chat_avatar_choose)).assertIsDisplayed()
                compose.onNode(isDialog()).captureBottomBar("chat-picture-editor")
                val field = compose.onNodeWithTag("chat-settings-name")
                field.assertTextContains("Bridge")
                field.performTextReplacement("   ")
                compose.onNodeWithText(label(R.string.save)).assertIsNotEnabled()
                compose.runOnIdle { enlarged.value = true }
                field.performScrollTo().performClick()
                field.performTextReplacement("Bridge".repeat(20))
                compose.onNodeWithTag("chat-settings-actions").assertIsDisplayed()
                compose.onNodeWithText(label(R.string.cancel)).assertIsDisplayed()
                compose.onNode(isDialog()).captureBottomBar("chat-picture-large")
                compose.onNodeWithText(label(R.string.cancel)).performClick()
                compose.runOnIdle { enlarged.value = false }
                open("Bridge")
                field.assertTextContains("Bridge")
                field.performTextReplacement("Bridge test")
                compose.onNodeWithText(label(R.string.save)).assertIsDisplayed().performClick()
                open("Bridge test")
                field.performTextReplacement("Bridge")
                compose.onNodeWithText(label(R.string.save)).assertIsDisplayed().performClick()
                waitFor { compose.onNodeWithText("Bridge").isDisplayed() }
                compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                compose.onNodeWithText(label(R.string.share_room)).assertDoesNotExist()
                compose.onNodeWithText(label(R.string.export_transcript)).assertDoesNotExist()
                compose.onNodeWithText(label(R.string.conversation_details)).assertDoesNotExist()
                compose.onNodeWithContentDescription(label(R.string.reply_details)).assertDoesNotExist()
                compose.onNodeWithText(label(R.string.settings)).assertIsDisplayed()
                compose.onNodeWithText(label(R.string.settings)).performClick()
                compose.onNodeWithContentDescription(label(R.string.back)).performClick()
                waitFor { compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                composer.assertDoesNotExist()
                val dock = compose.onNodeWithTag("bubbleDock")
                waitFor { dock.isDisplayed() }
                val initial = checkNotNull(model.state.value.bubbleFeed())
                val target = initial.target(initial.chats.maxBy { it.unread }.id)
                fun dockPicture() = compose.onNode(
                    hasTestTag("chat-picture:${target.scene}") and hasAnyAncestor(hasTestTag("bubbleDock")),
                    useUnmergedTree = true,
                )
                if (android.os.Build.VERSION.SDK_INT >= 29) {
                    dockPicture().assertDoesNotExist()
                    val prepared = kotlinx.coroutines.runBlocking { model.prepareChatAvatar(pictureUri) }
                    compose.runOnUiThread { model.saveChatSettings(target, null, prepared, true) }
                    waitFor { dockPicture().isDisplayed() }
                    assertTrue(model.state.value.ensembleChats.orEmpty()
                        .filter { it.id != target.scene }.all { it.avatar.isBlank() })
                    compose.onRoot().captureBottomBar("bubble-custom-avatar")
                }
                if (android.os.Build.VERSION.SDK_INT >= 29) {
                    compose.runOnUiThread { model.saveChatSettings(target, null, null, true) }
                    waitFor { model.state.value.ensembleChats.orEmpty().first { it.id == target.scene }.avatar.isBlank() }
                    dockPicture().assertDoesNotExist()
                }
                val restingDock = dock.fetchSemanticsNode().boundsInRoot.center
                val decor = compose.activity.window.decorView
                val systemOverlay = InstrumentationRegistry.getArguments().getString("verifySystemOverlay") == "true"
                val scenario = compose.activityRule.scenario
                if (systemOverlay) assertTrue(android.provider.Settings.canDrawOverlays(application))
                repeat(2) { attempt ->
                    val background = systemOverlay && attempt == 1
                    try {
                        if (background) {
                            compose.runOnUiThread {
                                model.bubbles.enable(false)
                                model.bubbles.enableOverlay(true)
                            }
                            scenario.moveToState(androidx.lifecycle.Lifecycle.State.CREATED)
                        }
                        val window = hasAnyAncestor(hasTestTag("bubbleWindow"))
                        val floating = if (!background) dock else compose.onNode(hasTestTag("bubbleDock") and window)
                        val input = if (!background) compose.onNodeWithTag("bubbleReply")
                            else compose.onNode(hasTestTag("bubbleReply") and window)
                        waitFor { floating.isDisplayed() }
                        if (background) captureOverlay("dock")
                        floating.performClick()
                        waitFor { input.isDisplayed() }
                        if (attempt == 0) input.performTextInput("Quick ")
                        else {
                            input.assertTextContains("Quick ")
                            input.performTextInput("channel ")
                            input.assertTextContains("Quick channel ")
                            if (background) captureOverlay("reply")
                            if (background) InstrumentationRegistry.getInstrumentation().sendStatus(0,
                                android.os.Bundle().apply {
                                    putString("stream", "\nOverlay restored the same draft with message notifications off.\n")
                                })
                        }
                        if (!background) compose.onNodeWithContentDescription(label(R.string.close)).performClick()
                    } finally {
                        if (background) {
                            scenario.moveToState(androidx.lifecycle.Lifecycle.State.RESUMED)
                            compose.runOnUiThread { model.bubbles.enableOverlay(false) }
                        }
                    }
                    compose.onNodeWithTag("bubbleWindow").assertDoesNotExist()
                    waitFor { dock.isDisplayed() }
                }
                // The panel can disappear before Android transfers focus and finishes
                // moving the host window back from the IME. Inject at the resting position.
                waitFor {
                    compose.runOnIdle { decor.hasWindowFocus() } && dock.isDisplayed() &&
                        (dock.fetchSemanticsNode().boundsInRoot.center - restingDock).getDistance() <= 2f
                }
                val screen = compose.onRoot().fetchSemanticsNode().boundsInRoot
                val start = dock.fetchSemanticsNode().boundsInRoot.center
                val travel = screen.center.x - start.x
                dock.performTouchInput { swipe(center, center + Offset(travel * 1.55f, 0f), 320) }
                compose.waitForIdle()
                val opposite = dock.fetchSemanticsNode().boundsInRoot.center
                assertTrue("Dock did not cross the screen: $start -> $opposite in $screen",
                    kotlin.math.abs(opposite.x - start.x) > screen.width * .5f)
                compose.onRoot().captureBottomBar("bubble-opposite")
                dock.performTouchInput { swipe(center, center - Offset(travel * 1.55f, 0f), 320) }
                compose.waitForIdle()
                assertEquals(start.x, dock.fetchSemanticsNode().boundsInRoot.center.x, 2f)
                compose.onRoot().captureBottomBar("bubble-docked")
                val closeBubble = compose.onNodeWithContentDescription(label(R.string.close))
                val quick = compose.onNodeWithTag("bubbleReply")
                val recordMotion = androidx.test.platform.app.InstrumentationRegistry.getArguments()
                    .getString("recordBubbleFrames") == "true"
                var elapsed = 0
                fun advanceBubble(ms: Long) {
                    if (!recordMotion) {
                        compose.mainClock.advanceTimeBy(ms)
                        return
                    }
                    repeat((ms / 16).toInt()) {
                        compose.mainClock.advanceTimeByFrame()
                        elapsed += 16
                        compose.onRoot().captureBottomBar("bubble-motion-$elapsed")
                    }
                }
                compose.mainClock.autoAdvance = false
                try {
                    if (recordMotion) compose.onRoot().captureBottomBar("bubble-motion-0")
                    dock.performClick()
                    advanceBubble(48)
                    compose.onRoot().captureBottomBar("bubble-enter-048")
                    advanceBubble(64)
                    compose.onRoot().captureBottomBar("bubble-enter-112")
                    closeBubble.performClick()
                    advanceBubble(32)
                    compose.onRoot().captureBottomBar("bubble-reverse-032")
                    advanceBubble(32)
                    compose.onRoot().captureBottomBar("bubble-reverse-064")
                    dock.performClick()
                    advanceBubble(416)
                    compose.mainClock.advanceTimeBy(384)
                } finally {
                    compose.mainClock.autoAdvance = true
                }
                compose.onNodeWithTag("bubblePanel").assertIsDisplayed()
                dock.assertDoesNotExist()
                compose.onRoot().captureBottomBar("bubble-expanded")
                waitFor { quick.isDisplayed() }
                val selected = model.state.value.ensembleChatId
                quick.assertTextContains("Quick channel ")
                quick.performClick()
                quick.performTextInput("check")
                compose.waitForIdle()
                compose.onRoot().captureBottomBar("bubble-typing")
                closeBubble.performClick()
                waitFor { dock.isDisplayed() }
                dock.performClick()
                quick.assertTextContains("Quick channel check")
                compose.onNodeWithContentDescription(label(R.string.send)).performClick()
                waitFor { model.state.value.ensembleChats?.find { it.name == "Radio" }?.recentMessages
                    ?.any { it.content == "Quick channel check" && it.mine } == true }
                assertEquals(selected, model.state.value.ensembleChatId)
                compose.onRoot().captureBottomBar("bubble-sent")
                compose.onNodeWithContentDescription(label(R.string.close)).performClick()
                compose.onRoot().captureBottomBar("room-single-threaded-absent")
                change(R.string.ensemble_join_chat, note)
                waitFor { composer.isDisplayed() && characterSawNote.get() && envSawNote.get() }
                compose.onRoot().captureBottomBar("room-single-threaded-present")
                back.performClick()
                open("Lab")
                waitFor { compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                waitFor { model.state.value.ensembleChats?.single { it.name == "Bridge" }?.playerJoined == true }
                change(R.string.ensemble_join_chat)
                waitFor { composer.isDisplayed() && model.state.value.ensembleChats?.single { it.name == "Bridge" }?.playerJoined == false }
                change(R.string.ensemble_leave_chat)
                waitFor { !composer.isDisplayed() && compose.onNodeWithText(label(R.string.ensemble_join_chat)).isDisplayed() }
                back.performClick()
                open("Radio")
                waitFor { composer.isDisplayed() }
                compose.onRoot().captureBottomBar("room-open-channel")
                assertTrue(runBlocking { model.send(radioMessage, emptyList(), AgentRole.Chat) })
                val thinking = compose.onNodeWithTag("ensemble-thinking")
                try {
                    waitFor { model.state.value.ensembleActivity.count { it.conversation == model.state.value.ensembleChatId } == 4 &&
                        thinking.isDisplayed() }
                } catch (timeout: androidx.compose.ui.test.ComposeTimeoutException) {
                    val state = model.state.value
                    throw AssertionError("Radio activity ${state.ensembleActivity.map { it.participant }}. " +
                        "Messages ${state.ensembleBlocks.size}. Error ${state.error}.", timeout)
                }
                waitFor { cedarAvatarIn("ensemble-thinking").isDisplayed() }
                val language = compose.activity.resources.configuration.locales[0].language
                if (language == "zh" || language == "ja") {
                    thinking.assertTextContains("Cedar、Dara、Emery", substring = true)
                }
                assertEquals(compose.onRoot().fetchSemanticsNode().boundsInRoot.center.x,
                    thinking.fetchSemanticsNode().boundsInRoot.center.x, 1f)
                compose.onRoot().captureBottomBar("room-thinking-chat")
                back.performClick()
                waitFor { compose.onNodeWithText("Channels").isDisplayed() && thinking.isDisplayed() }
                assertEquals(compose.onRoot().fetchSemanticsNode().boundsInRoot.center.x,
                    thinking.fetchSemanticsNode().boundsInRoot.center.x, 1f)
                compose.onRoot().captureBottomBar("room-thinking-overview")
                releaseRadio.countDown()
                thinking.performClick()
                compose.onNodeWithTag("room-character-roster").fetchSemanticsNode()
                waitFor { cedarAvatarIn("room-character-roster").isDisplayed() }
                compose.onNodeWithTag("room-debug:ada").assertDoesNotExist()
                compose.onNodeWithText(label(R.string.close)).performClick()
                compose.onNodeWithTag("ensemble-private-fab").assertDoesNotExist()
                compose.onNodeWithText("Bridge").fetchSemanticsNode()
                compose.onRoot().captureBottomBar("room-merged-list")
                compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                compose.onNodeWithText(label(R.string.settings)).performClick()
                compose.onNodeWithText(label(R.string.behavior_settings)).performClick()
                compose.onNodeWithText(label(R.string.professional_mode)).performClick()
                waitFor { model.state.value.professionalMode }
                back.performClick()
                back.performClick()
                open("Radio")
                val radio = checkNotNull(model.state.value.ensembleChats?.single { it.name == "Radio" })
                waitFor { model.state.value.ensembleChatId == radio.id && composer.isDisplayed() }
                val report = runBlocking { model.conversationDetails("ensemble", conversation = radio.id) }
                assertTrue(report.messages >= 2)
                compose.onNodeWithContentDescription(label(R.string.more_options)).performClick()
                open(label(R.string.conversation_details))
                val sheet = compose.onNodeWithTag("details-sheet")
                waitFor { sheet.isDisplayed() }
                val count = compose.onNodeWithText(label(R.string.details_messages))
                waitFor { compose.onAllNodesWithText(label(R.string.details_messages)).fetchSemanticsNodes().isNotEmpty() }
                count.performScrollTo().assertIsDisplayed().assertTextContains(
                    java.text.NumberFormat.getIntegerInstance(compose.activity.resources.configuration.locales[0])
                        .format(report.messages),
                )
                compose.onNode(hasContentDescription(label(R.string.close)) and hasAnyAncestor(hasTestTag("details-sheet")))
                    .performClick()
                waitFor { !sheet.isDisplayed() && composer.isDisplayed() }
                assertEquals(radio.id, model.state.value.ensembleChatId)
                compose.onNodeWithText(radioMessage).assertIsDisplayed()
                back.performClick()
                waitFor { compose.onNodeWithText("Channels").isDisplayed() && thinking.isDisplayed() }
                thinking.performClick()
                val debugAda = compose.onNodeWithTag("room-debug:ada")
                waitFor { debugAda.isDisplayed() }
                compose.onRoot().captureBottomBar("room-private-list")
                debugAda.performClick()
                waitFor { composer.isDisplayed() && model.state.value.ensemblePrivateParticipant == "ada" }
                waitFor { compose.onNodeWithContentDescription(label(R.string.add_attachment)).isDisplayed() }
                waitFor { compose.onNodeWithText(label(R.string.system_message)).isDisplayed() }
                compose.onRoot().captureBottomBar("room-character-debug")
                val toggle = compose.onNodeWithTag("room-pause-toggle")
                toggle.performClick()
                val pausedStatus = compose.onNodeWithText(label(R.string.core_error_room_paused))
                waitFor { model.state.value.roomPaused && pausedStatus.isDisplayed() }
                composer.assertDoesNotExist()
                compose.onNodeWithContentDescription(label(R.string.add_attachment)).assertDoesNotExist()
                compose.onNodeWithTag("send").assertDoesNotExist()
                compose.onRoot().captureBottomBar("room-manually-paused")
                toggle.performClick()
                waitFor { !model.state.value.roomPaused && composer.isDisplayed() }
            } finally {
                releaseRadio.countDown()
                compose.runOnIdle { owner.clear() }
                scope.cancel()
            }
        }
    }
}
