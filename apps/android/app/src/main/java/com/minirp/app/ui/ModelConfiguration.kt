package com.minirp.app.ui

import org.json.JSONArray
import org.json.JSONObject

internal fun projectModelCatalog(current: ChatState, event: JSONObject): ChatState {
    val id = event.optString("provider")
    val catalog = current.modelCatalogs[id] ?: return current
    if (catalog.request != event.optString("request")) return current
    if (event.optString("kind") == "models_error") return current.copy(
        modelCatalogs = current.modelCatalogs + (id to catalog.copy(
            loading = false, error = event.optString("message"),
        )),
    )
    val models = event.getJSONArray("items").objects()
    val changed = catalog.copy(
        choices = models.map(::decodeChoice).distinctBy { it.id },
        loading = false,
        error = null,
    )
    val discovered = changed.choices.associateBy { it.id }
    val provider = current.providers.find { it.id == id }
    fun refresh(model: SavedModel): SavedModel {
        if (model.provider != id) return model
        val choice = discovered[model.choice.id] ?: return model
        val refreshed = choice.copy(
            contextWindow = choice.contextWindow.takeIf { it > 0 } ?: model.choice.contextWindow,
            maxOutput = choice.maxOutput.takeIf { it > 0 } ?: model.choice.maxOutput,
            effortLevels = choice.effortLevels ?: model.choice.effortLevels,
            inputModalities = choice.inputModalities ?: model.choice.inputModalities,
        )
        return model.copy(
            choice = refreshed,
            contextWindowOverride = if (provider == null) model.contextWindowOverride
                else model.contextWindowOverride.boundedContextWindow(refreshed.contextLimit(provider)),
            reasoningEffort = model.reasoningEffort.takeIf {
                choice.effortLevels == null || it in choice.effortLevels
            }.orEmpty(),
        )
    }
    return current.copy(
        modelCatalogs = current.modelCatalogs + (id to changed),
        savedModels = current.savedModels.map(::refresh),
        assignments = current.assignments.mapValues { refresh(it.value) },
        tierAssignments = current.tierAssignments.mapValues { refresh(it.value) },
        tierMediaAssignments = current.tierMediaAssignments.mapValues { it.value?.let(::refresh) },
    )
}

internal fun runtimeConfiguration(current: ChatState, mainlandChina: Boolean, openUiInstructions: String): JSONObject {
    fun configuration(model: SavedModel?): JSONObject? {
        val provider = current.providers.find { it.id == model?.provider } ?: return null
        val choice = model?.choice ?: return null
        return encodeProvider(
            provider.copy(
                model = choice.id,
                contextWindow = choice.contextWindow.takeIf { it > 0 } ?: provider.contextWindow,
                maxOutput = choice.maxOutput.takeIf { it > 0 } ?: provider.maxOutput,
            )
        ).put("input_modalities", choice.inputModalities?.let(::JSONArray))
            .put("context_window_override", model.contextWindowOverride.boundedContextWindow(choice.contextLimit(provider)))
            .putMediaInput(model.mediaInput)
            .put("reasoning_effort", model.reasoningEffort.ifEmpty { choice.effortLevels.orEmpty().highestEffort() })
            .putCompaction(model.compaction)
    }
    val assignments = JSONObject()
    AgentRole.entries.filter { it.assignable }.forEach { role ->
        configuration(current.configuredAssignment(role))?.let { assignments.put(role.id, it) }
    }
    return JSONObject().apply {
        put(
            "provider",
            configuration(current.configuredAssignment(AgentRole.Chat))
                ?: JSONObject().put("model", ""),
        )
        put("agents", assignments)
        put(
            "settings",
            JSONObject()
                .put("fetch_backend", current.fetchMode)
                // Android shares the app WebView profile; false means API-only, not an isolated branch.
                .put("browser_isolated_profile", false)
                .put("search_provider", current.research.search.id)
                .put("fetch_provider", current.research.fetch.id)
                .put("_research_secret_storage", true)
                .put("_android_transcripts", true)
                .put("search_region", if (mainlandChina) "CN" else "")
                .put("android_open_ui", openUiInstructions)
                .put(
                    "search_key",
                    current.providers.find { it.url?.href?.contains("deepseek") == true }?.key.orEmpty(),
                ),
        )
    }
}
