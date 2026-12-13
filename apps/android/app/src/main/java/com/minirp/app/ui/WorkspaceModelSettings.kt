package com.minirp.app.ui

import com.minirp.app.core.CoreClient
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import org.json.JSONObject

internal class WorkspaceModelSettings(
    private val mutableState: MutableStateFlow<ChatState>,
    private val scope: CoroutineScope,
    private val client: suspend () -> CoreClient,
    private val persistConfiguration: () -> Unit,
    private val greetActiveChat: () -> Unit,
    private val resumePresetInterview: (String) -> Unit,
    private val modelFetchFailed: () -> String,
) {
    fun refreshModels(config: ProviderConfig) {
        val request = UUID.randomUUID().toString()
        mutableState.update {
            if (config !in it.providers) return@update it
            val existing = it.modelCatalogs[config.id] ?: ModelCatalog()
            it.copy(
                modelCatalogs =
                    it.modelCatalogs +
                        (config.id to
                            existing.copy(loading = true, error = null, request = request))
            )
        }
        if (mutableState.value.modelCatalogs[config.id]?.request != request) return
        scope.launch {
            try {
                client().send(JSONObject().put("op", "models")
                    .put("request", request).put("provider", encodeProvider(config)))
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                receive(JSONObject().put("kind", "models_error").put("request", request)
                    .put("provider", config.id)
                    .put("message", error.message ?: modelFetchFailed()))
            }
        }
    }

    suspend fun fetchModelEffortLevels(config: ProviderConfig, model: String): List<String>? =
        client().query(
            JSONObject().put("op", "model_effort_levels")
                .put("provider", encodeProvider(config.copy(model = model)))
        ).advertisedEffortLevels()

    fun saveProvider(config: ProviderConfig) {
        mutableState.update { current ->
            val previous = current.providers.find { it.id == config.id }
            val connectionChanged = previous == null ||
                previous.url != config.url || previous.protocol != config.protocol || previous.key != config.key
            current.copy(
                providers = current.providers.filterNot { it.id == config.id } + config,
                modelCatalogs = if (connectionChanged) current.modelCatalogs - config.id else current.modelCatalogs,
            )
        }
        persistConfiguration()
        refreshModels(config)
    }

    fun finishOnboarding(tiers: Map<AgentModelTier, SavedModel>, media: Map<AgentRole, SavedModel?>,
        professionalMode: Boolean) {
        val primary = tiers[AgentModelTier.Primary] ?: return
        mutableState.update {
            if (!it.showOnboarding || AgentModelTier.entries.any { tier ->
                    val model = tiers[tier]
                    model == null || model.choice.id.isBlank() || it.providers.none { provider -> provider.id == model.provider }
                }) {
                it
            } else {
                (tiers.values + media.values.filterNotNull()).fold(it) { current, model -> current.withSavedModel(model, enabled = true) }.copy(
                    assignments = it.assignments + (AgentRole.Chat to primary),
                    modelAssignmentMode = AgentModelMode.Tiers,
                    tierAssignments = tiers,
                    tierMediaAssignments = media,
                    professionalMode = professionalMode,
                    showOnboarding = false,
                )
            }
        }
        persistConfiguration()
    }

    fun deleteProvider(id: String) {
        mutableState.update {
            it.copy(
                providers = it.providers.filterNot { p -> p.id == id },
                assignments = it.assignments.filterValues { model -> model.provider != id },
                tierAssignments = it.tierAssignments.filterValues { model -> model.provider != id },
                tierMediaAssignments = it.tierMediaAssignments.mapValues { (_, model) -> model?.takeUnless { it.provider == id } },
                savedModels = it.savedModels.filterNot { model -> model.provider == id },
                modelCatalogs = it.modelCatalogs - id,
            )
        }
        persistConfiguration()
    }

    fun enableModel(model: SavedModel, enabled: Boolean) {
        mutableState.update { it.withSavedModel(model, enabled) }
        persistConfiguration()
        val provider = mutableState.value.providers.find { it.id == model.provider }
        if (enabled && provider?.protocol == "ollama" && model.choice.effortLevels == null) {
            scope.launch {
                val levels = try {
                    fetchModelEffortLevels(provider, model.choice.id)
                } catch (cancelled: CancellationException) {
                    throw cancelled
                } catch (_: Exception) {
                    return@launch
                }
                if (levels != null && provider in mutableState.value.providers &&
                    mutableState.value.savedModels.any { it.sameModel(model) }) {
                    updateModelSettings(model) { it.copy(choice = it.choice.copy(effortLevels = levels)) }
                }
            }
        }
    }

    private fun ChatState.withSavedModel(model: SavedModel, enabled: Boolean): ChatState {
        val models = savedModels.filterNot { it.sameModel(model) }
        return copy(
            savedModels = if (enabled) models + model else models,
            assignments =
                if (enabled && AgentRole.Chat !in assignments) assignments + (AgentRole.Chat to model)
                else if (enabled) assignments
                else assignments.filterValues { !it.sameModel(model) },
            tierAssignments = if (enabled) tierAssignments else tierAssignments.filterValues { !it.sameModel(model) },
            tierMediaAssignments = if (enabled) tierMediaAssignments else tierMediaAssignments.mapValues { (_, selected) ->
                selected?.takeUnless { it.sameModel(model) }
            },
        )
    }

    fun saveModelSettings(
        model: SavedModel, settings: CompactionSettings, reasoningEffort: String,
        effortLevels: List<String>?, mediaInput: MediaInputSettings = model.mediaInput,
        contextWindowOverride: Int? = model.contextWindowOverride,
    ) =
        updateModelSettings(model) {
            it.copy(
                choice = effortLevels?.let { levels -> it.choice.copy(effortLevels = levels) } ?: it.choice,
                compaction = settings, reasoningEffort = reasoningEffort, mediaInput = mediaInput,
                contextWindowOverride = contextWindowOverride,
            )
        }

    private fun updateModelSettings(model: SavedModel, transform: (SavedModel) -> SavedModel) {
        fun update(entry: SavedModel) =
            if (entry.sameModel(model)) transform(entry) else entry
        mutableState.update {
            it.copy(
                savedModels = it.savedModels.map(::update),
                assignments = it.assignments.mapValues { update(it.value) },
                tierAssignments = it.tierAssignments.mapValues { update(it.value) },
                tierMediaAssignments = it.tierMediaAssignments.mapValues { entry -> entry.value?.let(::update) },
            )
        }
        persistConfiguration()
    }

    fun assign(role: AgentRole, model: SavedModel?) {
        mutableState.update {
            when {
                role == AgentRole.Embedding || it.modelAssignmentMode == AgentModelMode.Roles ->
                    it.copy(assignments = if (model == null) it.assignments - role else it.assignments + (role to model))
                else -> {
                    if (role.descriptionKind != null) it.copy(tierMediaAssignments = it.tierMediaAssignments + (role to model))
                    else {
                        val tier = role.modelTier
                        it.copy(tierAssignments = if (model == null) it.tierAssignments - tier else it.tierAssignments + (tier to model))
                    }
                }
            }
        }
        persistConfiguration()
        if (model == null) return
        val current = mutableState.value
        val primaryTier = current.modelAssignmentMode == AgentModelMode.Tiers && role.modelTier == AgentModelTier.Primary
        if (role == AgentRole.Chat || primaryTier) greetActiveChat()
        if (current.presetEditorOpen && (role == AgentRole.Preset || role == AgentRole.Chat || primaryTier)) {
            resumePresetInterview(current.preset)
        }
    }

    fun inheritTierMedia(role: AgentRole) {
        if (role.descriptionKind == null || mutableState.value.modelAssignmentMode != AgentModelMode.Tiers) return
        mutableState.update { it.copy(tierMediaAssignments = it.tierMediaAssignments - role) }
        persistConfiguration()
    }

    fun assignTier(tier: AgentModelTier, model: SavedModel?) {
        val previous = mutableState.value
        mutableState.update {
            it.copy(tierAssignments = if (model == null) it.tierAssignments - tier else it.tierAssignments + (tier to model))
        }
        persistConfiguration()
        notifyAgentModelChanges(previous)
    }

    fun setAgentModelMode(mode: AgentModelMode) {
        val previous = mutableState.value
        if (previous.modelAssignmentMode == mode) return
        mutableState.update { it.copy(modelAssignmentMode = mode) }
        persistConfiguration()
        notifyAgentModelChanges(previous)
    }

    private fun notifyAgentModelChanges(previous: ChatState) {
        val current = mutableState.value
        val chat = current.assigned(AgentRole.Chat)
        val preset = current.assigned(AgentRole.Preset)
        if (chat != null && chat != previous.assigned(AgentRole.Chat)) greetActiveChat()
        if (current.presetEditorOpen && preset != null && preset != previous.assigned(AgentRole.Preset)) {
            resumePresetInterview(current.preset)
        }
    }

    fun receive(event: JSONObject) {
        val before = mutableState.value.savedModels
        mutableState.update { projectModelCatalog(it, event) }
        if (mutableState.value.savedModels != before) persistConfiguration()
    }
}
