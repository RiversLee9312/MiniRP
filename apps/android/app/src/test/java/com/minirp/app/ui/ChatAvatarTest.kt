package com.minirp.app.ui

import org.junit.Assert.*
import org.junit.Test

class ChatAvatarTest {
    private val room = BubbleTarget("preset", "room", "")
    private val lab = room.copy(scene = "lab")
    private val chat = ChatState(preset = room.preset, chatId = room.room)

    @Test fun normalChatUpdatesDoNotChangeASeparateWorkspace() {
        val updated = chat.withChatAvatar(room, "image")
        assertEquals("image", updated.chatAvatar)
        assertEquals(chat, updated.withChatAvatar(room, ""))
        assertSame(updated, updated.withChatAvatar(room.copy(room = "other"), "bad"))
        assertSame(updated, updated.withChatAvatar(room.copy(preset = "other"), "bad"))
        assertSame(updated, updated.withChatAvatar(lab, "bad"))
    }

    @Test fun subchatUpdatesPreserveTheRoomAndSiblingMessages() {
        val scene = EnsembleChat("lab", "Lab", emptyList(), unread = 2,
            recentMessages = listOf(BubbleMessage("one", "Actor", "Hello", false)))
        val sibling = scene.copy(id = "bridge", avatar = "other")
        val source = chat.copy(chatAvatar = "parent", ensembleChats = listOf(scene, sibling))
        val updated = source.withChatAvatar(lab, "custom")
        assertEquals("parent", updated.chatAvatar)
        assertEquals(listOf(scene.copy(avatar = "custom"), sibling), updated.ensembleChats)
        assertEquals(source, updated.withChatAvatar(lab, ""))
        assertSame(source, source.withChatAvatar(lab.copy(scene = "removed"), "bad"))
    }

    @Test fun chatAndCharacterInitialsSkipWhitespaceAndKeepUnicodeCodePointsIntact() {
        assertEquals("星", avatarInitial("  星港"))
        assertEquals("a", avatarInitial("ada"))
        assertEquals("🌙", avatarInitial("🌙 Moon"))
        assertEquals("م", avatarInitial("مرحبًا"))
        assertEquals("", avatarInitial("  "))
    }
}
