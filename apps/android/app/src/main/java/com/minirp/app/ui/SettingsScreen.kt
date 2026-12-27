package com.minirp.app.ui

import android.app.NotificationManager
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.res.Resources
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import androidx.appcompat.app.AppCompatDelegate
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.selection.toggleable
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.core.os.LocaleListCompat
import androidx.lifecycle.compose.LifecycleResumeEffect
import com.minirp.app.R
import com.minirp.app.core.TurnProtection
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.xmlpull.v1.XmlPullParser

@Composable
internal fun largeSettingsText() = androidx.compose.ui.platform.LocalDensity.current.fontScale >= 1.4f

@Composable
internal fun SettingsRow(
    content: @Composable () -> Unit,
    modifier: Modifier = Modifier,
    leadingContent: (@Composable () -> Unit)? = null,
    supportingContent: (@Composable () -> Unit)? = null,
    trailingContent: (@Composable () -> Unit)? = null,
    colors: ListItemColors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
    enabled: Boolean = true,
    index: Int = 0,
    count: Int = 1,
) {
    val rowModifier = Modifier.padding(bottom = ListItemDefaults.SegmentedGap)
        .clip(ListItemDefaults.segmentedShapes(index, count).shape).then(modifier)
    // Keep the complete row clickable. Give long explanations the full width below the control.
    if (!largeSettingsText() || trailingContent == null) {
        ListItem(content = content, modifier = rowModifier, leadingContent = leadingContent,
            supportingContent = supportingContent, trailingContent = trailingContent, colors = colors, enabled = enabled)
        return
    }
    ListItem(modifier = rowModifier, colors = colors, enabled = enabled, supportingContent = supportingContent,
        content = {
            Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Box(Modifier.weight(1f)) { content() }
                trailingContent?.invoke()
            }
        })
}

@Composable
internal fun DeclaredSettingsScreen(
    items: List<PluginSetting>,
    state: ChatState,
    model: ChatViewModel,
    modifier: Modifier = Modifier,
    licenseIndex: Boolean = false,
    onPage: (AppRoute.PluginPage) -> Unit,
    onLink: (PluginSetting) -> Unit,
) {
    if (licenseIndex) {
        FadingLazyColumn(modifier.fillMaxSize()) {
            items(items, key = { it.listKey }, contentType = { it.type }) { setting ->
                Column {
                    ListItem(
                        content = { Text(SettingTitle(setting)) },
                        colors = ListItemDefaults.colors(containerColor = MaterialTheme.colorScheme.background),
                        modifier = Modifier.fillMaxWidth().clickable(role = Role.Button) {
                            onPage(AppRoute.PluginPage(setting.plugin, setting.key))
                        },
                    )
                    HorizontalDivider()
                }
            }
        }
        return
    }
    FadingLazyColumn(modifier.fillMaxSize().testTag("declared-settings-list"), contentPadding = PaddingValues(horizontal = 16.dp, vertical = 16.dp)) {
        declaredSettingsRows(items, state, model, onPage, onLink)
    }
}

internal fun LazyListScope.declaredSettingsRows(
    items: List<PluginSetting>,
    state: ChatState,
    model: ChatViewModel,
    onPage: (AppRoute.PluginPage) -> Unit,
    onLink: (PluginSetting) -> Unit,
    nested: Boolean = false,
) {
    val visible = items.filterNot { it.plugin == "base" &&
        (it.binding == "theme" || it.binding == "reading_speed" && !state.ensembleReadingAnimation) }
    val rowTypes = setOf("page", "link", "boolean", "choice", "text")
    for ((index, setting) in visible.withIndex()) {
        val start = (0 until index).lastOrNull { visible[it].type !in rowTypes }?.plus(1) ?: 0
        val end = (index + 1 until visible.size).firstOrNull { visible[it].type !in rowTypes } ?: visible.size
        if (setting.type == "group") {
            item(setting.listKey, contentType = setting.type) {
                if (!nested) HorizontalDivider(Modifier.padding(vertical = 8.dp))
                Row(
                    Modifier.padding(start = 16.dp, top = 8.dp, bottom = 6.dp),
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                    verticalAlignment = Alignment.CenterVertically,
                ) {
                    SettingIcon(setting, state, model)
                    Text(SettingTitle(setting), style = MaterialTheme.typography.titleSmall,
                        color = MaterialTheme.colorScheme.primary)
                }
            }
            declaredSettingsRows(setting.children, state, model, onPage, onLink, nested = true)
        } else {
            item(setting.listKey, contentType = setting.type) {
                SettingItem(setting, state, model, onPage, onLink, index - start, end - start)
            }
        }
    }
}

