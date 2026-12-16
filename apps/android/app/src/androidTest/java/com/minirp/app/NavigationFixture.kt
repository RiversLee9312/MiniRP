package com.minirp.app

import android.app.Activity
import android.content.ClipData
import android.content.ContextWrapper
import android.content.Intent
import android.net.Uri
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivityResultRegistryOwner
import androidx.activity.result.ActivityResultRegistry
import androidx.activity.result.ActivityResultRegistryOwner
import androidx.activity.result.contract.ActivityResultContract
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.test.SemanticsNodeInteraction
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.performClick
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.core.app.ActivityOptionsCompat
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import com.minirp.app.data.Preferences
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.MiniRP
import java.io.File
import java.util.UUID
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.rules.TemporaryFolder

abstract class NavigationFixture {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()
    @get:Rule val temporary = TemporaryFolder()
    private val preferencesScope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
    protected val preset = UUID.randomUUID().toString()
    protected val otherPreset = UUID.randomUUID().toString()
    protected lateinit var presetFile: File
    protected lateinit var preferences: Preferences
    protected lateinit var model: ChatViewModel
    protected var documentPicker by mutableStateOf<ActivityResultRegistryOwner?>(null)
    protected var settingsPreview by mutableStateOf<(@androidx.compose.runtime.Composable () -> Unit)?>(null)
    protected var settingsAppearance by mutableStateOf<SettingsAppearance?>(null)

    protected data class SettingsAppearance(val dark: Boolean, val largeRtl: Boolean = false)

    protected open fun seedWorkspace(directory: File) = Unit

    @Before
    fun launchPresetHome() {
        val activity = compose.activity
        compose.runOnIdle { activity.configureMiniRPWindow() }
        val app = activity.application
        val directory = temporary.newFolder()
        val context =
            object : ContextWrapper(app) {
                override fun getFilesDir(): File = directory
            }
        presetFile =
            directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json")
        presetFile.writeText("""{"name":"Navigation fixture"}""")
        presetFile.parentFile!!
            .resolve("$otherPreset.json")
            .writeText("""{"name":"Switch target"}""")
        seedWorkspace(directory)
        preferences =
            Preferences(
                PreferenceDataStoreFactory.create(scope = preferencesScope) {
                    directory.resolve("preferences.preferences_pb")
                }
            )
        model = compose.runOnIdle {
            ViewModelProvider.create(
                    compose.activity,
                    viewModelFactory { initializer { ChatViewModel(app, context, preferences) } },
                )[ChatViewModel::class.java]
        }
        compose.setContent {
            val picker = documentPicker
            val appearance = settingsAppearance
            val density = LocalDensity.current
            val layout = LocalLayoutDirection.current
            val largeRtl = appearance?.largeRtl == true
            CompositionLocalProvider(
                LocalDensity provides if (largeRtl) Density(density.density, fontScale = 1.6f) else density,
                LocalLayoutDirection provides if (largeRtl) LayoutDirection.Rtl else layout,
                LocalActivityResultRegistryOwner provides (picker ?: activity),
            ) {
                settingsPreview?.invoke() ?: MiniRP(model, darkTheme = appearance?.dark ?: isSystemInDarkTheme())
            }
        }
        compose.waitUntil(10_000) { model.state.value.ready }
        val previous = model.state.value
        compose.runOnIdle { model.chooseChat(preset) }
        compose.waitUntil(10_000) {
            val current = model.state.value
            current.preset == preset &&
                (previous.preset != preset || current.conversationViewKey != previous.conversationViewKey)
        }
    }

    @After
    fun stopFixture() {
        preferencesScope.cancel()
    }

    protected fun settingRow(id: Int): SemanticsNodeInteraction =
        compose.onNode(hasText(compose.activity.getString(id)) and hasClickAction())

    protected fun openSettingsCategory(id: Int) {
        compose.onNodeWithContentDescription(compose.activity.getString(R.string.settings)).performClick()
        val category = settingRow(id)
        compose.waitUntil(10_000) { category.isDisplayed() }
        category.performClick()
    }

    protected fun setDocumentPicker(vararg files: File) {
        val registry = object : ActivityResultRegistry() {
            override fun <I, O> onLaunch(requestCode: Int, contract: ActivityResultContract<I, O>, input: I,
                options: ActivityOptionsCompat?) {
                check(contract.createIntent(compose.activity, input).action == Intent.ACTION_OPEN_DOCUMENT)
                val selected = ClipData.newRawUri("Fixture attachments", Uri.fromFile(files.first()))
                files.drop(1).forEach { selected.addItem(ClipData.Item(Uri.fromFile(it))) }
                dispatchResult(requestCode, Activity.RESULT_OK, Intent().apply {
                    data = Uri.fromFile(files.first())
                    clipData = selected
                })
            }
        }
        documentPicker = object : ActivityResultRegistryOwner { override val activityResultRegistry = registry }
    }
}
