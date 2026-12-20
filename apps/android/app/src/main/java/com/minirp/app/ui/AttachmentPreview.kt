package com.minirp.app.ui

import android.content.Intent
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Color
import android.graphics.pdf.PdfRenderer
import android.os.ParcelFileDescriptor
import android.provider.OpenableColumns
import android.system.Os
import android.system.OsConstants
import android.text.format.Formatter
import android.view.LayoutInflater
import android.widget.Toast
import androidx.annotation.OptIn
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Image
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.saveable.rememberSaveableStateHolder
import androidx.compose.ui.AbsoluteAlignment
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.painter.BitmapPainter
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.text
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.media3.common.MediaItem
import androidx.media3.common.AudioAttributes
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.ui.PlayerView
import coil3.request.ImageRequest
import com.minirp.app.R
import com.minirp.app.data.AttachmentFile
import java.io.File
import java.text.NumberFormat
import kotlin.math.roundToInt
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import me.saket.telephoto.zoomable.ZoomableContentLocation
import me.saket.telephoto.zoomable.coil3.ZoomableAsyncImage
import me.saket.telephoto.zoomable.rememberZoomableState
import me.saket.telephoto.zoomable.zoomable

@Composable
internal fun rememberAttachmentThumbnail(
    thumbnail: AttachmentThumbnail?,
    load: (suspend (AttachmentThumbnail) -> ByteArray)?,
): Bitmap? {
    if (thumbnail == null || load == null) return null
    val bitmap by produceState<Bitmap?>(null, thumbnail) {
        value = readPreview {
            val bytes = load(thumbnail)
            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, bounds)
            if (bounds.outWidth in 1..1280 && bounds.outHeight in 1..1280)
                BitmapFactory.decodeByteArray(bytes, 0, bytes.size)
            else null
        }.getOrNull()
    }
    return bitmap
}

@Composable
internal fun AttachmentPreviewDialog(file: AttachmentFile, origin: AttachmentOrigin?, close: () -> Unit) = key(file.uri) {
    val context = LocalContext.current
    val kind = file.previewKind
    val previewState = rememberSaveableStateHolder()
    fun openExternal() {
        runCatching {
            val intent = Intent(Intent.ACTION_VIEW).setDataAndType(file.openUri(context), file.mime)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            context.startActivity(intent)
        }.onFailure {
            Toast.makeText(context, R.string.attachment_preview_unavailable, Toast.LENGTH_SHORT).show()
        }
    }
    AttachmentPreviewSurface(origin, close) { dismiss ->
        PreviewHeader(file, dismiss, if (kind == AttachmentKind.Other) null else ::openExternal)
        Box(Modifier.weight(1f).fillMaxWidth().clipToBounds(), contentAlignment = Alignment.Center) {
            previewState.SaveableStateProvider(file.uri.toString()) {
                when (kind) {
                    AttachmentKind.Image -> ImagePreview(file)
                    AttachmentKind.Video, AttachmentKind.Audio -> MediaPreview(file)
                    AttachmentKind.Pdf -> PdfPreview(file)
                    AttachmentKind.Text -> TextPreview(file)
                    AttachmentKind.Other -> UnsupportedPreview(::openExternal)
                }
            }
        }
    }
}

