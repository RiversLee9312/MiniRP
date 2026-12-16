package com.minirp.app.ui

import android.content.ContentResolver
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.net.Uri
import android.os.Build
import android.util.Base64
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.Crossfade
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.testTag
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.minirp.app.R
import java.io.ByteArrayOutputStream
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal suspend fun encodeChatAvatar(resolver: ContentResolver, uri: Uri): JSONObject = withContext(Dispatchers.IO) {
    require(uri.scheme == ContentResolver.SCHEME_CONTENT)
    // Re-encode a bounded frame, without EXIF location or other source metadata.
    val bitmap = if (Build.VERSION.SDK_INT >= 28) {
        ImageDecoder.decodeBitmap(ImageDecoder.createSource(resolver, uri)) { decoder, info, _ ->
            decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
            val width = info.size.width
            val height = info.size.height
            val side = maxOf(width, height)
            if (side > 512) decoder.setTargetSize((width * 512L / side).toInt().coerceAtLeast(1),
                (height * 512L / side).toInt().coerceAtLeast(1))
        }
    } else {
        val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        resolver.openInputStream(uri)!!.use { BitmapFactory.decodeStream(it, null, options) }
        val side = maxOf(options.outWidth, options.outHeight)
        require(side > 0)
        options.inSampleSize = Integer.highestOneBit((side - 1) / 512).times(2).coerceAtLeast(1)
        options.inJustDecodeBounds = false
        requireNotNull(resolver.openInputStream(uri)!!.use { BitmapFactory.decodeStream(it, null, options) })
    }
    try {
        val bytes = ByteArrayOutputStream()
        check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, bytes))
        JSONObject().put("mime", "image/png").put("base64", Base64.encodeToString(bytes.toByteArray(), Base64.NO_WRAP))
    } finally {
        bitmap.recycle()
    }
}

@Composable
internal fun ChatAvatar(
    model: ChatViewModel, preset: String, room: String, scene: String, url: String, name: String,
    size: Dp = 32.dp,
) {
    val image = if (url.isBlank()) null else key(model, preset, room, scene, url) {
        produceState<Bitmap?>(null) {
            value = try { model.chatAvatars.bitmap(preset, room, scene, url) }
            catch (cancelled: CancellationException) { throw cancelled }
            catch (_: Exception) { null }
        }.value
    }
    NameAvatar(name, image, size, "chat-picture:${scene.ifEmpty { room }}")
}

@Composable
internal fun chatSettingsAction(model: ChatViewModel, state: ChatState, scene: EnsembleChat? = null): ToolbarAction? {
    if (state.chatId.isEmpty() || state.presetUpgradeRequired) return null
    val target = BubbleTarget(state.preset, state.chatId, scene?.id.orEmpty())
    var editing by rememberSaveable(target) { mutableStateOf<String?>(null) }
    val enabled = state.openingChat == null && !state.archiveBusy && !state.busy
    if (editing == target.tag) key(target) {
        ChatSettingsSheet(model, state, target, scene, enabled) { editing = null }
    }
    return ToolbarAction(R.string.chat_settings, "image", { editing = target.tag }, enabled = enabled)
}

