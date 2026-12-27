package com.minirp.app.ui

import android.icu.text.ListFormatter
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import androidx.paging.LoadState
import androidx.paging.Pager
import androidx.paging.PagingConfig
import androidx.paging.PagingSource
import androidx.paging.PagingState
import androidx.paging.compose.collectAsLazyPagingItems
import com.minirp.app.R
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject

@Composable
internal fun CopilotHistorySheet(
    trace: Boolean,
    onDismiss: () -> Unit,
    load: suspend (Int?) -> JSONObject,
    displayAssets: DisplayAssets?,
    loadThumbnail: suspend (AttachmentThumbnail) -> ByteArray,
    onSwitchBranch: ((String, String, String) -> Unit)? = null,
    onReplay: ((String, String) -> Unit)? = null,
    onBranch: ((block: String, conversation: String, afterReply: Boolean) -> Unit)? = null,
    loadDetails: (suspend (block: String, scene: String) -> ConversationDetails)? = null,
    professionalMode: Boolean = false,
) {
    val context = LocalContext.current
    val latestLoad by rememberUpdatedState(load)
    val list = rememberTranscriptListState()
    val flow = remember(trace, context) {
        Pager(PagingConfig(pageSize = 60, prefetchDistance = 8, enablePlaceholders = false)) {
            CopilotHistorySource(context) { latestLoad(it) }
        }.flow
    }
    val page = flow.collectAsLazyPagingItems()
    val blocks = page.itemSnapshotList.items
    val branchTargets = remember(blocks) { blocks.mapNotNull { block ->
        block.branchConversation?.let { block.id to it }
    }.toMap() }
    val loading = page.loadState.refresh is LoadState.Loading || page.loadState.prepend is LoadState.Loading
    val failed = page.loadState.refresh is LoadState.Error || page.loadState.prepend is LoadState.Error
    LaunchedEffect(list, page) {
        snapshotFlow {
            page.itemSnapshotList.items.firstOrNull()?.id?.takeIf {
                list.layoutInfo.visibleItemsInfo.isNotEmpty() && list.firstVisibleItemIndex < 8
            }
        }.collect { if (it != null && page.itemCount > 0) page[0] }
    }

    FullSheetFrame(onDismiss) { close ->
        val details = loadDetails?.let { rememberDetailsActions(professionalMode, trace, it) }
        ConversationSheetTopBar(stringResource(if (trace) R.string.copilot_trace else R.string.copilot_history), null, close) {
            if (details != null) ConversationInfoButton(details.conversation)
        }
        if (blocks.isEmpty()) {
            Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                if (loading) LoadingStatus(stringResource(R.string.agent_session_loading), Modifier.padding(16.dp))
                else if (failed) Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Text(stringResource(R.string.ensemble_trace_load_failed))
                    TextButton(onClick = page::retry) { Text(stringResource(R.string.retry)) }
                } else Text(stringResource(R.string.ensemble_archive_empty_history))
            }
        } else {
            if (failed) TextButton(onClick = page::retry, modifier = Modifier.align(Alignment.CenterHorizontally)) {
                Text(stringResource(R.string.retry))
            } else if (loading) LoadingStatus(stringResource(R.string.agent_session_loading), Modifier.padding(8.dp), compact = true)
            TraceLog(blocks, expandThoughts = false, modifier = Modifier.weight(1f).fillMaxWidth().testTag("copilot-history-list"),
                list = list, displayAssets = displayAssets, loadThumbnail = loadThumbnail, expandActivity = trace, historyKey = trace,
                onReplyDetails = details?.reply,
                onSwitchBranch = onSwitchBranch?.let { switch ->
                    { id, target -> branchTargets[id]?.let { switch(id, it, target) } }
                },
                onReplay = onReplay?.let { replay -> { id -> branchTargets[id]?.let { replay(id, it) } } },
                onBranch = onBranch?.let { branch -> { id -> branchTargets[id]?.let { branch(id, it, false) } } },
                onBranchReply = onBranch?.let { branch -> { id -> branchTargets[id]?.let { branch(id, it, true) } } })
        }
    }
}

private class CopilotHistorySource(
    private val context: android.content.Context,
    private val fetch: suspend (Int?) -> JSONObject,
) : PagingSource<Int, TraceBlock>() {
    override fun getRefreshKey(state: PagingState<Int, TraceBlock>): Int? = null

    override suspend fun load(params: LoadParams<Int>): LoadResult<Int, TraceBlock> = try {
        val cursor = params.key
        val page = fetch(cursor)
        val blocks = withContext(Dispatchers.Default) {
            page.getJSONArray("items").objects().flatMap(::decodeRow)
        }
        val previous = page.optInt("before").takeIf { it > 0 && (cursor == null || it < cursor) }
        LoadResult.Page(blocks, prevKey = previous, nextKey = null)
    } catch (cancelled: CancellationException) {
        throw cancelled
    } catch (error: Exception) {
        LoadResult.Error(error)
    }

    private fun decodeRow(row: JSONObject): List<TraceBlock> {
        row.optJSONObject("block")?.let { value ->
            val scene = row.optString("branch_conversation").takeIf(String::isNotBlank)
            return listOf(decodeBlock(value).copy(running = value.optBoolean("running"), branchConversation = scene,
                version = value.optString("version").takeIf { scene != null }.orEmpty()).deferMarkdown())
        }
        val id = row.getString("id")
        val timestamp = row.optLong("sent_at_ms")
        if (row.optString("kind") == "copilot_status") return listOf(TraceBlock(id, sentAtMs = timestamp,
            copilotStatus = CopilotUpdate(id, row.optString("text"))))

        val scene = row.optString("name")
        val locations = row.getJSONArray("locations")
        val places = List(locations.length()) { locations.getString(it) }
        if (row.optString("kind") == "copilot_location")
            return listOf(TraceBlock(id, timelineLabel = positionLabel(context, places), sentAtMs = timestamp))
        val label = if (scene.isBlank()) context.getString(R.string.copilot_no_scene) else context.getString(R.string.copilot_showing, scene)
        return buildList {
            add(TraceBlock(id, timelineLabel = label, sentAtMs = timestamp))
            if (places.isNotEmpty() && places != listOf(scene)) add(TraceBlock("$id:location", timelineLabel = positionLabel(context, places)))
        }
    }
}

private fun positionLabel(context: android.content.Context, places: List<String>): String =
    if (places.isEmpty()) context.getString(R.string.copilot_no_location)
    else context.getString(R.string.copilot_location,
        ListFormatter.getInstance(context.resources.configuration.locales[0]).format(places))
