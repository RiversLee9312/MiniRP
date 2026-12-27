package com.minirp.app.ui

import com.minirp.app.data.AssetUrl

import com.minirp.app.data.ProviderUrl

import com.mikepenz.markdown.model.State as MarkdownState
import org.json.JSONObject

data class AttachmentThumbnail(val url: AssetUrl, val attachment: JSONObject)

data class MessageAttachment(val id: String, val name: String, val mime: String, val thumbnail: AttachmentThumbnail?)

data class QuoteAttachment(val id: String, val text: String)

internal const val maxMessageAttachments = 20
internal const val maxQuoteLength = 32_768

data class BranchDraft(
    val text: String,
    val attachments: Map<String, JSONObject>,
    val openUiAction: JSONObject?,
    val quotes: List<QuoteAttachment> = emptyList(),
    val agent: AgentRole = AgentRole.Chat,
    val conversation: String = "",
)

data class ConversationDetails(
    val messages: Int = 0,
    val requests: Int = 0,
    val tools: Int = 0,
    val inputTokens: Long? = null,
    val outputTokens: Long? = null,
    val cachedTokens: Long? = null,
    val reasoningTokens: Long? = null,
    val contextTokens: Long? = null,
    val contextWindow: Long? = null,
    val estimated: Boolean = false,
    val partial: Boolean = false,
    val model: String = "",
    val durationMs: Long? = null,
    val firstTextMs: Long? = null,
)

data class ReplyEnd(val text: String, val firstBlock: String, val retryBlock: String = "")

data class ToolTraceUi(val program: String, val title: String = "", val state: String? = null)

data class TraceBlock(
    val id: String,
    val agent: String = "chat",
    val user: Boolean = false,
    val content: String = "",
    val reasoning: String = "",
    val tool: String = "",
    val arguments: String = "",
    val result: String = "",
    val running: Boolean = false,
    val streaming: Boolean = false,
    val version: String = "",
    val attachments: List<MessageAttachment> = emptyList(),
    val system: Boolean = false,
    val markdown: MarkdownState.Success? = null,
    val openUi: String? = null,
    val replyEnd: ReplyEnd? = null,
    val speaker: String = "",
    val openUiCollapsed: Boolean = false,
    val openUiTitle: String = "",
    val openUiState: String? = null,
    val openUiRevision: Int = 0,
    val openUiHostAction: String = "",
    val compaction: Boolean = false,
    val compactionFailed: Boolean = false,
    val pluginAgentId: String = "",
    val pluginRun: String = "",
    val pluginAgentName: String = "",
    val pluginStatus: String = "",
    val pluginSequence: Int = 0,
    val toolArgumentsUi: ToolTraceUi? = null,
    val toolResultUi: ToolTraceUi? = null,
    val toolTitle: String = "",
    val skillTitle: String = "",
    val quotes: List<QuoteAttachment> = emptyList(),
    val parentAgent: String = "",
    val sentAtMs: Long = 0,
    val deferredMarkdown: Boolean = false,
    val revealMs: Int = 0,
    val revealedFrom: Long = 0,
    val timelineLabel: String? = null,
    val copilotStatus: CopilotUpdate? = null,
    val branchConversation: String? = null,
    val retryBranches: RetryBranches? = null,
) {
    val attachmentNames: List<String> get() = attachments.map { it.name }

    val role: AgentRole
        get() =
            if (agent == "PluginAgent") AgentRole.Preset
            else
                AgentRole.entries.firstOrNull { it.id == agent || it.agentName == agent }
                    ?: AgentRole.Browser.takeIf { agent == "FetchAgent" }
                    ?: AgentRole.Chat
}

data class Choice(
    val id: String,
    val name: String,
    val contextWindow: Int = 0,
    val maxOutput: Int = 0,
    val ensemble: Boolean? = null,
    val inputModalities: List<String>? = null,
    val effortLevels: List<String>? = null,
    val avatar: String = "",
    val untitledBranch: Boolean = false,
)

data class ProviderConfig(
    val id: String = java.util.UUID.randomUUID().toString(),
    val name: String = "",
    val protocol: String = "openai",
    val url: ProviderUrl? = null,
    val key: String = "",
    val model: String = "",
    val thinking: Boolean = false,
    val contextWindow: Int = DEFAULT_CONTEXT_WINDOW,
    val maxOutput: Int = 8192,
)

internal val AgentRole.modelLabel: Int
    get() = if (this == AgentRole.Search) com.minirp.app.R.string.search_subagent else label

enum class AgentModelMode(val id: String) { Roles("roles"), Tiers("tiers") }

