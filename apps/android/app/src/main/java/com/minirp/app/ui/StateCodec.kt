package com.minirp.app.ui

import com.minirp.app.data.ProviderUrl
import com.minirp.app.data.AssetUrl
import org.json.JSONArray
import org.json.JSONObject

internal fun JSONArray.objects(): List<JSONObject> = (0 until length()).mapNotNull(::optJSONObject)

internal fun JSONObject?.presetAppearance(): PresetAppearance {
    val appearance = this?.optJSONObject("appearance") ?: return PresetAppearance()
    val avatars = appearance.optJSONObject("character_avatars")
    return PresetAppearance(
        backgroundUrl = AssetUrl.read(appearance.optJSONObject("background_url")),
        blurBackground = appearance.optBoolean("background_blur", true),
        themeColor = appearance.optString("theme_color").takeIf { it.matches(Regex("#[0-9a-fA-F]{6}")) }
            ?.let(android.graphics.Color::parseColor),
        characterAvatars = avatars?.keys()?.asSequence()?.mapNotNull { character ->
            avatars.optJSONObject(character)?.optString("id")?.takeIf { it.isNotBlank() }?.let { id ->
                AssetUrl.parse("minirp://assets/minirp.attachments/$id")?.let { character to it }
            }
        }?.toMap().orEmpty(),
    )
}

internal fun decodeProvider(value: JSONObject) =
    ProviderConfig(
        id = value.optString("id"),
        name = value.optString("name"),
        protocol = value.optString("protocol", "openai"),
        url = ProviderUrl.read(value.optJSONObject("url")),
        key = value.optString("key"),
        model = value.optString("model"),
        thinking = value.optBoolean("thinking"),
        contextWindow = value.optInt("context_window", DEFAULT_CONTEXT_WINDOW),
        maxOutput = value.optInt("max_output", 8192),
    )

internal fun encodeProvider(value: ProviderConfig) =
    JSONObject()
        .put("id", value.id)
        .put("name", value.name)
        .put("protocol", value.protocol)
        .put("url", value.url?.toJson())
        .put("key", value.key)
        .put("model", value.model)
        .put("thinking", value.thinking)
        .put("context_window", value.contextWindow)
        .put("max_output", value.maxOutput)

internal fun JSONObject.chatAvatarUrl(): String =
    (optJSONObject("avatar")?.opt("id") as? String)?.takeIf { it.matches(avatarAssetId) }
        ?.let { "minirp://assets/minirp.attachments/$it" }.orEmpty()

private val avatarAssetId = Regex("[a-zA-Z0-9_-]{1,96}")

internal fun decodeChoice(value: JSONObject) =
    Choice(
        value.getString("id"),
        value.optString("name", value.getString("id")),
        sequenceOf("context_length", "context_window", "inputTokenLimit", "max_input_tokens")
            .map { value.optInt(it) }
            .firstOrNull { it > 0 } ?: 0,
        sequenceOf(value.optInt("outputTokenLimit"), value.optInt("max_output_tokens"),
            value.optInt("max_tokens"), value.optJSONObject("top_provider")?.optInt("max_completion_tokens") ?: 0)
            .firstOrNull { it > 0 } ?: 0,
        ensemble = value.opt("ensemble") as? Boolean,
        avatar = value.chatAvatarUrl(),
        inputModalities =
            (value.optJSONArray("input_modalities") ?: value.optJSONObject("architecture")?.optJSONArray("input_modalities"))
                ?.let { (0 until it.length()).map(it::getString) },
        effortLevels = value.advertisedEffortLevels(),
    )

internal fun JSONObject.conversationName(): String = (opt("name") as? String).orEmpty()

internal fun decodeConversationChoice(value: JSONObject) = decodeChoice(value).copy(
    name = value.conversationName(),
    untitledBranch = value.optBoolean("untitled_branch"),
)

internal fun JSONObject.advertisedEffortLevels(): List<String>? {
    val levels = optJSONArray("effort_levels")
        ?: return null
    return (0 until levels.length()).mapNotNull { levels.opt(it) as? String }.distinct()
}

