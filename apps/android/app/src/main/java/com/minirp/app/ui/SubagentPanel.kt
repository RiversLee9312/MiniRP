package com.minirp.app.ui

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.hideFromAccessibility
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.LayoutDirection
import androidx.navigation.NavBackStackEntry
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import com.minirp.app.R
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable

private sealed interface AgentPanelRoute {
    @Serializable data class Subagents(val owner: String = "") : AgentPanelRoute

    @Serializable data class Trace(val owner: String, val workerId: String) : AgentPanelRoute
}

private typealias AgentPanelPage =
    @Composable (String, Boolean, () -> Unit, @Composable () -> Unit, @Composable ColumnScope.() -> Unit) -> Unit

internal val TraceBlock.subagentRole: AgentRole?
    get() = when {
        role == AgentRole.Search -> AgentRole.Search
        role == AgentRole.Browser || role in setOf(AgentRole.World, AgentRole.Preset, AgentRole.Plugin) &&
            speaker in setOf("BrowserAgent", "FetchAgent") -> AgentRole.Browser
        pluginRun.isNotBlank() || pluginAgentId.isNotBlank() || agent == "PluginAgent" || role == AgentRole.Plugin -> AgentRole.Plugin
        else -> null
    }

private val TraceBlock.browserOwner: AgentRole
    get() = if (pluginRun.isNotBlank()) AgentRole.Plugin else
        AgentRole.entries.firstOrNull { it.id == parentAgent || it.agentName == parentAgent }
            ?: role.takeIf { it == AgentRole.World || it == AgentRole.Preset }
            ?: AgentRole.Chat

private data class SubagentRun(
    val id: String, val blocks: List<TraceBlock>, val status: String, val children: List<Subagent> = emptyList(),
)

private data class Subagent(val id: String, val role: AgentRole, val name: String, val runs: List<SubagentRun>) {
    val latest = runs.last()
    val running = latest.status == "running"
    val icon = role.assignmentSymbol
}

internal typealias WorkerDetailsLoader =
    suspend (agent: String, owner: String, run: String, block: String) -> ConversationDetails

internal fun ChatViewModel.workerDetails(professionalMode: Boolean, participant: String = ""): WorkerDetailsLoader? =
    if (!professionalMode) null else { agent, owner, run, block ->
        conversationDetails(agent, block, run = run, participant = participant,
            owner = if (participant.isEmpty()) owner else "member")
    }

@Composable
private fun workerActions(
    parent: AgentRole,
    worker: Subagent,
    run: SubagentRun,
    route: AgentPanelRoute.Trace,
    load: WorkerDetailsLoader?,
): DetailsActions? {
    val nestedSearch = worker.role == AgentRole.Browser && route.owner.isNotEmpty() && parent == AgentRole.Chat
    val nestedPlugin = worker.role == AgentRole.Browser && route.owner.isNotEmpty() && parent == AgentRole.Preset
    val agent = when {
        nestedSearch -> "search/browser"
        worker.role == AgentRole.Browser -> "browser"
        else -> worker.role.id
    }
    val pluginRun = when {
        nestedPlugin -> route.owner.substringAfterLast('/')
        worker.role == AgentRole.Plugin -> run.id
        else -> ""
    }
    return rememberDetailsActions(load != null, route to run.id) { block, _ ->
        checkNotNull(load)(agent, if (nestedPlugin) "plugin" else parent.id, pluginRun, block)
    }
}

