package com.minirp.app

import android.content.Context
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.Clipboard
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextReplacement
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.ui.BranchDraft
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.ChatToolbar
import com.minirp.app.ui.Choice
import com.minirp.app.ui.Composer
import com.minirp.app.ui.LibraryChoiceRow
import com.minirp.app.ui.ReplyEnd
import com.minirp.app.ui.TraceBlock
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.withLegacyReplyActions
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.Test

class BranchActionsTest {
    @get:Rule val compose = createComposeRule()

    @Test
    fun unnamedConversationToolbarKeepsTheBodyOutOfTheTitle() {
        val state = mutableStateOf(ChatState(preset = "preset", chatId = "branch", blocks = listOf(
            TraceBlock("input", user = true, content = "Only in the message body"))))
        val scene = mutableStateOf<String?>(null)
        compose.setContent {
            MaterialExpressiveTheme {
                ChatToolbar(state.value, onMenu = {}, onSettings = {}, onPanel = {}, conversationTitle = scene.value)
            }
        }
        val context = ApplicationProvider.getApplicationContext<Context>()
        val newChat = compose.onNodeWithText(context.getString(R.string.new_chat))
        val newRoom = compose.onNodeWithText(context.getString(R.string.new_room))
        newChat.assertIsDisplayed()
        compose.onNodeWithText("Only in the message body").assertDoesNotExist()
        compose.runOnIdle { state.value = state.value.copy(untitledBranch = true) }
        compose.onNodeWithText(context.getString(R.string.branch_title, context.getString(R.string.new_chat))).assertIsDisplayed()
        newChat.assertDoesNotExist()
        compose.runOnIdle { state.value = state.value.copy(chatName = "EnvAgent title") }
        compose.onNodeWithText("EnvAgent title").assertIsDisplayed()
        compose.runOnIdle { state.value = state.value.copy(chatName = "", ensembleChats = emptyList()) }
        compose.onNodeWithText(context.getString(R.string.branch_title, context.getString(R.string.new_room))).assertIsDisplayed()
        compose.runOnIdle { state.value = state.value.copy(untitledBranch = false) }
        newRoom.assertIsDisplayed()
        compose.runOnIdle { state.value = state.value.copy(roomEnsemble = false) }
        newChat.assertIsDisplayed()
        newRoom.assertDoesNotExist()
        compose.runOnIdle { state.value = state.value.copy(roomEnsemble = true, ensembleChats = null) }
        newRoom.assertIsDisplayed()
        compose.runOnIdle { scene.value = "" }
        newChat.assertIsDisplayed()
        newRoom.assertDoesNotExist()
        compose.runOnIdle { scene.value = "Custom scene" }
        compose.onNodeWithText("Custom scene").assertIsDisplayed()
    }

    @Test
    fun libraryRowsDisplayExplicitBranchesWithoutInventingStoredNames() {
        val choice = mutableStateOf(Choice("branch-id", "", ensemble = false, untitledBranch = true))
        compose.setContent {
            MaterialExpressiveTheme {
                LibraryChoiceRow(choice.value, selected = false, enabled = true, onOpen = {}, onDelete = {}, fallback = R.string.new_room)
            }
        }
        val context = ApplicationProvider.getApplicationContext<Context>()
        compose.onNodeWithText(context.getString(R.string.branch_title, context.getString(R.string.new_chat))).assertIsDisplayed()
        compose.onNodeWithText("branch-id").assertDoesNotExist()
        compose.runOnIdle { choice.value = choice.value.copy(ensemble = true) }
        compose.onNodeWithText(context.getString(R.string.branch_title, context.getString(R.string.new_room))).assertIsDisplayed()
        compose.runOnIdle { choice.value = choice.value.copy(ensemble = null) }
        compose.onNodeWithText(context.getString(R.string.branch_title, context.getString(R.string.new_room))).assertIsDisplayed()
        compose.runOnIdle { choice.value = choice.value.copy(name = "EnvAgent title") }
        compose.onNodeWithText("EnvAgent title").assertIsDisplayed()
        compose.runOnIdle { choice.value = choice.value.copy(name = "", ensemble = false, untitledBranch = false) }
        compose.onNodeWithText(context.getString(R.string.new_chat)).assertIsDisplayed()
    }

