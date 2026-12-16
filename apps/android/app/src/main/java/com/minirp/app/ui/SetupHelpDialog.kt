package com.minirp.app.ui

import android.app.LocaleManager
import android.content.ClipData
import android.content.Context
import android.content.res.Resources
import android.os.Build
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.clickable
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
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
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import java.util.Locale
import kotlinx.coroutines.launch

private const val MiniRPDocs = "https://github.com/RiversLee9312/MiniRP/blob/main/README.md"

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
    val preview = when (topic) {
        SetupHelpTopic.Provider -> stringResource(R.string.setup_provider_detail)
        SetupHelpTopic.Models -> topicPrompt
        SetupHelpTopic.Web -> stringResource(R.string.research_apis)
    }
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

    AppModalSheet(onDismiss = close, contentWindowInsets = { appSafeInsets }) { dismiss ->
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
                val labels = SetupHelpTopic.entries.map { option ->
                    stringResource(when (option) {
                        SetupHelpTopic.Provider -> R.string.providers
                        SetupHelpTopic.Models -> R.string.models
                        SetupHelpTopic.Web -> R.string.setup_help_web
                    })
                }
                val measurer = rememberTextMeasurer()
                val style = MaterialTheme.typography.labelLarge
                BoxWithConstraints(Modifier.fillMaxWidth()) {
                    val available = with(androidx.compose.ui.platform.LocalDensity.current) { (maxWidth / labels.size - 24.dp).roundToPx() }
                    if (labels.all { measurer.measure(it, style, softWrap = false).size.width <= available }) {
                        SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                            SetupHelpTopic.entries.forEachIndexed { index, option ->
                                SegmentedButton(
                                    selected = topic == option,
                                    onClick = { topic = option },
                                    shape = SegmentedButtonDefaults.itemShape(index, labels.size),
                                    icon = {},
                                ) { Text(labels[index], style = style) }
                            }
                        }
                    } else {
                        Surface(shape = MaterialTheme.shapes.extraLarge, color = MaterialTheme.colorScheme.surfaceContainerHigh) {
                            Column(Modifier.selectableGroup()) {
                                SetupHelpTopic.entries.forEachIndexed { index, option ->
                                    Row(
                                        Modifier.fillMaxWidth().heightIn(min = 48.dp)
                                            .selectable(topic == option, role = Role.RadioButton) { topic = option }
                                            .padding(horizontal = 16.dp, vertical = 8.dp),
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(12.dp),
                                    ) {
                                        RadioButton(selected = topic == option, onClick = null)
                                        Text(labels[index], style = style)
                                    }
                                }
                            }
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
                            Text(if (showPrompt) "$promptIntro\n\n$preview" else preview, Modifier.testTag("setup-prompt-preview"),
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
