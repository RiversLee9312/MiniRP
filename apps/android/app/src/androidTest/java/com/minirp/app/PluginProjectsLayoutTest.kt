package com.minirp.app

import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.junit4.StateRestorationTester
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import com.minirp.app.ui.AgentConversation
import com.minirp.app.ui.AgentRole
import com.minirp.app.ui.AppRoute
import com.minirp.app.ui.ChatState
import com.minirp.app.ui.HomePresetMotion
import com.minirp.app.ui.HomePresetSurface
import com.minirp.app.ui.LocalAppSafeInsetsOverride
import com.minirp.app.ui.MiniRPTheme
import com.minirp.app.ui.PluginProjectItem
import com.minirp.app.ui.PluginProjectsSheet
import com.minirp.app.ui.PluginProjectsState
import com.minirp.app.ui.PresetEditorPhase
import com.minirp.app.ui.decodePluginProjects
import com.minirp.app.ui.rememberHomePresetMotion
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test

class PluginProjectsLayoutTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    private val preset = "11111111-1111-4111-8111-111111111111"
    private val initial = PluginProjectsState(
        preset = preset,
        selected = "project-b",
        items = listOf(
            PluginProjectItem("project-a", "Long report project name for wrapping", legacy = true,
                packageName = "local.minichat.p111111111111", hasDeployment = true),
            PluginProjectItem("project-b", "Current fixture", packageName = "local.minichat.p222222222222",
                selected = true),
        ),
        loaded = true,
    )

    @Test
    fun decodesCoreProjectEventWithSelectionLegacyMetadataAndValidation() {
        val event = JSONObject()
            .put("kind", "plugin_projects")
            .put("preset", preset)
            .put("selected", "project-b")
            .put(
                "items",
                JSONArray()
                    .put(
                        JSONObject()
                            .put("id", "project-a")
                            .put("name", "Legacy fixture")
                            .put("legacy", true)
                            .put("packageName", "local.minichat.plegacy")
                            .put("signer", "a".repeat(64))
                            .put("hasDeployment", true)
                            .put("selected", false)
                    )
                    .put(
                        JSONObject()
                            .put("id", "project-b")
                            .put("name", "Current fixture")
                            .put("legacy", false)
                            .put("packageName", "local.minichat.pcurrent")
                            .put("selected", false)
                    )
                    .put(JSONObject().put("id", "").put("name", "Invalid fixture")),
            )
        val decoded = checkNotNull(decodePluginProjects(event))
        assertEquals(preset, decoded.preset)
        assertEquals("project-b", decoded.selected)
        assertTrue(decoded.loaded)
        assertEquals(2, decoded.items.size)
        val legacy = decoded.items[0]
        assertTrue(legacy.legacy && legacy.hasDeployment)
        assertEquals("local.minichat.plegacy", legacy.packageName)
        assertFalse(legacy.selected)
        val current = decoded.current
        assertEquals("project-b", current?.id)
        assertTrue(current?.selected == true)
        assertFalse(decoded.matches("preset-b"))
        assertNull(decodePluginProjects(JSONObject().put("kind", "plugin_projects")))
    }

    @Test
    fun presetComposerDoesNotShowTheProjectPicker() {
        val state = ChatState(
            ready = true,
            preset = preset,
            presetEditor = PresetEditorPhase.Open,
            pluginProjects = initial,
        )
        compose.setContent {
            MiniRPTheme {
                Box(Modifier.fillMaxSize()) {
                    AgentConversation(state, AgentRole.Preset, Modifier.fillMaxSize(), {},
                        { false }, {})
                }
            }
        }
        compose.onNodeWithTag("plugin-project-picker").assertDoesNotExist()
        compose.onNodeWithText("Current fixture").assertDoesNotExist()
    }

    @Test
    fun openingPresetDoesNotTurnTheHomeSendButtonIntoAProgressIndicator() {
        val state = ChatState(ready = true, preset = preset, presetEditor = PresetEditorPhase.Opening)
        compose.setContent {
            MiniRPTheme {
                AgentConversation(state, AgentRole.Chat, Modifier.fillMaxSize(), {}, { false }, {})
            }
        }
        val sendIcon = hasContentDescription(compose.activity.getString(R.string.send))
        compose.onNode(sendIcon).assertIsDisplayed().assertIsNotEnabled()
    }

    @Test
    fun restoredPresetEditorIsExpandedBeforeTheFirstFrame() {
        val restoration = StateRestorationTester(compose)
        var motion: com.minirp.app.ui.HomePresetMotion? = null
        restoration.setContent { motion = rememberHomePresetMotion(preset, "", editorActive = true) }
        compose.runOnIdle { checkNotNull(motion).show(AppRoute.HomePreset(.5f, .5f, .5f, .2f)) }
        restoration.emulateSavedInstanceStateRestore()
        compose.runOnIdle {
            val restored = checkNotNull(motion)
            assertTrue(restored.presented)
            assertEquals(1f, restored.progress, 0f)
            assertEquals(1f, restored.surfaceAlpha(), 0f)
            assertEquals(0f, restored.homeAlpha(), 0f)
        }
    }

    @Test
    fun pendingPresetCoversThePageWithUnifiedLoadingUntilTheEditorIsReady() {
        val motion = HomePresetMotion(restoredOpen = true)
        var ready by mutableStateOf(false)
        compose.setContent {
            MiniRPTheme {
                HomePresetSurface(motion, "Fixture", active = true, locked = false, ready = ready,
                    onClose = { true }, onDismissed = motion::hide) {
                    Box(Modifier.fillMaxSize().testTag("ready-preset-editor"))
                }
            }
        }
        val screen = compose.onNodeWithTag("agent-page").assertIsDisplayed()
        assertEquals(compose.onRoot().fetchSemanticsNode().boundsInRoot, screen.fetchSemanticsNode().boundsInRoot)
        val loading = compose.onNodeWithTag("agent-session-opening").assertIsDisplayed()
        val announcement = hasContentDescription(compose.activity.getString(R.string.agent_session_loading))
        compose.onNode(announcement and SemanticsMatcher.expectValue(
            SemanticsProperties.ProgressBarRangeInfo, ProgressBarRangeInfo.Indeterminate),
            useUnmergedTree = true).assertIsDisplayed()
        val editor = compose.onNodeWithTag("ready-preset-editor")
        editor.assertDoesNotExist()
        compose.runOnIdle { ready = true }
        editor.assertIsDisplayed()
        loading.assertDoesNotExist()
    }

    @Test
    fun presetDestinationFadesInWhileTheTitleContainerIsStillExpanding() {
        val motion = HomePresetMotion()
        var ready by mutableStateOf(false)
        compose.setContent {
            MiniRPTheme {
                HomePresetSurface(motion, "Fixture", active = true, locked = false, ready = ready,
                    onClose = { true }, onDismissed = motion::hide) {
                    Box(Modifier.fillMaxSize().testTag("ready-preset-editor"))
                }
            }
        }
        compose.mainClock.autoAdvance = false
        try {
            compose.runOnIdle {
                motion.show(AppRoute.HomePreset(.5f, .5f, .48f, .2f))
                assertEquals(0f, motion.surfaceAlpha(), 0f)
            }
            compose.mainClock.advanceTimeBy(64)
            compose.runOnIdle {
                assertTrue(motion.progress > 0f && motion.progress < 1f)
                assertTrue(motion.surfaceAlpha() > 0f && motion.surfaceAlpha() < 1f)
            }
            compose.onNodeWithTag("agent-session-opening").assertIsDisplayed()
            compose.runOnIdle { ready = true }
            compose.mainClock.advanceTimeByFrame()
            compose.onNodeWithTag("ready-preset-editor").assertIsDisplayed()
            compose.runOnIdle { assertTrue(motion.progress < 1f) }
        } finally {
            compose.mainClock.autoAdvance = true
        }
    }

    @Test
    fun sheetCreatesSyntheticProjectAndCallsDismiss() {
        var created: String? = null
        var dismissed = false
        compose.setContent {
            MiniRPTheme {
                PluginProjectsSheet(
                    preset = preset,
                    projects = initial,
                    onRefresh = { initial },
                    onCreate = { name ->
                        created = name
                        initial.copy(selected = "project-new", items = initial.items + PluginProjectItem(
                            "project-new", name, packageName = "local.minichat.pnew", selected = true))
                    },
                    onSelect = { initial },
                    onDismiss = { dismissed = true },
                )
            }
        }
        compose.onNodeWithText("Current fixture").assertIsDisplayed()
        compose.onNodeWithTag("plugin-project-name").performClick()
        compose.onNodeWithTag("plugin-project-name").performTextInput("Report fixture")
        compose.onNodeWithTag("plugin-project-create").assertIsEnabled().performClick()
        compose.waitUntil(5_000) { created == "Report fixture" && dismissed }
    }

    @Test
    fun sheetControlsRespectSyntheticCutoutNavigationAndRtlLargeText() {
        val left = 48
        val right = 56
        val bottom = 96
        var direction by mutableStateOf(LayoutDirection.Rtl)
        compose.setContent {
            MiniRPTheme {
                val density = LocalDensity.current
                CompositionLocalProvider(
                    LocalAppSafeInsetsOverride provides WindowInsets(left, 24, right, bottom),
                    LocalLayoutDirection provides direction,
                    LocalDensity provides Density(density.density, fontScale = 1.5f),
                ) {
                    PluginProjectsSheet(
                        preset = preset,
                        projects = initial,
                        onRefresh = { initial },
                        onCreate = { initial },
                        onSelect = { initial },
                        onDismiss = {},
                    )
                }
            }
        }
        val name = compose.onNodeWithTag("plugin-project-name").assertIsDisplayed().fetchSemanticsNode()
        val create = compose.onNodeWithTag("plugin-project-create").assertIsDisplayed().fetchSemanticsNode()
        for (node in listOf(name, create)) {
            val bounds = node.boundsInRoot
            val view = (node.root as ViewRootForTest).view
            assertTrue("Controls avoid horizontal cutouts", bounds.left >= left && bounds.right <= view.width - right)
            assertTrue("Controls avoid the bottom gesture area", bounds.bottom <= view.height - bottom)
        }
        compose.runOnIdle { direction = LayoutDirection.Ltr }
        compose.waitForIdle()
        compose.onNodeWithText("Long report project name for wrapping").assertIsDisplayed()
        compose.onNodeWithTag("plugin-project-name").assertIsDisplayed()
        compose.onNodeWithTag("plugin-project-create").assertIsDisplayed()
    }
}
