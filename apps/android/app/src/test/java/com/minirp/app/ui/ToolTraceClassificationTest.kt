package com.minirp.app.ui

import org.junit.Assert.assertEquals
import org.junit.Test

class ToolTraceClassificationTest {
    private fun worker(parent: String, suffix: String) = TraceBlock(
        "tool-$suffix", "TemporaryAgent", tool = "search", pluginAgentId = "worker-$suffix",
        pluginRun = "run-$suffix", parentAgent = parent,
    )

    @Test
    fun workerToolTracesStayInPresetActivityForEveryDelegatingRole() {
        val chat = worker("ChatAgent", "chat")
        val world = worker("EnvAgent", "env")
        val preset = worker("PresetAgent", "preset")
        assertEquals(AgentRole.Plugin, chat.subagentRole)
        assertEquals(0, subagentCount(AgentRole.Chat, listOf(chat, world, preset)))
        assertEquals(0, subagentCount(AgentRole.World, listOf(chat, world, preset)))
        assertEquals(3, subagentCount(AgentRole.Preset, listOf(chat, world, preset)))
    }

    @Test
    fun legacyWorkerTraceWithoutParentStaysInPresetPanel() {
        val legacy = TraceBlock("legacy", "PluginAgent", tool = "search",
            pluginAgentId = "worker", pluginRun = "run")
        assertEquals(0, subagentCount(AgentRole.Chat, listOf(legacy)))
        assertEquals(1, subagentCount(AgentRole.Preset, listOf(legacy)))
    }
}
