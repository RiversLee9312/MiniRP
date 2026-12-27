package com.minirp.app.ui

import com.minirp.app.data.AssetUrl

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Canvas
import android.graphics.ColorSpace
import android.graphics.ImageDecoder
import android.graphics.Matrix
import android.graphics.Movie
import android.graphics.SurfaceTexture
import android.graphics.drawable.Animatable
import android.graphics.drawable.Drawable
import android.media.MediaMetadataRetriever
import android.media.MediaPlayer
import android.os.Build
import android.os.SystemClock
import android.util.LruCache
import android.view.Surface
import android.view.TextureView
import android.view.View
import android.widget.FrameLayout
import android.widget.ImageView
import androidx.compose.foundation.Image
import androidx.compose.foundation.layout.Box
import androidx.compose.material3.ColorScheme
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.blur
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.drawWithCache
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.blur.BlurRadiusSpec
import androidx.compose.ui.graphics.blur.BlurStop
import androidx.compose.ui.graphics.compositeOver
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.currentStateAsState
import java.io.File
import kotlin.math.roundToInt
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

data class PresetAppearance(
    val backgroundUrl: AssetUrl? = null,
    val blurBackground: Boolean = true,
    val themeColor: Int? = null,
    val characterAvatars: Map<String, AssetUrl> = emptyMap(),
)

internal data class PresetBackground(val file: File, val mime: String, val poster: Bitmap, val seedColor: Color?) {
    val animated = mime.startsWith("video/") || mime == "image/gif"
    private var sourceUsers = 0
    private var discarded = false

    @Synchronized fun retainSource() { sourceUsers++ }

    @Synchronized fun releaseSource() {
        sourceUsers--
        if (sourceUsers == 0 && discarded) file.delete()
    }

    @Synchronized fun discardSource() {
        discarded = true
        if (sourceUsers == 0) file.delete()
    }
}

internal data class PresetBackgroundKey(val preset: String, val url: AssetUrl, val generation: String, val frame: String)

internal class PresetBackgroundCache(
    private val directory: File,
    private val save: suspend (String, String, String, File) -> String,
) {
    private data class Entry(val background: PresetBackground, val bytes: Int)

    private val loadLock = Mutex()
    private var closed = false
    private val entries = object : LruCache<PresetBackgroundKey, Entry>(192 * 1024 * 1024) {
        override fun sizeOf(key: PresetBackgroundKey, value: Entry): Int = value.bytes

        override fun entryRemoved(evicted: Boolean, key: PresetBackgroundKey, oldValue: Entry, newValue: Entry?) {
            if (oldValue.background.animated) oldValue.background.discardSource()
        }
    }

    fun available(key: PresetBackgroundKey): PresetBackground? = (entries.get(key)
        ?: entries.snapshot().keys.lastOrNull { it.copy(frame = key.frame) == key }?.let(entries::get))?.background

    suspend fun load(key: PresetBackgroundKey): PresetBackground? = loadLock.withLock {
        entries.get(key)?.let { return@withLock it.background }
        withContext(Dispatchers.IO) {
            val source = File.createTempFile("preset-background-", ".media", directory)
            var retained = false
            try {
                val mime = save(key.preset, key.url.href, key.frame, source).lowercase()
                val background = decodePresetBackground(source, mime)
                val mediaBytes = if (background.animated) source.length().toInt() else 0
                // This weight caps decoded bitmap memory at 32 MiB within the shared budget.
                val bytes = background.poster.allocationByteCount * 6 + mediaBytes
                synchronized(this@PresetBackgroundCache) {
                    if (closed) return@withContext null
                    entries.put(key, Entry(background, bytes))
                    retained = background.animated
                }
                background
            } finally {
                if (!retained) source.delete()
            }
        }
    }

    @Synchronized fun close() {
        closed = true
        entries.evictAll()
    }
}

@Composable
internal fun rememberPresetBackground(model: ChatViewModel, state: ChatState): PresetBackground? {
    val url = state.appearance.backgroundUrl ?: return null
    if (state.preset.isEmpty()) return null
    val packageName = url.href.substringAfter("://assets/", "").substringBefore('/')
    val owner = state.installedPlugins.firstOrNull {
        it.presetId == state.preset && it.availableIn(state.preset) && it.packageName == packageName
    } ?: return null
    val size = LocalWindowInfo.current.containerSize
    val frame = when {
        size.width <= 0 || size.height <= 0 -> ""
        size.width * 10 >= size.height * 11 -> "landscape"
        size.height * 10 >= size.width * 11 -> "portrait"
        else -> "square"
    }
    val cache = model.presetBackgrounds
    val request = PresetBackgroundKey(state.preset, url, owner.generation, frame)
    var result by remember(cache, request) { mutableStateOf(cache.available(request)) }
    LaunchedEffect(cache, request) {
        try {
            cache.load(request)?.let { result = it }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            // A missing, disabled or undecodable Asset leaves the standard conversation surface visible.
        }
    }
    return result
}

