package com.minirp.app.ui

import com.minirp.app.data.AssetUrl

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.util.LruCache
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

internal class CharacterAvatars(
    private val preset: String,
    private val load: suspend (String, String, String) -> ByteArray,
) {
    private val images = AvatarImages<Pair<String, AssetUrl>>()

    suspend fun bitmap(character: String, url: AssetUrl): Bitmap? =
        images.bitmap(character to url) { load(preset, character, url.href) }
}

internal class ChatAvatars(private val load: suspend (String, String, String, String) -> ByteArray) {
    private val images = AvatarImages<Pair<BubbleTarget, String>>()

    suspend fun bitmap(preset: String, room: String, scene: String, url: String): Bitmap? {
        if (url.isBlank()) return null
        return images.bitmap(BubbleTarget(preset, room, scene) to url) { load(preset, room, scene, url) }
    }
}

private class AvatarImages<K : Any> {
    private val images = LruCache<K, Bitmap>(32)

    suspend fun bitmap(key: K, load: suspend () -> ByteArray): Bitmap? = withContext(Dispatchers.IO) {
        images.get(key)?.let { return@withContext it }
        val data = load()
        val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(data, 0, data.size, options)
        if (options.outWidth !in 1..8192 || options.outHeight !in 1..8192) return@withContext null
        options.inJustDecodeBounds = false
        options.inSampleSize = Integer.highestOneBit((maxOf(options.outHeight, options.outWidth) / 96).coerceAtLeast(1))
        BitmapFactory.decodeByteArray(data, 0, data.size, options)?.also { images.put(key, it) }
    }
}

@Composable
internal fun ThinkingAvatar(member: EnsembleActivity, url: AssetUrl?, images: CharacterAvatars?, ring: Color,
    size: androidx.compose.ui.unit.Dp = 22.dp) {
    val picture by keyAvatar(url.takeUnless { member.isEnvironment }, member.participant, images)
    NameAvatar(member.speaker, picture, size, "character-avatar:${member.participant}", ring, member.isEnvironment)
}

internal fun avatarInitial(name: String): String =
    name.trim().takeIf { it.isNotEmpty() }?.let { it.substring(0, it.offsetByCodePoints(0, 1)) }.orEmpty()

@Composable
internal fun NameAvatar(name: String, bitmap: Bitmap?, size: androidx.compose.ui.unit.Dp, imageTag: String,
    ring: Color? = null, environment: Boolean = false) {
    val colors = MaterialTheme.colorScheme
    Box(
        Modifier.size(size).clip(CircleShape).background(colors.secondaryContainer)
            .then(if (ring == null) Modifier else Modifier.border(1.5.dp, ring, CircleShape)),
        contentAlignment = Alignment.Center,
    ) {
        when {
            environment -> Symbol("language", size = 15)
            bitmap == null -> Text(avatarInitial(name), modifier = Modifier.clearAndSetSemantics {},
                style = if (size >= 72.dp) MaterialTheme.typography.headlineLarge else MaterialTheme.typography.labelSmall,
                color = colors.onSecondaryContainer, maxLines = 1)
            else -> Image(remember(bitmap) { bitmap.asImageBitmap() }, null,
                Modifier.fillMaxSize().testTag(imageTag), contentScale = ContentScale.Crop)
        }
    }
}

@Composable
private fun keyAvatar(url: AssetUrl?, character: String, images: CharacterAvatars?) =
    androidx.compose.runtime.key(url, character, images) {
        produceState<Bitmap?>(null) {
            if (url == null || images == null) return@produceState
            value = try { images.bitmap(character, url) }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { null }
        }
    }
