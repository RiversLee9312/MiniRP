package com.minirp.app.ui

import android.app.LocaleManager
import android.content.ClipData
import android.content.Context
import android.content.res.Resources
import android.os.Build
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.ClipEntry
import androidx.compose.ui.platform.LocalClipboard
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.navigation.NavBackStackEntry
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import com.minirp.app.R
import java.util.Locale
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable

@Serializable
private enum class SetupStep { Welcome, Provider, Model, Media, Effort, Preferences }

@Serializable
private data class SetupPage(val step: SetupStep, val tier: AgentModelTier = AgentModelTier.Primary)

internal enum class SetupHelpTopic { Provider, Models, Web }

private const val MiniRPDocs = "https://github.com/RiversLee9312/MiniRP/blob/main/README.md"
private const val MiniRPReleases = "https://github.com/RiversLee9312/MiniRP/releases/latest"

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun FirstRunGuide(state: ChatState, model: ChatViewModel, authorizeBackgroundTurns: ((Boolean) -> Unit)?) {
    val provider = state.providers.lastOrNull()
    val uriHandler = LocalUriHandler.current
    val navigation = rememberNavController()
    val destination by navigation.currentBackStackEntryAsState()
    val activeStep = destination?.toRoute<SetupPage>()?.step ?: SetupStep.Welcome
    var resumeSetup by rememberSaveable { mutableStateOf(provider != null) }
    fun open(step: SetupStep, tier: AgentModelTier = AgentModelTier.Primary) {
        navigation.pushPage(SetupPage(step, tier))
    }
    LaunchedEffect(destination) {
        if (destination != null && resumeSetup) {
            resumeSetup = false
            if (activeStep == SetupStep.Welcome) {
                open(SetupStep.Provider)
                open(SetupStep.Model)
            }
        }
    }
    var editing by rememberSaveable { mutableStateOf(false) }
    var help by rememberSaveable { mutableStateOf<SetupHelpTopic?>(null) }
    var selections by rememberSaveable(provider?.id) { mutableStateOf(ArrayList(AgentModelTier.entries.map { "" })) }
    var addByIdTier by rememberSaveable(provider?.id) { mutableStateOf<AgentModelTier?>(null) }
    val modelIdBack = rememberPopupBackState { addByIdTier = null }
    fun editModelId(tier: AgentModelTier?) {
        addByIdTier = tier
        modelIdBack.expanded = tier != null
    }
    SideEffect { modelIdBack.expanded = addByIdTier != null }
    var mediaPicker by rememberSaveable(provider?.id) { mutableStateOf<AgentRole?>(null) }
    var imageModelId by rememberSaveable(provider?.id) { mutableStateOf("") }
    var audioModelId by rememberSaveable(provider?.id) { mutableStateOf("") }
    var requestedEffort by rememberSaveable(provider?.id, selections[AgentModelTier.Primary.ordinal]) { mutableStateOf("") }
    var backgroundReplies by rememberSaveable { mutableStateOf(false) }
    var professionalMode by rememberSaveable { mutableStateOf(state.professionalMode) }
    val snackbars = remember { SnackbarHostState() }

    val catalog = state.modelCatalogs[provider?.id]
    fun select(tier: AgentModelTier, id: String) { selections = ArrayList(selections).apply { set(tier.ordinal, id) } }
    fun choiceFor(tier: AgentModelTier): Choice? = selections[tier.ordinal].trim().takeIf { it.isNotEmpty() }?.let { id ->
        catalog?.choices?.find { it.id == id } ?: Choice(id, id)
    }
    val mediaRoles = listOf(AgentRole.ImageDescription, AgentRole.AudioDescription)
    fun mediaChoice(role: AgentRole): Choice? = catalog?.choices?.firstOrNull {
        it.id == if (role == AgentRole.ImageDescription) imageModelId else audioModelId
    }
    val primary = choiceFor(AgentModelTier.Primary)
    val (effortLevels, effortLoadFailed, effortReported) = rememberThinkingEffortOptions(
        provider, primary.takeIf { activeStep == SetupStep.Effort || activeStep == SetupStep.Preferences },
        catalog?.loading == true, model::fetchModelEffortLevels,
    )

    LaunchedEffect(activeStep, provider?.id) {
        if ((activeStep == SetupStep.Model || activeStep == SetupStep.Effort) && provider != null && catalog == null)
            model.refreshModels(provider)
    }
    LaunchedEffect(state.error) {
        state.error?.let {
            snackbars.showSnackbar(it)
            model.clearError()
        }
    }

    val screen: @Composable (NavBackStackEntry) -> Unit = { entry ->
        val (step, tier) = entry.toRoute<SetupPage>()
        val choice = choiceFor(tier)
        var modelSearch by rememberSaveable(provider?.id, tier) { mutableStateOf("") }
        val title = when (step) {
            SetupStep.Welcome -> R.string.setup_welcome
            SetupStep.Provider -> R.string.setup_connect_provider
            SetupStep.Model -> tier.label
            SetupStep.Media -> R.string.setup_media_title
            SetupStep.Effort -> R.string.setup_effort_title
            SetupStep.Preferences -> R.string.settings
        }
        Scaffold(
            topBar = {
                TopAppBar(
                    title = {
                        Text(stringResource(title), Modifier.semantics { heading() }.testTag("setup-title"),
                            maxLines = 2, overflow = TextOverflow.Ellipsis)
                    },
                    navigationIcon = {
                        if (step != SetupStep.Welcome)
                            IconButton(onClick = { navigation.popPage(entry) }) { Symbol("arrow_back", stringResource(R.string.back)) }
                    },
                    actions = {
                        val helpTopic = when (step) {
                            SetupStep.Provider -> SetupHelpTopic.Provider
                            SetupStep.Model -> SetupHelpTopic.Models
                            else -> null
                        }
                        helpTopic?.let { topic -> HelpIconButton { help = topic } }
                    },
                )
            },
            bottomBar = {
                if (step in setOf(SetupStep.Model, SetupStep.Media, SetupStep.Effort, SetupStep.Preferences)) {
                    val choosingModel = step == SetupStep.Model
                    Surface(tonalElevation = 2.dp) {
                        Box(Modifier.fillMaxWidth()
                            .windowInsetsPadding(WindowInsets.safeDrawing.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom))
                            .padding(16.dp).testTag("setup-footer")) {
                            Button(
                                enabled = provider != null && when (step) {
                                    SetupStep.Model -> choice != null && catalog?.loading == false
                                    SetupStep.Media -> true
                                    else -> primary != null && (effortLevels != null || effortLoadFailed)
                                },
                                onClick = {
                                    if (choosingModel) {
                                        val next = AgentModelTier.entries.getOrNull(tier.ordinal + 1)
                                        if (next == null) open(SetupStep.Media) else open(SetupStep.Model, next)
                                    } else if (step == SetupStep.Media) open(SetupStep.Effort)
                                    else if (step == SetupStep.Effort) open(SetupStep.Preferences)
                                    else if (primary != null && provider != null) {
                                        val selected = requestedEffort.takeIf { it in effortLevels.orEmpty() }.orEmpty()
                                        val primaryModel = SavedModel(provider.id,
                                            primary.copy(effortLevels = effortLevels.takeIf { effortReported }), reasoningEffort = selected)
                                        val models = AgentModelTier.entries.mapNotNull { kind ->
                                            val candidate = choiceFor(kind) ?: return@mapNotNull null
                                            kind to if (candidate.id == primary.id) primaryModel else SavedModel(provider.id, candidate)
                                        }.toMap()
                                        val media = mediaRoles.associateWith { role ->
                                            mediaChoice(role)?.let { candidate ->
                                                models.values.firstOrNull { it.choice.id == candidate.id }
                                                    ?: SavedModel(provider.id, candidate)
                                            }
                                        }
                                        authorizeBackgroundTurns?.invoke(backgroundReplies)
                                        model.finishOnboarding(models, media, professionalMode)
                                    }
                                },
                                modifier = Modifier.fillMaxWidth(),
                            ) {
                                Text(stringResource(if (step == SetupStep.Preferences) R.string.setup_done else R.string.setup_next))
                            }
                        }
                    }
                }
            },
            snackbarHost = { SnackbarHost(snackbars) },
        ) { padding ->
            LazyColumn(
                Modifier.fillMaxSize().padding(padding).consumeWindowInsets(padding).imePadding().selectableGroup(),
                contentPadding = PaddingValues(24.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                when (step) {
                    SetupStep.Welcome -> {
                        item { Text(stringResource(R.string.setup_welcome_detail)) }
                        item {
                            Column {
                                Text(stringResource(R.string.setup_download_notice), style = MaterialTheme.typography.bodyMedium)
                                TextButton(onClick = { uriHandler.openUri(MiniRPReleases) }) {
                                    Text(stringResource(R.string.setup_official_download))
                                }
                            }
                        }
                        item {
                            Button(onClick = { open(SetupStep.Provider) }) {
                                Text(stringResource(R.string.setup_begin))
                            }
                        }
                    }
                    SetupStep.Provider -> {
                        item { Text(stringResource(R.string.setup_provider_detail)) }
                        item {
                            Surface(shape = MaterialTheme.shapes.large, color = MaterialTheme.colorScheme.tertiaryContainer) {
                                Row(Modifier.fillMaxWidth().padding(14.dp),
                                    horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                                    Symbol("info", size = 20)
                                    Text(stringResource(R.string.setup_per_request_warning),
                                        style = MaterialTheme.typography.bodyMedium)
                                }
                            }
                        }
                        item {
                            Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                                if (provider != null) {
                                    Text(provider.name, style = MaterialTheme.typography.titleMedium)
                                    Button(onClick = { open(SetupStep.Model) }) {
                                        Text(stringResource(R.string.setup_choose_model))
                                    }
                                }
                                OutlinedButton(onClick = { editing = true }) {
                                    Text(stringResource(if (provider == null) R.string.add_provider else R.string.edit_provider))
                                }
                            }
                        }
                    }
                    SetupStep.Model -> {
                        item {
                            Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                                val roles = AgentRole.entries.filter { it.modelTier == tier && it.descriptionKind == null }
                                if (roles.isNotEmpty()) Text(roles.map { stringResource(it.modelLabel) }.joinToString(" · "),
                                    style = MaterialTheme.typography.bodyMedium)
                                Text(provider?.name.orEmpty(), style = MaterialTheme.typography.bodyMedium,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                            }
                        }
                        if (catalog == null || catalog.loading) {
                            item {
                                LinearProgressIndicator(Modifier.fillMaxWidth())
                            }
                        } else if (catalog.choices.isEmpty()) {
                            item {
                                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                                    Text(
                                        stringResource(
                                            if (catalog.error == null) R.string.no_models else R.string.model_fetch_failed,
                                        ),
                                        style = MaterialTheme.typography.titleMedium,
                                    )
                                    Text(stringResource(R.string.setup_model_fallback))
                                    OutlinedTextField(
                                        value = selections[tier.ordinal],
                                        onValueChange = { select(tier, it) },
                                        label = { Text(stringResource(R.string.model_id)) },
                                        singleLine = true,
                                        modifier = Modifier.fillMaxWidth(),
                                    )
                                    if (provider != null)
                                        TextButton(onClick = { model.refreshModels(provider) }) {
                                            Text(stringResource(R.string.retry))
                                        }
                                }
                            }
                        } else {
                            item {
                                OutlinedTextField(
                                    value = modelSearch,
                                    onValueChange = { modelSearch = it },
                                    label = { Text(stringResource(R.string.search_models)) },
                                    singleLine = true,
                                    modifier = Modifier.fillMaxWidth(),
                                )
                                FlowRow {
                                    TextButton(onClick = { editModelId(tier) }) { Text(stringResource(R.string.add_model_by_id)) }
                                    TextButton(onClick = { provider?.let(model::refreshModels) }) { Text(stringResource(R.string.refresh_models)) }
                                }
                                if (catalog.error != null)
                                    Text(stringResource(R.string.model_fetch_failed), color = MaterialTheme.colorScheme.error)
                                if (choice != null && catalog.choices.none { it.id == choice.id }) {
                                    Text(choice.id, style = MaterialTheme.typography.bodyMedium)
                                }
                            }
                            items(
                                catalog.choices.filter { it.name.contains(modelSearch, true) || it.id.contains(modelSearch, true) },
                                key = { it.id },
                            ) { entry ->
                                val checked = choice?.id == entry.id
                                ListItem(
                                    content = { Text(entry.name) },
                                    supportingContent = if (entry.name != entry.id) { { Text(entry.id) } } else null,
                                    trailingContent = { RadioButton(selected = checked, onClick = null) },
                                    colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surfaceContainer),
                                    modifier = Modifier.selectable(checked, role = Role.RadioButton) {
                                        select(tier, entry.id)
                                    },
                                )
                            }
                        }
                    }
                    SetupStep.Media -> {
                        item { Text(stringResource(R.string.setup_media_detail)) }
                        item {
                            Column(verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
                                mediaRoles.forEachIndexed { index, role ->
                                    SegmentedListItem(onClick = { mediaPicker = role },
                                        shapes = ListItemDefaults.segmentedShapes(index, mediaRoles.size),
                                        supportingContent = { Text(mediaChoice(role)?.name ?: stringResource(R.string.media_description_off)) },
                                        leadingContent = { Symbol(if (role == AgentRole.ImageDescription) "image" else "graphic_eq", size = 20) },
                                        trailingContent = { Symbol("chevron_right") }) {
                                        Text(stringResource(role.modelLabel))
                                    }
                                }
                            }
                        }
                    }
                    SetupStep.Effort -> {
                        item { Text(stringResource(R.string.setup_effort_detail)) }
                        item {
                            ThinkingEffortField(effortLevels, requestedEffort, effortLoadFailed) { requestedEffort = it }
                        }
                        item { ReadingSpeedSetting(state.readingSpeed, model::changeReadingSpeed) }
                    }
                    SetupStep.Preferences -> {
                        item {
                            val backgroundAvailable = authorizeBackgroundTurns != null
                            Column(verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
                                if (backgroundAvailable) {
                                    SetupPreference(R.string.background_turns, R.string.background_turns_description,
                                        "schedule", backgroundReplies, 0, 2) { backgroundReplies = it }
                                }
                                SetupPreference(R.string.professional_mode, R.string.setup_professional_description,
                                    "tune", professionalMode, if (backgroundAvailable) 1 else 0,
                                    if (backgroundAvailable) 2 else 1) { professionalMode = it }
                            }
                        }
                    }
                }
            }
        }
    }
    val currentScreen by rememberUpdatedState(screen)
    PageNavHost(navigation, SetupPage(SetupStep.Welcome), Modifier.fillMaxSize()) {
        page<SetupPage> { entry -> currentScreen(entry) }
    }
    addByIdTier?.let { tier ->
        AddModelByIdDialog(onDismiss = { editModelId(null) }) { id ->
            select(tier, id)
            editModelId(null)
        }
    }
    if (editing) {
        val initial = remember(provider) { provider ?: ProviderConfig() }
        ProviderEditor(
            initial = initial,
            templates = state.catalog,
            onSave = {
                model.saveProvider(it)
                editing = false
                open(SetupStep.Model)
            },
            onDelete = null,
            onDismiss = { editing = false },
        )
    }
    mediaPicker?.let { role ->
        if (provider != null) {
            val selected = mediaChoice(role)?.let { SavedModel(provider.id, it) }
            val available = catalog?.choices.orEmpty().map { SavedModel(provider.id, it) }
            AssignmentSheet(role, state.copy(savedModels = available, assignments = selected?.let { mapOf(role to it) }.orEmpty(),
                modelAssignmentMode = AgentModelMode.Roles), onDismiss = { mediaPicker = null }, onChoose = { model ->
                    val id = model?.choice?.id.orEmpty()
                    if (role == AgentRole.ImageDescription) imageModelId = id else audioModelId = id
                    mediaPicker = null
                }, onManage = null)
        }
    }
    help?.let { topic -> SetupHelpDialog(topic) { help = null } }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun SetupPreference(title: Int, detail: Int, icon: String, checked: Boolean, position: Int, count: Int,
    onChange: (Boolean) -> Unit) {
    SegmentedListItem(
        modifier = Modifier.toggleable(checked, role = Role.Switch, onValueChange = onChange),
        shapes = ListItemDefaults.segmentedShapes(position, count),
        leadingContent = { Symbol(icon) },
        supportingContent = { Text(stringResource(detail)) },
        trailingContent = { Switch(checked, onCheckedChange = null) },
    ) { Text(stringResource(title)) }
}