internal fun decodePresetBackground(file: File, mime: String): PresetBackground {
    val poster = checkNotNull(if (mime.startsWith("video/")) videoPoster(file) else imagePoster(file))
    val scale = minOf(1f, 96f / maxOf(poster.width, poster.height))
    val sample = Bitmap.createScaledBitmap(
        poster, (poster.width * scale).roundToInt().coerceAtLeast(1),
        (poster.height * scale).roundToInt().coerceAtLeast(1), true,
    )
    val pixels = IntArray(sample.width * sample.height)
    sample.getPixels(pixels, 0, sample.width, 0, 0, sample.width, sample.height)
    if (sample !== poster) sample.recycle()
    return PresetBackground(file, mime, poster, accentFromPixels(pixels))
}

private const val hueBins = 24

internal fun accentFromPixels(pixels: IntArray): Color? {
    val bins = Array(hueBins) { FloatArray(4) }
    var visible = 0f
    for (pixel in pixels) {
        val alpha = (pixel ushr 24) / 255f
        visible += alpha
        val red = pixel ushr 16 and 255
        val green = pixel ushr 8 and 255
        val blue = pixel and 255
        val high = maxOf(red, green, blue)
        val range = high - minOf(red, green, blue)
        if (range < 12 || alpha == 0f) continue
        val hue = when (high) {
            red -> (green - blue).toFloat() / range
            green -> 2f + (blue - red).toFloat() / range
            else -> 4f + (red - green).toFloat() / range
        }
        val bin = bins[((hue * hueBins / 6).roundToInt() + hueBins) % hueBins]
        val weight = alpha * minOf(1f, range / 48f)
        bin[0] += weight
        bin[1] += red * weight
        bin[2] += green * weight
        bin[3] += blue * weight
    }
    var best = 0
    var score = 0f
    for (index in bins.indices) {
        if (bins[index][0] == 0f) continue
        val support = bins[index][0] * 2 + bins[(index + hueBins - 1) % hueBins][0] + bins[(index + 1) % hueBins][0]
        if (support > score) {
            best = index
            score = support
        }
    }
    val (weight, red, green, blue) = bins[best]
    if (score < visible * .08f || weight == 0f) return null
    return Color((red / weight).roundToInt(), (green / weight).roundToInt(), (blue / weight).roundToInt())
}

private const val MAX_POSTER_EDGE = 1600

private fun imagePoster(file: File): Bitmap? {
    if (Build.VERSION.SDK_INT >= 28) return ImageDecoder.decodeBitmap(ImageDecoder.createSource(file)) { decoder, info, _ ->
        decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
        decoder.setTargetColorSpace(ColorSpace.get(ColorSpace.Named.SRGB))
        val scale = maxOf(info.size.width, info.size.height).toFloat() / MAX_POSTER_EDGE
        if (scale > 1) decoder.setTargetSize(
            (info.size.width / scale).toInt().coerceAtLeast(1), (info.size.height / scale).toInt().coerceAtLeast(1),
        )
    }
    val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
    BitmapFactory.decodeFile(file.path, options)
    options.inJustDecodeBounds = false
    options.inSampleSize = 1
    while (maxOf(options.outWidth, options.outHeight) / options.inSampleSize > MAX_POSTER_EDGE) options.inSampleSize *= 2
    return BitmapFactory.decodeFile(file.path, options)
}

private fun videoPoster(file: File): Bitmap? {
    val video = MediaMetadataRetriever()
    try {
        video.setDataSource(file.path)
        val duration = video.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull() ?: 0
        val timeUs = duration.coerceIn(0, 2000) * 500
        return if (Build.VERSION.SDK_INT >= 27) {
            video.getScaledFrameAtTime(timeUs, MediaMetadataRetriever.OPTION_CLOSEST, MAX_POSTER_EDGE, MAX_POSTER_EDGE)
        } else video.getFrameAtTime(timeUs, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)
    } finally { video.release() }
}

private const val minimumScrimOpacity = 0.64f
private const val minimumTextContrast = 4.5f

