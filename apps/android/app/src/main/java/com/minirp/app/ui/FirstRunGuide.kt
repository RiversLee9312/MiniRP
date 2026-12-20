package com.minirp.app.ui

import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.navigation.NavBackStackEntry
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import com.minirp.app.R
import kotlinx.serialization.Serializable

internal enum class SetupStep { Welcome, Provider, Model, Media, Effort, Preferences }

@Serializable
internal data class SetupPage(private val stepName: String, private val tierId: String) {
    constructor(step: SetupStep, tier: AgentModelTier = AgentModelTier.Primary) : this(step.name, tier.id)

    val step: SetupStep get() = SetupStep.valueOf(stepName)
    val tier: AgentModelTier get() = AgentModelTier.entries.first { it.id == tierId }

    fun next(): SetupPage? = when (step) {
        SetupStep.Welcome -> SetupPage(SetupStep.Provider)
        SetupStep.Provider -> SetupPage(SetupStep.Model)
        SetupStep.Model -> AgentModelTier.entries.getOrNull(tier.ordinal + 1)?.let { SetupPage(SetupStep.Model, it) }
            ?: SetupPage(SetupStep.Media)
        SetupStep.Media -> SetupPage(SetupStep.Effort)
        SetupStep.Effort -> SetupPage(SetupStep.Preferences)
        SetupStep.Preferences -> null
    }
}

internal enum class SetupHelpTopic { Provider, Models, Web }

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
        val page = entry.toRoute<SetupPage>()
        val step = page.step
        val tier = page.tier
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
            contentWindowInsets = appSafeInsets,
            topBar = {
                TopAppBar(
                    windowInsets = appSafeInsets.only(WindowInsetsSides.Top + WindowInsetsSides.Horizontal),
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
                SetupFooter(step, enabled = provider != null && when (step) {
                    SetupStep.Model -> choice != null && catalog?.loading == false
                    SetupStep.Media -> true
                    else -> primary != null && (effortLevels != null || effortLoadFailed)
                }) {
                    val next = page.next()
                    if (next != null) navigation.pushPage(next)
                    else if (provider != null && primary != null) {
                        val (models, media) = setupAssignments(
                            provider.id, primary, effortLevels, effortReported, requestedEffort, ::choiceFor, ::mediaChoice,
                        )
                        authorizeBackgroundTurns?.invoke(backgroundReplies)
                        model.finishOnboarding(models, media, professionalMode)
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
                    SetupStep.Model -> setupModelItems(
                        tier, provider, catalog, choice, selections[tier.ordinal], modelSearch, { modelSearch = it },
                        select = { select(tier, it) }, addById = { editModelId(tier) }, refresh = { provider?.let(model::refreshModels) },
                    )
                    SetupStep.Media -> {
                        item { Text(stringResource(R.string.setup_media_detail)) }
                        item {
                            Column(verticalArrangement = Arrangement.spacedBy(ListItemDefaults.SegmentedGap)) {
                                SetupMediaRoles.forEachIndexed { index, role ->
                                    SegmentedListItem(onClick = { mediaPicker = role },
                                        shapes = ListItemDefaults.segmentedShapes(index, SetupMediaRoles.size),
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
                        item {
                            SettingsRow(content = { Text(stringResource(R.string.ensemble_reading_animation)) },
                                trailingContent = { Switch(state.ensembleReadingAnimation, onCheckedChange = null) },
                                modifier = Modifier.toggleable(state.ensembleReadingAnimation, role = Role.Switch,
                                    onValueChange = model::changeEnsembleReadingAnimation))
                        }
                        if (state.ensembleReadingAnimation) {
                            item { ReadingSpeedSetting(state.readingSpeed, model::changeReadingSpeed) }
                        }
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

@Composable
private fun SetupFooter(step: SetupStep, enabled: Boolean, advance: () -> Unit) {
    if (step == SetupStep.Welcome || step == SetupStep.Provider) return
    Surface(tonalElevation = 2.dp) {
        Box(
            Modifier.fillMaxWidth()
                .windowInsetsPadding(appSafeInsets.only(WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom))
                .padding(16.dp)
                .testTag("setup-footer"),
        ) {
            Button(enabled = enabled, onClick = advance, modifier = Modifier.fillMaxWidth()) {
                Text(stringResource(if (step == SetupStep.Preferences) R.string.setup_done else R.string.setup_next))
            }
        }
    }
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
