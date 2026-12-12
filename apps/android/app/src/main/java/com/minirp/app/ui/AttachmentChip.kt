package com.minirp.app.ui

import android.graphics.Bitmap
import android.webkit.MimeTypeMap
import androidx.compose.foundation.Image
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.isSpecified
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.LayoutCoordinates
import androidx.compose.ui.layout.boundsInWindow
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInWindow
import androidx.compose.ui.layout.positionOnScreen
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextDirection
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import coil3.compose.AsyncImage
import com.minirp.app.R
import com.minirp.app.data.AttachmentFile

internal enum class AttachmentKind(val symbol: String) {
    Image("image"), Video("play_arrow"), Audio("graphic_eq"), Pdf("auto_stories"), Text("browse"), Other("archive")
}

internal val AttachmentFile.previewKind: AttachmentKind
    get() = when {
        mime.startsWith("image/") -> AttachmentKind.Image
        mime.startsWith("video/") -> AttachmentKind.Video
        mime.startsWith("audio/") -> AttachmentKind.Audio
        mime == "application/pdf" -> AttachmentKind.Pdf
        mime.startsWith("text/") || mime == "application/json" || mime == "application/xml" -> AttachmentKind.Text
        else -> AttachmentKind.Other
    }

internal val AttachmentFile.formatLabel: String?
    get() = (MimeTypeMap.getSingleton().getExtensionFromMimeType(mime)
        ?: name.substringAfterLast('.', "").takeIf { it.length in 1..8 && it.all(Char::isLetterOrDigit) })?.uppercase()

// A lazy item can disappear or be reused while its dialog is still on screen.
internal class AttachmentOrigin {
    var coordinates: LayoutCoordinates? = null

    fun visibleBounds(): Rect? {
        val source = coordinates?.takeIf { it.isAttached } ?: return null
        val visible = source.boundsInWindow().takeUnless { it.isEmpty } ?: return null
        val screen = source.positionOnScreen().takeIf { it.isSpecified } ?: return null
        return visible.translate(screen - source.positionInWindow())
    }
}

@Composable
internal fun AttachmentChip(
    name: String,
    file: AttachmentFile?,
    open: (AttachmentOrigin) -> Unit,
    modifier: Modifier = Modifier,
    preview: Bitmap? = null,
    remove: (() -> Unit)? = null,
    enabled: Boolean = true,
) {
    val colors = MaterialTheme.colorScheme
    val origin = remember(file?.uri) { AttachmentOrigin() }
    DisposableEffect(origin) { onDispose { origin.coordinates = null } }
    Surface(modifier.onGloballyPositioned { origin.coordinates = it }, shape = MaterialTheme.shapes.large,
        color = if (remove != null) colors.surfaceContainerHigh else colors.surface) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Row(
                Modifier.widthIn(max = 240.dp).heightIn(min = 56.dp)
                    .clickable(enabled = enabled && file != null, onClickLabel = stringResource(R.string.preview_attachment, name),
                        role = Role.Button, onClick = { open(origin) })
                    .padding(start = 6.dp, end = if (remove != null) 4.dp else 14.dp, top = 6.dp, bottom = 6.dp),
                horizontalArrangement = Arrangement.spacedBy(10.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                AttachmentThumbnailTile(file, preview)
                Text(name, style = MaterialTheme.typography.labelLarge.copy(textDirection = TextDirection.Content),
                    maxLines = 1, overflow = TextOverflow.MiddleEllipsis)
            }
            if (remove != null) {
                IconButton(onClick = remove, enabled = enabled, shapes = IconButtonDefaults.shapes()) {
                    Symbol("close", stringResource(R.string.remove_attachment, name), size = 20)
                }
            }
        }
    }
}

@Composable
private fun AttachmentThumbnailTile(file: AttachmentFile?, preview: Bitmap?) {
    val kind = file?.previewKind ?: AttachmentKind.Other
    val colors = MaterialTheme.colorScheme
    val color = when (kind) {
        AttachmentKind.Audio, AttachmentKind.Video -> colors.tertiaryContainer
        AttachmentKind.Text, AttachmentKind.Pdf -> colors.primaryContainer
        else -> colors.secondaryContainer
    }
    var failed by remember(file?.uri) { mutableStateOf(false) }
    Surface(
        Modifier.size(44.dp),
        shape = if (kind == AttachmentKind.Audio && preview == null) CircleShape else MaterialTheme.shapes.medium,
        color = color,
    ) {
        Box(contentAlignment = Alignment.Center) {
            when {
                preview != null -> Image(preview.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop)
                file != null && kind == AttachmentKind.Image && !failed ->
                    AsyncImage(file.uri, null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop, onError = { failed = true })
                else -> Symbol(kind.symbol)
            }
        }
    }
}