internal fun backgroundScrim(colors: ColorScheme, dark: Boolean): Color {
    val foregrounds = listOf(colors.onSurface, colors.onSurfaceVariant, colors.primary, colors.error)
        .map { it.luminance() }
    fun hasContrast(background: Color): Boolean {
        val luminance = background.luminance()
        return foregrounds.all { foreground ->
            val contrast = (maxOf(foreground, luminance) + 0.05f) / (minOf(foreground, luminance) + 0.05f)
            contrast >= minimumTextContrast
        }
    }

    val neutral = if (dark) Color.Black else Color.White
    // Use the image color that gives the least contrast with the theme's text.
    val worstCaseImage = if (dark) Color.White else Color.Black
    val surfaceTint = lerp(neutral, colors.surface, 0.2f)
    val base = if (hasContrast(surfaceTint)) surfaceTint else neutral
    if (hasContrast(base.copy(alpha = minimumScrimOpacity).compositeOver(worstCaseImage))) {
        return base.copy(alpha = minimumScrimOpacity)
    }

    var low = minimumScrimOpacity
    var high = 1f
    repeat(10) {
        val opacity = (low + high) / 2
        if (hasContrast(base.copy(alpha = opacity).compositeOver(worstCaseImage))) high = opacity
        else low = opacity
    }
    return base.copy(alpha = high)
}

internal val LocalHomeWallpaperContrast = staticCompositionLocalOf<HomeWallpaperContrast?> { null }

internal val LocalBackdropMotionEnabled = staticCompositionLocalOf { true }

private fun Modifier.wallpaperHeading(height: Dp, tint: Color): Modifier {
    if (height <= 0.dp) return this
    val fade = height + 32.dp
    val protected = maxOf(height - 12.dp, height * .5f) / fade
    return drawWithCache {
        val end = fade.toPx()
        val brush = Brush.verticalGradient(0f to tint, protected to tint, 1f to Color.Transparent, endY = end)
        onDrawWithContent {
            drawContent()
            drawRect(brush, size = Size(size.width, minOf(size.height, end)))
        }
    }.blur {
        blurRadiusSpec = BlurRadiusSpec.linearGradient(
            start = DpOffset.Zero, end = DpOffset(0.dp, fade),
            stops = listOf(BlurStop(0f, 16.dp), BlurStop(protected, 13.dp), BlurStop(1f, 0.dp)),
        )
    }
}

@Composable
internal fun PresetBackdrop(
    background: PresetBackground?,
    conversation: Boolean,
    blur: Boolean,
    modifier: Modifier,
    contrast: HomeWallpaperContrast? = null,
    headingHeight: Dp = 0.dp,
) {
    if (background == null) return
    DisposableEffect(background) {
        if (background.animated) background.retainSource()
        onDispose { if (background.animated) background.releaseSource() }
    }
    val colors = MaterialTheme.colorScheme
    val dark = miniRPDarkTheme()
    val running = LocalLifecycleOwner.current.lifecycle.currentStateAsState().value.isAtLeast(Lifecycle.State.RESUMED) &&
        LocalBackdropMotionEnabled.current
    val treatment = when {
        contrast != null -> Modifier.homeWallpaperHalo(contrast)
            .then(sampleHomeWallpaper(background, contrast, colors.surface, running))
        conversation && blur -> backdropGlass(background, dark, running)
        conversation -> {
            val tint = backgroundScrim(colors, dark)
            Modifier.drawWithContent {
                drawContent()
                drawRect(tint)
            }
        }
        else -> Modifier
    }
    val headingTint = remember(colors, dark) { backgroundScrim(colors, dark) }
    Box(modifier.clipToBounds().testTag("preset-background").wallpaperHeading(headingHeight, headingTint).then(treatment)) {
        Image(
            remember(background) { background.poster.asImageBitmap() }, null,
            Modifier.matchParentSize(), contentScale = ContentScale.Crop,
        )
        key(background.file) {
            when {
                background.mime.startsWith("video/") ->
                    AndroidView(
                        factory = { context -> VideoBackground(context) },
                        modifier = Modifier.matchParentSize(),
                        onReset = null,
                        onRelease = VideoBackground::release,
                        update = { it.update(background.file, running) },
                    )
                background.mime == "image/gif" -> GifBackground(background.file, running, Modifier.matchParentSize())
            }
        }
    }
}

@Composable
private fun GifBackground(file: File, running: Boolean, modifier: Modifier) {
    if (Build.VERSION.SDK_INT < 28) {
        LegacyGifBackground(file, running, modifier)
        return
    }
    var image by remember(file) { mutableStateOf<Drawable?>(null) }
    LaunchedEffect(file) {
        image = withContext(Dispatchers.IO) {
            runCatching {
                ImageDecoder.decodeDrawable(ImageDecoder.createSource(file)) { decoder, info, _ ->
                    val scale = maxOf(info.size.width, info.size.height).toFloat() / MAX_POSTER_EDGE
                    if (scale > 1) decoder.setTargetSize(
                        (info.size.width / scale).toInt().coerceAtLeast(1), (info.size.height / scale).toInt().coerceAtLeast(1),
                    )
                }
            }.getOrNull()
        }
    }
    AndroidView(
        factory = { ImageView(it).apply { scaleType = ImageView.ScaleType.CENTER_CROP } },
        modifier = modifier,
        onReset = null,
        onRelease = { (it.drawable as? Animatable)?.stop(); it.setImageDrawable(null) },
        update = { view ->
            if (view.drawable !== image) {
                (view.drawable as? Animatable)?.stop()
                view.setImageDrawable(image)
                (image as? android.graphics.drawable.AnimatedImageDrawable)?.repeatCount =
                    android.graphics.drawable.AnimatedImageDrawable.REPEAT_INFINITE
            }
            (image as? Animatable)?.let { if (running) it.start() else it.stop() }
        },
    )
}

