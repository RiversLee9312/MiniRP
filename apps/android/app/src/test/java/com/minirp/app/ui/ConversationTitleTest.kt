package com.minirp.app.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertSame
import org.junit.Assert.assertFalse
import org.junit.Test

class ConversationTitleTest {
    @Test fun titleUpdatesBelongToTheExactPresetAndRoom() {
        val source = ChatState(preset = "preset", chatId = "room", chatName = "Custom title",
            blocks = listOf(TraceBlock("message", user = true, content = "Message body")))
        assertSame(source, source.withConversationTitle("other", "room", "Stale title"))
        assertSame(source, source.withConversationTitle("preset", "other", "Stale title"))
        assertSame(source, source.withConversationTitle("", "room", "Missing preset"))
        assertSame(source, source.withConversationTitle("preset", "", "Missing room"))
        val untitled = source.withConversationTitle("preset", "room", "")
        assertEquals("", untitled.chatName)
        assertEquals(source.blocks, untitled.blocks)
        assertEquals("EnvAgent title", untitled.withConversationTitle("preset", "room", "EnvAgent title").chatName)
        val branch = untitled.copy(untitledBranch = true)
        assertFalse(branch.withConversationTitle("preset", "room", "EnvAgent title").untitledBranch)
        val home = ChatState(preset = "preset")
        assertSame(home, home.withConversationTitle("preset", "", "Stale title"))
    }
}