private fun Locale.regionCode(): String =
    getUnicodeLocaleType("rg")?.removeSuffix("zzzz")?.uppercase(Locale.ROOT)
        ?.takeIf { it.length == 2 } ?: country

internal fun usesMainlandChina(appLocale: Locale, deviceLocale: Locale): Boolean {
    val region = deviceLocale.regionCode().ifBlank { appLocale.regionCode() }
    return if (region.isNotBlank()) region == "CN"
    else appLocale.language == "zh" && appLocale.script != "Hant"
}

internal fun Context.deviceLocale(): Locale =
    if (Build.VERSION.SDK_INT >= 33)
        getSystemService(LocaleManager::class.java)?.systemLocales?.get(0)
            ?: Resources.getSystem().configuration.locales[0]
    else Resources.getSystem().configuration.locales[0]

@OptIn(ExperimentalMaterial3Api::class)
@Composable
internal fun SetupHelpDialog(initialTopic: SetupHelpTopic = SetupHelpTopic.Provider, close: () -> Unit) {
    var topic by rememberSaveable(initialTopic) { mutableStateOf(initialTopic) }
    var showPrompt by rememberSaveable { mutableStateOf(false) }
    val clipboard = LocalClipboard.current
    val scope = rememberCoroutineScope()
    val context = LocalContext.current
    val locale = LocalConfiguration.current.locales[0]
    val deviceLocale = context.deviceLocale()
    val assistants = stringResource(
        if (usesMainlandChina(locale, deviceLocale)) R.string.setup_assistants_china
        else R.string.setup_assistants_global,
    )
    val language = locale.getDisplayName(locale)
    val region = deviceLocale.regionCode().ifBlank { locale.regionCode() }
        .ifBlank { stringResource(R.string.setup_unknown_region) }
    val promptIntro = stringResource(R.string.setup_help_intro, language, region, MiniRPDocs)
    val topicPrompt = stringResource(when (topic) {
        SetupHelpTopic.Provider -> R.string.setup_help_model_prompt
        SetupHelpTopic.Models -> R.string.setup_help_tier_prompt
        SetupHelpTopic.Web -> R.string.setup_help_web_prompt
    })
    val prompt = buildList {
        add(stringResource(R.string.setup_help_harness))
        add(promptIntro)
        add(topicPrompt)
        if (topic != SetupHelpTopic.Web) add(stringResource(R.string.setup_help_no_per_request_rp))
        add(stringResource(R.string.setup_help_research))
        add(stringResource(R.string.setup_help_coaching))
        add(stringResource(R.string.setup_help_privacy))
    }.joinToString("\n\n")
    val copy = stringResource(R.string.setup_copy_prompt)
    var copied by remember(topic) { mutableStateOf(false) }

    AppModalSheet(onDismiss = close, contentWindowInsets = { WindowInsets.safeDrawing }) { dismiss ->
        Column(
            Modifier.align(Alignment.CenterHorizontally).widthIn(max = 600.dp).fillMaxWidth().heightIn(max = 600.dp),
        ) {
            SheetHeading(stringResource(R.string.setup_help_title), onBack = null, actions = {}, close = dismiss,
                titleMaxLines = 2)
            Column(
                Modifier.fillMaxWidth().weight(1f, fill = false).verticalScroll(rememberScrollState())
                    .padding(horizontal = 20.dp, vertical = 12.dp),
                verticalArrangement = Arrangement.spacedBy(16.dp),
            ) {
                Text(stringResource(R.string.setup_help_detail, assistants), style = MaterialTheme.typography.bodyLarge,
                    color = MaterialTheme.colorScheme.onSurfaceVariant)
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                    SetupHelpTopic.entries.forEachIndexed { index, option ->
                        SegmentedButton(
                            selected = topic == option,
                            onClick = { topic = option },
                            shape = SegmentedButtonDefaults.itemShape(index, SetupHelpTopic.entries.size),
                            icon = {},
                        ) {
                            Text(stringResource(when (option) {
                                SetupHelpTopic.Provider -> R.string.providers
                                SetupHelpTopic.Models -> R.string.models
                                SetupHelpTopic.Web -> R.string.setup_help_web
                            }), maxLines = 2, overflow = TextOverflow.Ellipsis)
                        }
                    }
                }
                Surface(shape = MaterialTheme.shapes.extraLarge, color = MaterialTheme.colorScheme.surfaceContainerHigh) {
                    Column {
                        val actionLabel = stringResource(if (showPrompt) R.string.collapse else R.string.expand)
                        Row(
                            Modifier.fillMaxWidth().heightIn(min = 48.dp)
                                .clickable(role = Role.Button, onClickLabel = actionLabel) { showPrompt = !showPrompt }
                                .padding(horizontal = 16.dp, vertical = 12.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            Text(stringResource(R.string.setup_prompt_preview), Modifier.weight(1f),
                                style = MaterialTheme.typography.titleSmall)
                            DisclosureChevron(showPrompt, size = 18)
                        }
                        SelectionContainer(Modifier.padding(start = 16.dp, end = 16.dp, bottom = 16.dp)) {
                            Text(if (showPrompt) prompt else topicPrompt, Modifier.testTag("setup-prompt-preview"),
                                maxLines = if (showPrompt) Int.MAX_VALUE else 3, overflow = TextOverflow.Ellipsis,
                                style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurfaceVariant)
                        }
                    }
                }
            }
            HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)
            Button(
                onClick = {
                    scope.launch {
                        clipboard.setClipEntry(ClipEntry(ClipData.newPlainText(copy, prompt)))
                        copied = true
                    }
                },
                modifier = Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp).heightIn(min = 48.dp),
            ) {
                Symbol(if (copied) "check" else "content_copy", size = 18)
                Spacer(Modifier.width(8.dp))
                Text(if (copied) stringResource(R.string.copied) else copy,
                    Modifier.semantics { liveRegion = LiveRegionMode.Polite })
            }
        }
    }
}
