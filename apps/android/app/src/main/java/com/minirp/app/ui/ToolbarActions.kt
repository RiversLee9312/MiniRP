package com.minirp.app.ui

import androidx.compose.animation.animateContentSize
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import com.minirp.app.R

internal data class ToolbarAction(
    val label: Int,
    val icon: String,
    val select: () -> Unit,
    val primary: Boolean = false,
    val enabled: Boolean = true,
    val count: Int = 0,
    val button: (@Composable () -> Unit)? = null,
)

@Composable
internal fun ToolbarActions(
    actions: List<ToolbarAction>,
    overflow: List<ToolbarAction> = emptyList(),
    onMenuSeen: (() -> Unit)? = null,
) {
    val compact = actions.size + (if (overflow.isEmpty()) 0 else 1) >= 3
    val inline = if (compact) actions.filter(ToolbarAction::primary) else actions
    val menu = overflow + if (compact) actions.filterNot(ToolbarAction::primary) else emptyList()
    Row(Modifier.animateContentSize()) {
        inline.forEach { action ->
            key(action.label) {
                if (action.button != null) action.button.invoke()
                else IconButton(onClick = action.select, enabled = action.enabled) {
                    Symbol(action.icon, stringResource(action.label))
                }
            }
        }
        if (menu.isNotEmpty()) {
            var expanded by remember { mutableStateOf(false) }
            Box {
                PresetEntryHint(stringResource(R.string.preset_chat_hint), onMenuSeen.takeUnless { expanded }) {
                    IconButton(onClick = {
                        onMenuSeen?.invoke()
                        expanded = true
                    }) { Symbol("more_horiz", stringResource(R.string.more_options)) }
                }
                DropdownMenu(expanded, onDismissRequest = { expanded = false }) {
                    for (action in menu) {
                        DropdownMenuItem(
                            text = { Text(stringResource(action.label)) },
                            leadingIcon = { Symbol(action.icon) },
                            trailingIcon = if (action.count > 0) {
                                { Text(if (action.count > 99) "99+" else action.count.toString()) }
                            } else null,
                            enabled = action.enabled,
                            onClick = {
                                expanded = false
                                action.select()
                            },
                        )
                    }
                }
            }
        }
    }
}