internal fun List<String>.highestEffort(): String {
    // Capability maps may arrive in alphabetical order. Arrays with provider-specific levels keep their advertised order.
    val ranks = mapOf("none" to 0, "minimal" to 1, "low" to 2, "medium" to 3, "high" to 4,
        "xhigh" to 5, "max" to 6, "ultra" to 7)
    return if (all { it.lowercase() in ranks }) maxByOrNull { ranks.getValue(it.lowercase()) }.orEmpty()
    else lastOrNull().orEmpty()
}

internal fun decodeModel(value: JSONObject) =
    SavedModel(
        value.getString("provider"),
        decodeChoice(value).let { choice ->
            if (choice.effortLevels?.isEmpty() == true && !value.optBoolean("effort_levels_reported"))
                choice.copy(effortLevels = null) else choice
        },
        CompactionSettings(
            threshold = value.optInt("compact_at_percent", DEFAULT_COMPACTION_PERCENT).coerceIn(1, 100),
            background = value.optBoolean("background_compaction", true),
            backgroundThreshold = value.optInt("background_compact_at_percent", DEFAULT_BACKGROUND_COMPACTION_PERCENT).coerceIn(1, 99),
        ),
        reasoningEffort = value.optString("reasoning_effort"),
        mediaInput = MediaInputSettings(value.descriptionOverride("describe_images"), value.descriptionOverride("describe_audio")),
        contextWindowOverride = value.optInt("context_window_override").takeIf { it >= MIN_CONTEXT_WINDOW },
    )

// Older saves wrote false even when the user had never changed the switch.
private fun JSONObject.descriptionOverride(key: String): Boolean? =
    (opt(key) as? Boolean)?.takeIf { it || optBoolean("media_input_overrides") }

internal fun encodeModel(value: SavedModel) =
    JSONObject()
        .put("provider", value.provider)
        .put("id", value.choice.id)
        .put("name", value.choice.name)
        .put("context_length", value.choice.contextWindow)
        .put("context_window_override", value.contextWindowOverride)
        .put("max_output_tokens", value.choice.maxOutput)
        .put("input_modalities", value.choice.inputModalities?.let(::JSONArray))
        .put("effort_levels", value.choice.effortLevels?.let(::JSONArray))
        .put("effort_levels_reported", value.choice.effortLevels != null)
        .put("reasoning_effort", value.reasoningEffort)
        .put("media_input_overrides", true)
        .putMediaInput(value.mediaInput)
        .putCompaction(value.compaction)

internal fun JSONObject.putMediaInput(value: MediaInputSettings): JSONObject =
    put("describe_images", value.describeImages).put("describe_audio", value.describeAudio)

internal fun JSONObject.putCompaction(value: CompactionSettings): JSONObject =
    put("compact_at_percent", value.threshold)
        .put("background_compaction", value.background)
        .put("background_compact_at_percent", value.backgroundThreshold)

internal fun SavedModel.sameModel(other: SavedModel?) =
    provider == other?.provider && choice.id == other.choice.id

internal fun decodeToolTraceUi(value: JSONObject?): ToolTraceUi? {
    val program = value?.optString("program").orEmpty()
    if (value == null || program.isBlank()) return null
    return ToolTraceUi(program, value.optString("title"), value.optJSONObject("state")?.toString())
}

internal fun TraceBlock.withToolTraceMetadata(value: JSONObject): TraceBlock {
    fun title(key: String, previous: String): String = when {
        !value.has(key) -> previous
        value.isNull(key) -> ""
        else -> value.optString(key)
    }
    val tool = title("tool_title", toolTitle)
    val skill = title("skill_title", skillTitle)
    val argumentsUi = if (value.has("tool_arguments_ui")) decodeToolTraceUi(value.optJSONObject("tool_arguments_ui")) else toolArgumentsUi
    val resultUi = if (value.has("tool_result_ui")) decodeToolTraceUi(value.optJSONObject("tool_result_ui")) else toolResultUi
    return if (tool == toolTitle && skill == skillTitle && argumentsUi == toolArgumentsUi && resultUi == toolResultUi) this
    else copy(toolTitle = tool, skillTitle = skill, toolArgumentsUi = argumentsUi, toolResultUi = resultUi)
}

