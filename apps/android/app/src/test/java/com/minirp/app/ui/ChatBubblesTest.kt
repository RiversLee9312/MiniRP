package com.minirp.app.ui

import org.junit.Assert.*
import org.junit.Test
import kotlinx.coroutines.flow.asFlow
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.yield

class ChatBubblesTest {
    private val scene = EnsembleChat("one", "Channel", emptyList(), bubbleEligible = true)
    private val room = ChatState(preset = "fixture", chatId = "room", ensembleChats = listOf(scene))
    private fun ChatState.push(id: String, mine: Boolean = false) =
        withBubbleMessage("fixture", "room", "one", BubbleMessage(id, "Actor", id, mine))

    @Test fun changingRecipientsCancelsOldImageReadsBeforeStartingTheNextDelivery() = runBlocking {
        for (replacement in listOf(
            null, room.copy(preset = "other"), room.copy(chatId = "other"),
            room.copy(copilot = CopilotState(enabled = true)),
            room.copy(ensembleChats = listOf(scene.copy(playerJoined = false))),
            room.copy(ensembleChats = listOf(scene.copy(avatar = "new"))),
            room.copy(ensembleChats = listOf(scene.copy(id = "another"))),
        )) {
            val start = room.bubbleFeed()
            val feeds = MutableStateFlow(start)
            val entered = CompletableDeferred<Unit>()
            val cancelled = CompletableDeferred<Unit>()
            val retired = CompletableDeferred<BubbleFeed?>()
            val job = launch {
                feeds.deliverMessages { feed, changed ->
                    assertTrue(changed)
                    if (feed == start) {
                        entered.complete(Unit)
                        try { awaitCancellation() } finally { cancelled.complete(Unit) }
                    }
                    assertTrue(cancelled.isCompleted)
                    retired.complete(feed)
                }
            }
            try {
                withTimeout(5000) {
                    entered.await()
                    feeds.value = replacement?.bubbleFeed()
                    assertEquals(feeds.value, retired.await())
                }
            } finally { job.cancelAndJoin() }
        }
    }

    @Test fun streamingPreviewsConflateWithoutRestartingImageReads() = runBlocking {
        val feeds = MutableStateFlow(room.bubbleFeed())
        val entered = CompletableDeferred<Unit>()
        val allow = CompletableDeferred<Unit>()
        val delivered = CompletableDeferred<BubbleFeed?>()
        var starts = 0
        val job = launch {
            feeds.deliverMessages { feed, changed ->
                if (changed) {
                    starts++
                    entered.complete(Unit)
                    allow.await()
                } else delivered.complete(feed)
            }
        }
        try {
            withTimeout(5000) {
                entered.await()
                repeat(100) {
                    feeds.value = room.push("event-$it").bubbleFeed()
                    yield()
                }
                allow.complete(Unit)
                assertEquals(feeds.value, delivered.await())
                assertEquals(1, starts)
            }
        } finally { job.cancelAndJoin() }
    }

    @Test fun unrelatedTranscriptUpdatesDoNotRescanAllChannelsOrKeepRevokedPreviews() = runBlocking {
        var reads = 0
        val channels = object : AbstractList<EnsembleChat>() {
            override val size = 256
            override fun get(index: Int): EnsembleChat {
                reads++
                return scene.copy(id = index.toString(), playerJoined = index % 2 == 0)
            }
        }
        val active = room.copy(ensembleChats = channels)
        val states = List(100) { active.copy(roomPaused = it % 2 == 0) }
        val feeds = (states + room.copy(presetUpgradeRequired = true) + room)
            .asFlow().bubbleFeeds().toList()
        assertEquals(3, feeds.size)
        assertEquals(128, feeds.first()!!.chats.size)
        assertEquals(256, reads)
        assertNull(feeds[1])
        assertEquals(listOf(scene), feeds.last()!!.chats)
    }

