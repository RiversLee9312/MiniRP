package com.minirp.app.ui

import com.minirp.app.R
import com.minirp.app.core.CoreClient
import com.minirp.app.data.AttachmentStore
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import org.json.JSONObject

internal class ConversationSubmission(
    private val state: MutableStateFlow<ChatState>,
    private val attachments: AttachmentStore,
    private val client: suspend () -> CoreClient,
    private val appLocale: () -> String,
    private val getString: (Int) -> String,
    private val report: (Exception) -> Unit,
) {
    suspend fun send(
        text: String,
        documents: List<String>,
        role: AgentRole,
        system: Boolean = false,
        pluginAttachment: PluginAttachmentType? = null,
        openUiAction: JSONObject? = null,
        quotes: List<QuoteAttachment> = emptyList(),
        presetUpgrade: Boolean = false,
    ): Boolean {
        val current = state.value
        if (role != AgentRole.Preset && !current.canOpenChatIn(current.preset)) return false
        if (presetUpgrade && (role != AgentRole.Preset || !current.canReviewPresetUpgrade || !current.presetEditorOpen)) return false
        if (role == AgentRole.Chat && current.roomPaused && current.ensembleChats != null) return false
        if (!current.ready || current.preparing || current.preset.isBlank()) return false
        val sceneDraft = current.branchDraft?.takeIf {
            it.agent == role && it.conversation.isNotBlank() && it.conversation == current.ensembleChatId
        }
        if (role == AgentRole.Chat && current.copilot.enabled && current.ensemblePrivateParticipant.isBlank() && sceneDraft == null) return false
        if (
            role == AgentRole.Chat &&
                current.ensembleChats != null &&
                current.ensembleChatId.isBlank()
        )
            return false
        if (openUiAction != null && current.busy) return false
        if (role == AgentRole.Chat && current.ensembleChats?.any {
                it.id == current.ensembleChatId && it.singleThreaded && !it.playerJoined
            } == true) return false
        val attachmentError = when {
            quotes.size + documents.size > maxMessageAttachments -> R.string.core_error_attachment_limit
            quotes.any { it.text.isBlank() } -> R.string.attachment_read_failed
            quotes.any { it.text.length > maxQuoteLength } -> R.string.attachment_quote_too_long
            else -> null
        }
        if (attachmentError != null) {
            state.update { it.copy(error = getString(attachmentError)) }
            return false
        }
        if (current.isGenerating(role) && (role != AgentRole.Chat || current.ensembleChats == null)) {
            if (text.isBlank() && documents.isEmpty() && quotes.isEmpty()) return false
            return steer(current, text, documents, role, system, pluginAttachment, quotes)
        }
        if (current.busy) return false
        val provider = current.providers.find { it.id == current.assigned(role)?.provider }
        if (provider == null) {
            state.update {
                it.copy(
                    error = getString(R.string.no_provider_configured)
                )
            }
            return false
        }
        state.update { it.copy(submitting = role, replyError = null) }
        try {
            val draft = when {
                presetUpgrade -> null
                role == AgentRole.Preset -> current.presetBranchDraft
                else -> sceneDraft ?: current.branchDraft?.takeIf { it.agent == role && it.conversation.isBlank() }
            }
            val imported =
                attachments.import(
                    documents,
                    pluginAttachment,
                    draft?.attachments.orEmpty(),
                )
            quotes.forEach { imported.put(it.toJson()) }
            val action = openUiAction ?: draft?.takeIf { !system && it.text == text }?.openUiAction
            currentCoroutineContext().ensureActive()
            val result =
                client().query(
                        JSONObject()
                            .put("op", "message")
                            .put("chat", current.chatId)
                            .put("conversation", current.ensembleChatId)
                            .put("preset", current.preset)
                            .put("agent", role.id)
                            .put("locale", appLocale())
                            .put("role", if (system) "system" else "user")
                            .put("text", text)
                            .put("editor_turn", role == AgentRole.Preset)
                            .apply { if (presetUpgrade) put("preset_upgrade", true) }
                            .put("open_ui_action", action)
                            .put("attachments", imported),
                        timeoutMillis = null,
                    )
            val accepted = result.optString("kind") == "message_accepted"
            if (accepted && draft != null) state.update {
                when {
                    it.preset != current.preset -> it
                    role == AgentRole.Preset && it.presetBranchDraft === draft -> it.copy(presetBranchDraft = null)
                    role != AgentRole.Preset && it.chatId == current.chatId && it.branchDraft === draft ->
                        it.copy(branchDraft = null)
                    else -> it
                }
            }
            return accepted
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (error: Exception) {
            report(error)
            return false
        } finally {
            state.update { it.copy(submitting = null) }
        }
    }

    private suspend fun steer(
        current: ChatState, text: String, documents: List<String>, role: AgentRole, system: Boolean,
        pluginAttachment: PluginAttachmentType?, quotes: List<QuoteAttachment>,
    ): Boolean {
        return try {
            val files = attachments.import(documents, pluginAttachment, emptyMap())
            quotes.forEach { files.put(it.toJson()) }
            val result = client().query(
                    JSONObject()
                        .put("op", "steer")
                        .put("chat", current.chatId)
                        .put("preset", current.preset)
                        .put("conversation", if (role == AgentRole.Chat) current.ensembleChatId else "")
                        .put("agent", role.id)
                        .put("locale", appLocale())
                        .put("role", if (system) "system" else "user")
                        .put("text", text)
                        .put("attachments", files), timeoutMillis = null,
                )
            result.optString("kind") in setOf("steer_accepted", "message_accepted")
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
            false
        }
    }
}
