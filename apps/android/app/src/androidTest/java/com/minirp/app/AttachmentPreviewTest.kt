package com.minirp.app

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.pdf.PdfDocument
import android.net.Uri
import android.content.res.Configuration
import android.os.Build
import android.os.LocaleList
import android.view.KeyEvent
import android.view.View
import android.view.ViewGroup
import android.view.TextureView
import android.view.WindowManager
import androidx.compose.material3.MaterialExpressiveTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.Color as ComposeColor
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.ui.test.onAllNodesWithTag
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertHasClickAction
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.click
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.doubleClick
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.StateRestorationTester
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performSemanticsAction
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.test.swipeUp
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.text.style.ResolvedTextDirection
import androidx.navigationevent.DirectNavigationEventInput
import androidx.navigationevent.NavigationEvent
import androidx.navigationevent.findViewTreeNavigationEventDispatcherOwner
import androidx.core.view.WindowInsetsCompat
import androidx.core.graphics.ColorUtils
import androidx.core.view.ViewCompat
import androidx.media3.common.Player
import androidx.media3.ui.PlayerView
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.AgentMediaSampler
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentRole
import com.minirp.app.data.AttachmentFile
import com.minirp.app.data.AttachmentStore
import com.minirp.app.ui.AttachmentChip
import com.minirp.app.ui.AttachmentOrigin
import com.minirp.app.ui.AttachmentPreviewDialog
import com.minirp.app.ui.BranchDraft
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.TraceLog
import com.minirp.app.ui.appLanguageTags
import com.minirp.app.ui.decodeBlock
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.Locale
import java.util.UUID
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Rule
import org.junit.Test
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue

class AttachmentPreviewTest {
    private val motion = object : MotionDurationScale { override var scaleFactor = 1f }
    @get:Rule val compose = createComposeRule(effectContext = motion)
    private val context get() = InstrumentationRegistry.getInstrumentation().targetContext
    private fun snapshot(name: String) = compose.onNode(isDialog()).captureBottomBar("attachment-$name")

    @Test
    fun savedHeifAttachmentsRecoverTheirMimeFromTheFileName() {
        val store = AttachmentStore(context)
        val id = UUID.randomUUID().toString()
        assertEquals("image/heic", store.saved(id, "postcard.HEIC", "application/octet-stream")?.mime)
        assertEquals("image/heif", store.saved(id, "postcard.heif", "")?.mime)
        assertEquals("image/heif", store.saved(id, "postcard.heic", "image/heif")?.mime)
    }

    @Test
    fun convertsAnOwnerDeviceHeifFixtureThroughTheAndroidSampler() = runBlocking {
        val fixtureName = InstrumentationRegistry.getArguments().getString("heifFixture")
        assumeTrue(fixtureName?.matches(Regex("[a-zA-Z0-9_-]+\\.heic")) == true)
        val fixture = context.cacheDir.resolve(checkNotNull(fixtureName))
        val staged = context.cacheDir.resolve("heif-test-" + UUID.randomUUID()).apply { mkdir() }
        try {
            val source = fixture.copyTo(staged.resolve("asset-source-input"))
            val output = staged.resolve("asset-sample-output")
            val metadata = AgentMediaSampler.sample(staged, JSONObject()
                .put("source", source.name).put("output", output.name)
                .put("mode", "image_metadata").put("mime", "image/heic"), context)
            val encoded = AgentMediaSampler.sample(staged, JSONObject()
                .put("source", source.name).put("output", output.name)
                .put("mode", "image_encode").put("mime", "image/heic").put("format", "jpeg"), context)
            assertEquals("image/jpeg", encoded.optString("mime"))
            val bitmap = checkNotNull(android.graphics.BitmapFactory.decodeFile(output.path))
            try {
                assertEquals(metadata.getInt("width"), bitmap.width)
                assertEquals(metadata.getInt("height"), bitmap.height)
            } finally { bitmap.recycle() }
            assertTrue(fixture.readBytes().contentEquals(source.readBytes()))
        } finally { staged.deleteRecursively() }
    }

