package com.minirp.app

import com.minirp.app.ui.*
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class ChatAvatarCodecTest {
    @Test fun unnamedConversationEntriesDoNotUseIdsOrMessagePreviewsAsNames() {
        val value = JSONObject().put("id", "scene").put("members", JSONArray())
            .put("recent_messages", JSONArray().put(JSONObject().put("content", "Message body")))
        assertEquals("scene", decodeChoice(value).name)
        for (name in listOf(JSONObject.NULL, "", "Manual name")) {
            value.put("name", name)
            val expected = if (name is String) name else ""
            assertEquals(expected, decodeConversationChoice(value).name)
            assertEquals(expected, decodeEnsembleChat(value).name)
        }
        value.remove("name")
        assertEquals("", decodeConversationChoice(value).name)
        assertEquals(false, decodeConversationChoice(value).untitledBranch)
        assertEquals(null, decodeConversationChoice(value).ensemble)
        value.put("untitled_branch", true)
        assertEquals(true, decodeConversationChoice(value).untitledBranch)
        value.put("ensemble", true)
        assertEquals(true, decodeConversationChoice(value).ensemble)
        value.put("ensemble", false)
        assertEquals(false, decodeConversationChoice(value).ensemble)
        assertEquals("", decodeEnsembleChat(value).name)
    }

    @Test fun libraryAndSceneSnapshotsUseOnlyTheAttachedAssetIdAndHonorExplicitReset() {
        val value = JSONObject().put("id", "scene").put("name", "Scene").put("members", JSONArray())
        assertEquals("", decodeChoice(value).avatar)
        for (invalid in listOf(JSONObject.NULL, "../private", "https://invalid.example/picture", 42)) {
            value.put("avatar", JSONObject().put("id", invalid))
            assertEquals("", decodeEnsembleChat(value).avatar)
        }
        value.put("avatar", JSONObject().put("id", "abc123").put("url", "https://invalid.example/picture"))
        val expected = "minirp://assets/minirp.attachments/abc123"
        assertEquals(expected, decodeChoice(value).avatar)
        val scene = decodeEnsembleChat(value)
        assertEquals(expected, scene.avatar)
        val source = ChatState(preset = "p", chatId = "r", ensembleChats = listOf(scene))
        val event = JSONObject().put("preset", "p").put("chat", "r").put("conversation", scene.id)
        assertEquals(source, source.withChatAvatar(event))
        event.put("avatar", JSONObject.NULL)
        assertEquals("", projectEnsembleChat(source, event, emptyList()).ensembleChats!!.single().avatar)
    }
}
