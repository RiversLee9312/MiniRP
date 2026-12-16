package com.minirp.app.ui

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class PresetUpgradeTest {
    private val old = ChatState(ready = true, preset = "old", presetUpgradeRequired = true)

    @Test fun onlyTheAffectedPresetIsBlockedUntilCoreConfirmsTheUpgrade() {
        assertTrue(old.canReviewPresetUpgrade)
        assertFalse(old.canOpenChatIn("old"))
        assertTrue(old.canOpenChatIn("other"))
        assertFalse(old.copy(presetSetupPending = true).presetExitLocked)
        assertFalse(old.copy(recoverableRuns = setOf(AgentRole.Preset)).canOpenChatIn("old"))
        val upgraded = old.copy(presetUpgradeRequired = false, legacyPluginsDisabled = true)
        assertTrue(upgraded.canOpenChatIn("old"))
        assertTrue(upgraded.legacyPluginsDisabled)
        assertFalse(upgraded.canReviewPresetUpgrade)
        assertFalse(upgraded.copy(legacyPluginsDisabled = false).hasPresetUpgrade)
        assertFalse(upgraded.copy(preset = "").canReviewPresetUpgrade)
    }

    @Test fun pausedAndReopenedUpgradesNeverLockTheUserOutOfSettingsOrUnlockOrdinaryChats() {
        for (phase in PresetEditorPhase.entries) {
            for (paused in listOf(false, true)) {
                val state = old.copy(
                    presetEditor = phase,
                    presetSetupPending = true,
                    presetUpgradePaused = paused,
                    recoverableRuns = if (paused) setOf(AgentRole.Preset) else emptySet(),
                )
                assertFalse(state.presetExitLocked)
                assertFalse(state.canOpenChatIn(state.preset))
                assertTrue(state.canOpenChatIn("another"))
                if (phase == PresetEditorPhase.Opening) assertFalse(state.canReviewPresetUpgrade)
                else assertTrue(state.canReviewPresetUpgrade)
            }
        }
    }

    @Test fun openingPermissionIsIndependentOfHistoricalPluginStatusAndTurnSubmission() {
        val stale = TraceBlock("past", agent = "plugin", pluginStatus = "running")
        val restored = old.copy(blocks = listOf(stale))
        assertTrue(restored.canEnterPresetEditor)
        assertTrue(restored.canReviewPresetUpgrade)
        assertFalse(restored.presetExitLocked)
        for (phase in PresetEditorPhase.entries) {
            for (busy in listOf(true, false)) {
                val current = restored.copy(presetEditor = phase, busy = busy)
                assertTrue(current.canEnterPresetEditor == (phase == PresetEditorPhase.Closed))
                assertFalse(current.copy(submitting = AgentRole.Preset).canEnterPresetEditor)
                if (busy) assertFalse(current.canReviewPresetUpgrade)
                if (busy) assertFalse(current.copy(presetUpgradeRequired = false).canEnterPresetEditor)
            }
        }
        assertFalse(old.copy(ready = false).canEnterPresetEditor)
        assertFalse(old.copy(preset = "").canEnterPresetEditor)
        assertTrue(old.copy(activeTurns = setOf(AgentRole.Preset)).presetExitLocked)
    }

    @Test fun repeatedUpgradeSubmissionsCannotSteerOrInterruptAnActiveTurn() {
        assertFalse(old.copy(presetEditor = PresetEditorPhase.Opening).canReviewPresetUpgrade)
        assertFalse(old.copy(submitting = AgentRole.Preset).canReviewPresetUpgrade)
        assertFalse(old.copy(busy = true).canReviewPresetUpgrade)
        assertFalse(old.copy(activeTurns = setOf(AgentRole.Preset)).canReviewPresetUpgrade)
        assertTrue(old.copy(recoverableRuns = setOf(AgentRole.Preset)).canReviewPresetUpgrade)
    }
}
