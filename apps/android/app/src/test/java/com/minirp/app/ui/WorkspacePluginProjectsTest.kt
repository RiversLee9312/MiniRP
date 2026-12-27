package com.minirp.app.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class WorkspacePluginProjectsTest {
    private val preset = "preset-a"

    @Test
    fun stateMatchesOnlyItsOwnPresetAndResolvesTheSelectedProject() {
        val legacy = PluginProjectItem("project-a", "Legacy fixture", legacy = true,
            packageName = "local.minichat.plegacy", signer = "a".repeat(64), hasDeployment = true)
        val current = PluginProjectItem("project-b", "Current fixture",
            packageName = "local.minichat.pcurrent", selected = true)
        val state = PluginProjectsState(preset, "project-b", listOf(legacy, current), loaded = true)
        assertTrue(state.matches(preset))
        assertFalse(state.matches("preset-b"))
        assertFalse(state.matches(""))
        assertEquals("project-b", state.current?.id)
        assertEquals("Current fixture", state.current?.name)
        assertTrue(legacy.legacy && legacy.hasDeployment)
        assertTrue(current.selected)
    }

    @Test
    fun emptyStateHasNoCurrentProject() {
        assertNull(PluginProjectsState().current)
        assertFalse(PluginProjectsState().loaded)
        assertFalse(PluginProjectsState(preset = preset).matches(""))
    }
}
