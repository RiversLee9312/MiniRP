package com.minirp.app

import org.json.JSONObject

internal object PlatformToolScenario {
    const val Interview = "What should your tabletop preset do?"
    const val ProjectName = "Signing flow fixture"
    const val FinishedPresetName = "Fixture tabletop"
    const val SetupRequest = "Create a tabletop preset whose plugin-managed calendar starts on 2032-02-29. Develop, debug, and publish a small plugin."
    const val SetupReply = "The tabletop preset and plugin are ready."
    const val PresetLockRequest = "Verify the preset navigation lock."
    const val PresetLockReply = "The navigation lock probe completed."
    const val EnvLockRequest = "Continue this work when the world panel closes."
    const val EnvLockReply = "The world work completed."
    const val DiceRequest = "Roll thirty dice with a modifier of minus seven."
    const val DiceReply = "The dice results were checked."
    const val AssetRequest = "Inspect the attached PDF using its Asset URL."
    const val AssetReply = "The PDF asset and page sample were checked."
    const val PluginSettingsTitle = "Station choices"
    const val PluginSettingsToggle = "Show diagnostic notes"

    fun json(vararg pairs: Pair<String, Any>) = JSONObject().apply { pairs.forEach { (key, value) -> put(key, value) } }
}