enum class AgentModelTier(val id: String, val label: Int, val symbol: String) {
    Primary("primary", com.minirp.app.R.string.primary_agents, "groups"),
    Auxiliary("auxiliary", com.minirp.app.R.string.auxiliary_agents, "hub"),
    Utility("utility", com.minirp.app.R.string.utility_agents, "tune"),
}

enum class AgentRole(val id: String, val agentName: String, val label: Int) {
    Chat("chat", "ChatAgent", com.minirp.app.R.string.chat),
    Search("search", "SearchAgent", com.minirp.app.R.string.search_agent),
    World("env", "EnvAgent", com.minirp.app.R.string.world),
    Preset("preset", "PresetAgent", com.minirp.app.R.string.preset),
    Plugin("plugin", "PluginAgent", com.minirp.app.R.string.plugin_agent),
    Browser("fetch", "BrowserAgent", com.minirp.app.R.string.fetch_agent),
    ImageDescription("image_description", "ImageDescription", com.minirp.app.R.string.image_description_model),
    Embedding("embedding", "Embedding", com.minirp.app.R.string.embedding_model),
    AudioDescription("audio_description", "AudioDescription", com.minirp.app.R.string.audio_description_model);

    val independentModel: Boolean get() = this == Embedding || descriptionKind != null

    // Retired search/fetch roles stay for reading historical traces but are no
    // longer model-assignment targets.
    val assignable: Boolean get() = this != Search && this != Browser

    val descriptionKind: String?
        get() = when (this) {
            ImageDescription -> "image"
            AudioDescription -> "audio"
            else -> null
        }

    val modelTier: AgentModelTier
        get() = when (this) {
            Chat, World, Preset -> AgentModelTier.Primary
            Search, Plugin, Browser -> AgentModelTier.Auxiliary
            ImageDescription, AudioDescription, Embedding -> AgentModelTier.Utility
        }
}

internal const val DEFAULT_COMPACTION_PERCENT = 80
internal const val DEFAULT_BACKGROUND_COMPACTION_PERCENT = 70
internal const val MIN_CONTEXT_WINDOW = 2048
internal const val MAX_CONTEXT_WINDOW = 10_000_000
internal const val DEFAULT_CONTEXT_WINDOW = 128_000

internal fun Choice.contextLimit(provider: ProviderConfig): Int =
    (contextWindow.takeIf { it > 0 } ?: provider.contextWindow.takeIf { it > 0 } ?: MIN_CONTEXT_WINDOW)
        .coerceAtMost(MAX_CONTEXT_WINDOW)

internal fun Int?.boundedContextWindow(limit: Int): Int? =
    this?.takeIf { it >= MIN_CONTEXT_WINDOW && limit >= MIN_CONTEXT_WINDOW }?.coerceAtMost(limit)

data class CompactionSettings(
    val threshold: Int = DEFAULT_COMPACTION_PERCENT,
    val background: Boolean = true,
    val backgroundThreshold: Int = DEFAULT_BACKGROUND_COMPACTION_PERCENT,
)

data class SavedModel(
    val provider: String,
    val choice: Choice,
    val compaction: CompactionSettings = CompactionSettings(),
    val reasoningEffort: String = "",
    val mediaInput: MediaInputSettings = MediaInputSettings(),
    val contextWindowOverride: Int? = null,
)

data class MediaInputSettings(val describeImages: Boolean? = null, val describeAudio: Boolean? = null)

internal fun Choice.needsDescription(kind: String, protocol: String): Boolean =
    (kind == "audio" && protocol !in setOf("openai", "gemini")) ||
        inputModalities?.none { it.equals(kind, true) || it.startsWith("$kind/", true) } != false

data class ModelCatalog(
    val choices: List<Choice> = emptyList(),
    val loading: Boolean = false,
    val error: String? = null,
    val request: String = "",
)

data class ReplyError(val agent: AgentRole, val message: String, val presetInterview: Boolean = false, val details: String? = null)

data class BubbleMessage(val id: String, val speaker: String, val content: String, val mine: Boolean)

data class EnsembleChat(
    val id: String,
    val name: String,
    val members: List<String>,
    val group: String = "",
    val singleThreaded: Boolean = false,
    val playerJoined: Boolean = true,
    val presentMembers: List<String> = members,
    val privateParticipant: String = "",
    val bubbleEligible: Boolean = false,
    val recentMessages: List<BubbleMessage> = emptyList(),
    val unread: Int = 0,
    val presentMemberIds: List<String> = emptyList(),
    val avatar: String = "",
)

