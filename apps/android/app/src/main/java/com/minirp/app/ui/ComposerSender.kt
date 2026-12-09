package com.minirp.app.ui

import androidx.compose.runtime.*
import kotlinx.coroutines.launch

internal class ComposerSender(val submitting: Boolean, private val defaultSystem: Boolean, private val submit: (Boolean) -> Unit) {
    fun send(system: Boolean = defaultSystem) = submit(system)
}

@Composable
internal fun rememberComposerSender(
    canSubmit: Boolean,
    defaultSystem: Boolean,
    allowAttachments: Boolean,
    text: MutableState<String>,
    files: MutableState<ArrayList<String>>,
    quotes: MutableState<List<QuoteAttachment>>,
    attachmentType: MutableState<String>,
    pluginType: PluginAttachmentType?,
    onSubmit: suspend (ComposerSubmission) -> Boolean,
): ComposerSender {
    var submitting by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    return ComposerSender(submitting, defaultSystem) { system ->
        if (canSubmit && !submitting) {
            val sentFiles = if (allowAttachments) files.value.toList() else emptyList()
            val sentQuotes = if (allowAttachments) quotes.value.toList() else emptyList()
            val input = text.value
            val typeAtSubmit = attachmentType.value
            if (input.isNotBlank() || sentFiles.isNotEmpty() || sentQuotes.isNotEmpty()) {
                val draft = ComposerSubmission(input, sentFiles, system, pluginType, sentQuotes)
                submitting = true
                scope.launch {
                    try {
                        if (onSubmit(draft)) {
                            if (text.value.startsWith(input)) text.value = text.value.removePrefix(input).trimStart('\n')
                            quotes.value = quotes.value - sentQuotes.toSet()
                            if (attachmentType.value == typeAtSubmit) {
                                val sent = sentFiles.toSet()
                                files.value = ArrayList(files.value.filterNot { it in sent })
                                if (files.value.isEmpty()) attachmentType.value = ""
                            }
                        }
                    } finally {
                        submitting = false
                    }
                }
            }
        }
    }
}
