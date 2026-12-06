package com.minirp.app.ui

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
    private val images = LruCache<String, Bitmap>(32)

    suspend fun bitmap(character: String, url: String): Bitmap? = withContext(Dispatchers.IO) {
        images.get(url)?.let { return@withContext it }
        val data = load(preset, character, url)
        val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        BitmapFactory.decodeByteArray(data, 0, data.size, options)
        if (options.outWidth !in 1..8192 || options.outHeight !in 1..8192) return@withContext null
        options.inJustDecodeBounds = false
        options.inSampleSize = Integer.highestOneBit((maxOf(options.outHeight, options.outWidth) / 96).coerceAtLeast(1))
        BitmapFactory.decodeByteArray(data, 0, data.size, options)?.also { images.put(url, it) }
    }
}

@Composable
internal fun ThinkingAvatar(member: EnsembleActivity, url: String?, images: CharacterAvatars?, ring: Color,
    size: androidx.compose.ui.unit.Dp = 22.dp) {
    val picture by keyAvatar(url.takeUnless { member.isEnvironment }, member.participant, images)
    val colors = MaterialTheme.colorScheme
    Box(
        Modifier.size(size).clip(CircleShape).background(colors.secondaryContainer)
            .border(1.5.dp, ring, CircleShape),
        contentAlignment = Alignment.Center,
    ) {
        val bitmap = picture
        if (member.isEnvironment) {
            Symbol("language", size = 15)
        } else if (bitmap == null) {
            val name = member.speaker.trim()
            Text(name.takeIf { it.isNotEmpty() }?.let { it.substring(0, it.offsetByCodePoints(0, 1)) }.orEmpty(),
                modifier = Modifier.clearAndSetSemantics {}, style = MaterialTheme.typography.labelSmall,
                color = colors.onSecondaryContainer, maxLines = 1)
        } else {
            val image = remember(bitmap) { bitmap.asImageBitmap() }
            Image(image, null, Modifier.fillMaxSize().testTag("character-avatar:${member.participant}"),
                contentScale = ContentScale.Crop)
        }
    }
}

@Composable
private fun keyAvatar(url: String?, character: String, images: CharacterAvatars?) =
    androidx.compose.runtime.key(url, character, images) {
        produceState<Bitmap?>(null) {
            if (url == null || images == null) return@produceState
            value = try { images.bitmap(character, url) }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { null }
        }
    }