private fun subagents(parent: AgentRole, blocks: List<TraceBlock>): List<Subagent> {
    val byRole = blocks.filter { it.subagentRole != null }.groupBy { it.subagentRole }
    val browser = byRole[AgentRole.Browser].orEmpty()
    return buildList {
        if (parent == AgentRole.Chat) {
            val search = byRole[AgentRole.Search].orEmpty()
            val nested = researchWorker(AgentRole.Browser, browser.filter { it.browserOwner == AgentRole.Search })
            researchWorker(AgentRole.Search, search, listOfNotNull(nested))?.let(::add)
        }
        researchWorker(AgentRole.Browser, browser.filter { it.browserOwner == parent })?.let(::add)
        if (parent == AgentRole.Preset) {
            val nested = browser.filter { it.browserOwner == AgentRole.Plugin }.groupBy { it.pluginRun }
            val pluginRows = blocks.filter { it.pluginRun.isNotBlank() }
            addAll(pluginRows.groupBy { it.pluginAgentId.ifBlank { it.pluginRun } }.map { (id, steps) ->
                Subagent(
                    id, AgentRole.Plugin,
                    steps.firstNotNullOfOrNull { it.pluginAgentName.takeIf(String::isNotBlank) }.orEmpty(),
                    steps.groupBy { it.pluginRun }.map { (run, trace) ->
                        val status = trace.firstNotNullOfOrNull { it.pluginStatus.takeIf(String::isNotBlank) }.orEmpty()
                        val children = researchWorker(AgentRole.Browser, nested[run].orEmpty())
                        SubagentRun(run, trace.filter { it.subagentRole != AgentRole.Browser }, status, listOfNotNull(children))
                    },
                )
            }.asReversed().sortedByDescending { it.running })
        }
    }
}

private fun researchWorker(role: AgentRole, trace: List<TraceBlock>, children: List<Subagent> = emptyList()): Subagent? {
    if (trace.isEmpty() && children.isEmpty()) return null
    val status = if (trace.any { it.running || it.streaming } || children.any { it.running }) "running" else ""
    return Subagent(role.id, role, "", listOf(SubagentRun(role.id, trace, status, children)))
}

internal fun subagentCount(parent: AgentRole, blocks: List<TraceBlock>): Int = subagents(parent, blocks).size

private fun List<Subagent>.at(owner: String): List<Subagent> = if (owner.isBlank()) this else
    owner.split('/').chunked(2).fold(this) { children, path ->
        children.find { it.id == path[0] }?.runs?.find { it.id == path.getOrNull(1) }?.children.orEmpty()
    }

