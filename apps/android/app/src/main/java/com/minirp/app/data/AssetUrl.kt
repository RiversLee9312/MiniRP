package com.minirp.app.data

import org.json.JSONObject

@JvmInline
value class AssetUrl private constructor(val href: String) {
    val type: String get() = "asset"

    internal fun toJson(): JSONObject = JSONObject().put("type", type).put("href", href)

    companion object {
        private val owner = Regex("[a-z][a-z0-9_]{0,47}(\\.[a-z][a-z0-9_]{0,47})+")
        private val id = Regex("[A-Za-z0-9_-][A-Za-z0-9_.-]{0,239}")

        fun parse(href: String): AssetUrl? {
            val prefix = "minirp://assets/"
            if (href.length > prefix.length + 150 + 1 + 240 || !href.startsWith(prefix)) return null
            val parts = href.removePrefix(prefix).split('/')
            if (parts.size != 2 || parts[0].length > 150 || !owner.matches(parts[0]) || !id.matches(parts[1])) return null
            return AssetUrl(href)
        }

        fun read(value: JSONObject?): AssetUrl? {
            if (value == null || value.length() != 2 || value.opt("type") != "asset") return null
            return (value.opt("href") as? String)?.let(::parse)
        }
    }
}
