package com.minirp.app.ui

import com.minirp.app.MiniRPWebViews
import com.minirp.app.MiniRPWebViews.Surface as WebSurface
import android.content.Context
import android.content.Intent
import android.graphics.RectF
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.view.MotionEvent
import android.view.View
import android.view.ViewGroup
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.FrameLayout
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.animation.core.*
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.webkit.WebViewAssetLoader
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import com.minirp.app.R
import java.io.ByteArrayInputStream
import java.io.InputStream
import java.util.Locale
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import org.json.JSONObject

data class OpenUiInteractions(
    val reply: (String, String, JSONObject) -> Boolean,
    val restore: (String) -> String,
    val save: (String, String) -> Unit,
    val hostAction: ((String, String) -> Boolean)? = null,
)

internal const val PresetHomeAction = "preset-home"
internal enum class PresetHomeResult { Available, SetupPending, Working, Unavailable }

@Composable
internal fun LoadingHighlight(modifier: Modifier) {
    val transition = rememberInfiniteTransition(label = "OpenUI loading")
    val phase = transition.animateFloat(-1f, 1.5f, infiniteRepeatable(tween(1500, easing = LinearEasing)), label = "Highlight")
    val color = MaterialTheme.colorScheme.onSurfaceVariant
    Box(modifier.drawBehind {
        val x = phase.value * size.width
        if (size.width > 0f) drawRoundRect(Brush.linearGradient(
            listOf(color.copy(alpha = .05f), color.copy(alpha = .14f), color.copy(alpha = .05f)),
            androidx.compose.ui.geometry.Offset(x, 0f), androidx.compose.ui.geometry.Offset(x + size.width * .65f, size.height * .15f)
        ), cornerRadius = androidx.compose.ui.geometry.CornerRadius(12.dp.toPx()))
    })
}

private const val openUiInlineLimit = 420
private const val openUiPreviewHeight = 144
private const val openUiOverflowViewportHeight = 560

@Composable
internal fun OpenUiReply(
    block: TraceBlock,
    interactions: OpenUiInteractions?,
    pages: OpenUiPageCache,
    displayAssets: DisplayAssets? = null,
    viewKey: String = block.id,
    toolPresentation: Boolean = false,
    toolHeader: (@Composable () -> Unit)? = null,
    fallback: (@Composable () -> Unit)? = null,
) {
    var expanded by rememberSaveable { mutableStateOf(false) }
    var measuredHeight by rememberSaveable { mutableIntStateOf(120) }
    val hasPreview = if (toolPresentation) measuredHeight > openUiInlineLimit else block.openUiCollapsed
    val inlineOverflow = !hasPreview && measuredHeight > 4096
    val toolRevision = block.openUiRevision.takeIf { toolPresentation }
    var loaded by remember(viewKey, toolRevision) { mutableStateOf(false) }
    var failed by remember(viewKey, toolRevision) { mutableStateOf(false) }
    val presetHome = block.openUiHostAction == PresetHomeAction
    val title = if (presetHome) stringResource(R.string.preset_return_home)
        else block.openUiTitle.ifBlank { stringResource(R.string.interactive_reply) }
    val renderedBlock = if (presetHome) {
        val detail = JSONObject.quote(stringResource(R.string.preset_return_home_detail))
        val label = JSONObject.quote(title)
        block.copy(openUi = """root = Col([Text($detail), Button($label, @ToAssistant("$PresetHomeAction"))])""")
    } else block
    val context = LocalContext.current
    val supported = remember { OpenUiPage.isSupported() }
    if (!supported) {
        if (fallback != null) fallback() else Text(stringResource(R.string.interactive_reply_unavailable))
        return
    }
    if (failed && fallback != null) {
        fallback()
        return
    }
    LaunchedEffect(viewKey, toolRevision, loaded, failed, block.streaming) {
        if (!block.streaming && !loaded && !failed) {
            delay(10_000)
            failed = true
        }
    }

    fun closeExpanded() {
        if (!expanded) return
        pages.park(openUiCacheKey(viewKey, toolPresentation))
        expanded = false
    }

    fun handleMessage(message: JSONObject) {
        val type = message.optString("type")
        if (hasPreview && !expanded && (type == "state" || type == "reply" || type == "link")) return
        when (type) {
            "height" -> measuredHeight = message.optInt("height", 120).coerceAtLeast(1)
            "rendered" -> {
                loaded = true
                failed = false
            }
            "error" -> {
                failed = true
                loaded = false
            }
            "state" ->
                message.optJSONObject("value")?.let {
                    interactions?.save?.invoke(block.id, it.toString())
                }
            "reply" -> {
                val text = message.optString("text").trim()
                if (presetHome) {
                    if (text == PresetHomeAction && interactions?.hostAction?.invoke(block.id, text) == true)
                        closeExpanded()
                    return
                }
                if (text.length !in 1..2000) return
                val data =
                    JSONObject()
                        .put("form", message.optJSONObject("form"))
                        .put("context", message.opt("context"))
                if (
                    data.toString().length <= 16384 &&
                        interactions?.reply?.invoke(block.id, text, data) == true
                ) {
                    closeExpanded()
                }
            }
            "link" -> {
                val url = message.optString("url")
                if (isDisplayAssetUrl(url)) {
                    displayAssets?.download(block.id, url)
                    return
                }
                val uri = Uri.parse(url)
                if (uri.scheme == "https" && !uri.host.isNullOrBlank() && uri.userInfo == null)
                    runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, uri)) }
            }
        }
    }

    toolHeader?.invoke()
    Surface(
        color = if (toolPresentation) MaterialTheme.colorScheme.surfaceContainerLow else Color.Transparent,
        shape = if (toolPresentation) MaterialTheme.shapes.large else androidx.compose.ui.graphics.RectangleShape,
        modifier = Modifier.fillMaxWidth(),
    ) {
        Column {
            Box(
                Modifier.fillMaxWidth()
                    .height((if (hasPreview) minOf(openUiPreviewHeight, measuredHeight) else if (inlineOverflow) openUiOverflowViewportHeight else measuredHeight).dp)
                    .testTag("open-ui-preview:$viewKey"),
                contentAlignment = Alignment.Center,
            ) {
                if (!expanded && !failed) {
                    OpenUiWebView(
                        renderedBlock,
                        interactions,
                        Modifier.matchParentSize().graphicsLayer { alpha = if (loaded) 1f else 0f }
                            .then(if (hasPreview) Modifier.progressiveScrollBlur({ false }, { loaded }) else Modifier)
                            .then(if (loaded) Modifier.testTag("open-ui-rendered:$viewKey") else Modifier),
                        inlineOverflow,
                        pages,
                        displayAssets,
                        viewKey,
                        toolPresentation,
                        previewOnly = hasPreview,
                        onMessage = ::handleMessage,
                    )
                    if (!loaded) LoadingHighlight(Modifier.matchParentSize())
                    if (hasPreview && loaded) {
                        Box(
                            Modifier.align(Alignment.BottomCenter).fillMaxWidth().height(24.dp)
                                .background(
                                    Brush.verticalGradient(
                                        listOf(Color.Transparent, MaterialTheme.colorScheme.surfaceContainerLow),
                                    )
                                ),
                        )
                    }
                }
                if (failed && !loaded)
                    Text(
                        stringResource(R.string.interactive_reply_unavailable),
                        Modifier.padding(12.dp),
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
            }
            if (hasPreview && !failed)
                TextButton(
                    onClick = { pages.park(openUiCacheKey(viewKey, toolPresentation)); expanded = true },
                    modifier = Modifier.align(Alignment.End).padding(horizontal = 6.dp),
                ) {
                    Text(stringResource(R.string.expand))
                }
        }
    }
    if (expanded && !failed)
        FullSheet(title, onDismiss = ::closeExpanded) {
            OpenUiWebView(
                renderedBlock,
                interactions,
                Modifier.weight(1f).fillMaxWidth().testTag("open-ui-expanded:$viewKey"),
                true,
                pages,
                displayAssets,
                viewKey,
                toolPresentation,
                onMessage = ::handleMessage,
            )
        }
}

