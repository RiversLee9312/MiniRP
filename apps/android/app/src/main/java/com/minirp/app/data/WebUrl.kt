package com.minirp.app.data

import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import org.json.JSONObject

@JvmInline
value class WebUrl private constructor(val href: String) {
    internal fun toJson(): JSONObject = JSONObject().put("type", "web").put("href", href)

    companion object {
        private val malformedEscape = Regex("%(?![0-9a-fA-F]{2})")

        fun parse(text: String): WebUrl? {
            val scheme = text.indexOf("://")
            if (scheme < 0 || text.length > 8192 ||
                text.any { it.isISOControl() || it.isWhitespace() || it == '\\' } ||
                malformedEscape.containsMatchIn(text)) return null
            val authority = text.substring(scheme + 3).substringBefore('/').substringBefore('?').substringBefore('#')
            if (authority.isEmpty() || '@' in authority) return null
            return text.toHttpUrlOrNull()?.let { WebUrl(it.toString()) }
        }

        internal fun read(value: JSONObject?): WebUrl? =
            value?.takeIf { it.length() == 2 && it.opt("type") == "web" }
                ?.let { it.opt("href") as? String }?.let(::parse)
    }
}