@Composable
private fun ChatSettingsSheet(
    model: ChatViewModel, state: ChatState, target: BubbleTarget, scene: EnsembleChat?,
    enabled: Boolean, dismiss: () -> Unit,
) {
    val original = scene?.name ?: state.chatName
    val url = scene?.avatar ?: state.chatAvatar
    val editable = scene?.privateParticipant.isNullOrBlank()
    var name by rememberSaveable { mutableStateOf(original) }
    var selected by rememberSaveable { mutableStateOf<Uri?>(null) }
    var reset by rememberSaveable { mutableStateOf(false) }
    val picker = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { uri ->
        if (uri != null) {
            selected = uri
            reset = false
        }
    }
    val uri = selected
    val prepared = key(uri) {
        produceState<Result<Pair<JSONObject, Bitmap>>?>(null) {
            if (uri != null) value = try {
                val image = model.prepareChatAvatar(uri)
                val preview = withContext(Dispatchers.Default) {
                    val bytes = Base64.decode(image.getString("base64"), Base64.DEFAULT)
                    requireNotNull(BitmapFactory.decodeByteArray(bytes, 0, bytes.size))
                }
                Result.success(image to preview)
            } catch (cancelled: CancellationException) {
                throw cancelled
            } catch (error: Exception) {
                Result.failure(error)
            }
        }.value
    }
    val picture = prepared?.getOrNull()
    val changedName = name.trim().takeIf { editable && it != original }
    val invalid = changedName != null && (changedName.isEmpty() || changedName.any(Char::isISOControl))
    val dirty = changedName != null || reset || uri != null
    val room = scene == null && state.ensembleChats != null
    val limit = if (scene == null) 180 else 120
    val locale = LocalConfiguration.current.locales[0]
    val displayName = name.trim().ifBlank { stringResource(if (room) R.string.new_room else R.string.new_chat) }
    val density = androidx.compose.ui.platform.LocalDensity.current
    AppModalSheet(onDismiss = dismiss) { close ->
        CompositionLocalProvider(androidx.compose.ui.platform.LocalDensity provides density) {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState())) {
                SheetHeading(stringResource(R.string.chat_settings), null, {}, close)
                Column(
                    Modifier.fillMaxWidth().padding(horizontal = 20.dp).padding(top = 12.dp, bottom = 20.dp),
                    verticalArrangement = Arrangement.spacedBy(16.dp),
                ) {
                    Surface(shape = MaterialTheme.shapes.extraLarge, color = MaterialTheme.colorScheme.surfaceContainerHigh) {
                        Column(
                            Modifier.fillMaxWidth().padding(16.dp),
                            horizontalAlignment = Alignment.CenterHorizontally,
                            verticalArrangement = Arrangement.spacedBy(12.dp),
                        ) {
                            Crossfade(picture?.second to (reset || uri != null), label = "Chat avatar") { (image, draft) ->
                                if (draft) NameAvatar(displayName, image, 96.dp, "chat-avatar-preview")
                                else ChatAvatar(model, target.preset, target.room, target.scene, url, displayName, 96.dp)
                            }
                            if (uri != null && prepared == null) LinearProgressIndicator()
                            if (prepared?.isFailure == true) Text(stringResource(R.string.attachment_read_failed),
                                color = MaterialTheme.colorScheme.error)
                            FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally)) {
                                FilledTonalButton(onClick = {
                                    picker.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.ImageOnly))
                                }) {
                                    Symbol("image", size = 18)
                                    Spacer(Modifier.width(8.dp))
                                    Text(stringResource(R.string.chat_avatar_choose))
                                }
                                if (uri != null || (!reset && url.isNotBlank())) TextButton(onClick = {
                                    selected = null
                                    reset = url.isNotBlank()
                                }) { Text(stringResource(R.string.chat_avatar_reset)) }
                            }
                        }
                    }
                    OutlinedTextField(
                        value = name, onValueChange = { if (it.length <= limit) name = it },
                        modifier = Modifier.fillMaxWidth().testTag("chat-settings-name"),
                        label = { Text(stringResource(if (room) R.string.rename else R.string.chat_name)) },
                        readOnly = !editable, singleLine = true, isError = invalid,
                        supportingText = if (!editable) null else ({
                            Text(String.format(locale, "%d/%d", name.length, limit),
                                style = LocalTextStyle.current.copy(textDirection = TextDirection.Ltr))
                        }),
                        shape = MaterialTheme.shapes.large,
                    )
                    if (scene == null && state.assigned(AgentRole.World) != null &&
                        (room || state.blocks.any { it.user && it.role == AgentRole.Chat })) {
                        TextButton(enabled = enabled && !dirty, onClick = {
                            model.generateTitle(target)
                            close()
                        }) { Text(stringResource(R.string.generate_title)) }
                    }
                    FlowRow(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.End)) {
                        TextButton(onClick = close) { Text(stringResource(R.string.cancel)) }
                        Button(
                            enabled = enabled && dirty && !invalid && (uri == null || picture != null),
                            onClick = {
                                model.saveChatSettings(target, changedName, picture?.first, reset || uri != null)
                                close()
                            },
                        ) { Text(stringResource(R.string.save)) }
                    }
                }
            }
        }
    }
}