data class CopilotChoice(val id: String, val text: String, val revealMs: Int = 0)
data class CopilotQuestion(val id: String, val text: String, val options: List<CopilotChoice>,
    val revealMs: Int = 0, val startedAt: Long = 0, val conversation: String = "")
internal data class RoomQuestionPrompt(val question: CopilotQuestion, val speaker: String,
    val answer: suspend (ComposerSubmission, String?) -> Boolean)
data class CopilotUpdate(val id: String, val text: String, val revealMs: Int = 0, val startedAt: Long = 0)
data class CopilotState(
    val enabled: Boolean = false,
    val question: CopilotQuestion? = null,
    val sceneName: String = "",
    val preview: String = "",
    val working: Boolean = false,
    val status: String = "",
    val awaitingStatus: Boolean = false,
    val update: CopilotUpdate? = null,
    val responseAcknowledged: Boolean = false,
    val waitingForCharacters: Boolean = false,
    val responseQueued: Boolean = false,
    val responseStarted: Boolean = true,
    val previewUpdate: CopilotUpdate? = null,
) {
    val waitingForHandoff: Boolean get() = waitingForCharacters || responseQueued
    val replying: Boolean get() = awaitingStatus && responseStarted && !waitingForHandoff
    val showingWork: Boolean get() = working && (!awaitingStatus || replying)
}

data class EnsembleGroup(val id: String, val name: String)

internal data class RoomBranch(val room: String, val conversation: String)

data class EnsembleActivity(val conversation: String, val participant: String, val speaker: String) {
    val isEnvironment: Boolean get() = participant == "EnvAgent"
}


data class RoomLoading(
    val id: String,
    val ready: Int,
    val total: Int,
    val progress: Float,
    val messages: List<String>,
    val declaredProgress: Boolean = false,
    val creating: Boolean = false,
)

enum class PresetEditorPhase {
    Closed,
    Opening,
    Open,
}

enum class RoomNetwork { Connected, Disconnected, Reconnecting }

data class OpeningChat(val preset: String, val chat: String, val request: String)

data class StorageMigration(val completed: Int, val total: Int, val failed: Int) {
    val progress: Float?
        get() = if (total <= 0) null else completed.coerceIn(0, total).toFloat() / total
}

