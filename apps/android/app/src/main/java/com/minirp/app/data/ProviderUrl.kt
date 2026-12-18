package com.minirp.app.data

import org.json.JSONObject

@JvmInline
value class ProviderUrl private constructor(val href: String) {
    internal fun toJson(): JSONObject = JSONObject().put("type", "web").put("href", href)

    companion object {
        fun parse(text: String): ProviderUrl? =
            if ('#' in text) null else WebUrl.parse(text)?.let { ProviderUrl(it.href) }

        internal fun read(value: JSONObject?): ProviderUrl? =
            WebUrl.read(value)?.let { parse(it.href) }
    }
}