@Composable
private fun SettingItem(
    setting: PluginSetting,
    state: ChatState,
    model: ChatViewModel,
    open: (AppRoute.PluginPage) -> Unit,
    onLink: (PluginSetting) -> Unit,
    index: Int,
    count: Int,
) {
    val title = SettingTitle(setting)
    val leading: (@Composable () -> Unit)? =
        if (setting.icon.isBlank() && setting.iconAsset == null) null else ({ SettingIcon(setting, state, model) })
    val value =
        when (setting.binding) {
            "thoughts" -> state.expandThoughts
            "professional_mode" -> state.professionalMode
            "ensemble_reading_animation" -> state.ensembleReadingAnimation
            "fetch" -> state.fetchMode
            else -> setting.value
        }
    when (setting.type) {
        "slider" -> if (setting.plugin == "base" && setting.binding == "reading_speed") {
            ReadingSpeedSetting(state.readingSpeed, model::changeReadingSpeed)
        }
        "license-text" -> androidx.compose.foundation.text.selection.SelectionContainer {
            Text(setting.markdown, Modifier.padding(horizontal = 12.dp), style = MaterialTheme.typography.bodyMedium)
        }
        "markdown", "openui" -> {
            val isCard = setting.type == "openui"
            val inline = if (isCard) "" else setting.localizedMarkdown.ifBlank { setting.markdown }
            val asset = setting.assetUrl.takeIf { isCard || setting.localizedMarkdown.isBlank() }?.href.orEmpty()
            val content by
                produceState(inline, asset, inline, state.preset) {
                    if (asset.isNotBlank()) {
                        try {
                            this.value = model.plugins.markdown(asset)
                        } catch (cancelled: CancellationException) {
                            throw cancelled
                        } catch (failure: Exception) {
                            model.pluginFailure(failure)
                        }
                    }
                }
            if (isCard && content.isNotBlank()) {
                val pages = remember(state.preset, setting.plugin, asset) {
                    OpenUiPageCache(listOf("settings", state.preset, setting.plugin, asset))
                }
                val sourceLabel = stringResource(R.string.ffmpeg_source)
                val info = remember(sourceLabel) { org.json.JSONObject().put("appPlatform", "Android")
                    .put("appVersion", com.minirp.app.BuildConfig.VERSION_NAME)
                    .put("ffmpegSource", sourceLabel).toString() }
                OpenUiReply(TraceBlock(setting.listKey, openUi = content, openUiTitle = title, openUiState = info),
                    interactions = null, pages = pages)
            } else if (content.isNotEmpty()) Row(
                Modifier.padding(12.dp),
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                leading?.invoke()
                Box(Modifier.weight(1f)) { MessageMarkdown(content) }
            }
        }
        "page",
        "link" ->
            SegmentedListItem(
                onClick = {
                    if (setting.type == "page") open(AppRoute.PluginPage(setting.plugin, setting.key))
                    else onLink(setting)
                },
                modifier = Modifier.padding(bottom = ListItemDefaults.SegmentedGap),
                colors = ListItemDefaults.segmentedColors(containerColor = MaterialTheme.colorScheme.surfaceContainerHigh),
                shapes = ListItemDefaults.segmentedShapes(index, count),
                leadingContent = if (largeSettingsText()) null else leading,
                trailingContent = { Symbol("chevron_right") },
            ) { Text(title) }
        "boolean" ->
            SettingsRow(
                content = { Text(title) },
                index = index, count = count,
                leadingContent = leading,
                trailingContent = { Switch(value == true, onCheckedChange = null) },
                modifier = Modifier.toggleable(value == true, role = Role.Switch) { model.updateSetting(setting, it) },
            )
        "choice" -> {
            var choosing by remember { mutableStateOf(false) }
            // Android has no isolated browser profile; page fetching is API-only.
            val options = if (setting.binding == "fetch") setting.options.filter { it.value == "api" } else setting.options
            val active = options.firstOrNull { it.value == value }
            val selected = if (active == null) "" else SettingTitle(active)
            Box {
                SettingsRow(
                    content = { Text(title) },
                    index = index, count = count,
                    leadingContent = leading,
                    supportingContent = { if (selected.isNotEmpty()) Text(selected) },
                    trailingContent = { DisclosureChevron(choosing) },
                    modifier = Modifier.clickable { choosing = true },
                )
                DropdownMenu(choosing, { choosing = false }) {
                    options.forEach { option ->
                        DropdownMenuItem(
                            text = { Text(SettingTitle(option)) },
                            onClick = {
                                choosing = false
                                model.updateSetting(setting, option.value)
                            },
                        )
                    }
                }
            }
        }
        "text" -> {
            var editing by rememberSaveable { mutableStateOf(false) }
            val saved = value as? String ?: ""
            SettingsRow(
                content = { Text(title) },
                index = index, count = count,
                leadingContent = leading,
                supportingContent = {
                    if (saved.isNotBlank())
                        Text(saved, maxLines = 2, overflow = TextOverflow.Ellipsis)
                },
                trailingContent = { Symbol("chevron_right") },
                modifier = Modifier.clickable { editing = true },
            )
            if (editing) {
                var draft by rememberSaveable { mutableStateOf(saved) }
                AlertDialog(
                    onDismissRequest = { editing = false },
                    title = { Text(title) },
                    text = {
                        OutlinedTextField(
                            draft,
                            { draft = it.take(16000) },
                            Modifier.fillMaxWidth(),
                            singleLine = !setting.multiline,
                            minLines = if (setting.multiline) 5 else 1,
                            maxLines = if (setting.multiline) 12 else 1,
                        )
                    },
                    dismissButton = {
                        TextButton(onClick = { editing = false }) {
                            Text(stringResource(R.string.cancel))
                        }
                    },
                    confirmButton = {
                        Button(
                            onClick = {
                                model.updateSetting(setting, draft)
                                editing = false
                            }
                        ) {
                            Text(stringResource(R.string.save))
                        }
                    },
                )
            }
        }
    }
}