internal fun JSONObject.retryBranches() = optJSONArray("retry_branches")?.let { options ->
    RetryBranches.parse(options.length(), opt("retry_index") as? Int ?: -1) { options.opt(it) as? String }
}

internal fun decodeBlock(value: JSONObject) =
    TraceBlock(
        value.getString("id"),
        value.optString("agent"),
        value.optString("kind", value.optString("role")) in setOf("user", "system"),
        value.optString("content"),
        value.optString("reasoning"),
        value.optString("tool").takeUnless { it == "compact_context" }.orEmpty(),
        value.optString("arguments"),
        value.optString("result"),
        version = value.optString("version"),
        retryBranches = value.retryBranches(),
        sentAtMs = value.optLong("sent_at_ms"),
        revealMs = value.optInt("reveal_ms"),
        revealedFrom = if (value.optInt("reveal_ms") > 0)
            android.os.SystemClock.elapsedRealtime() - value.optLong("reveal_elapsed_ms").coerceAtLeast(0) else 0,
        attachments = value.messageAttachments(),
        system = value.optString("kind", value.optString("role")) == "system",
        openUi = value.optString("open_ui").takeIf(String::isNotBlank),
        replyEnd =
            if (value.optString("kind") == "reply_end")
                ReplyEnd(value.optString("reply"), value.optString("first_block"), value.optString("retry_block"))
            else null,
        speaker = value.optString("speaker").takeUnless { value.isNull("speaker") }.orEmpty(),
        openUiCollapsed = value.optBoolean("open_ui_collapsed"),
        openUiTitle = value.optString("open_ui_title"),
        openUiState = value.optJSONObject("open_ui_state")?.toString(),
        openUiRevision = value.optInt("open_ui_revision"),
        openUiHostAction = value.optString("open_ui_host_action"),
        compaction = value.optBoolean("compaction") || value.optString("tool") == "compact_context",
        compactionFailed = value.optBoolean("compaction_failed"),
        pluginAgentId = value.optString("plugin_agent"),
        pluginRun = value.optString("plugin_run", value.optString("plugin_agent")),
        pluginAgentName = value.optString("plugin_agent_name"),
        pluginStatus = value.optString("plugin_status"),
        pluginSequence = value.optInt("plugin_sequence"),
        running = value.optString("plugin_status") == "running",
        quotes = value.quoteAttachments(),
        parentAgent = value.optString("parent_agent"),
    ).withToolTraceMetadata(value)

internal fun decodeConversationDetails(value: JSONObject): ConversationDetails {
    fun count(key: String) = value.optLong(key, -1L).takeIf { it >= 0L }
    return ConversationDetails(
        messages = value.optInt("messages"), requests = value.optInt("requests"), tools = value.optInt("tools"),
        inputTokens = count("input_tokens"), outputTokens = count("output_tokens"),
        cachedTokens = count("cached_tokens"), reasoningTokens = count("reasoning_tokens"),
        contextTokens = count("context_tokens"), contextWindow = count("context_window"),
        estimated = value.optBoolean("estimated"), partial = value.optBoolean("partial"),
        model = value.optString("model"), durationMs = count("duration_ms"), firstTextMs = count("first_text_ms"),
    )
}

internal fun bubbleMessage(value: JSONObject): BubbleMessage? {
    val id = value.optString("id")
    val role = value.optString("role", value.optString("kind"))
    if (id.isBlank() || value.optBoolean("_harness_hidden") || value.optString("private_participant").isNotBlank() ||
        role !in listOf("user", "assistant", "system") || value.has("tool") || value.optBoolean("compaction")) return null
    val text = value.optString("content")
    return BubbleMessage(id, value.optString("speaker").takeUnless { value.isNull("speaker") }.orEmpty(),
        if (text.length <= 360) text else text.take(359).trimEnd { it.isHighSurrogate() } + "…",
        role == "user")
}

