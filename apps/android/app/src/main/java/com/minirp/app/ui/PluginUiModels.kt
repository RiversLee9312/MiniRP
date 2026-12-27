package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import com.minirp.app.R
import com.minirp.app.data.AssetUrl
import org.json.JSONArray
import org.json.JSONObject

data class SettingOption(val value: String, val title: String, val label: String, val localizedTitle: String = "")

@ConsistentCopyVisibility
data class PluginSettingUrl private constructor(val type: String, val href: String) {
    internal companion object {
        fun read(value: JSONObject?, type: String): PluginSettingUrl? {
            if (type == "asset") return AssetUrl.read(value)?.let { PluginSettingUrl(it.type, it.href) }
            if (value == null || value.length() != 2 || value.optString("type") != type) return null
            val href = value.opt("href") as? String ?: return null
            val prefix = when (type) {
                "hook" -> "minirp://hooks/minirp.app/"
                else -> return null
            }
            return if (href.startsWith(prefix) && href.length > prefix.length) PluginSettingUrl(type, href) else null
        }
    }
}

data class PluginSetting(
    val plugin: String,
    val key: String,
    val title: String,
    val titles: JSONObject?,
    val value: Any?,
    val type: String,
    val markdown: String,
    val label: String,
    val binding: String,
    val multiline: Boolean,
    val options: List<SettingOption>,
    val children: List<PluginSetting>,
    val assetUrl: PluginSettingUrl? = null,
    val url: PluginSettingUrl? = null,
    val icon: String = "",
    val iconAsset: PluginSettingUrl? = null,
    val localizedTitle: String = "",
    val localizedMarkdown: String = "",
) {
    val listKey
        get() = "$plugin/$key"

    fun localized(locale: java.util.Locale): String = localizedTitle.ifBlank {
        titles
            ?.let {
                it.optString(locale.toLanguageTag()).ifBlank {
                    val chinese =
                        if (locale.country in setOf("HK", "TW", "MO")) "zh-Hant" else "zh-Hans"
                    if (locale.language == "zh") it.optString(chinese)
                    else it.optString(locale.language)
                }
            }
            .orEmpty()
            .ifBlank { title }
    }
}

data class PluginAttachmentType(
    val plugin: String,
    val id: String,
    val name: String,
    val mimeTypes: List<String>,
) {
    val key
        get() = "$plugin/$id"
}

data class PluginInfo(
    val id: String,
    val name: String,
    val builtIn: Boolean,
    val command: Boolean,
    val permissions: List<String>,
    val network: List<String>,
    val attachments: List<PluginAttachmentType>,
    val packageName: String = "",
    val signer: String = "",
    val scope: PluginScope = PluginScope(),
    val presetId: String = "",
    val generation: String = "",
    val enabled: Boolean = true,
    val description: String = "",
    val version: String = "",
    val deniedPermissions: Set<String> = emptySet(),
    val compatibilityDisabled: Boolean = false,
) {
    fun availableIn(preset: String): Boolean = enabled && !compatibilityDisabled && scope.allows(preset)
    fun allows(permission: String) = permission in permissions && permission !in deniedPermissions

    val status: Int
        get() = when {
            builtIn -> R.string.built_in
            compatibilityDisabled -> R.string.plugin_compatibility_disabled
            enabled -> R.string.plugin_enabled
            else -> R.string.plugin_disabled
        }
}

enum class PluginScopeMode(val id: String, val label: Int) {
    Global("global", R.string.plugin_scope_global),
    Include("include", R.string.plugin_scope_include),
    Exclude("exclude", R.string.plugin_scope_exclude),
}

data class PluginScope(
    val mode: PluginScopeMode = PluginScopeMode.Global,
    val presets: Set<String> = emptySet(),
) {
    fun allows(preset: String): Boolean =
        when (mode) {
            PluginScopeMode.Global -> true
            PluginScopeMode.Include -> preset in presets
            PluginScopeMode.Exclude -> preset !in presets
        }

    internal fun encode(): JSONObject =
        JSONObject().put("mode", mode.id).put("presets", JSONArray(presets.sorted()))
}

internal fun JSONObject.strings(key: String) =
    optJSONArray(key)?.let { list -> List(list.length()) { list.getString(it) } }.orEmpty()

internal fun decodePluginSetting(value: JSONObject): PluginSetting =
    PluginSetting(
        value.getString("plugin"),
        value.getString("key"),
        value.optString("title"),
        value.optJSONObject("titles"),
        value.opt("value"),
        value.optString("type"),
        value.optString("markdown"),
        value.optString("label"),
        value.optString("binding"),
        value.optBoolean("multiline"),
        value
            .optJSONArray("options")
            ?.objects()
            ?.map {
                SettingOption(it.getString("value"), it.getString("title"), it.optString("label"), it.optString("localizedTitle"))
            }
            .orEmpty(),
        value.optJSONArray("items")?.objects()?.map { decodePluginSetting(it) }.orEmpty(),
        assetUrl = PluginSettingUrl.read(value.optJSONObject("assetUrl"), "asset"),
        url = PluginSettingUrl.read(value.optJSONObject("url"), "hook"),
        icon = if (value.getString("plugin") == "base") value.opt("icon") as? String ?: "" else "",
        iconAsset = PluginSettingUrl.read(value.optJSONObject("icon"), "asset"),
        localizedTitle = value.optString("localizedTitle"),
        localizedMarkdown = value.optString("localizedMarkdown"),
    )

internal fun decodePlugin(value: JSONObject): PluginInfo {
    val id = value.getString("id")
    val scope = value.optJSONObject("scope")
    return PluginInfo(
        id,
        value.getString("name"),
        value.optBoolean("builtIn"),
        value.optBoolean("command"),
        value.strings("permissions"),
        value.optJSONArray("network")?.let { urls ->
            List(urls.length()) { urls.getJSONObject(it).getString("href") }
        }.orEmpty(),
        value
            .optJSONArray("attachments")
            ?.objects()
            ?.map {
                PluginAttachmentType(
                    id,
                    it.getString("id"),
                    it.getString("name"),
                    it.strings("mimeTypes"),
                )
            }
            .orEmpty(),
        packageName = value.optString("packageName"),
        signer = value.optString("signer"),
        presetId = value.optString("presetId"),
        generation = value.optString("generation"),
        enabled = value.optBoolean("enabled", true),
        description = value.optString("description"),
        version = value.optString("version"),
        deniedPermissions = value.strings("deniedPermissions").toSet(),
        compatibilityDisabled = value.optBoolean("compatibilityDisabled"),
        scope =
            PluginScope(
                PluginScopeMode.entries.firstOrNull { it.id == scope?.optString("mode") }
                    ?: PluginScopeMode.Global,
                scope?.strings("presets").orEmpty().toSet(),
            ),
    )
}