@Composable
private fun PreviewHeader(file: AttachmentFile, close: () -> Unit, openExternal: (() -> Unit)?) {
    val context = LocalContext.current
    val size by produceState<String?>(null, file.uri) {
        value = readPreview {
            val bytes = if (file.uri.scheme == "file") {
                File(checkNotNull(file.uri.path)).takeIf { it.isFile }?.length()
            } else {
                context.contentResolver.query(file.uri, arrayOf(OpenableColumns.SIZE), null, null, null)?.use {
                    if (it.moveToFirst() && !it.isNull(0)) it.getLong(0) else null
                }
            }
            bytes?.takeIf { it >= 0 }?.let { Formatter.formatShortFileSize(context, it) }
        }.getOrNull()
    }
    Row(
        Modifier.fillMaxWidth().heightIn(min = 72.dp).padding(horizontal = 12.dp, vertical = 8.dp),
        horizontalArrangement = Arrangement.spacedBy(12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        FilledTonalIconButton(onClick = close, shapes = IconButtonDefaults.shapes(),
            colors = IconButtonDefaults.filledTonalIconButtonColors(
                containerColor = MaterialTheme.colorScheme.surfaceContainerHighest.copy(alpha = .80f),
                contentColor = MaterialTheme.colorScheme.onSurface)) {
            Symbol("close", stringResource(R.string.close))
        }
        Column(Modifier.weight(1f).semantics(mergeDescendants = true) { heading() }) {
            Text(file.name, Modifier.testTag("attachment-title"),
                style = MaterialTheme.typography.titleMedium.copy(textDirection = TextDirection.Content),
                maxLines = 2, overflow = TextOverflow.Ellipsis)
            val metadata = listOfNotNull(file.formatLabel, size).joinToString("  ·  ")
            if (metadata.isNotEmpty()) Text(metadata, style = MaterialTheme.typography.labelMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, overflow = TextOverflow.Ellipsis)
        }
        if (openExternal != null) {
            FilledIconButton(onClick = openExternal, shapes = IconButtonDefaults.shapes()) {
                Icon(painterResource(R.drawable.ic_attachment_open_in_new), stringResource(R.string.open_attachment_external))
            }
        }
    }
}

@Composable
private fun UnsupportedPreview(openExternal: () -> Unit) {
    Column(
        Modifier.widthIn(max = 440.dp).fillMaxWidth().verticalScroll(rememberScrollState())
            .padding(horizontal = 24.dp, vertical = 24.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Surface(Modifier.size(112.dp), color = MaterialTheme.colorScheme.secondaryContainer,
            shape = MaterialTheme.shapes.extraLarge) {
            Box(contentAlignment = Alignment.Center) { Symbol("browse", size = 48) }
        }
        Text(stringResource(R.string.attachment_preview_unavailable), textAlign = TextAlign.Center,
            style = MaterialTheme.typography.titleMedium)
        Button(onClick = openExternal) {
            Icon(painterResource(R.drawable.ic_attachment_open_in_new), null, Modifier.size(ButtonDefaults.IconSize))
            Spacer(Modifier.width(ButtonDefaults.IconSpacing))
            Text(stringResource(R.string.open_attachment_external), textAlign = TextAlign.Center)
        }
    }
}

@kotlin.OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun PreviewMessage(label: Int, loading: Boolean = false) {
    if (loading) {
        if (showPreviewProgress()) LoadingStatus(stringResource(label), Modifier.padding(20.dp))
        return
    }
    Column(
        Modifier.fillMaxWidth().wrapContentHeight().verticalScroll(rememberScrollState()).padding(20.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(12.dp),
    ) {
        Symbol("info", size = 32)
        Text(stringResource(label), style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center,
            color = MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

// Local attachments usually load before the dialog finishes opening.
@Composable
private fun showPreviewProgress(): Boolean {
    val show by produceState(false) {
        delay(150)
        value = true
    }
    return show
}

@Composable
private fun ImagePreview(file: AttachmentFile) {
    val context = LocalContext.current
    var failed by remember { mutableStateOf(false) }
    var loaded by remember { mutableStateOf(false) }
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        if (failed) PreviewMessage(R.string.attachment_read_failed)
        else {
            val request = remember(file.uri) {
                ImageRequest.Builder(context).data(file.uri)
                    .listener(onSuccess = { _, _ -> loaded = true }, onError = { _, _ -> failed = true }).build()
            }
            ZoomableAsyncImage(model = request, contentDescription = file.name, modifier = Modifier.fillMaxSize(),
                contentScale = ContentScale.Fit)
            if (!loaded) PreviewMessage(R.string.attachment_loading, loading = true)
        }
    }
}

@OptIn(UnstableApi::class)
@Composable
private fun MediaPreview(file: AttachmentFile) {
    val context = LocalContext.current
    val audioOnly = file.mime.startsWith("audio/")
    var failed by remember(file.uri) { mutableStateOf(false) }
    var prepared by remember(file.uri) { mutableStateOf(false) }
    var buffering by remember(file.uri) { mutableStateOf(false) }
    val player = remember(file.uri) {
        // Some hardware codecs advertise support but reject small video frames at configuration.
        ExoPlayer.Builder(context, DefaultRenderersFactory(context).setEnableDecoderFallback(true))
            .setAudioAttributes(AudioAttributes.DEFAULT, true)
            .setHandleAudioBecomingNoisy(true)
            .build()
    }
    DisposableEffect(player) {
        val listener = object : Player.Listener {
            override fun onPlayerError(error: PlaybackException) { failed = true }
            override fun onPlaybackStateChanged(playbackState: Int) {
                if (playbackState == Player.STATE_READY || playbackState == Player.STATE_ENDED) prepared = true
                buffering = playbackState == Player.STATE_BUFFERING && player.playWhenReady
            }
            override fun onPlayWhenReadyChanged(playWhenReady: Boolean, reason: Int) {
                buffering = player.playbackState == Player.STATE_BUFFERING && playWhenReady
            }
        }
        player.addListener(listener)
        player.setMediaItem(MediaItem.fromUri(file.uri))
        player.prepare()
        onDispose {
            player.removeListener(listener)
            player.release()
        }
    }
    LifecycleEventEffect(Lifecycle.Event.ON_STOP) { player.pause() }
    if (failed) PreviewMessage(R.string.attachment_read_failed)
    else if (!prepared) PreviewMessage(R.string.attachment_loading, loading = true)
    else if (audioOnly) Column(horizontalAlignment = Alignment.CenterHorizontally) {
        if (buffering && showPreviewProgress())
            LoadingStatus(stringResource(R.string.attachment_loading), Modifier.padding(12.dp), compact = true)
        AttachmentAudioControls(player)
    } else Box(Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        AndroidView(
            factory = { (LayoutInflater.from(it).inflate(R.layout.attachment_video_player, null) as PlayerView).apply {
                this.player = player
                setShowPreviousButton(false)
                setShowNextButton(false)
            } },
            modifier = Modifier.fillMaxSize().testTag("attachment-video"),
            onRelease = { it.player = null },
        )
        if (buffering && showPreviewProgress()) {
            Surface(Modifier.padding(16.dp).widthIn(max = 240.dp), shape = MaterialTheme.shapes.large) {
                LoadingStatus(stringResource(R.string.attachment_loading), Modifier.padding(16.dp), compact = true)
            }
        }
    }
}

private data class PreviewText(val text: String, val truncated: Boolean)

@Composable
private fun TextPreview(file: AttachmentFile) {
    val context = LocalContext.current
    val result by produceState<Result<PreviewText>?>(null, file.uri) {
        value = readPreview {
            checkNotNull(context.contentResolver.openInputStream(file.uri)).use { input ->
                val limit = 256 * 1024
                val bytes = ByteArray(limit + 1)
                var size = 0
                while (size < bytes.size) {
                    ensureActive()
                    val count = input.read(bytes, size, bytes.size - size)
                    if (count <= 0) break
                    size += count
                }
                val first = bytes[0].toInt() and 255
                val second = bytes[1].toInt() and 255
                val encoding = when {
                    first == 255 && second == 254 -> Charsets.UTF_16LE
                    first == 254 && second == 255 -> Charsets.UTF_16BE
                    else -> Charsets.UTF_8
                }
                PreviewText(String(bytes, 0, minOf(size, limit), encoding).removePrefix("\uFEFF"), size > limit)
            }
        }
    }
    val contents = result?.getOrNull()
    when {
        result == null -> PreviewMessage(R.string.attachment_loading, loading = true)
        contents == null -> PreviewMessage(R.string.attachment_read_failed)
        else -> SelectionContainer {
            val scroll = rememberScrollState()
            Column(Modifier.fillMaxSize().fadingScrollEdges(scroll, Orientation.Vertical)
                .verticalScroll(scroll).padding(horizontal = 24.dp, vertical = 20.dp),
                horizontalAlignment = Alignment.CenterHorizontally) {
                Text(contents.text, style = MaterialTheme.typography.bodyLarge.copy(textDirection = TextDirection.Content),
                    modifier = Modifier.widthIn(max = 680.dp).fillMaxWidth().testTag("attachment-text"))
                if (contents.truncated) Text(stringResource(R.string.attachment_preview_truncated),
                    color = MaterialTheme.colorScheme.onSurfaceVariant, modifier = Modifier.padding(top = 12.dp))
            }
        }
    }
}

private data class PreviewPage(val image: Bitmap, val index: Int, val pageCount: Int)

@Composable
private fun PdfPreview(file: AttachmentFile) {
    val context = LocalContext.current
    var index by rememberSaveable { mutableIntStateOf(0) }
    val requested = index
    val result by produceState<Result<PreviewPage>?>(null, file.uri, requested) {
        value = readPreview {
            suspend fun render(descriptor: ParcelFileDescriptor): PreviewPage {
                val pdf = try { PdfRenderer(descriptor) } catch (failure: Exception) {
                    descriptor.close()
                    throw failure
                }
                return pdf.use {
                    pdf.openPage(requested).use { page ->
                        val scale = 1800f / maxOf(page.width, page.height)
                        val bitmap = Bitmap.createBitmap((scale * page.width).roundToInt().coerceAtLeast(1),
                            (scale * page.height).roundToInt().coerceAtLeast(1), Bitmap.Config.ARGB_8888)
                        bitmap.eraseColor(Color.WHITE)
                        page.render(bitmap, null, null, PdfRenderer.Page.RENDER_MODE_FOR_DISPLAY)
                        PreviewPage(bitmap, requested, pdf.pageCount)
                    }
                }
            }
            val resolver = context.contentResolver
            val descriptor = checkNotNull(resolver.openFileDescriptor(file.uri, "r"))
            if (runCatching { Os.lseek(descriptor.fileDescriptor, 0, OsConstants.SEEK_CUR) }.isSuccess) {
                render(descriptor)
            } else {
                descriptor.close()
                val copy = File.createTempFile("attachment-pdf-", ".pdf", context.cacheDir)
                try {
                    checkNotNull(resolver.openInputStream(file.uri)).use { input ->
                        copy.outputStream().use { output ->
                            val buffer = ByteArray(32 * 1024)
                            while (true) {
                                ensureActive()
                                val count = input.read(buffer)
                                if (count < 0) break
                                output.write(buffer, 0, count)
                            }
                        }
                    }
                    render(ParcelFileDescriptor.open(copy, ParcelFileDescriptor.MODE_READ_ONLY))
                } finally { copy.delete() }
            }
        }
    }
    val page = result?.getOrNull()
    when {
        result == null -> PreviewMessage(R.string.attachment_loading, loading = true)
        page == null -> PreviewMessage(R.string.attachment_read_failed)
        else -> PdfPreviewLayout(page, requested == page.index, onPage = { index = it })
    }
}

@Composable
private fun PdfPreviewLayout(page: PreviewPage, ready: Boolean, onPage: (Int) -> Unit) {
    BoxWithConstraints(Modifier.fillMaxSize().testTag("attachment-pdf-layout")) {
        val window = LocalWindowInfo.current.containerSize
        val label = stringResource(R.string.preview_pdf_page, page.index + 1, page.pageCount)
        val previous = { onPage(page.index - 1) }
        val next = { onPage(page.index + 1) }
        val hasPrevious = ready && page.index > 0
        val hasNext = ready && page.index + 1 < page.pageCount
        when {
            page.pageCount < 2 -> PdfPageViewport(page, ready, Modifier.fillMaxSize())
            window.width > window.height && maxWidth >= 560.dp -> {
                val digits = page.pageCount.toString().length
                val railWidth = with(LocalDensity.current) { 12.sp.toDp() * digits + 16.dp }.coerceIn(56.dp, 88.dp)
                val gutter = railWidth + 24.dp
                // Center portrait pages in the safe area. Wide pages can use the entire left gutter.
                val fittedWidth = maxHeight * page.image.width.toFloat() / page.image.height
                val left = (maxWidth - gutter - fittedWidth).coerceIn(0.dp, gutter)
                PdfPageViewport(page, ready, Modifier.fillMaxSize().absolutePadding(left = left, right = gutter),
                    vertical = true)
                PdfPageRail(page, label, hasPrevious, hasNext, previous, next,
                    modifier = Modifier.align(AbsoluteAlignment.CenterRight).absolutePadding(right = 12.dp).width(railWidth))
            }
            else -> Column(Modifier.fillMaxSize(), horizontalAlignment = Alignment.CenterHorizontally) {
                PdfPageViewport(page, ready, Modifier.weight(1f).fillMaxWidth())
                PdfPageControls(label, hasPrevious, hasNext, previous, next)
            }
        }
    }
}

@Composable
private fun PdfPageViewport(page: PreviewPage, ready: Boolean, modifier: Modifier, vertical: Boolean = false) {
    Box(modifier.clipToBounds(), contentAlignment = Alignment.Center) {
        if (!ready) {
            if (showPreviewProgress()) LoadingStatus(stringResource(R.string.attachment_loading), Modifier.padding(16.dp), compact = true)
            return@Box
        }
        val motion = MaterialTheme.motionScheme
        val direction = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1 else 1
        AnimatedContent(page, transitionSpec = {
            val sign = if (targetState.index > initialState.index) 1 else -1
            val slide = if (vertical) slideInVertically(motion.fastSpatialSpec()) { sign * it / 12 }
                else slideInHorizontally(motion.fastSpatialSpec()) { direction * sign * it / 16 }
            (fadeIn(motion.fastEffectsSpec()) + slide) togetherWith
                fadeOut(motion.fastEffectsSpec())
        }, label = "PDF page") { displayed ->
            val painter = remember(displayed.image) { BitmapPainter(displayed.image.asImageBitmap()) }
            val zoom = rememberZoomableState().apply {
                setContentLocation(ZoomableContentLocation.scaledInsideAndCenterAligned(painter.intrinsicSize))
            }
            Image(painter, stringResource(R.string.preview_pdf_page, displayed.index + 1, displayed.pageCount),
                Modifier.fillMaxSize().zoomable(zoom), contentScale = ContentScale.Inside)
        }
    }
}

@Composable
private fun PdfPageRail(
    page: PreviewPage,
    label: String,
    hasPrevious: Boolean,
    hasNext: Boolean,
    previous: () -> Unit,
    next: () -> Unit,
    modifier: Modifier,
) {
    val scheme = MaterialTheme.colorScheme
    val locale = LocalConfiguration.current.locales[0]
    val numbers = remember(locale) { NumberFormat.getIntegerInstance(locale).apply { isGroupingUsed = false } }
    val current = numbers.format(page.index + 1)
    val total = numbers.format(page.pageCount)
    val buttonColors = IconButtonDefaults.filledTonalIconButtonColors(
        containerColor = scheme.primaryContainer,
        contentColor = scheme.onPrimaryContainer,
        disabledContainerColor = androidx.compose.ui.graphics.Color.Transparent,
    )
    Surface(modifier.testTag("attachment-pdf-rail"), shape = CircleShape,
        color = scheme.surfaceContainerHigh.copy(alpha = .94f), shadowElevation = 2.dp) {
        Column(Modifier.padding(4.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            FilledTonalIconButton(onClick = previous, enabled = hasPrevious, colors = buttonColors,
                modifier = Modifier.size(48.dp).testTag("attachment-pdf-previous"),
                shapes = IconButtonDefaults.shapes()) {
                Symbol("expand_less", stringResource(R.string.preview_previous))
            }
            BoxWithConstraints(Modifier.weight(1f, fill = false).fillMaxWidth().clearAndSetSemantics {
                text = AnnotatedString(label)
                liveRegion = LiveRegionMode.Polite
            }, contentAlignment = Alignment.Center) {
                val style = MaterialTheme.typography.titleMedium.copy(fontFeatureSettings = "tnum")
                if (maxHeight < 64.dp) {
                    Text("$current/$total", maxLines = 1, style = style.copy(textDirection = TextDirection.Ltr),
                        autoSize = TextAutoSize.StepBased(8.sp, 16.sp))
                } else {
                    Column(Modifier.padding(vertical = 4.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                        Text(current, Modifier.weight(1f, fill = false), maxLines = 1,
                            style = style, autoSize = TextAutoSize.StepBased(8.sp, 18.sp))
                        HorizontalDivider(Modifier.width(24.dp).padding(vertical = 4.dp), color = scheme.outlineVariant)
                        Text(total, Modifier.weight(1f, fill = false), maxLines = 1,
                            style = MaterialTheme.typography.labelMedium.copy(fontFeatureSettings = "tnum"),
                            color = scheme.onSurfaceVariant, autoSize = TextAutoSize.StepBased(8.sp, 13.sp))
                    }
                }
            }
            FilledTonalIconButton(onClick = next, enabled = hasNext, colors = buttonColors,
                modifier = Modifier.size(48.dp).testTag("attachment-pdf-next"),
                shapes = IconButtonDefaults.shapes()) {
                Symbol("expand_more", stringResource(R.string.preview_next))
            }
        }
    }
}

@Composable
private fun PdfPageControls(
    label: String,
    hasPrevious: Boolean,
    hasNext: Boolean,
    previous: () -> Unit,
    next: () -> Unit,
) {
    Surface(Modifier.padding(12.dp), shape = MaterialTheme.shapes.extraLarge,
        color = MaterialTheme.colorScheme.surfaceContainerHigh.copy(alpha = .86f), shadowElevation = 2.dp) {
        Row(Modifier.padding(4.dp), horizontalArrangement = Arrangement.spacedBy(8.dp),
            verticalAlignment = Alignment.CenterVertically) {
            FilledTonalIconButton(onClick = previous, enabled = hasPrevious, shapes = IconButtonDefaults.shapes()) {
                Symbol("chevron_left", stringResource(R.string.preview_previous))
            }
            Text(label, Modifier.weight(1f, fill = false).semantics { liveRegion = LiveRegionMode.Polite },
                style = MaterialTheme.typography.labelLarge, textAlign = TextAlign.Center)
            FilledTonalIconButton(onClick = next, enabled = hasNext, shapes = IconButtonDefaults.shapes()) {
                Symbol("chevron_right", stringResource(R.string.preview_next))
            }
        }
    }
}

private suspend fun <T> readPreview(block: suspend kotlinx.coroutines.CoroutineScope.() -> T): Result<T> =
    try { Result.success(withContext(Dispatchers.IO, block)) }
    catch (cancelled: CancellationException) { throw cancelled }
    catch (failure: Exception) { Result.failure(failure) }