@Composable
internal fun SubagentAction(count: Int, hideWhenEmpty: Boolean = false, onClick: () -> Unit) {
    if (hideWhenEmpty && count == 0) return
    val colors = MaterialTheme.colorScheme
    IconButton(onClick = onClick, modifier = Modifier.testTag("subagents-action")) {
        BadgedBox(badge = {
            if (count > 0) {
                Badge(
                    Modifier.wrapContentSize(unbounded = true).testTag("subagents-count"),
                    containerColor = colors.secondary,
                    contentColor = colors.onSecondary,
                ) {
                    Text(
                        text = if (count > 99) "99+" else count.toString(),
                        color = colors.onSecondary,
                        style = LocalTextStyle.current.copy(textDirection = TextDirection.Ltr),
                        softWrap = false,
                        maxLines = 1,
                    )
                }
            }
        }) {
            Symbol("account_tree", stringResource(R.string.subagents))
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun AgentPanel(
    parent: AgentRole,
    blocks: List<TraceBlock>,
    displayAssets: DisplayAssets?,
    onClose: () -> Unit,
    active: Boolean = true,
    locked: Boolean = false,
    canSwitchPreset: Boolean = true,
    canExportTranscript: Boolean = false,
    showExportTranscript: Boolean = true,
    onExportTranscript: (String, String) -> Unit = { _, _ -> },
    onSettings: () -> Unit = {},
    onUpgrade: (() -> Unit)? = null,
    details: DetailsActions? = null,
    workerDetails: WorkerDetailsLoader? = null,
    library: @Composable (DrawerState) -> Unit = {},
    snackbarHost: @Composable () -> Unit = {},
    conversation: (@Composable (Modifier) -> Unit)? = null,
) {
    val workers by rememberUpdatedState(remember(parent, blocks) { subagents(parent, blocks) })
    val currentConversation by rememberUpdatedState(conversation)
    val currentAssets by rememberUpdatedState(displayAssets)
    val loadWorker by rememberUpdatedState(workerDetails)
    val exportTranscript by rememberUpdatedState(onExportTranscript)
    val exportEnabled by rememberUpdatedState(canExportTranscript)
    val fullScreen = conversation != null
    var workersRoot by rememberSaveable { mutableStateOf<String?>(null) }
    val navigation = key(workersRoot) { rememberNavController() }
    val entry by navigation.currentBackStackEntryAsState()
    val root = entry == null || navigation.previousBackStackEntry == null
    var runSelections by rememberSaveable { mutableStateOf(hashMapOf<String, String>()) }
    fun selectionKey(route: AgentPanelRoute.Trace) = route.owner + "/" + route.workerId
    fun selectedRun(worker: Subagent, route: AgentPanelRoute.Trace) =
        worker.runs.find { it.id == runSelections[selectionKey(route)] } ?: worker.latest
    val focus = LocalFocusManager.current
    val keyboard = LocalSoftwareKeyboardController.current
    fun openSubagents(owner: String = "", from: NavBackStackEntry? = null) {
        if (from == null) {
            if (!fullScreen || workersRoot != null) return
            workersRoot = owner
        } else if (!navigation.pushPage(AgentPanelRoute.Subagents(owner), from)) return
        focus.clearFocus()
        keyboard?.hide()
    }
    val drawer = rememberDrawerState(DrawerValue.Closed)
    val scope = rememberCoroutineScope()
    val workerMotion = rememberSurfaceDismissal()
    val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1f else 1f
    fun closeWorkers() = workerMotion.close { workersRoot = null }
    LaunchedEffect(workersRoot) { if (workersRoot != null) workerMotion.show() }
    val drawerShowing = drawer.coversPage
    var libraryMounted by remember { mutableStateOf(false) }
    SideEffect { if (drawerShowing) libraryMounted = true }
    LaunchedEffect(locked, canSwitchPreset) {
        if ((!locked || !canSwitchPreset) && drawerShowing) drawer.close()
    }
    val frame by rememberUpdatedState<AgentPanelPage>(
        { title, atRoot, back, actions, content ->
            AgentPanelFrame(topBar = {
                TopAppBar(title = { Text(title, Modifier.semantics { heading() }, maxLines = 1, overflow = TextOverflow.Ellipsis) },
                    navigationIcon = {
                        if (locked && atRoot) {
                            if (canSwitchPreset) IconButton(onClick = { scope.launch { drawer.open() } }) {
                                Symbol("menu", stringResource(R.string.open_menu))
                            }
                        } else IconButton(onClick = if (atRoot) onClose else back) {
                            Symbol("arrow_back", stringResource(R.string.back))
                        }
                    },
                    actions = {
                        actions()
                    })
            }, snackbarHost = snackbarHost) {
                Column(Modifier.fillMaxSize(), content = content)
            }
        }
    )
    val conversationPage: @Composable () -> Unit = {
        frame(stringResource(parent.label), true, onClose, {
            ToolbarActions(buildList {
                if (workers.isNotEmpty()) add(ToolbarAction(R.string.subagents, "account_tree", { openSubagents() }, primary = true,
                    button = { SubagentAction(workers.size) { openSubagents() } }))
                if (onUpgrade != null) add(ToolbarAction(R.string.preset_upgrade, "extension", onUpgrade, primary = true))
                if (details != null) add(details.toolbar)
                if (showExportTranscript) add(ToolbarAction(R.string.export_transcript, "share", { exportTranscript("", "") },
                    enabled = exportEnabled && canSwitchPreset))
                if (locked || parent == AgentRole.Preset) add(ToolbarAction(R.string.settings, "settings", onSettings, primary = true))
            })
        }) {
            currentConversation?.invoke(Modifier.weight(1f).fillMaxWidth())
        }
    }
    // The worker pages open over the editor, leaving its composer and scroll state attached.
    val body: @Composable (closeSheet: () -> Unit) -> Unit = { closeSheet ->
        val start = AgentPanelRoute.Subagents(workersRoot.orEmpty())
        val panelPage: AgentPanelPage =
            { title, atRoot, back, actions, content ->
                if (fullScreen) frame(title, atRoot, back, actions, content)
                else Column(Modifier.fillMaxSize().background(BottomSheetDefaults.ContainerColor)) {
                    SheetHeading(title, back.takeUnless { atRoot }, actions, closeSheet)
                    content()
                    snackbarHost()
                }
            }
        val currentPanelPage by rememberUpdatedState(panelPage)
        PageNavHost(navigation, start, Modifier.fillMaxSize(), backEnabled = active && !drawerShowing && !workerMotion.closing) {
            page<AgentPanelRoute.Subagents> { page ->
                val owner = page.toRoute<AgentPanelRoute.Subagents>().owner
                val children = workers.at(owner)
                currentPanelPage(stringResource(R.string.subagents), !fullScreen && owner.isEmpty(), {
                    if (fullScreen && navigation.currentBackStackEntry == page && navigation.previousBackStackEntry == null) closeWorkers()
                    else navigation.popPage(page)
                }, {}) {
                    LazyColumn(Modifier.weight(1f).fillMaxWidth()) {
                        if (children.isEmpty()) item {
                            Text(stringResource(R.string.ensemble_no_trace), Modifier.padding(16.dp))
                        }
                        items(children, key = { it.id }, contentType = { it.role }) { worker ->
                            ListItem(
                                content = {
                                    Text(
                                        worker.name.ifBlank { stringResource(worker.role.label) },
                                        maxLines = 1,
                                        overflow = TextOverflow.Ellipsis,
                                    )
                                },
                                supportingContent = if (worker.latest.status.isNotBlank()) {
                                    { Text(pluginRunStatus(worker.latest.status)) }
                                } else null,
                                leadingContent = { Symbol(worker.icon) },
                                trailingContent = { Symbol("chevron_right") },
                                colors = ListItemDefaults.colors(containerColor = Color.Transparent),
                                modifier = Modifier.testTag("plugin-agent:${worker.id}").clickable {
                                    navigation.pushPage(AgentPanelRoute.Trace(owner, worker.id), from = page)
                                },
                            )
                            HorizontalDivider(Modifier.padding(horizontal = 16.dp))
                        }
                    }
                }
            }
            page<AgentPanelRoute.Trace> { page ->
                val route = page.toRoute<AgentPanelRoute.Trace>()
                val worker = workers.at(route.owner).find { it.id == route.workerId }
                val run = worker?.let { selectedRun(it, route) }
                val workerInfo = if (worker != null && run != null)
                    workerActions(parent, worker, run, route, loadWorker) else null
                val title = worker?.let { it.name.ifBlank { stringResource(it.role.label) } } ?: stringResource(R.string.subagents)
                currentPanelPage(title, false, { navigation.popPage(page) }, {
                    if (worker != null && run != null) {
                        SubagentAction(run.children.size, hideWhenEmpty = true) {
                            openSubagents(listOf(route.owner, worker.id, run.id).filter(String::isNotBlank).joinToString("/"), from = page)
                        }
                        if (workerInfo != null) ConversationInfoButton(workerInfo.conversation)
                    }
                }) {
                    if (worker != null && run != null) {
                        SubagentTrace(worker, run, { selected ->
                            runSelections = HashMap(runSelections).apply { put(selectionKey(route), selected) }
                        }, currentAssets, showExportTranscript, exportEnabled, exportTranscript, workerInfo?.reply)
                    }
                }
            }
        }
    }
    if (!fullScreen) {
        FullSheetFrame(onClose, dismissOnBack = root) { close -> body(close) }
        return
    }
    val workersVisible = workersRoot != null
    val coversConversation by remember(workerMotion) { derivedStateOf { workerMotion.progress >= 1f } }
    SurfaceBackHandler(enabled = active && !drawerShowing && root && locked && !workersVisible) {}
    workerMotion.HandleBack(enabled = active && !drawerShowing && workersVisible && (root || workerMotion.closing)) {
        workersRoot = null
    }
    val page: @Composable () -> Unit = {
        Box(Modifier.fillMaxSize().clipToBounds()) {
            val editorInput = if (workersVisible) Modifier.pointerInput(Unit) {
                awaitPointerEventScope {
                    while (true) awaitPointerEvent(PointerEventPass.Initial).changes.forEach { it.consume() }
                }
            } else Modifier
            val editorSemantics = when {
                !workersVisible -> Modifier
                coversConversation -> Modifier.clearAndSetSemantics {}
                else -> Modifier.semantics { hideFromAccessibility() }
            }
            Box(editorInput.then(editorSemantics)) { conversationPage() }
            if (workersVisible) {
                Box(Modifier.fillMaxSize().graphicsLayer {
                    translationX = direction * size.width * (1f - workerMotion.progress)
                }.pointerInput(Unit) { awaitPointerEventScope { while (true) awaitPointerEvent() } }) {
                    body(::closeWorkers)
                }
            }
        }
    }
    if (parent == AgentRole.Preset) {
        // Submitting disables the drawer without reparenting the focused text field.
        MiniRPDrawer(
            modifier = Modifier.testTag("agent-page"), drawerState = drawer,
            gesturesEnabled = active && root && drawerShowing,
            drawerContent = {
                if (libraryMounted || drawerShowing) library(drawer)
                else ModalDrawerSheet(drawerState = drawer, modifier = Modifier.width(360.dp)) {}
            },
            content = page,
        )
    } else Box(Modifier.fillMaxSize().testTag("agent-page")) { page() }
}

@Composable
private fun AgentPanelFrame(
    topBar: @Composable () -> Unit,
    snackbarHost: @Composable () -> Unit,
    content: @Composable () -> Unit,
) {
    val footer = remember { mutableIntStateOf(0) }
    val bar = chatToolbarColors(onBackground = false)
    Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background)) {
        Column(Modifier.fillMaxSize()) {
            topBar()
            Box(Modifier.fillMaxWidth().weight(1f)
                .windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Horizontal))) {
                CompositionLocalProvider(
                    LocalTraceBarColors provides TraceBarColors(bar.containerColor, bar.titleContentColor),
                    LocalConversationFooter provides footer,
                ) { content() }
            }
        }
        val height = with(LocalDensity.current) { footer.intValue.toDp() }
        Box(Modifier.align(Alignment.BottomCenter).padding(bottom = height)
            .consumeWindowInsets(PaddingValues(bottom = height))
            .windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Bottom))
            .testTag("page-snackbar")) { snackbarHost() }
    }
}

