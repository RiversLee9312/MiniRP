package com.minirp.app.ui

import androidx.paging.InvalidatingPagingSourceFactory
import androidx.paging.Pager
import androidx.paging.PagingConfig
import androidx.paging.PagingData
import androidx.paging.cachedIn
import com.minirp.app.core.CoreClient
import com.minirp.app.data.LibraryPagingSource
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal class WorkspaceLibrary(private val scope: CoroutineScope, private val client: suspend () -> CoreClient) {
    class LibraryFeed(
        val preset: String,
        val factory: InvalidatingPagingSourceFactory<Int, Choice>,
        scope: CoroutineScope,
    ) {
        private val job = SupervisorJob(scope.coroutineContext[Job])
        val pages: Flow<PagingData<Choice>> =
            Pager(
                    PagingConfig(pageSize = 30, enablePlaceholders = false),
                    pagingSourceFactory = factory,
                )
                .flow
                .cachedIn(CoroutineScope(scope.coroutineContext + job))

        fun close() = job.cancel()
    }

    private val presetFeed = library("", listPresets = true)
    val presets = presetFeed.pages
    private val chatFeed = MutableStateFlow(library(""))
    internal val chatLibrary = chatFeed.asStateFlow()

    fun selectPreset(preset: String) {
        val previous = chatFeed.value
        if (previous.preset == preset) return
        chatFeed.value = library(preset)
        previous.close()
    }


    fun invalidate(preset: String, presetsChanged: Boolean) {
        if (preset.isBlank() || presetsChanged) presetFeed.factory.invalidate()
        chatFeed.value.takeIf { it.preset == preset }?.factory?.invalidate()
    }

    fun removePreset(id: String, fallback: String) {
        if (chatFeed.value.preset == id) selectPreset(fallback)
    }

    private fun library(preset: String, listPresets: Boolean = false): LibraryFeed {
        val factory = InvalidatingPagingSourceFactory {
            LibraryPagingSource { offset, limit ->
                if (preset.isEmpty() && !listPresets) return@LibraryPagingSource emptyList()
                withContext(Dispatchers.Default) {
                    val result =
                        client()
                            .query(
                                JSONObject()
                                    .put("op", "library_page")
                                    .put("preset", preset)
                                    .put("offset", offset)
                                    .put("limit", limit)
                            )
                    result.getJSONArray("items").objects().map { item ->
                        if (listPresets) decodeChoice(item) else decodeConversationChoice(item)
                    }
                }
            }
        }
        return LibraryFeed(preset, factory, scope)
    }
}
