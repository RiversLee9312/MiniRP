package com.minirp.app.ui

import android.app.Application
import androidx.compose.runtime.*
import androidx.compose.ui.text.input.TextFieldValue
import com.minirp.app.data.Preferences
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.*

internal data class BubbleTarget(val preset: String, val room: String, val scene: String) {
    val tag get() = "minirp.bubble.$preset.$room.$scene"
}

internal data class BubbleFeed(
    val preset: String, val room: String, val chats: List<EnsembleChat>, val copilot: CopilotState?,
) {
    fun target(scene: String) = BubbleTarget(preset, room, scene)
}

internal fun ChatState.canSubmitBubble(target: BubbleTarget, question: String?): Boolean {
    if (presetUpgradeRequired || ensembleChats == null || preset != target.preset || chatId != target.room) return false
    if (target.scene.isNotEmpty()) return question == null && canQuickReply(target.scene)
    return copilot.enabled && question == copilot.question?.id && (!roomPaused || question != null)
}

private data class BubbleSource(
    val preset: String, val room: String, val chats: List<EnsembleChat>, val copilot: CopilotState?,
) {
    fun feed() = BubbleFeed(preset, room, chats.filter { it.canPreview }, copilot)
}

private fun ChatState.bubbleSource(): BubbleSource? {
    if (presetUpgradeRequired || chatId.isBlank() || preset.isBlank() || ensembleChats == null) return null
    return BubbleSource(preset, chatId, ensembleChats, copilot.takeIf { it.enabled })
}

internal fun ChatState.bubbleFeed(): BubbleFeed? = bubbleSource()?.feed()

// Check the small source projection before filtering every chat. Never retain a
// whole ChatState (including its transcript) just to compare successive emissions.
internal fun Flow<ChatState>.bubbleFeeds(): Flow<BubbleFeed?> =
    map { it.bubbleSource() }.distinctUntilChanged().map { it?.feed() }.distinctUntilChanged()

// Content updates share a delivery worker. Only a change in authority, recipient
// or avatar cancels an in-flight load. Streaming text cannot starve the worker.
internal fun BubbleFeed?.sameRecipients(other: BubbleFeed?): Boolean {
    if (this === other) return true
    if (this == null || other == null || preset != other.preset || room != other.room) return false
    if (copilot != null || other.copilot != null) return copilot != null && other.copilot != null
    return chats.size == other.chats.size && chats.indices.all { index ->
        val chat = chats[index]
        val next = other.chats[index]
        chat.id == next.id && chat.avatar == next.avatar
    }
}

internal suspend fun StateFlow<BubbleFeed?>.deliverMessages(deliver: suspend (BubbleFeed?, Boolean) -> Unit) {
    distinctUntilChanged { old, new -> old.sameRecipients(new) }.collectLatest { destination ->
        var first = true
        this@deliverMessages.filter { it.sameRecipients(destination) }.collect {
            deliver(it, first)
            first = false
        }
    }
}

internal class ChatBubbleController(
    private val app: Application, private val model: ChatViewModel,
    private val preferences: Preferences, private val scope: CoroutineScope, production: Boolean,
) {
    val drafts = mutableStateMapOf<BubbleTarget, TextFieldValue>()
    val sending = mutableStateMapOf<BubbleTarget, Boolean>()
    private val notifications = BubbleNotifications(app, recoverPrevious = production)
    private val overlay = BubbleOverlay(app, model)
    private val visible = MutableStateFlow(true)
    private val enabled = MutableStateFlow(false)
    val immersive = enabled.asStateFlow()
    private val external = MutableStateFlow(false)
    val overlayEnabled = external.asStateFlow()
    var dockX by mutableFloatStateOf(1f)
    var dockY by mutableFloatStateOf(.28f)

    init {
        scope.launch {
            enabled.value = preferences.immersiveEnabled()
            external.value = preferences.overlayEnabled()
            val feed = model.state.bubbleFeeds().onEach { current ->
                if (drafts.isNotEmpty()) {
                    val targets = current?.chats?.mapTo(mutableSetOf()) { current.target(it.id) }.orEmpty()
                    val pilot = if (current?.copilot != null) current.target("") else null
                    drafts.keys.filterNot { it == pilot || it in targets }.forEach { drafts.remove(it) }
                }
            }.shareIn(this, SharingStarted.Eagerly, replay = 1)

            launch {
                combine(feed, visible, external) { current, foreground, allowed ->
                    allowed && !foreground && current != null &&
                        (current.copilot != null || current.chats.isNotEmpty())
                }.distinctUntilChanged().collect { show ->
                    if (show && !visible.value && external.value) overlay.show() else overlay.hide()
                }
            }
            combine(feed, visible, enabled) { current, foreground, notify ->
                current.takeIf { notify && !foreground }
            }.stateIn(this).deliverMessages { current, changed ->
                withContext(Dispatchers.IO) {
                    try {
                        if (changed) notifications.retireMissing(current)
                        if (current == null) return@withContext
                        val images = buildMap<String, android.graphics.Bitmap> {
                            if (current.copilot != null) return@buildMap
                            for (chat in current.chats) {
                                if (visible.value || !enabled.value) return@withContext
                                if (!notifications.needsAvatar(current, chat)) continue
                                val image = try {
                                    model.chatAvatars.bitmap(current.preset, current.room, chat.id, chat.avatar)
                                } catch (cancelled: CancellationException) {
                                    throw cancelled
                                } catch (_: Exception) { null }
                                if (image != null) put(chat.id, image)
                            }
                        }
                        ensureActive()
                        // The model may already have changed before the shared flow catches up.
                        val snapshot = model.state.value
                        val latest = snapshot.bubbleFeed()
                        if (!current.sameRecipients(latest)) return@withContext
                        val job = coroutineContext.job
                        var checked = snapshot
                        notifications.sync(latest, images) {
                            val next = model.state.value
                            if (checked !== next && current.sameRecipients(next.bubbleFeed())) checked = next
                            job.isActive && !visible.value && enabled.value && checked === next
                        }
                    } catch (cancelled: CancellationException) {
                        throw cancelled
                    } catch (_: RuntimeException) {
                        // A disabled channel or revoked notification permission cannot stop the floating window.
                    }
                }
            }
        }
    }

    fun foreground(value: Boolean) {
        if (value) overlay.hide()
        visible.value = value
    }

    fun enableOverlay(value: Boolean) {
        external.value = value
        if (!value) overlay.hide()
        scope.launch { preferences.setOverlay(value) }
    }

    fun enable(value: Boolean) {
        enabled.value = value
        scope.launch { preferences.setImmersive(value) }
    }

    fun send(target: BubbleTarget, text: String, question: String?) {
        if (sending.containsKey(target) || text.isBlank()) return
        sending[target] = true
        scope.launch {
            try {
                // Never reinterpret an old tap as an answer to a newly arrived question.
                if (!model.state.value.canSubmitBubble(target, question)) return@launch
                val accepted = if (target.scene.isNotEmpty())
                    model.roomActions.quickReply(target.preset, target.room, target.scene, text)
                else model.roomActions.sendCopilot(target.room, question.orEmpty(),
                    ComposerSubmission(text, emptyList(), false, null, emptyList()))
                if (accepted && drafts[target]?.text == text) drafts.remove(target)
            } finally { sending.remove(target) }
        }
    }

    fun close() {
        overlay.hide()
        runCatching { notifications.sync(null) }
    }
}