@Composable
private fun SubagentTrace(
    worker: Subagent,
    run: SubagentRun,
    onSelectRun: (String) -> Unit,
    displayAssets: DisplayAssets?,
    showExportTranscript: Boolean,
    canExportTranscript: Boolean,
    onExportTranscript: (String, String) -> Unit,
    onReplyDetails: ((TraceBlock) -> Unit)?,
) {
    var choosingRun by remember { mutableStateOf(false) }
    val status = pluginRunStatus(run.status)
    val steps = remember(run) {
        if (run.status == "running") run.blocks
        else run.blocks.map { block ->
            if (block.running || block.streaming) block.copy(running = false, streaming = false)
            else block
        }
    }
    Column(Modifier.fillMaxSize().testTag("plugin-agent-trace")) {
        if (worker.runs.size > 1) {
            Box(Modifier.padding(horizontal = 16.dp)) {
                val currentNumber = worker.runs.indexOf(run) + 1
                OutlinedButton(onClick = { choosingRun = true }) {
                    Text(stringResource(R.string.plugin_run, currentNumber))
                    DisclosureChevron(choosingRun, size = 18)
                }
                DropdownMenu(choosingRun, { choosingRun = false }) {
                    worker.runs.indices.reversed().forEach { index ->
                        val option = worker.runs[index]
                        DropdownMenuItem(
                            text = { Text(stringResource(R.string.plugin_run, index + 1)) },
                            trailingIcon = { Text(pluginRunStatus(option.status)) },
                            onClick = {
                                onSelectRun(option.id)
                                choosingRun = false
                            },
                        )
                    }
                }
            }
        }
        if (worker.role == AgentRole.Plugin) Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
            Text(status, Modifier.weight(1f), style = MaterialTheme.typography.labelLarge)
            if (showExportTranscript) ExportTranscriptButton(
                onClick = { onExportTranscript(worker.name, run.id) },
                enabled = canExportTranscript && run.status != "running",
            )
        }
        key(run.id) {
            TraceLog(
                steps,
                expandThoughts = true,
                modifier = Modifier.weight(1f).fillMaxWidth(),
                displayAssets = displayAssets,
                expandActivity = true,
                onReplyDetails = onReplyDetails,
            )
        }
    }
}

@Composable
private fun pluginRunStatus(status: String): String = when (status) {
    "running" -> stringResource(R.string.running)
    "finished" -> stringResource(R.string.plugin_run_finished)
    "failed" -> stringResource(R.string.plugin_run_failed)
    "cancelled" -> stringResource(R.string.plugin_run_cancelled)
    "interrupted" -> stringResource(R.string.plugin_run_interrupted)
    "archived" -> stringResource(R.string.plugin_run_archived)
    else -> status
}
