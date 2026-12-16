package com.minirp.app.ui

import android.os.Bundle
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.LocalSaveableStateRegistry
import androidx.compose.runtime.saveable.listSaver
import androidx.compose.runtime.saveable.rememberSaveable

internal data class ComposerSubmission(
    val text: String,
    val files: List<String>,
    val system: Boolean,
    val pluginAttachment: PluginAttachmentType?,
    val quotes: List<QuoteAttachment>,
)

private val draftQuoteSaver = listSaver<List<QuoteAttachment>, String>(
    save = { quotes -> quotes.flatMap { listOf(it.id, it.text) } },
    restore = { saved -> saved.chunked(2).map { (id, text) -> QuoteAttachment(id, text) } },
)

internal class AgentEditorDraft(source: BranchDraft?, saved: Bundle?) {
    var upgrade by mutableStateOf(saved?.getBoolean("upgrade") == true)
    val text = mutableStateOf(saved?.getString("text") ?: source?.text.orEmpty())
    val files = mutableStateOf(saved?.getStringArrayList("files") ?: ArrayList(source?.attachments.orEmpty().keys))
    val quotes = mutableStateOf(saved?.getStringArrayList("quotes")?.chunked(2)?.mapNotNull {
        if (it.size == 2) QuoteAttachment(it[0], it[1]) else null
    } ?: source?.quotes.orEmpty())
    val attachedType = mutableStateOf(saved?.getString("attachedType").orEmpty())
    val pendingType = mutableStateOf(saved?.getString("pendingType").orEmpty())

    fun save() = Bundle().apply {
        putBoolean("upgrade", upgrade)
        putString("text", text.value)
        putStringArrayList("files", files.value)
        putStringArrayList("quotes", ArrayList(quotes.value.flatMap { listOf(it.id, it.text) }))
        putString("attachedType", attachedType.value)
        putString("pendingType", pendingType.value)
    }
}

@Composable
internal fun rememberAgentEditorDraft(source: BranchDraft?): AgentEditorDraft {
    val registry = LocalSaveableStateRegistry.current
    // The caller scopes this registry to one agent session. Its navigation entry can change.
    val key = "agent-editor-draft"
    val draft = remember(registry) { AgentEditorDraft(source, registry?.consumeRestored(key) as? Bundle) }
    DisposableEffect(registry, draft) {
        val entry = registry?.registerProvider(key, draft::save)
        onDispose { entry?.unregister() }
    }
    return draft
}

@Composable
internal fun rememberDraftQuotes(draft: BranchDraft?): MutableState<List<QuoteAttachment>> =
    rememberSaveable(stateSaver = draftQuoteSaver) { mutableStateOf(draft?.quotes.orEmpty()) }

@Composable
internal fun rememberDraftFiles(draft: BranchDraft?): MutableState<ArrayList<String>> =
    rememberSaveable { mutableStateOf(ArrayList(draft?.attachments.orEmpty().keys)) }