@Composable
private fun OpenUiWebView(
    block: TraceBlock,
    interactions: OpenUiInteractions?,
    modifier: Modifier,
    expanded: Boolean,
    pages: OpenUiPageCache?,
    displayAssets: DisplayAssets?,
    viewKey: String,
    toolPresentation: Boolean,
    previewOnly: Boolean = false,
    onMessage: (JSONObject) -> Unit,
) {
    val dark = miniRPDarkTheme()
    val rtl = LocalLayoutDirection.current == LayoutDirection.Rtl
    val locale = LocalConfiguration.current.locales[0].toLanguageTag()
    val theme = MaterialTheme.colorScheme.openUiTheme().toString()
    val payload =
        remember(
            block.openUi,
            block.streaming,
            block.openUiState,
            block.openUiRevision,
            dark,
            rtl,
            locale,
            theme,
            expanded,
            previewOnly,
        ) {
            openUiPayload(
                block.openUi.orEmpty(), block.openUiState?.let(::JSONObject), block.openUiRevision,
                dark, rtl, locale, JSONObject(theme),
            )
                .put("streaming", block.streaming)
                .put("expanded", expanded)
                .put("readOnly", previewOnly)
                .toString()
        }
    AndroidView(
        factory = ::OpenUiSlot,
        modifier = modifier,
        update = { slot ->
            slot.setPreviewOnly(previewOnly)
            val page = slot.bind(viewKey, expanded, pages, toolPresentation, onMessage)
            page.previewOnly = previewOnly
            page.ownsVerticalScroll = expanded
            page.setMediaReader(if (toolPresentation) null
                else displayAssets?.let { assets -> { url -> assets.openMedia(block.id, url) } }
            )
            page.render(payload) {
                if (toolPresentation) null else interactions?.restore?.invoke(block.id)
            }
        },
        onReset = OpenUiSlot::unbind,
        onRelease = OpenUiSlot::unbind,
    )
}

private fun Color.rgb(): String = String.format(Locale.ROOT, "#%06x", toArgb() and 0xffffff)

internal fun ColorScheme.openUiTheme() =
    JSONObject()
        .put("foreground", surface.rgb())
        .put("textNeutralPrimary", onSurface.rgb())
        .put("textNeutralSecondary", onSurfaceVariant.rgb())
        .put("intelligentSurface", surfaceContainer.rgb())
        .put("intelligentSurfaceStrong", surfaceContainerHigh.rgb())
        .put("intelligentBorder", outlineVariant.rgb())
        .put("intelligentFocus", primary.rgb())
        .put("intelligentRangeThumb", primary.rgb())
        .put("intelligentChart1", primary.rgb())
        .put("intelligentChart2", secondary.rgb())
        .put("intelligentChart3", tertiary.rgb())

internal fun openUiPayload(
    program: String,
    state: JSONObject?,
    revision: Int,
    dark: Boolean,
    rtl: Boolean,
    locale: String,
    theme: JSONObject,
) = JSONObject()
    .put("program", program)
    .put("managedState", state)
    .put("managedRevision", revision)
    .put("dark", dark)
    .put("rtl", rtl)
    .put("locale", locale)
    .put("theme", theme)
