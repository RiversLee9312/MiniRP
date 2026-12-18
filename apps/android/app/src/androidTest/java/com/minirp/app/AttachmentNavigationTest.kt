package com.minirp.app

import android.graphics.Bitmap
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTextInput
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.Choice
import com.minirp.app.ui.ProviderConfig
import com.minirp.app.ui.SavedModel
import com.minirp.app.ui.objects
import java.io.RandomAccessFile
import java.util.UUID
import java.util.concurrent.LinkedBlockingQueue
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class AttachmentNavigationTest : NavigationFixture() {
    @Test
    fun sendsPickedImageAndDocumentAndAcceptsAFollowUp() {
        val chatId = UUID.randomUUID().toString()
        checkNotNull(presetFile.parentFile?.parentFile).resolve("conversations/$preset").apply { mkdirs() }
            .resolve("$chatId.json").writeText("""{"id":"$chatId","name":"Attachment fixture","messages":[],"blocks":[]}""")
        val files = temporary.newFolder()
        val note = files.resolve("attachment-fixture.txt")
        val noteSize = 129L * 1024 * 1024
        RandomAccessFile(note, "rw").use { it.setLength(noteSize) }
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
            val provider = ProviderConfig(id = "fixture", name = "Fixture", url = providerUrl(server.url("/v1").toString()))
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
            val storedNote = model.state.value.blocks.flatMap { it.attachments }.first { it.name == note.name }
            val storedFile = checkNotNull(presetFile.parentFile?.parentFile).resolve("attachments/${storedNote.id}")
            assertEquals(noteSize, storedFile.length())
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
                url = providerUrl(server.url("/v1").toString()))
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
}
