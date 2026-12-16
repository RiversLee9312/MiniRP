package com.minirp.app

import com.minirp.app.ui.*
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Test

class ChatAvatarCodecTest {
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