data class ChatState(
    val openingChat: OpeningChat? = null,
    val olderTranscripts: Map<AgentRole, String> = emptyMap(),
    val busy: Boolean = false,
    val generating: AgentRole? = null,
    val activeTurns: Set<AgentRole> = emptySet(),
    val recoverableRuns: Set<AgentRole> = emptySet(),
    val ready: Boolean = false,
    val storageMigration: StorageMigration? = null,
    val showOnboarding: Boolean = false,
    val submitting: AgentRole? = null,
    val preset: String = "",
    val presetSetupPending: Boolean = false,
    val presetUpgradeRequired: Boolean = false,
    val presetUpgradePaused: Boolean = false,
    val legacyPluginsDisabled: Boolean = false,
    val presetHomeHintSeen: Boolean = false,
    val presetChatHintSeen: Boolean = false,
    val copilotMinimizeHintSeen: Boolean = false,
    val chatName: String = "",
    val untitledBranch: Boolean = false,
    val roomEnsemble: Boolean? = null,
    val chatAvatar: String = "",
    val chatId: String = "",
    val conversationViewKey: String = "home",
    val blocks: List<TraceBlock> = emptyList(),
    val ensembleBlocks: List<TraceBlock> = emptyList(),
    val ensembleChats: List<EnsembleChat>? = null,
    val ensembleGroups: List<EnsembleGroup> = emptyList(),
    val roomLoading: RoomLoading? = null,
    val participants: List<Choice> = emptyList(),
    val ensembleChatId: String = "",
    val ensembleCamera: Boolean = false,
    val ensembleActivity: List<EnsembleActivity> = emptyList(),
    val ensemblePrivateParticipant: String = "",
    val chatMode: String = "character",
    val chatGreeting: Boolean = false,
    val copilotPreset: Boolean = false,
    val copilot: CopilotState = CopilotState(),
    val roomQuestion: CopilotQuestion? = null,
    val roomQuestionSpeaker: String = "",
    val roomPaused: Boolean = false,
    val roomNetwork: RoomNetwork = RoomNetwork.Connected,
    val readinessStalled: Boolean = false,
    val readingSpeed: Int = 16,
    val ensembleReadingAnimation: Boolean = true,
    val providers: List<ProviderConfig> = emptyList(),
    val savedModels: List<SavedModel> = emptyList(),
    val assignments: Map<AgentRole, SavedModel> = emptyMap(),
    val modelAssignmentMode: AgentModelMode = AgentModelMode.Roles,
    val tierAssignments: Map<AgentModelTier, SavedModel> = emptyMap(),
    // An absent entry follows the utility model. A null entry explicitly turns the description off.
    val tierMediaAssignments: Map<AgentRole, SavedModel?> = emptyMap(),
    val modelCatalogs: Map<String, ModelCatalog> = emptyMap(),
    val catalog: List<ProviderConfig> = emptyList(),
    val presetName: String = "",
    val appearance: PresetAppearance = PresetAppearance(),
    val presetEditor: PresetEditorPhase = PresetEditorPhase.Closed,
    val branchDraft: BranchDraft? = null,
    val presetBranchDraft: BranchDraft? = null,
    val expandThoughts: Boolean = false,
    val professionalMode: Boolean = false,
    val fetchMode: String = "api",
    val research: ResearchSettings = ResearchSettings(),
    val error: String? = null,
    val replyError: ReplyError? = null,
    val pluginSettings: List<PluginSetting> = emptyList(),
    val pluginProjects: PluginProjectsState = PluginProjectsState(),
    val installedPlugins: List<PluginInfo> = emptyList(),
    val archiveBusy: Boolean = false,
    val archiveSaved: Boolean = false,
) {
    internal fun canOpenChatIn(target: String) = target != preset || !presetUpgradeRequired

    internal val hasPresetUpgrade
        get() = ready && preset.isNotBlank() && presetUpgradeRequired

    // Viewing a session does not start a turn. Never gate navigation on historical tool rows.
    internal val canEnterPresetEditor
        get() = ready && preset.isNotBlank() && presetEditor == PresetEditorPhase.Closed &&
            submitting == null && (!busy || presetUpgradeRequired)

    internal val canReviewPresetUpgrade
        get() = hasPresetUpgrade && !preparing && !busy && !presetWorking

    val preparing
        get() = submitting != null || presetEditor == PresetEditorPhase.Opening

    val canExportTranscript
        get() = ready && generating == null && !preparing && !archiveBusy

    val presetEditorOpen
        get() = presetEditor == PresetEditorPhase.Open

    val presetWorking
        get() = isGenerating(AgentRole.Preset) || submitting == AgentRole.Preset

    val presetExitLocked
        get() = (presetSetupPending && !presetUpgradeRequired) || presetWorking

    fun isGenerating(role: AgentRole): Boolean = role == generating || role in activeTurns

    internal fun tierSelection(tier: AgentModelTier): SavedModel? =
        tierAssignments[tier] ?: assignments[AgentRole.Chat].takeIf { tier == AgentModelTier.Primary }

    internal fun canAssignModel(role: AgentRole, model: SavedModel): Boolean {
        if (role == AgentRole.Embedding) return providers.any { it.id == model.provider && it.protocol == "openai" }
        val kind = role.descriptionKind ?: return true
        val protocol = providers.find { it.id == model.provider }?.protocol ?: return false
        return (kind != "audio" || protocol in listOf("openai", "gemini")) &&
            model.choice.inputModalities?.any { it.equals(kind, true) || it.startsWith("$kind/", true) } != false
    }

    internal fun inheritedTierMedia(role: AgentRole): SavedModel? {
        val kind = role.descriptionKind ?: return null
        val utility = tierSelection(AgentModelTier.Utility) ?: return null
        return utility.takeIf { providers.any { provider ->
            provider.id == utility.provider && !utility.choice.needsDescription(kind, provider.protocol)
        } }
    }

    internal fun configuredAssignment(role: AgentRole): SavedModel? =
        if (role == AgentRole.Embedding) assignments[role]?.takeIf { canAssignModel(role, it) }
        else when (modelAssignmentMode) {
            AgentModelMode.Roles -> assignments[role]
            AgentModelMode.Tiers -> when {
                role.descriptionKind == null -> tierSelection(role.modelTier)
                role in tierMediaAssignments -> tierMediaAssignments[role]?.takeIf { canAssignModel(role, it) }
                else -> inheritedTierMedia(role)
            }
        }

    fun assigned(role: AgentRole): SavedModel? = configuredAssignment(role)
        ?: configuredAssignment(AgentRole.Preset).takeIf { role == AgentRole.Plugin }
        ?: configuredAssignment(AgentRole.Chat).takeIf { !role.independentModel }
}

internal fun ChatState.withConversationTitle(preset: String, room: String, name: String): ChatState =
    if (chatId.isNotEmpty() && this.preset == preset && chatId == room)
        copy(chatName = name, untitledBranch = untitledBranch && name.isBlank())
    else this