internal fun decodeEnsembleChat(value: JSONObject): EnsembleChat {
    val members = value.getJSONArray("members")
    val present = value.optJSONArray("present_members") ?: members
    return EnsembleChat(
        value.getString("id"),
        value.conversationName(),
        List(members.length()) { members.getString(it) },
        group = value.optString("group"),
        singleThreaded = value.optBoolean("singleThreaded"),
        playerJoined = value.optBoolean("player_joined", true),
        presentMembers = List(present.length()) { present.getString(it) },
        privateParticipant = value.optString("private_participant"),
        avatar = value.chatAvatarUrl(),
        bubbleEligible = value.optBoolean("bubble_eligible"),
        recentMessages = value.optJSONArray("recent_messages")?.objects()?.mapNotNull(::bubbleMessage).orEmpty().takeLast(5),
        presentMemberIds = value.optJSONArray("present_member_ids")?.let { ids ->
            List(ids.length()) { ids.getString(it) }
        }.orEmpty(),
    )
}

internal fun decodeEnsembleGroup(value: JSONObject) = EnsembleGroup(value.getString("id"), value.getString("name"))

internal fun decodeEnsembleActivity(value: JSONObject): EnsembleActivity? {
    val conversation = value.optString("conversation")
    val participant = value.optString("participant")
    return if (participant.isBlank()) null
        else EnsembleActivity(conversation, participant, value.optString("speaker"))
}

internal fun JSONObject.isEnsembleMessage(): Boolean =
    optString("role", optString("kind")) in setOf("user", "system", "assistant")

internal fun JSONObject.branchDraft(): BranchDraft {
    val files = optJSONArray("attachments")?.objects().orEmpty()
        .filter { it.optString("kind") != "quote" && it.optString("id").isNotBlank() }
        .associateBy { "saved-attachment:${it.optString("id")}" }
    val agent = AgentRole.entries.firstOrNull { it.id == optString("agent") } ?: AgentRole.Chat
    return BranchDraft(optString("text"), files, optJSONObject("open_ui_action"), quoteAttachments(), agent, optString("conversation"))
}

internal fun List<TraceBlock>.withLegacyReplyActions(): List<TraceBlock> {
    val savedStarts = mapNotNull { it.replyEnd?.firstBlock }.toHashSet()
    return buildList {
        val reply = mutableListOf<String>()
        var last = ""
        var hasSavedEnd = false
        fun appendLegacyEnd() {
            if (reply.isNotEmpty()) {
                add(TraceBlock("copy:$last", replyEnd = ReplyEnd(reply.joinToString("\n\n"), "")))
                reply.clear()
            }
        }
        for (block in this@withLegacyReplyActions) {
            if (block.role == AgentRole.Chat) {
                if (block.user) appendLegacyEnd()
                if (block.id in savedStarts) hasSavedEnd = true
                if (block.replyEnd != null) {
                    hasSavedEnd = false
                    reply.clear()
                } else if (!block.user && !hasSavedEnd) {
                    val text =
                        block.content.trim('\r', '\n').ifBlank {
                            block.openUi?.let { "```openui-lang\n$it\n```" }.orEmpty()
                        }
                    if (text.isNotBlank()) {
                        reply.add(text)
                        last = block.id
                    }
                }
            }
            add(block)
        }
        appendLegacyEnd()
    }
}

internal fun JSONObject.quoteAttachments(): List<QuoteAttachment> =
    optJSONArray("attachments")?.objects().orEmpty().mapNotNull { item ->
        val text = item.optString("text")
        val id = item.optString("id")
        if (item.optString("kind") == "quote" && id.isNotBlank() && text.isNotBlank())
            QuoteAttachment(id, text)
        else null
    }

internal fun QuoteAttachment.toJson(): JSONObject =
    JSONObject().put("id", id).put("kind", "quote").put("text", text)

internal fun JSONObject.messageAttachments(): List<MessageAttachment> =
    optJSONArray("attachments")?.objects().orEmpty()
        .filter { it.optString("kind") != "quote" }
        .map { attachment ->
            val id = attachment.optString("id")
            val url = AssetUrl.read(attachment.optJSONObject("thumbnail_url"))
                ?: AssetUrl.parse("minirp://assets/minirp.legacy/attachment-thumbnail").takeIf { attachment.has("thumbnail") }
            MessageAttachment(id, attachment.optString("name"), attachment.optString("mime"),
                url?.let { AttachmentThumbnail(it, attachment) })
        }
