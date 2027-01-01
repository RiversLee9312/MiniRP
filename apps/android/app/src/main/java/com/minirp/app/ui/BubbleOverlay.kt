package com.minirp.app.ui

import android.app.Application
import android.graphics.PixelFormat
import android.provider.Settings
import android.view.Gravity
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ComposeView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.dp
import androidx.lifecycle.*
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.compose.LifecycleStartEffect
import androidx.savedstate.*
import com.minirp.app.core.localizedAppContext

@Composable
private fun rememberBubbleFeed(state: ChatState) =
    remember(state.presetUpgradeRequired, state.chatId, state.preset, state.ensembleChats, state.copilot) {
        state.bubbleFeed()
    }

@Composable
private fun BubbleVisibility(model: ChatViewModel) {
    LifecycleStartEffect(model) {
        model.bubbleVisibility(true)
        onStopOrDispose { model.bubbleVisibility(false) }
    }
}

@Composable
private fun PilotBar(model: ChatViewModel, state: ChatState) {
    Surface(shape = MaterialTheme.shapes.extraLarge, color = MaterialTheme.colorScheme.surfaceContainerHigh) {
        Column(Modifier.padding(12.dp).heightIn(max = 420.dp)) {
            val info = state.copilot
            if (state.roomPaused) {
                CopilotActivity(info, Modifier.weight(1f, false), paused = true)
            } else {
                if (info.question != null || info.replying || info.update != null) CopilotChoices(info, { question, optionId ->
                    val target = BubbleTarget(state.preset, state.chatId, "")
                    if (model.state.value.canSubmitBubble(target, question.id))
                        model.roomActions.sendCopilot(state.chatId, question.id, optionId = optionId)
                    else false
                }, Modifier.weight(1f, false))
                else CopilotActivity(info, Modifier.weight(1f, false).padding(bottom = ComposerControlGap))
                BubbleInput(model, state, "")
            }
        }
    }
}

private class OverlayLifecycle : LifecycleOwner, SavedStateRegistryOwner {
    override val lifecycle = LifecycleRegistry(this)
    private val controller = SavedStateRegistryController.create(this)
    override val savedStateRegistry get() = controller.savedStateRegistry
    init {
        controller.performRestore(null)
        lifecycle.currentState = Lifecycle.State.RESUMED
    }
}

internal class BubbleOverlay(private val app: Application, private val model: ChatViewModel) {
    private val windows = app.getSystemService(WindowManager::class.java)
    private var view: ComposeView? = null
    private var owner: OverlayLifecycle? = null

    fun hide() {
        val current = view ?: return
        view = null
        owner?.lifecycle?.currentState = Lifecycle.State.DESTROYED
        owner = null
        runCatching { windows.removeViewImmediate(current) }
        current.disposeComposition()
    }

    fun show() {
        if (view != null || !Settings.canDrawOverlays(app)) return
        val host = OverlayLifecycle()
        owner = host
        val params = LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT,
            LayoutParams.TYPE_APPLICATION_OVERLAY, LayoutParams.FLAG_NOT_FOCUSABLE or LayoutParams.FLAG_SECURE,
            PixelFormat.TRANSLUCENT)
        val context = app.localizedAppContext()
        val direction = context.resources.configuration.layoutDirection
        val dockGravity = Gravity.getAbsoluteGravity(Gravity.TOP or Gravity.START, direction)
        params.gravity = dockGravity
        val root = ComposeView(context).apply { layoutDirection = direction }
        view = root
        root.setViewTreeLifecycleOwner(host)
        root.setViewTreeSavedStateRegistryOwner(host)
        root.setContent {
            val state by model.state.collectAsStateWithLifecycle()
            val feed = rememberBubbleFeed(state) ?: return@setContent
            MiniRPTheme {
                if (feed.copilot != null) {
                    BubbleVisibility(model)
                    SideEffect { position(root, params, true, Gravity.BOTTOM or Gravity.CENTER_HORIZONTAL, 0, 0) }
                    Box(Modifier.testTag("bubbleWindow").widthIn(max = 360.dp).windowInsetsPadding(appSafeInsets).imePadding()) {
                        PilotBar(model, state)
                    }
                } else if (feed.chats.isNotEmpty()) {
                    FloatingChats(model, state, feed.chats, open = null) { expanded, x, y ->
                        if (expanded) BubbleVisibility(model)
                        SideEffect {
                            if (expanded) position(root, params, true, Gravity.CENTER, 0, 0)
                            else position(root, params, false, dockGravity, x, y)
                        }
                    }
                }
            }
        }
        runCatching { windows.addView(root, params) }.onFailure { hide() }
    }

    private fun position(root: ComposeView, params: LayoutParams, input: Boolean, gravity: Int, x: Int, y: Int) {
        val flags = LayoutParams.FLAG_SECURE or
            if (input) LayoutParams.FLAG_NOT_TOUCH_MODAL else LayoutParams.FLAG_NOT_FOCUSABLE
        if (params.flags == flags && params.gravity == gravity && params.x == x && params.y == y) return
        params.flags = flags
        params.gravity = gravity
        params.x = x
        params.y = y
        if (root.isAttachedToWindow) runCatching { windows.updateViewLayout(root, params) }.onFailure {
            root.post { if (view === root) hide() }
        }
    }
}
