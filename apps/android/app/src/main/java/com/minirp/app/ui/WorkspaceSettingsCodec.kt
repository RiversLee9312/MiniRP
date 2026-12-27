package com.minirp.app.ui

import org.json.JSONArray
import org.json.JSONObject

internal fun restoreWorkspaceSettings(current: ChatState, profiles: JSONArray, options: JSONObject): ChatState {
    val providers = profiles.objects().map(::decodeProvider)
    val saved =
        options.optJSONArray("models")?.objects()?.map(::decodeModel)
            ?: providers
                .filter { it.model.isNotBlank() }
                .map {
                    SavedModel(
                        it.id,
                        Choice(it.model, it.model, it.contextWindow, it.maxOutput),
                    )
                }
    fun savedSelection(ref: JSONObject): SavedModel? =
        saved.find { it.provider == ref.optString("provider") && it.choice.id == ref.optString("id") }
    val assignments =
        AgentRole.entries.filter { it.assignable }
            .mapNotNull { role ->
                val ref = options.optJSONObject("assignments")?.optJSONObject(role.id)
                val selection =
                    if (ref != null) savedSelection(ref)
                    else if (role == AgentRole.Chat)
                        saved.find {
                            it.provider == options.optString("provider")
                        } ?: saved.firstOrNull()
                    else null
                selection?.let { role to it }
            }
            .toMap()
    val tierRefs = options.optJSONObject("model_tiers")
    val tiers = AgentModelTier.entries.mapNotNull { tier ->
        tierRefs?.optJSONObject(tier.id)?.let(::savedSelection)?.let { tier to it }
    }.toMap()
    val tierMediaRefs = options.optJSONObject("tier_media_assignments")
    val tierMedia = AgentRole.entries
        .filter { it.descriptionKind != null && tierMediaRefs?.has(it.id) == true }
        .associateWith { role -> tierMediaRefs?.optJSONObject(role.id)?.let(::savedSelection) }
    val mode = AgentModelMode.entries.firstOrNull { it.id == options.optString("model_assignment_mode") }
        ?: AgentModelMode.Roles
    return current.copy(
        providers = providers,
        savedModels = saved,
        assignments = assignments,
        modelAssignmentMode = mode,
        tierAssignments = tiers,
        tierMediaAssignments = tierMedia,
        presetHomeHintSeen = options.optBoolean("preset_home_hint_seen"),
        presetChatHintSeen = options.optBoolean("preset_chat_hint_seen"),
        copilotMinimizeHintSeen = options.optBoolean("copilot_minimize_hint_seen"),
        expandThoughts = options.optBoolean("cot"),
        professionalMode = options.optBoolean("professional_mode"),
        readingSpeed = options.optInt("reading_speed", 16).coerceIn(4, 80),
        ensembleReadingAnimation = options.optBoolean("ensemble_reading_animation", true),
        // Android has no isolated browser profile; local fetch is always API-only.
        fetchMode = "api",
        research = decodeResearchSettings(options),
    )
}

internal fun workspaceSettings(current: ChatState, reopenEditor: Boolean): Pair<JSONArray, JSONObject> {
    val assignments = JSONObject()
    current.assignments.filterKeys { it.assignable }.forEach { (role, model) ->
        assignments.put(role.id, encodeModel(model))
    }
    val tiers = JSONObject()
    current.tierAssignments.forEach { (tier, model) -> tiers.put(tier.id, encodeModel(model)) }
    val tierMedia = JSONObject()
    current.tierMediaAssignments.forEach { (role, model) ->
        tierMedia.put(role.id, model?.let(::encodeModel) ?: JSONObject.NULL)
    }
    return Pair(
        JSONArray(current.providers.map(::encodeProvider)),
        JSONObject()
            .put("models", JSONArray(current.savedModels.map(::encodeModel)))
            .put("assignments", assignments)
            .put("model_assignment_mode", current.modelAssignmentMode.id)
            .put("model_tiers", tiers)
            .put("tier_media_assignments", tierMedia)
            .put("preset", current.preset)
            .put("preset_editor_open", reopenEditor)
            .put("chat", current.chatId)
            .put("cot", current.expandThoughts)
            .put("professional_mode", current.professionalMode)
            .put("reading_speed", current.readingSpeed)
            .put("ensemble_reading_animation", current.ensembleReadingAnimation)
            .put("onboarding_complete", !current.showOnboarding)
            .put("preset_home_hint_seen", current.presetHomeHintSeen)
            .put("preset_chat_hint_seen", current.presetChatHintSeen)
            .put("copilot_minimize_hint_seen", current.copilotMinimizeHintSeen)
            .put("search_provider", current.research.search.id)
            .put("fetch_provider", current.research.fetch.id)
            .put("fetch", current.fetchMode),
    )
}