    @Test fun eligibilityFailsClosedAndRejectsStaleEvents() {
        for (chat in listOf(scene.copy(privateParticipant = "actor"), scene.copy(playerJoined = false),
            scene.copy(bubbleEligible = false))) {
            val state = room.copy(ensembleChats = listOf(chat))
            assertFalse(state.canQuickReply(chat.id))
            assertSame(state, state.push("ignored"))
            assertTrue(state.bubbleFeed()!!.chats.isEmpty())
        }
        for (state in listOf(room.copy(preset = "other"), room.copy(chatId = "other")))
            assertSame(state, state.push("stale"))
    }

    @Test fun previewIsBoundedOrderedAndIdempotent() {
        var current = room
        repeat(32) { current = current.push(it.toString()) }
        assertSame(current, current.push("31"))
        val edited = current.withBubbleMessage("fixture", "room", "one", BubbleMessage("30", "Actor", "Edited", false))
        val messages = edited.ensembleChats!!.single()
        assertEquals("Edited", messages.recentMessages[3].content)
        assertEquals("31", messages.recentMessages.last().id)
        assertEquals(32, messages.unread)
        val chat = current.push("reply", mine = true).ensembleChats!!.single()
        assertEquals(listOf("28", "29", "30", "31", "reply"), chat.recentMessages.map { it.id })
        assertEquals(32, chat.unread)
    }

    @Test fun unrelatedDisabledPluginsDoNotSuppressAnUpgradedRoomsBubbles() {
        val upgraded = room.copy(ready = true, legacyPluginsDisabled = true)
        assertFalse(upgraded.canReviewPresetUpgrade)
        assertTrue(upgraded.canQuickReply(scene.id))
        assertEquals(listOf(scene), upgraded.bubbleFeed()!!.chats)
        for (ready in listOf(false, true)) {
            val blocked = upgraded.copy(ready = ready, presetUpgradeRequired = true)
            assertFalse(blocked.canQuickReply(scene.id))
            assertNull(blocked.bubbleFeed())
        }
    }

    @Test fun staleBubbleTapsCannotSendAfterRevocationOrAnswerAnotherQuestion() {
        val target = BubbleTarget(room.preset, room.chatId, scene.id)
        assertTrue(room.canSubmitBubble(target, null))
        assertFalse(room.copy(ensembleChats = emptyList()).canSubmitBubble(target, null))
        assertFalse(room.canSubmitBubble(target.copy(preset = "other"), null))
        assertFalse(room.canSubmitBubble(target.copy(room = "other"), null))
        val pilot = target.copy(scene = "")
        assertFalse(room.canSubmitBubble(pilot, null))
        val active = room.copy(copilot = CopilotState(enabled = true))
        assertTrue(active.canSubmitBubble(pilot, null))
        assertFalse(active.canSubmitBubble(target, null))
        assertFalse(active.copy(roomPaused = true).canSubmitBubble(pilot, null))
        val paused = active.copy(roomPaused = true, copilot = active.copilot.copy(
            question = CopilotQuestion("new", "question", emptyList())))
        assertFalse(paused.canSubmitBubble(pilot, "new"))
        assertFalse(paused.canSubmitBubble(pilot, null))
        assertFalse(paused.canSubmitBubble(pilot, "old"))
        assertFalse(paused.copy(presetUpgradeRequired = true).canSubmitBubble(pilot, "new"))
        assertFalse(paused.copy(ensembleChats = null).canSubmitBubble(pilot, "new"))
    }

    @Test fun onlyFreePlayerInputCanQuickReply() {
        assertTrue(room.canQuickReply("one"))
        assertFalse(room.canQuickReply("two"))
        assertFalse(room.copy(roomPaused = true).canQuickReply("one"))
        assertFalse(room.copy(roomQuestion = CopilotQuestion("id", "question", emptyList(), conversation = "lab")).canQuickReply("one"))
        assertFalse(room.copy(copilot = CopilotState(enabled = true)).canQuickReply("one"))
    }
}