@Suppress("DEPRECATION")
@Composable
private fun LegacyGifBackground(file: File, running: Boolean, modifier: Modifier) {
    var movie by remember(file) { mutableStateOf<Movie?>(null) }
    LaunchedEffect(file) { movie = withContext(Dispatchers.IO) { Movie.decodeFile(file.path) } }
    AndroidView(factory = ::MovieBackground, modifier = modifier) {
        it.movie = movie
        it.running = running
        it.invalidate()
    }
}

@Suppress("DEPRECATION")
private class MovieBackground(context: Context) : View(context) {
    var movie: Movie? = null
    var running = false
    private var start = 0L

    override fun onDraw(canvas: Canvas) {
        val gif = movie ?: return
        if (gif.width() < 1 || gif.height() < 1) return
        val now = SystemClock.uptimeMillis()
        if (start == 0L) start = now
        gif.setTime(((now - start) % gif.duration().coerceAtLeast(1)).toInt())
        val scale = maxOf(width.toFloat() / gif.width(), height.toFloat() / gif.height())
        canvas.save()
        canvas.translate((width - gif.width() * scale) / 2, (height - gif.height() * scale) / 2)
        canvas.scale(scale, scale)
        gif.draw(canvas, 0f, 0f)
        canvas.restore()
        if (running) postInvalidateOnAnimation()
    }
}

private class VideoBackground(context: Context) : FrameLayout(context), TextureView.SurfaceTextureListener {
    private val texture = TextureView(context).apply {
        isOpaque = false
        surfaceTextureListener = this@VideoBackground
    }
    private var file: File? = null
    private var player: MediaPlayer? = null
    private var prepared = false
    private var running = false

    init { addView(texture, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.MATCH_PARENT)) }

    fun update(source: File, play: Boolean) {
        running = play
        if (file != source) {
            file = source
            release()
            texture.surfaceTexture?.takeIf { texture.isAvailable }?.let(::prepare)
        }
        updatePlayback()
    }

    private fun prepare(surface: SurfaceTexture) {
        val source = file ?: return
        val active = MediaPlayer()
        player = active
        try {
            active.setDataSource(source.path)
            val output = Surface(surface)
            try { active.setSurface(output) } finally { output.release() }
            active.setOnPreparedListener {
                if (player == it) {
                    prepared = true
                    it.isLooping = true
                    it.setVolume(0f, 0f)
                    fillTexture(it.videoWidth, it.videoHeight)
                    updatePlayback()
                }
            }
            active.setOnVideoSizeChangedListener { sourcePlayer, width, height ->
                if (player == sourcePlayer) fillTexture(width, height)
            }
            active.setOnErrorListener { failed, _, _ ->
                if (player == failed) release()
                true
            }
            active.prepareAsync()
        } catch (_: Exception) { release() }
    }

    private fun updatePlayback() {
        val active = player?.takeIf { prepared } ?: return
        if (running && !active.isPlaying) active.start()
        if (!running && active.isPlaying) active.pause()
    }

    private fun fillTexture(width: Int, height: Int) {
        if (width < 1 || height < 1 || texture.width < 1 || texture.height < 1) return
        val aspect = (width.toFloat() / height) / (texture.width.toFloat() / texture.height)
        texture.setTransform(Matrix().apply {
            setScale(maxOf(1f, aspect), maxOf(1f, 1f / aspect), texture.width / 2f, texture.height / 2f)
        })
    }

    fun release() {
        prepared = false
        player?.release()
        player = null
    }

    override fun onSurfaceTextureAvailable(surface: SurfaceTexture, width: Int, height: Int) = prepare(surface)
    override fun onSurfaceTextureSizeChanged(surface: SurfaceTexture, width: Int, height: Int) {
        player?.takeIf { prepared }?.let { fillTexture(it.videoWidth, it.videoHeight) }
    }
    override fun onSurfaceTextureDestroyed(surface: SurfaceTexture): Boolean { release(); return true }
    override fun onSurfaceTextureUpdated(surface: SurfaceTexture) = Unit
}