@Composable
private fun SettingIcon(setting: PluginSetting, state: ChatState, model: ChatViewModel) {
    val asset = setting.iconAsset?.href
    if (asset == null) {
        if (setting.icon.isNotBlank()) Symbol(setting.icon)
        return
    }
    val generation = state.installedPlugins.firstOrNull { it.id == setting.plugin }?.generation
    val bitmap by produceState<Bitmap?>(null, asset, generation, state.preset) {
        value = null
        try {
            val data = model.plugins.icon(asset)
            value = withContext(Dispatchers.Default) {
                val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
                BitmapFactory.decodeByteArray(data, 0, data.size, options)
                options.inJustDecodeBounds = false
                while (maxOf(options.outWidth, options.outHeight) / options.inSampleSize.coerceAtLeast(1) > 128) {
                    options.inSampleSize = options.inSampleSize.coerceAtLeast(1) * 2
                }
                BitmapFactory.decodeByteArray(data, 0, data.size, options)
            }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            // A dynamic or missing image does not prevent the setting from being used.
        }
    }
    val image = bitmap
    if (image == null) Symbol("extension")
    else Image(image.asImageBitmap(), contentDescription = null, modifier = Modifier.size(24.dp))
}

@Composable
internal fun SettingTitle(setting: PluginSetting): String =
    setting.localizedTitle.ifBlank { localTitle(setting.label, setting.localized(LocalConfiguration.current.locales[0])) }

@Composable
private fun SettingTitle(option: SettingOption): String =
    option.localizedTitle.ifBlank { localTitle(option.label, option.title) }

@Composable
private fun localTitle(label: String, fallback: String): String {
    val context = LocalContext.current
    val res =
        remember(label) {
            if (label.isBlank()) 0
            else context.resources.getIdentifier(label, "string", context.packageName)
        }
    return if (res == 0) fallback else stringResource(res)
}

internal class ActionsRouter(
    context: Context,
    navigate: (AppRoute) -> Unit,
    fallbackLanguage: () -> Unit,
) {
    private val handlers: Map<String, () -> Unit> =
        mapOf(
            "providers" to { navigate(AppRoute.Providers) },
            "models" to { navigate(AppRoute.Models) },
            "agents" to { navigate(AppRoute.Agents) },
            "research-services" to { navigate(AppRoute.Research) },
            "background-turns" to { navigate(AppRoute.BackgroundTurns) },
            "plugins" to { navigate(AppRoute.Plugins) },
            "language" to
                {
                    if (Build.VERSION.SDK_INT >= 33)
                        context.startActivity(
                            Intent(
                                Settings.ACTION_APP_LOCALE_SETTINGS,
                                Uri.parse("package:${context.packageName}"),
                            )
                        )
                    else fallbackLanguage()
                },
        )

    fun open(url: String): Boolean {
        val prefix =
            when {
                url.startsWith("minirp://hooks/minirp.app/") -> "minirp://hooks/minirp.app/"
                url.startsWith("minirp://actions/minirp.app/hooks/") ->
                    "minirp://actions/minirp.app/hooks/"
                url.startsWith("minichat://actions/minichat.app/hooks/") ->
                    "minichat://actions/minichat.app/hooks/"
                else -> return false
            }
        val handler = handlers[url.removePrefix(prefix)] ?: return false
        handler()
        return true
    }
}

internal fun appLanguageTags(resources: Resources): List<String> = buildList {
    resources.getXml(R.xml._generated_res_locale_config).use { config ->
        while (config.next() != XmlPullParser.END_DOCUMENT) {
            if (config.eventType == XmlPullParser.START_TAG && config.name == "locale") {
                config.getAttributeValue("http://schemas.android.com/apk/res/android", "name")?.let(::add)
            }
        }
    }
}

@Composable
internal fun LegacyLanguageSheet(close: () -> Unit) {
    FullSheet(stringResource(R.string.language), close) {
        val resources = LocalContext.current.resources
        val tags = remember(resources) { listOf("") + appLanguageTags(resources) }
        FadingLazyColumn {
            itemsIndexed(tags, key = { _, tag -> tag }, contentType = { _, _ -> "language" }) { index, tag ->
                SettingsRow(
                    index = index, count = tags.size,
                    content = {
                        Text(
                            if (tag.isEmpty()) stringResource(R.string.system_default)
                            else java.util.Locale.forLanguageTag(tag).let { it.getDisplayName(it) }
                        )
                    },
                    modifier =
                        Modifier.clickable {
                            AppCompatDelegate.setApplicationLocales(
                                LocaleListCompat.forLanguageTags(tag)
                            )
                            close()
                        },
                )
            }
        }
    }
}
