package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.os.Process
import android.util.Log
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.core.CoreClient
import com.minirp.app.data.Preferences
import java.util.concurrent.atomic.AtomicInteger
import java.util.concurrent.atomic.AtomicReference
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import mockwebserver3.Dispatcher
import mockwebserver3.MockResponse
import mockwebserver3.MockWebServer
import mockwebserver3.RecordedRequest
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class LiveResearchApiDeviceTest {
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun reportsQaHostResearchCredentialPresence() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val preferences = Preferences(app)
        val credentials = runCatching { researchCredentials(preferences) }
            .onFailure { Log.w("ResearchCredentialProbe", "credentialPathError=${it.javaClass.simpleName}") }
            .getOrNull()
        Log.i(
            "ResearchCredentialProbe",
            "sameUid=${Process.myUid() == app.applicationInfo.uid} search=${credentials?.searchProvider != null} " +
                "fetch=${credentials?.fetchProvider != null} deepseekProviderFallback=${credentials?.deepseekProviderFallback == true}",
        )
        assertTrue(credentials != null)
    }

    @Test
    fun publicNeutralSearchApiOnlySmokeUsesConfiguredCredentialWhenAvailable() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val preferences = Preferences(app)
        val credentials = researchCredentials(preferences)
        val searchProvider = credentials.searchProvider ?: "deepseek"
        publicSearchSmoke(app, preferences, searchProvider, credentials.fetchProvider ?: searchProvider)
    }

    @Test
    fun publicNeutralOpenUrlUsesConfiguredHostCredentialApiOnlyAndReusesCache() = runBlocking {
        val app = ApplicationProvider.getApplicationContext<Context>()
        val preferences = Preferences(app)
        val credentials = researchCredentials(preferences)
        val fetchProvider = credentials.fetchProvider
        assumeTrue(
            "No configured Fetch API credential is available through the isolated QA host path; " +
                "Android API-only openUrl cannot run and no local fallback is used.",
            fetchProvider != null,
        )
        publicOpenUrlSmoke(app, preferences, credentials.searchProvider ?: fetchProvider!!, fetchProvider!!)
    }

    private data class ResearchCredentials(
        val searchProvider: String?,
        val fetchProvider: String?,
        val deepseekProviderFallback: Boolean,
    )

    private suspend fun researchCredentials(preferences: Preferences): ResearchCredentials {
        val (profiles, options) = preferences.load()
        val keys = options.optJSONObject("research_keys")
        val providers = listOf("deepseek", "tavily", "exa", "brave")
        val fetchable = listOf("deepseek", "tavily", "exa")
        val searchProvider = providers.firstOrNull { !keys?.optString(it).isNullOrBlank() }
        val fetchProvider = fetchable.firstOrNull { !keys?.optString(it).isNullOrBlank() }
        val deepseekProviderFallback = (0 until profiles.length()).any { index ->
            val profile = profiles.optJSONObject(index) ?: return@any false
            val url = profile.optJSONObject("url")?.optString("href") ?: profile.optString("url")
            url.contains("deepseek", ignoreCase = true) && profile.optString("key").isNotBlank()
        }
        return ResearchCredentials(searchProvider, fetchProvider, deepseekProviderFallback)
    }

    private suspend fun publicSearchSmoke(
        app: Context,
        preferences: Preferences,
        searchProvider: String,
        fetchProvider: String,
    ) {
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        val round = AtomicInteger()
        val query = "Svalbard Global Seed Vault"
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val messages = body.getJSONArray("messages")
                    val history = (0 until messages.length()).map(messages::getJSONObject)
                    val result = history.latestToolResult().orEmpty()
                    val delta = when (round.getAndIncrement()) {
                        0 -> CodeModeFixture.delta("live-search-1", "search", obj("query" to query))
                        1 -> {
                            val hits = JSONObject(result).getJSONArray("results")
                            assertTrue("Public search returned no results: $result", hits.length() > 0)
                            val hit = hits.getJSONObject(0)
                            val address = hit.getJSONObject("url")
                            assertEquals("web", address.getString("type"))
                            assertTrue(address.getString("href").startsWith("http"))
                            assertTrue(hit.getJSONObject("assetUrl").getString("href").startsWith("minirp://assets/"))
                            assertTrue((hit.optString("snippet") + hit.optString("content")).isNotBlank())
                            obj("content" to "Live public search verified.")
                        }
                        else -> error("Unexpected live public search round")
                    }
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: ${obj("choices" to JSONArray().put(obj("delta" to delta)))}\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Live public search fixture failed.").build()
                }
            }
            server.start()
            val core = CoreClient(workspace, scope, seedDefaultPreset = false, preferences = preferences)
            try {
                val preset = core.query(obj(
                    "op" to "create_preset", "name" to "Live public search smoke", "open" to true, "interview" to false,
                )).getString("preset")
                core.send(obj(
                    "op" to "configure",
                    "provider" to obj(
                        "id" to "fixture", "name" to "Fixture", "protocol" to "openai", "model" to "fixture",
                        "url" to obj("type" to "web", "href" to server.url("/v1").toString()),
                    ),
                    "agents" to obj(),
                    "settings" to liveResearchSettings(searchProvider, fetchProvider),
                ))
                core.send(obj(
                    "op" to "message", "agent" to "preset", "preset" to preset,
                    "text" to "Run a neutral public web search smoke test.",
                ))
                withTimeout(120_000) {
                    core.events.first { event ->
                        failure.get()?.let { throw AssertionError("Live public search fixture failed", it) }
                        if (event.optString("kind") == "error") throw AssertionError(event.toString())
                        event.optString("kind") == "completed" && event.optString("text") == "Live public search verified."
                    }
                }
                assertTrue(failure.get() == null)
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    private suspend fun publicOpenUrlSmoke(
        app: Context,
        preferences: Preferences,
        searchProvider: String,
        fetchProvider: String,
    ) {
        val directory = temporary.newFolder()
        val workspace = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val failure = AtomicReference<Throwable>()
        val round = AtomicInteger()
        val firstAsset = AtomicReference("")
        val url = "https://example.com/"
        MockWebServer().use { server ->
            server.dispatcher = object : Dispatcher() {
                override fun dispatch(request: RecordedRequest): MockResponse = try {
                    val body = JSONObject(checkNotNull(request.body).utf8())
                    val messages = body.getJSONArray("messages")
                    val history = (0 until messages.length()).map(messages::getJSONObject)
                    val result = history.latestToolResult().orEmpty()
                    val delta = when (round.getAndIncrement()) {
                        0 -> CodeModeFixture.delta(
                            "live-openurl-1", "openUrl",
                            obj("url" to obj("type" to "web", "href" to url)),
                        )
                        1 -> {
                            val page = JSONObject(result)
                            assertTrue("Public openUrl failed: $result",
                                !page.has("error") && page.optString("content").contains("Example Domain", ignoreCase = true))
                            val content = page.getString("content")
                            assertTrue("Public page text was incomplete: $content",
                                content.length > 100 && content.contains("illustrative examples", ignoreCase = true))
                            val asset = page.getJSONObject("assetUrl")
                            assertEquals("asset", asset.getString("type"))
                            val href = asset.getString("href")
                            assertTrue(href.startsWith("minirp://assets/"))
                            firstAsset.set(href)
                            CodeModeFixture.delta(
                                "live-openurl-2", "openUrl",
                                obj("url" to obj("type" to "web", "href" to url)),
                            )
                        }
                        2 -> {
                            val cached = JSONObject(result)
                            assertTrue("Cached public openUrl failed: $result",
                                !cached.has("error") && cached.optString("content").contains("Example Domain", ignoreCase = true))
                            assertEquals(firstAsset.get(), cached.getJSONObject("assetUrl").getString("href"))
                            obj("content" to "Live public openUrl verified.")
                        }
                        else -> error("Unexpected live public openUrl round")
                    }
                    MockResponse.Builder().setHeader("Content-Type", "text/event-stream")
                        .body("data: ${obj("choices" to JSONArray().put(obj("delta" to delta)))}\n\ndata: [DONE]\n\n").build()
                } catch (error: Throwable) {
                    failure.compareAndSet(null, error)
                    MockResponse.Builder().code(500).body("Live public openUrl fixture failed.").build()
                }
            }
            server.start()
            val core = CoreClient(workspace, scope, seedDefaultPreset = false, preferences = preferences)
            try {
                val preset = core.query(obj(
                    "op" to "create_preset", "name" to "Live public openUrl smoke", "open" to true, "interview" to false,
                )).getString("preset")
                core.send(obj(
                    "op" to "configure",
                    "provider" to obj(
                        "id" to "fixture", "name" to "Fixture", "protocol" to "openai", "model" to "fixture",
                        "url" to obj("type" to "web", "href" to server.url("/v1").toString()),
                    ),
                    "agents" to obj(),
                    "settings" to liveResearchSettings(searchProvider, fetchProvider),
                ))
                core.send(obj(
                    "op" to "message", "agent" to "preset", "preset" to preset,
                    "text" to "Run a neutral public page read smoke test.",
                ))
                withTimeout(120_000) {
                    core.events.first { event ->
                        failure.get()?.let { throw AssertionError("Live public openUrl fixture failed", it) }
                        if (event.optString("kind") == "error") throw AssertionError(event.toString())
                        event.optString("kind") == "completed" && event.optString("text") == "Live public openUrl verified."
                    }
                }
                assertTrue(failure.get() == null)
            } finally {
                core.close()
                scope.cancel()
            }
        }
    }

    private fun liveResearchSettings(searchProvider: String, fetchProvider: String) = obj(
        "search_provider" to searchProvider,
        "fetch_provider" to fetchProvider,
        "_research_secret_storage" to true,
        "browser_isolated_profile" to false,
        "fetch_backend" to "api",
        "search_region" to "",
    )

    private fun obj(vararg values: Pair<String, Any>) = JSONObject().apply {
        for ((key, value) in values) put(key, value)
    }
}
