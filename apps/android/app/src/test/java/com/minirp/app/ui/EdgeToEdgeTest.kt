package com.minirp.app.ui

import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import org.w3c.dom.Element
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class EdgeToEdgeTest {
    private val root = generateSequence(File("").absoluteFile) { it.parentFile }
        .first { it.resolve("apps/android/app/src/main").isDirectory }
        .resolve("apps/android/app/src/main/java/com/minirp/app")
    private val ui = root.resolve("ui")
    private fun source(name: String) = ui.resolve("$name.kt").readText()

    @Test fun gestureBarCutoutKeyboardAndThreeButtonsUseTheLargestInsetOnEachEdge() {
        val density = Density(2f)
        for (rtl in LayoutDirection.entries)
        for (side in listOf(0, 80))
        for (navigation in listOf(0, 30, 96))
        for (keyboard in listOf(0, 540)) {
            val drawing = WindowInsets(side, 64, 0, maxOf(navigation, keyboard))
            val gestures = WindowInsets(0, 12, side, 48)
            val safe = safeInsets(drawing, gestures)
            assertEquals(side, safe.getLeft(density, rtl))
            assertEquals(side, safe.getRight(density, rtl))
            assertEquals(64, safe.getTop(density))
            assertEquals(maxOf(48, navigation, keyboard), safe.getBottom(density))
        }
    }

    @Test fun everyActivityConfiguresItsOwnEdgeToEdgeWindowBeforeComposition() {
        val manifest = root.resolve("../../../../AndroidManifest.xml")
        val document = DocumentBuilderFactory.newInstance().apply { isNamespaceAware = true }
            .newDocumentBuilder().parse(manifest)
        val activities = document.getElementsByTagName("activity")
        assertTrue(activities.length > 0)
        for (index in 0 until activities.length) {
            val element = activities.item(index) as Element
            val namespace = "http://schemas.android.com/apk/res/android"
            val name = element.getAttributeNS(namespace, "name")
            val relative = name.removePrefix("com.minirp.app.").removePrefix(".").replace('.', '/')
            val code = root.resolve("$relative.kt").readText()
            val configure = code.indexOf("configureMiniRPWindow()")
            assertTrue(name, configure >= 0 && configure < code.indexOf("setContent {"))
            assertEquals(name, "adjustResize", element.getAttributeNS(namespace, "windowSoftInputMode"))
        }
    }

    @Test fun chatSettingsCanScrollAboveTheKeyboardWithoutApplyingTheSheetInsetsTwice() {
        val editor = source("ChatAvatar").substringAfter("fun ChatSettingsSheet(")
        assertTrue("AppModalSheet(" in editor)
        assertTrue("fadingVerticalScroll(" in editor)
        assertTrue("imePadding(" !in editor && "navigationBarsPadding(" !in editor)
        assertTrue("contentWindowInsets().union(appSafeInsets)" in source("ModalSheet"))
    }

    @Test fun everyDestinationUsesAnAuditedWindowOrPageHost() {
        val routes = Regex("""data (?:class|object) (\w+)""").findAll(source("AppRoute")).map { it.groupValues[1] }.toSet()
        val hosts = mapOf("WorkspaceScreen" to "PageScaffold(", "SettingsRoutes" to "PageScaffold(",
            "CopilotPage" to "composable<AppRoute.Copilot>")
        val registered = hosts.flatMap { (host, marker) ->
            val code = source(host)
            assertTrue(host, marker in code)
            Regex("""(?:page|composable)<AppRoute\.(\w+)>""").findAll(code).map { it.groupValues[1] }.toList()
        }
        assertEquals(routes.sorted(), registered.sorted())
        assertTrue("enableEdgeToEdge(" in root.resolve("MainActivity.kt").readText())
        for (file in ui.walkTopDown().filter { it.extension == "kt" }) {
            val code = file.readText()
            val fullScreen = Regex("""usePlatformDefaultWidth\s*=\s*false""").findAll(code).count()
            if (fullScreen > 0) {
                assertEquals(file.name, fullScreen, Regex("""decorFitsSystemWindows\s*=\s*false""").findAll(code).count())
                assertEquals(file.name, fullScreen, Regex("""\bEdgeToEdgeDialogWindow\(""").findAll(code).count())
                assertTrue(file.name, "appSafeInsets" in code)
            }
            if ("TYPE_APPLICATION_OVERLAY" in code)
                assertTrue(file.name, "windowInsetsPadding(appSafeInsets)" in code)
            if (Regex("""\bScaffold\(""").containsMatchIn(code) || "ModalBottomSheet(" in code)
                assertTrue(file.name, "appSafeInsets" in code && "contentWindowInsets" in code)
        }
        for (host in listOf("AgentConversation", "ChatPageContent", "EnsembleRoom", "CopilotWindow",
            "SubagentPanel", "FirstRunGuide", "AttachmentPreviewSurface", "PresetUpgrade", "BubbleOverlay", "ChatBubbles", "AgentSessionOpening", "StorageMigrationScreen"))
            assertTrue(host, "appSafeInsets" in source(host))
    }
}
