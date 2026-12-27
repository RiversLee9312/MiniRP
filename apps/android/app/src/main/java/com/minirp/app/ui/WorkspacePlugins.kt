package com.minirp.app.ui

import android.util.LruCache
import com.minirp.app.core.CoreClient
import java.io.File
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal class WorkspacePlugins(
    private val uiScope: CoroutineScope,
    private val client: suspend () -> CoreClient,
    private val appLocale: () -> String,
    private val command: (String, JSONObject.() -> Unit) -> Unit,
    private val receive: suspend (JSONObject) -> Unit,
    private val report: (Exception) -> Unit,
) {
    private data class PageCacheKey(val locale: String, val preset: String, val installed: List<PluginInfo>,
        val settings: List<PluginSetting>)
    private var pageCacheKey: PageCacheKey? = null
    private var pages = LruCache<Pair<String, String>, PluginSetting>(8)
    private var sentLocale: String? = null

    fun pageCache(locale: String, state: ChatState): LruCache<Pair<String, String>, PluginSetting> {
        val key = PageCacheKey(locale, state.preset, state.installedPlugins, state.pluginSettings)
        if (key != pageCacheKey) {
            pageCacheKey = key
            pages = LruCache(8)
        }
        return pages
    }

    fun configureCredential(plugin: PluginInfo, config: JSONObject, done: () -> Unit) =
        uiScope.launch {
            try {
                client().query(JSONObject().put("op", "plugin_secret_configure").put("plugin", plugin.id)
                    .put("packageName", plugin.packageName).put("signer", plugin.signer).put("config", config))
                done()
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                report(failure)
            }
        }

    fun updateValue(setting: PluginSetting, value: Any) {
        uiScope.launch {
            try {
                val result =
                    client()
                        .query(
                            JSONObject()
                                .put("op", "plugin_setting")
                                .put("id", setting.plugin)
                                .put("key", setting.key)
                                .put("value", value)
                        )
                receive(result)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (failure: Exception) {
                report(failure)
            }
        }
    }

    suspend fun inspect(file: File) =
        decodePlugin(
            client()
                .query(JSONObject().put("op", "plugin_inspect").put("path", file.path).put("locale", appLocale()))
                .getJSONObject("item")
        )

    suspend fun page(id: String, key: String): PluginSetting = withContext(Dispatchers.Default) {
        decodePluginSetting(
            client()
                .query(JSONObject().put("op", "plugin_page").put("id", id).put("key", key).put("locale", appLocale()))
                .getJSONObject("item")
        )
    }

    suspend fun install(file: File) {
        client().query(JSONObject().put("op", "plugin_install").put("path", file.path).put("locale", appLocale()))
        command("plugins_list") {}
        command("plugin_settings") {}
    }

    suspend fun refreshLocale(locale: String) {
        if (sentLocale == locale) return
        try {
            client().send(JSONObject().put("op", "plugin_locale").put("locale", locale))
            sentLocale = locale
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
        }
    }

    fun remove(id: String) =
        changePlugin(JSONObject().put("op", "plugin_uninstall").put("id", id))

    fun setEnabled(id: String, enabled: Boolean) =
        changePlugin(JSONObject().put("op", "plugin_enabled").put("id", id).put("enabled", enabled))

    fun setPermission(id: String, permission: String, allowed: Boolean) =
        changePlugin(JSONObject().put("op", "plugin_permission").put("id", id)
            .put("permission", permission).put("allowed", allowed))

    private fun changePlugin(command: JSONObject) = uiScope.launch {
        try {
            receive(client().query(command))
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (failure: Exception) {
            report(failure)
        }
    }

    suspend fun setScope(id: String, scope: PluginScope) {
        val result =
            client()
                .query(
                    JSONObject()
                        .put("op", "plugin_scope")
                        .put("id", id)
                        .put("scope", scope.encode())
                )
        receive(result)
    }

    fun openSettingLink(setting: PluginSetting) =
        command("plugin_action") {
            put("id", setting.plugin)
            put("key", setting.key)
        }

    suspend fun markdown(url: String): String =
        client().readAsset(url, 256 * 1024).decodeToString(throwOnInvalidSequence = true)

    suspend fun icon(url: String): ByteArray =
        client().readAsset(url, 256 * 1024)

    fun run(id: String) = command("plugin_command") { put("id", id) }
}