    private fun snapshotWindow(name: String) {
        if (InstrumentationRegistry.getArguments().getString("captureBottomBars") != "true") return
        val view = (compose.onNode(isDialog()).fetchSemanticsNode().root as ViewRootForTest).view
        compose.waitUntil(5_000) { view.hasWindowFocus() }
        val automation = InstrumentationRegistry.getInstrumentation().uiAutomation
        val bitmap = checkNotNull(automation.takeScreenshot())
        try {
            val directory = context.cacheDir.resolve("bottom-bars").apply { mkdirs() }
            directory.resolve("attachment-$name.png").outputStream().use {
                check(bitmap.compress(Bitmap.CompressFormat.PNG, 100, it))
            }
        } finally { bitmap.recycle() }
    }

    private fun assertFullscreen() {
        compose.waitForIdle()
        val preview = compose.onNodeWithTag("attachment-preview").fetchSemanticsNode()
        val bounds = preview.boundsInRoot
        val content = compose.onNodeWithTag("preview-safe-content", useUnmergedTree = true).fetchSemanticsNode().boundsInRoot
        val view = (preview.root as ViewRootForTest).view
        val close = compose.onNodeWithContentDescription(context.getString(R.string.close))
            .assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        compose.runOnIdle {
            assertEquals(0f, bounds.left, 1f)
            assertEquals(0f, bounds.top, 1f)
            assertEquals(view.rootView.width.toFloat(), bounds.right, 1f)
            assertEquals(view.rootView.height.toFloat(), bounds.bottom, 1f)
            if (Build.VERSION.SDK_INT >= 30) {
                val window = view.context.getSystemService(WindowManager::class.java).currentWindowMetrics.bounds
                val location = IntArray(2)
                view.getLocationOnScreen(location)
                assertEquals(window.left, location[0])
                assertEquals(window.top, location[1])
                assertEquals(window.right, location[0] + bounds.right.toInt())
                assertEquals(window.bottom, location[1] + bounds.bottom.toInt())
            }
            val bars = checkNotNull(ViewCompat.getRootWindowInsets(view))
                .getInsets(WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout() or
                    WindowInsetsCompat.Type.mandatorySystemGestures() or WindowInsetsCompat.Type.ime())
            assertTrue(content.top >= bars.top && content.bottom <= bounds.bottom - bars.bottom)
            assertTrue(content.left >= bars.left && content.right <= bounds.right - bars.right)
            assertTrue(close.top >= bars.top && close.left >= bars.left && close.right <= bounds.right - bars.right)
        }
    }

    private fun assertTitleContrast() {
        val image = compose.onNodeWithTag("attachment-title", useUnmergedTree = true).captureToImage().asAndroidBitmap()
        val samples = buildList {
            for (y in 0 until image.height step 3) for (x in 0 until image.width step 3) {
                add(ColorUtils.calculateLuminance(image.getPixel(x, y)))
            }
        }.sorted()
        // Ignore isolated anti-aliasing pixels. The remaining ink and glass should have readable contrast.
        val contrast = (samples[samples.size * 99 / 100] + .05) / (samples[samples.size / 100] + .05)
        assertTrue("Title contrast was $contrast", contrast >= 4.5)
    }

