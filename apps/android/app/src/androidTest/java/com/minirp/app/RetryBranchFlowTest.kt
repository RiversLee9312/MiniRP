package com.minirp.app

import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.*
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import com.minirp.app.ui.*
import java.io.File
import java.net.InetAddress
import java.util.UUID
import java.util.concurrent.CopyOnWriteArrayList
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test

class RetryBranchFlowTest : NavigationFixture() {
    private val original = UUID.randomUUID().toString()
    private val prompt = "Read the signal flag."
    private val answers = listOf("North flag.", "South flag.")

    override fun seedWorkspace(directory: File) {
        presetFile.writeText("""{"name":"Flags","chat_mode":"single","search_enabled":false}""")
        directory.resolve("workspace/conversations/$preset").apply { mkdirs() }.resolve("$original.json")
            .writeText("""{"id":"$original","name":"Signal tower","messages":[],"blocks":[]}""")
    }

    @Test
    fun retryReusesInputAndSwitchingRestoresBothDraftsWithoutCallingTheModel() {
        val requests = CopyOnWriteArrayList<JSONObject>()
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse {
                    if (request.url.encodedPath == "/v1/models") return MockResponse.Builder()
                        .setHeader("Content-Type", "application/json")
                        .body("""{"data":[{"id":"fixture","name":"Signal fixture"}]}""").build()
                    requests.add(JSONObject(checkNotNull(request.body).utf8()))
                    val answer = answers.getOrNull(requests.lastIndex) ?: return MockResponse.Builder().code(400).build()
                    return MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: {\"choices\":[{\"delta\":{\"content\":\"$answer\"}}]}\n\ndata: [DONE]\n\n").build()
                }
            }
            server.start(InetAddress.getByName("127.0.0.1"), 0)
            val provider = ProviderConfig(id = "flags", name = "Flags", url = providerUrl(server.url("/v1").toString()))
            compose.runOnIdle {
                model.saveProvider(provider)
                model.enableModel(SavedModel(provider.id, Choice("fixture", "Signal fixture")), true)
                model.chooseChat(preset, original)
            }
            val editor = compose.onNodeWithTag("composer")
            compose.waitUntil(15_000) {
                val state = model.state.value
                state.chatId == original && state.assigned(AgentRole.Chat)?.provider == provider.id &&
                    !state.preparing && editor.isDisplayed()
            }
            editor.performTextInput(prompt)
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.send)).performClick()

            fun awaitAnswer(index: Int, owner: String? = null): TraceBlock {
                try {
                    compose.waitUntil(30_000) {
                        val state = model.state.value
                        val footer = state.blocks.lastOrNull { it.replyEnd?.text == answers[index] }
                        !state.busy && !state.preparing && (owner == null || state.chatId == owner) &&
                            footer != null && compose.onNodeWithTag("retry-reply:${footer.id}").isDisplayed()
                    }
                } catch (timeout: ComposeTimeoutException) {
                    val state = model.state.value
                    throw AssertionError("Retry fixture stalled: request count=${requests.size}, busy=${state.busy}, " +
                        "preparing=${state.preparing}, expected owner=${owner == null || state.chatId == owner}, " +
                        "footers=${state.blocks.mapNotNull { it.replyEnd?.text }}, error=${state.replyError}", timeout)
                }
                val blocks = model.state.value.blocks
                val input = blocks.single { it.user && it.content == prompt }
                val end = blocks.single { it.replyEnd != null }
                assertEquals(input.id, end.replyEnd?.retryBlock)
                assertEquals(answers[index], end.replyEnd?.text)
                return end
            }
            val first = awaitAnswer(0, original)
            compose.onNodeWithTag("retry-reply:${first.id}").performClick()
            val retry = awaitAnswer(1)
            assertEquals("", editor.fetchSemanticsNode().config[SemanticsProperties.EditableText].text)
            val child = model.state.value.chatId
            assertNotEquals(original, child)
            val ids = listOf(original, child)
            assertEquals(ids, retry.retryBranches?.ids)
            assertEquals(1, retry.retryBranches?.index)
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.open_menu)).performClick()
            val currentRow = compose.onNodeWithTag("library-choice-$child")
            compose.waitUntil(10_000) { currentRow.isDisplayed() }
            compose.onNodeWithTag("library-choice-$original").assertDoesNotExist()
            compose.onNode(hasTestTag("chat-picture:$child") and hasAnyAncestor(hasTestTag("library-choice-$child")))
                .assertDoesNotExist()
            currentRow.performClick()
            compose.waitUntil(10_000) { !model.state.value.preparing && editor.isDisplayed() }
            val inputId = model.state.value.blocks.single { it.user }.id
            compose.onNodeWithTag("branch-picker:$inputId").assertDoesNotExist()
            compose.onNodeWithTag("branch-picker:${retry.id}").assertIsDisplayed()
            assertEquals(2, requests.size)
            for (request in requests) {
                val messages = request.getJSONArray("messages").objects().map { it.optString("content") }
                assertEquals(1, messages.count { it == prompt })
                assertFalse(messages.any { it in answers })
            }

            fun switch(end: TraceBlock, previous: Boolean, draft: String): TraceBlock {
                val action = if (previous) "branch-previous" else "branch-next"
                val index = if (previous) 0 else 1
                // A draft edit can raise the IME after the semantics node has appeared.
                compose.runOnIdle {
                    val window = compose.activity.window
                    WindowCompat.getInsetsController(window, window.decorView).hide(WindowInsetsCompat.Type.ime())
                }
                compose.waitUntil(10_000) {
                    ViewCompat.getRootWindowInsets(compose.activity.window.decorView)
                        ?.isVisible(WindowInsetsCompat.Type.ime()) != true
                }
                compose.onNodeWithTag("$action:${end.id}").performScrollTo().assertIsDisplayed().assertIsEnabled().performClick()
                val shown = awaitAnswer(index, ids[index])
                assertEquals(ids, shown.retryBranches?.ids)
                assertEquals(index, shown.retryBranches?.index)
                compose.onNodeWithTag("$action:${shown.id}").assertIsNotEnabled()
                assertEquals(draft, editor.fetchSemanticsNode().config[SemanticsProperties.EditableText].text)
                assertEquals(2, requests.size)
                return shown
            }

            editor.performTextReplacement("Child draft")
            compose.onRoot().captureBottomBar("retry-branch-child")
            val parent = switch(retry, true, "")
            editor.performTextReplacement("Parent draft")
            val back = switch(parent, false, "Child draft")
            switch(back, true, "Parent draft")
            compose.onRoot().captureBottomBar("retry-branch-parent")
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.branch_chat)).performClick()
            compose.waitUntil(10_000) { model.state.value.chatId !in ids && !model.state.value.preparing }
            val fork = model.state.value.chatId
            assertTrue(model.state.value.chatName.contains("Signal tower"))
            assertEquals(2, requests.size)
            compose.onNodeWithContentDescription(compose.activity.getString(R.string.open_menu)).performClick()
            compose.waitUntil(10_000) { compose.onNodeWithTag("library-choice-$fork").isDisplayed() }
            compose.onNodeWithTag("library-choice-$original").assertIsDisplayed()
            compose.onNodeWithTag("library-choice-$child").assertDoesNotExist()
        }
    }
}