    @Test
    fun loadingAnOlderReplyKeepsCopyWithoutDuplicatingAModernFooter() {
        val blocks =
            listOf(
                TraceBlock("old-input", user = true),
                TraceBlock("old-answer", content = "Older answer"),
                TraceBlock("input", user = true),
                TraceBlock("partial", content = "Checking"),
                TraceBlock("steer", user = true),
                TraceBlock("final", content = "New answer"),
                TraceBlock("end", version = "saved", replyEnd = ReplyEnd("New answer", "input")),
            )
        val actions = blocks.withLegacyReplyActions().filter { it.replyEnd != null }
        assertEquals(listOf("Older answer", "New answer"), actions.map { it.replyEnd!!.text })
        assertEquals(listOf("", "saved"), actions.map { it.version })
    }

    @Test
    fun replyFooterCopiesTheCompletedReplyAndBranchesAtItsOwnCheckpoint() {
        val blocks = mutableStateOf(listOf(TraceBlock("response", content = "Visible reply")))
        var copied = ""
        var branched = ""
        var retried = ""
        compose.setContent {
            val clipboard = LocalClipboard.current
            val testClipboard =
                remember(clipboard) {
                    object : Clipboard by clipboard {
                        override suspend fun setClipEntry(clipEntry: ClipEntry?) {
                            copied = clipEntry?.clipData?.getItemAt(0)?.text?.toString().orEmpty()
                        }
                    }
                }
            MaterialExpressiveTheme {
                CompositionLocalProvider(LocalClipboard provides testClipboard) {
                    TraceLog(blocks.value, false, onBranchReply = { branched = it }, onReplay = { retried = it })
                }
            }
        }
        val context = ApplicationProvider.getApplicationContext<Context>()
        val copy = compose.onNodeWithContentDescription(context.getString(R.string.copy))
        val branch = compose.onNodeWithContentDescription(context.getString(R.string.branch_chat))
        copy.assertDoesNotExist()
        branch.assertDoesNotExist()
        compose.runOnIdle {
            blocks.value +=
                TraceBlock(
                    "end",
                    version = "saved",
                    replyEnd = ReplyEnd("**Visible reply**", "user", "original-input"),
                )
        }
        compose.onRoot().captureBottomBar("branch-retry-icon")
        copy.performClick()
        compose.onNodeWithContentDescription(context.getString(R.string.retry)).performClick()
        branch.performClick()
        compose.runOnIdle {
            assertEquals("**Visible reply**", copied)
            assertEquals("end", branched)
            assertEquals("original-input", retried)
        }
    }

    @Test
    fun branchDraftIsEditableAndFilesSendOnlyWhenTheUserSubmits() {
        val source = "saved-attachment:attachment"
        val draft =
            mutableStateOf<BranchDraft?>(
                BranchDraft(
                    "Original prompt",
                    mapOf(source to JSONObject().put("name", "notes.pdf")),
                    null,
                )
            )
        val submitted = mutableListOf<Pair<String, List<String>>>()
        compose.setContent {
            MaterialExpressiveTheme {
                key(draft.value != null) {
                    Composer(
                        busy = false,
                        preparing = false,
                        onCancel = {},
                        onSubmit = { message ->
                            submitted += message.text to message.files
                            true
                        },
                        draft = draft.value,
                    )
                }
            }
        }
        val input = compose.onNodeWithTag("composer")
        val send = compose.onNodeWithTag("send")
        input.assertTextContains("Original prompt")
        compose.onNodeWithText("notes.pdf").assertIsDisplayed()
        input.performTextReplacement("Edited prompt")
        compose.runOnIdle { assertEquals(emptyList<Pair<String, List<String>>>(), submitted) }
        send.performClick()
        compose.runOnIdle {
            assertEquals(listOf("Edited prompt" to listOf(source)), submitted)
            draft.value = null
        }
        send.assertIsNotEnabled()
        compose.onNodeWithText("notes.pdf").assertDoesNotExist()
    }
}