    @Test
    fun savedConversationShowsPreviewForLegacyTextAttachment() {
        val id = UUID.randomUUID().toString().replace("-", "").take(12)
        val file = file(id).apply { writeText("Text from the saved attachment.") }
        try {
            val row = decodeBlock(JSONObject().put("id", "attachment-fixture").put("kind", "user")
                .put("attachments", JSONArray().put(JSONObject().put("id", id).put("name", "Field notes.txt"))))
            compose.setContent {
                MaterialExpressiveTheme { TraceLog(listOf(row), false, Modifier.fillMaxSize()) }
            }
            compose.onNodeWithText("Field notes.txt").performClick()
            compose.waitUntil(8_000) {
                compose.onNodeWithTag("attachment-text").isDisplayed()
            }
            compose.onNodeWithText("Text from the saved attachment.").assertIsDisplayed()
            assertFullscreen()
            compose.onNodeWithContentDescription(context.getString(R.string.open_attachment_external)).assertIsEnabled()
            snapshot("text")
            InstrumentationRegistry.getInstrumentation().sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)
            compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
            compose.onNodeWithText("Field notes.txt").assertIsDisplayed()
        } finally { file.delete() }
    }

    @Test
    fun draftImageOpensBeforeSendAndCanStillBeRemovedSeparately() {
        val id = UUID.randomUUID().toString()
        val file = file(id)
        val image = Bitmap.createBitmap(640, 960, Bitmap.Config.ARGB_8888)
        image.eraseColor(Color.rgb(55, 97, 144))
        Canvas(image).apply {
            val paint = Paint(Paint.ANTI_ALIAS_FLAG)
            paint.color = Color.rgb(245, 205, 134)
            drawCircle(410f, 380f, 148f, paint)
            paint.color = Color.rgb(27, 65, 96)
            drawCircle(90f, 960f, 530f, paint)
            paint.color = Color.rgb(17, 41, 57)
            drawCircle(640f, 1060f, 524f, paint)
        }
        file.outputStream().use { image.compress(Bitmap.CompressFormat.PNG, 100, it) }
        image.recycle()
        try {
            val metadata = JSONObject().put("id", id).put("name", "Reference.png").put("mime", "image/png")
            val draft = BranchDraft("", mapOf("saved-attachment:" + id to metadata), null)
            compose.setContent {
                MaterialExpressiveTheme {
                    AgentConversation(ChatState(ready = true, chatId = "fixture", branchDraft = draft),
                        AgentRole.Chat, onCancel = {}, onSend = { error("Preview should not send the draft") }, onModels = {})
                }
            }
            compose.waitUntil(8_000) { compose.onNodeWithText("Reference.png").isDisplayed() }
            val strip = compose.onNodeWithTag("composer-attachments")
            val tile = compose.onNodeWithTag("draft-file", useUnmergedTree = true).fetchSemanticsNode().boundsInRoot
            val area = strip.fetchSemanticsNode().boundsInRoot
            val field = compose.onNodeWithTag("composer").fetchSemanticsNode().boundsInRoot
            val gap = with(compose.density) { 8.dp.toPx() }
            assertTrue(tile.top > area.top && tile.bottom <= area.bottom)
            assertTrue("The draft attachment needs a gap above the input field", field.top - tile.bottom >= gap - 1)
            strip.captureBottomBar("attachment-draft")
            compose.onNodeWithText("Reference.png").performTouchInput { click() }
            compose.waitUntil(8_000) { compose.onNodeWithContentDescription("Reference.png").isDisplayed() }
            compose.waitUntil(8_000) {
                !compose.onNodeWithText(context.getString(R.string.attachment_loading)).isDisplayed()
            }
            compose.onNodeWithTag("attachment-preview").assertIsDisplayed()
            assertFullscreen()
            snapshot("image")
            compose.onNodeWithContentDescription("Reference.png").performTouchInput { doubleClick() }
            compose.waitForIdle()
            snapshot("image-zoom")
            compose.onNodeWithContentDescription(context.getString(R.string.close)).performTouchInput { click() }
            compose.onNodeWithContentDescription(context.getString(R.string.remove_attachment, "Reference.png"))
                .performTouchInput { click() }
            compose.waitUntil(8_000) { !compose.onNodeWithText("Reference.png").isDisplayed() }
        } finally { file.delete() }
    }

    @Test
    fun audioPreviewLetsTheReaderSeekPlayAndPause() {
        val id = UUID.randomUUID().toString()
        val bytes = ByteBuffer.allocate(64_044).order(ByteOrder.LITTLE_ENDIAN)
        bytes.put("RIFF".toByteArray()).putInt(64_036)
        bytes.put("WAVEfmt ".toByteArray()).putInt(16).putShort(1).putShort(1)
        bytes.putInt(8_000).putInt(8_000).putShort(1).putShort(8)
        bytes.put("data".toByteArray()).putInt(64_000)
        bytes.put(ByteArray(64_000) { 0x80.toByte() })
        val source = file(id).apply { writeBytes(bytes.array()) }
        try {
            val attachment = JSONObject().put("id", id).put("name", "Sample.wav").put("mime", "audio/wav")
            val message = decodeBlock(JSONObject().put("id", "sound-fixture").put("kind", "user")
                .put("attachments", JSONArray().put(attachment)))
            compose.setContent { MaterialExpressiveTheme { TraceLog(listOf(message), false, Modifier.fillMaxSize()) } }
            compose.onNodeWithText("Sample.wav").performClick()
            compose.waitUntil(8_000) { compose.onNodeWithText("0:08").isDisplayed() }
            compose.onNodeWithContentDescription(context.getString(R.string.audio_position))
                .performSemanticsAction(SemanticsActions.SetProgress) { it(0.5f) }
            compose.waitUntil(8_000) { compose.onNodeWithText("0:04").isDisplayed() }
            assertFullscreen()
            snapshot("audio")
            compose.onNodeWithContentDescription(context.getString(R.string.audio_play)).performTouchInput { click() }
            compose.waitUntil(8_000) { compose.onNodeWithContentDescription(context.getString(R.string.audio_pause)).isDisplayed() }
            snapshot("playing")
            compose.onNodeWithContentDescription(context.getString(R.string.audio_pause)).performClick()
            compose.onNodeWithContentDescription(context.getString(R.string.close)).performClick()
            compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
        } finally { source.delete() }
    }

    @Test
    fun savedPdfKeepsPageControlsInSyncWithTheDisplayedPage() {
        val id = UUID.randomUUID().toString()
        val source = file(id)
        try {
            val pdf = PdfDocument()
            try {
                for (number in 1..2) {
                    val page = pdf.startPage(PdfDocument.PageInfo.Builder(360, 480, number).create())
                    page.canvas.drawColor(Color.WHITE)
                    val ink = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.rgb(30, 54, 75); textSize = 24f }
                    page.canvas.drawText("Field notes  /  0$number", 24f, 52f, ink)
                    ink.textSize = 13f
                    repeat(12) { page.canvas.drawText("Observation ${number * 12 - 11 + it}", 24f, 88f + 26f * it, ink) }
                    pdf.finishPage(page)
                }
                source.outputStream().use { pdf.writeTo(it) }
            } finally { pdf.close() }
            val restoration = StateRestorationTester(compose)
            openSavedFile(id, "Notes.pdf", "application/pdf", restoration)
            val previous = compose.onNodeWithContentDescription(context.getString(R.string.preview_previous))
            val next = compose.onNodeWithContentDescription(context.getString(R.string.preview_next))
            fun awaitPage(number: Int) {
                val label = context.getString(R.string.preview_pdf_page, number, 2)
                compose.waitUntil(8_000) { compose.onNodeWithText(label).isDisplayed() }
                compose.onNodeWithContentDescription(label).assertIsDisplayed()
            }
            awaitPage(1)
            val expectedPager = InstrumentationRegistry.getArguments().getString("attachmentPdfPager")
            if (expectedPager != null) {
                val page = compose.onNodeWithContentDescription(context.getString(R.string.preview_pdf_page, 1, 2))
                    .fetchSemanticsNode().boundsInRoot
                val button = next.fetchSemanticsNode().boundsInRoot
                when (expectedPager) {
                    "side" -> {
                        assertPdfRail(1, 2)
                        val layout = compose.onNodeWithTag("attachment-pdf-layout").fetchSemanticsNode().boundsInRoot
                        if (page.height * .75f <= page.width) assertEquals(layout.center.x, page.center.x, 1f)
                    }
                    "bottom" -> assertTrue(button.top >= page.bottom)
                    else -> error("Unknown PDF pager position: $expectedPager")
                }
            }
            snapshot("pdf")
            previous.assertIsNotEnabled()
            next.assertIsEnabled().performTouchInput { doubleClick() }
            awaitPage(2)
            if (expectedPager == "side") assertPdfRail(2, 2)
            next.assertIsNotEnabled()
            snapshot("pdf-next")
            restoration.emulateSavedInstanceStateRestore()
            awaitPage(2)
            next.assertIsNotEnabled()
            previous.assertIsEnabled().performTouchInput { click() }
            awaitPage(1)
            compose.onNodeWithContentDescription(context.getString(R.string.close)).performClick()
            compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
        } finally { source.delete() }
    }

    private fun assertPdfRail(number: Int, count: Int) {
        val label = context.getString(R.string.preview_pdf_page, number, count)
        val page = compose.onNodeWithContentDescription(label).fetchSemanticsNode().boundsInRoot
        val rail = compose.onNodeWithTag("attachment-pdf-rail").assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val frame = compose.onNodeWithTag("attachment-pdf-layout").fetchSemanticsNode().boundsInRoot
        val counter = compose.onNodeWithText(label).assertIsDisplayed().fetchSemanticsNode().boundsInRoot
        val touch = with(compose.density) { 48.dp.roundToPx() }
        fun button(tag: String) = compose.onNodeWithTag(tag)
            .assertHasClickAction().assertIsDisplayed().fetchSemanticsNode().boundsInRoot.also {
                assertTrue("$tag measured ${it.width} × ${it.height} px, expected at least $touch px",
                    it.width + 1 >= touch && it.height + 1 >= touch)
            }
        val previous = button("attachment-pdf-previous")
        val next = button("attachment-pdf-next")
        assertTrue(rail.left > page.right && rail.height > rail.width)
        assertEquals(with(compose.density) { 12.dp.toPx() }, frame.right - rail.right, 1f)
        assertEquals(frame.center.y, rail.center.y, 1f)
        assertEquals(rail.center.x, previous.center.x, 1f)
        assertEquals(rail.center.x, counter.center.x, 1f)
        assertEquals(rail.center.x, next.center.x, 1f)
        assertTrue(previous.bottom <= counter.top && counter.bottom <= next.top)
    }

    @Test
    fun rtlPdfKeepsControlsOnThePhysicalRightAcrossPageShapes() {
        val id = UUID.randomUUID().toString()
        val source = file(id)
        try {
            val pdf = PdfDocument()
            try {
                for (number in 1..10) {
                    val width = if (number == 1) 1280 else 320
                    val page = pdf.startPage(PdfDocument.PageInfo.Builder(width, 400, number).create())
                    page.canvas.drawColor(Color.WHITE)
                    val ink = Paint(Paint.ANTI_ALIAS_FLAG).apply { color = Color.rgb(36, 52, 86); textSize = 32f }
                    page.canvas.drawText("Sheet $number", 32f, 64f, ink)
                    pdf.finishPage(page)
                }
                source.outputStream().use { pdf.writeTo(it) }
            } finally { pdf.close() }
            val file = JSONObject().put("id", id).put("name", "Sheets.pdf").put("mime", "application/pdf")
            val message = decodeBlock(JSONObject().put("id", "pdf-rtl").put("kind", "user")
                .put("attachments", JSONArray().put(file)))
            compose.setContent {
                CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Rtl,
                    LocalDensity provides Density(LocalDensity.current.density, 1.6f)) {
                    MaterialExpressiveTheme(colorScheme = darkColorScheme()) {
                        TraceLog(listOf(message), false, backdrop())
                    }
                }
            }
            compose.onNodeWithText("Sheets.pdf").performTouchInput { click() }
            val expected = InstrumentationRegistry.getArguments().getString("attachmentPdfPager")
            fun awaitPage(number: Int) {
                val label = context.getString(R.string.preview_pdf_page, number, 10)
                compose.waitUntil(8_000) { compose.onNodeWithText(label).isDisplayed() }
                if (expected == "side") assertPdfRail(number, 10)
            }
            awaitPage(1)
            val next = compose.onNodeWithContentDescription(context.getString(R.string.preview_next))
            val before = next.fetchSemanticsNode().boundsInRoot
            snapshot("pdf-wide-rtl")
            if (expected == "side") {
                // Hit the outer strip of the 48 dp button, outside a centered 40 dp icon container.
                compose.onNodeWithTag("attachment-pdf-next").performTouchInput { click(percentOffset(.05f, .5f)) }
            } else next.performTouchInput { click() }
            awaitPage(2)
            assertEquals(before, next.fetchSemanticsNode().boundsInRoot)
            snapshot("pdf-narrow-rtl")
            compose.onNodeWithContentDescription(context.getString(R.string.close)).performClick()
            compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
        } finally { source.delete() }
    }

    @Test
    fun unsupportedFileOffersALabeledExternalAction() {
        val id = UUID.randomUUID().toString()
        val source = file(id).apply { writeBytes(byteArrayOf(0, 1, 2)) }
        try {
            openSavedFile(id, "Archive.zip", "application/zip")
            compose.onNodeWithText(context.getString(R.string.attachment_preview_unavailable)).assertIsDisplayed()
            compose.onNodeWithText(context.getString(R.string.open_attachment_external)).assertIsDisplayed().assertIsEnabled()
            snapshot("unsupported")
            compose.onNodeWithContentDescription(context.getString(R.string.close)).performClick()
            compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
        } finally { source.delete() }
    }

    private fun openSavedFile(id: String, name: String, mime: String, restoration: StateRestorationTester? = null) {
        val attachment = JSONObject().put("id", id).put("name", name).put("mime", mime)
        val message = decodeBlock(JSONObject().put("id", "file-fixture").put("kind", "user")
            .put("attachments", JSONArray().put(attachment)))
        val content: @Composable () -> Unit = {
            MaterialExpressiveTheme { TraceLog(listOf(message), false, backdrop()) }
        }
        if (restoration == null) compose.setContent(content) else restoration.setContent(content)
        compose.onNodeWithText(name).performClick()
        compose.waitUntil(8_000) { compose.onNodeWithTag("attachment-preview").isDisplayed() }
        assertFullscreen()
    }

    private fun backdrop() = Modifier.fillMaxSize().background(Brush.linearGradient(
        listOf(ComposeColor(0xff365db0), ComposeColor(0xff51b3a0), ComposeColor(0xffffcf9e)),
    ))

    @Test
    fun largeRtlPreviewKeepsReadingPositionWhenBackIsCancelled() {
        val id = UUID.randomUUID().toString()
        val name = "2026 – ملاحظات الرحلة الطويلة في فصل الربيع – Field notes.txt"
        val source = file(id).apply { writeText((1..120).joinToString("\n") { "Paragraph $it. A note from the field." }) }
        try {
            val attachment = JSONObject().put("id", id).put("name", name).put("mime", "text/plain")
            val message = decodeBlock(JSONObject().put("id", "rtl-file").put("kind", "user")
                .put("attachments", JSONArray().put(attachment)))
            compose.setContent {
                CompositionLocalProvider(
                    LocalLayoutDirection provides LayoutDirection.Rtl,
                    LocalDensity provides Density(LocalDensity.current.density, 1.6f),
                ) {
                    MaterialExpressiveTheme(colorScheme = darkColorScheme()) {
                        TraceLog(listOf(message), false, backdrop())
                    }
                }
            }
            compose.onNodeWithText(name).performTouchInput { click() }
            val body = compose.onNodeWithTag("attachment-text")
            compose.waitUntil(8_000) { body.isDisplayed() }
            assertFullscreen()
            val layout = mutableListOf<TextLayoutResult>()
            body.performSemanticsAction(SemanticsActions.GetTextLayoutResult) { it(layout) }
            assertEquals(ResolvedTextDirection.Ltr, layout.single().getParagraphDirection(0))
            assertEquals(1.6f, layout.single().layoutInput.density.fontScale, .01f)
            val close = compose.onNodeWithContentDescription(context.getString(R.string.close))
            val initialWidth = close.fetchSemanticsNode().boundsInRoot.width
            val top = { body.fetchSemanticsNode().positionInRoot.y }
            val initial = top()
            body.performTouchInput { swipeUp() }
            compose.waitForIdle()
            val reading = top()
            assertTrue(reading < initial)
            snapshot("rtl-dark")
            snapshotWindow("window-dark")
            assertTitleContrast()
            val view = (body.fetchSemanticsNode().root as ViewRootForTest).view
            val input = DirectNavigationEventInput()
            val dispatcher = compose.runOnIdle {
                checkNotNull(view.findViewTreeNavigationEventDispatcherOwner()).navigationEventDispatcher.apply {
                    addInput(input)
                }
            }
            try {
                compose.runOnIdle {
                    input.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_RIGHT))
                    input.backProgressed(NavigationEvent(progress = .52f, swipeEdge = NavigationEvent.EDGE_RIGHT))
                }
                snapshot("predictive-back")
                assertNotEquals(reading, top())
                val returningWidth = close.assertIsDisplayed().fetchSemanticsNode().boundsInRoot.width
                assertTrue(returningWidth > 0f && returningWidth < initialWidth)
                compose.runOnIdle { input.backCancelled() }
                compose.waitForIdle()
                assertEquals(reading, top(), 1f)
                assertEquals(initialWidth, close.fetchSemanticsNode().boundsInRoot.width, 1f)
                snapshot("back-cancel")
                compose.runOnIdle {
                    input.backStarted(NavigationEvent(swipeEdge = NavigationEvent.EDGE_RIGHT))
                    input.backProgressed(NavigationEvent(progress = .5f, swipeEdge = NavigationEvent.EDGE_RIGHT))
                    input.backCompleted()
                }
                compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
                compose.onNodeWithText(name).assertIsDisplayed()
            } finally {
                compose.runOnIdle { dispatcher.removeInput(input) }
            }
        } finally { source.delete() }
    }

    @Test
    fun removedOriginAndDisabledMotionStillDismissExactlyOnce() {
        motion.scaleFactor = 0f
        val file = AttachmentFile(Uri.EMPTY, "Archive.zip", "application/zip")
        var showChip by mutableStateOf(true)
        var origin by mutableStateOf<AttachmentOrigin?>(null)
        var dismissals = 0
        compose.setContent {
            MaterialExpressiveTheme {
                if (showChip) AttachmentChip(file.name, file, open = { origin = it })
                origin?.let {
                    AttachmentPreviewDialog(file, it) { dismissals++; origin = null }
                }
            }
        }
        compose.onNodeWithText(file.name).performTouchInput { click() }
        compose.onNodeWithTag("attachment-preview").assertIsDisplayed()
        compose.runOnIdle { showChip = false }
        compose.runOnIdle { assertEquals(null, checkNotNull(origin).visibleBounds()) }
        assertFullscreen()
        val close = checkNotNull(compose.onNodeWithContentDescription(context.getString(R.string.close))
            .fetchSemanticsNode().config[SemanticsActions.OnClick].action)
        compose.runOnIdle { close(); close() }
        compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
        compose.runOnIdle { assertEquals(1, dismissals) }
    }

    @Test
    fun opensAndReturnsToTheTappedFileThenReopensTheOtherFile() {
        val files = listOf("First.txt", "Second.txt").associateWith { name ->
            file(UUID.randomUUID().toString()).apply { writeText("Contents of $name") }
        }
        try {
            val metadata = JSONArray()
            files.forEach { (name, file) ->
                metadata.put(JSONObject().put("id", file.name).put("name", name).put("mime", "text/plain"))
            }
            val message = decodeBlock(JSONObject().put("id", "two-files").put("kind", "user").put("attachments", metadata))
            compose.setContent { MaterialExpressiveTheme { TraceLog(listOf(message), false, backdrop()) } }
            val first = compose.onNodeWithText("First.txt")
            val start = first.fetchSemanticsNode().boundsInRoot
            val preview = compose.onNodeWithTag("attachment-preview")
            val close = compose.onNodeWithContentDescription(context.getString(R.string.close))
            compose.mainClock.autoAdvance = false
            try {
                first.performTouchInput { click() }
                compose.waitUntil(5_000) {
                    compose.mainClock.advanceTimeByFrame()
                    compose.onAllNodesWithTag("attachment-preview").fetchSemanticsNodes().isNotEmpty()
                }
                compose.mainClock.advanceTimeBy(64)
                val opening = preview.fetchSemanticsNode().positionInRoot
                assertTrue(opening.y > 0f && opening.y < start.top)
                snapshot("opening")
                snapshotWindow("window-opening")
                compose.mainClock.advanceTimeBy(500)
                assertFullscreen()
                compose.onNodeWithText("Contents of First.txt").assertIsDisplayed()
                close.performTouchInput { click() }
                compose.mainClock.advanceTimeBy(100)
                val closing = preview.fetchSemanticsNode().positionInRoot
                assertTrue(closing.y > 0f && closing.y < start.top)
                snapshot("closing")
                snapshotWindow("window-closing")
                compose.mainClock.advanceTimeBy(400)
            } finally { compose.mainClock.autoAdvance = true }
            preview.assertDoesNotExist()
            compose.onNodeWithText("Second.txt").performTouchInput { click() }
            compose.waitUntil(5_000) { compose.onNodeWithText("Contents of Second.txt").isDisplayed() }
            compose.onNodeWithText("Contents of First.txt").assertDoesNotExist()
            compose.waitUntil(5_000) { compose.onNodeWithTag("attachment-glass").isDisplayed() }
            assertFullscreen()
            snapshot("glass")
            snapshotWindow("window-light")
            assertTitleContrast()
            close.performTouchInput { click() }
            preview.assertDoesNotExist()
        } finally { files.values.forEach { it.delete() } }
    }

    @androidx.annotation.OptIn(androidx.media3.common.util.UnstableApi::class)
    @Test
    fun videoUsesAClippedTextureDuringDismissal() {
        val id = UUID.randomUUID().toString()
        val source = file(id)
        try {
            InstrumentationRegistry.getInstrumentation().context.assets.open("asset-responses/fixture.mp4").use { input ->
                source.outputStream().use { input.copyTo(it) }
            }
            openSavedFile(id, "Clip.mp4", "video/mp4")
            val video = compose.onNodeWithTag("attachment-video")
            compose.waitUntil(8_000) { video.isDisplayed() }
            fun findPlayer(view: View): PlayerView? {
                if (view is PlayerView) return view
                if (view is ViewGroup) for (index in 0 until view.childCount) {
                    findPlayer(view.getChildAt(index))?.let { return it }
                }
                return null
            }
            val root = (video.fetchSemanticsNode().root as ViewRootForTest).view
            val player = compose.runOnIdle {
                val view = checkNotNull(findPlayer(root.rootView))
                assertTrue(view.videoSurfaceView is TextureView)
                checkNotNull(view.player)
            }
            compose.waitUntil(10_000) { compose.runOnIdle { player.playbackState == Player.STATE_READY } }
            snapshot("video")
            compose.runOnIdle {
                // Loop this one-second, silent fixture so even slow screenshot capture covers playback.
                player.repeatMode = Player.REPEAT_MODE_ONE
                val button = root.rootView.findViewById<View>(androidx.media3.ui.R.id.exo_play_pause)
                assertTrue(checkNotNull(button).performClick())
            }
            compose.waitUntil(5_000) { compose.runOnIdle { player.isPlaying && player.currentPosition > 50 } }
            snapshotWindow("video-playing")
            compose.mainClock.autoAdvance = false
            try {
                compose.onNodeWithContentDescription(context.getString(R.string.close)).performTouchInput { click() }
                compose.mainClock.advanceTimeBy(84)
                snapshot("video-closing")
                snapshotWindow("window-video-closing")
                compose.mainClock.advanceTimeBy(500)
            } finally { compose.mainClock.autoAdvance = true }
            compose.onNodeWithTag("attachment-preview").assertDoesNotExist()
        } finally { source.delete() }
    }

    @Test
    fun generatedLanguageListIncludesFiftyLanguagesAndLocalizedUrduLayout() {
        val tags = appLanguageTags(context.resources)
        assertEquals(50, tags.distinct().size)
        val urdu = Locale.forLanguageTag("ur")
        val localized = context.createConfigurationContext(Configuration(context.resources.configuration).apply {
            setLocales(LocaleList(urdu))
        })
        assertEquals(View.LAYOUT_DIRECTION_RTL, localized.resources.configuration.layoutDirection)
        val english = context.createConfigurationContext(Configuration(context.resources.configuration).apply {
            setLocales(LocaleList(Locale.ENGLISH))
        })
        assertNotEquals(english.getString(R.string.settings), localized.getString(R.string.settings))
    }

    private fun file(id: String): File = context.filesDir.resolve("workspace/attachments").apply { mkdirs() }.resolve(id)
}
