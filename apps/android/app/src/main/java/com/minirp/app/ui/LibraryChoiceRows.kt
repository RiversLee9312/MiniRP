package com.minirp.app.ui

import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.paging.LoadState
import androidx.paging.compose.LazyPagingItems
import com.minirp.app.R

internal fun LazyListScope.pagingStatus(rows: LazyPagingItems<Choice>) {
    when {
        rows.loadState.refresh is LoadState.Loading || rows.loadState.append is LoadState.Loading ->
            item {
                LoadingStatus(stringResource(R.string.running), Modifier.padding(12.dp), compact = true)
            }
        rows.loadState.refresh is LoadState.Error || rows.loadState.append is LoadState.Error ->
            item {
                TextButton(onClick = rows::retry) { Text(stringResource(R.string.retry)) }
            }
    }
}

@Composable
internal fun LibraryChoiceRow(
    choice: Choice,
    selected: Boolean,
    enabled: Boolean,
    onOpen: () -> Unit,
    onDelete: () -> Unit,
    fallback: Int = R.string.new_chat,
    actions: List<Pair<Int, () -> Unit>> = emptyList(),
    isPreset: Boolean = false,
) {
    val rowFallback = if (isPreset) fallback else choice.ensemble?.let(::conversationFallback) ?: fallback
    val label = displayConversationTitle(choice.name, choice.untitledBranch, rowFallback)
    var menu by remember { mutableStateOf(false) }
    val delete = stringResource(R.string.delete)
    val longClickLabel = if (actions.isEmpty()) delete else stringResource(R.string.more_options)
    Box {
        Surface(
            shape = MaterialTheme.shapes.large,
            color =
                if (selected) MaterialTheme.colorScheme.secondaryContainer
                else androidx.compose.ui.graphics.Color.Transparent,
        ) {
            Row(
                Modifier.fillMaxWidth()
                    .heightIn(min = 48.dp)
                    .testTag("library-choice-${choice.id}")
                    .combinedClickable(
                        enabled = enabled,
                        role = Role.Button,
                        onLongClickLabel = longClickLabel,
                        onClick = onOpen,
                        onLongClick = { menu = true },
                    )
                    .padding(horizontal = 16.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Text(label, maxLines = 1, overflow = TextOverflow.Ellipsis)
            }
        }
        DropdownMenu(menu, { menu = false }) {
            actions.forEach { (title, run) ->
                DropdownMenuItem(
                    text = { Text(stringResource(title)) },
                    leadingIcon = { Symbol("share") },
                    onClick = { menu = false; run() },
                )
            }
            DropdownMenuItem(
                text = { Text(delete) },
                leadingIcon = { Symbol("delete") },
                onClick = {
                    menu = false
                    onDelete()
                },
            )
        }
    }
}

@Composable
internal fun DeleteLibraryChoice(
    choice: Choice,
    isPreset: Boolean,
    onDismiss: () -> Unit,
    isRoom: Boolean = false,
    onConfirm: () -> Unit,
) {
    val room = !isPreset && (choice.ensemble ?: isRoom)
    AlertDialog(
        onDismissRequest = onDismiss,
        title = {
            Text(
                stringResource(
                    R.string.delete_named,
                    displayConversationTitle(choice.name, choice.untitledBranch,
                        conversationFallback(room)),
                )
            )
        },
        text = if (isPreset) ({ Text(stringResource(R.string.delete_preset_detail)) }) else null,
        dismissButton = {
            TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) }
        },
        confirmButton = {
            TextButton(onClick = onConfirm) {
                Text(
                    stringResource(
                        when {
                            isPreset -> R.string.delete_preset
                            room -> R.string.delete
                            else -> R.string.delete_chat
                        }
                    )
                )
            }
        },
    )
}
