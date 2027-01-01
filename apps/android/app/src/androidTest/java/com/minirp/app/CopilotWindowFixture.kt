package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.widthIn
import androidx.compose.runtime.Composable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.semantics.getOrNull
import androidx.compose.ui.test.hasTestTag
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.unit.dp
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.Rule

abstract class CopilotWindowFixture {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    protected val frameSpeed: Int?
        get() = InstrumentationRegistry.getArguments().getString("copilotFrameSpeed")?.toInt()

    protected fun framePhase(name: String, action: () -> Unit) {
        val speed = frameSpeed
        if (speed == null) action()
        else profileFrames(compose.activity.packageName, "MiniRPCopilotMotion", "speed=$speed phase=$name", action)
    }

    @Composable
    protected fun FixtureWindow(compact: Boolean, content: @Composable () -> Unit) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.BottomCenter) {
            val viewport = if (compact) Modifier.widthIn(max = 420.dp).heightIn(max = 440.dp)
                else Modifier.fillMaxSize()
            Box(viewport) { content() }
        }
    }

    protected fun replyLayout(): String =
        listOf("copilot-status-full", "copilot-status-full-header", "copilot-status-full-scroll",
            "copilot-status-full-toggle", "composer-card", "composer", "send", "ensemble-thinking").joinToString("; ") { tag ->
            val matches = compose.onAllNodes(hasTestTag(tag), useUnmergedTree = true)
            val nodes = matches.fetchSemanticsNodes()
            if (nodes.isEmpty()) "$tag: absent"
            else nodes.mapIndexed { index, node ->
                val scroll = node.config.getOrNull(SemanticsProperties.VerticalScrollAxisRange)
                "$tag: displayed=${matches[index].isDisplayed()}, size=${node.size}, " +
                    "position=${node.positionInRoot}, bounds=${node.boundsInRoot}" +
                    (scroll?.let { ", scroll=${it.value()}/${it.maxValue()}" } ?: "")
            }.joinToString(" / ")
        }
}
