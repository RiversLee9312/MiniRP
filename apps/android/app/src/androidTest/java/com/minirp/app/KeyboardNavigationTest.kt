package com.minirp.app

import android.app.Activity
import android.app.Application
import android.content.ContextWrapper
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.view.KeyEvent
import androidx.compose.ui.platform.ViewRootForTest
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTextContains
import androidx.compose.ui.test.isDisplayed
import androidx.compose.ui.test.junit4.v2.createEmptyComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextInput
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.datastore.preferences.core.PreferenceDataStoreFactory
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import androidx.test.core.app.ActivityScenario
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.data.Preferences
import com.minirp.app.ui.ChatViewModel
import java.util.UUID
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

class KeyboardNavigationTest {
    @get:Rule val compose = createEmptyComposeRule()
    @get:Rule val temporary = TemporaryFolder()

    @Test
    fun mainActivityDocksComposerToKeyboardAndKeepsDraftThroughBack() {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val app = instrumentation.targetContext.applicationContext as MiniRPApplication
        assumeTrue(Build.VERSION.SDK_INT >= 29 && app.packageName.endsWith(".qa"))
        val record = InstrumentationRegistry.getArguments().getString("recordKeyboard") == "true"
        fun pause() { if (record) SystemClock.sleep(650) }
        val directory = temporary.newFolder()
        val preset = UUID.randomUUID().toString()
        directory.resolve("workspace/presets").apply { mkdirs() }.resolve("$preset.json")
            .writeText(JSONObject().put("name", "Keyboard navigation fixture").toString())
        val scope = CoroutineScope(Dispatchers.IO)
        val preferences = Preferences(PreferenceDataStoreFactory.create(scope = scope) { directory.resolve("keyboard.preferences_pb") })
        runBlocking {
            preferences.save(JSONArray(), JSONObject().put("preset", preset).put("onboarding_complete", true)
                .put("preset_home_hint_seen", true))
        }
        val callbacks = object : Application.ActivityLifecycleCallbacks {
            override fun onActivityPreCreated(activity: Activity, state: Bundle?) {
                if (activity !is MainActivity) return
                val fixture = object : ContextWrapper(app) { override fun getFilesDir() = directory }
                ViewModelProvider.create(app.chatModels, viewModelFactory {
                    initializer { ChatViewModel(app, fixture, preferences) }
                })[ChatViewModel::class.java]
            }

            override fun onActivityCreated(activity: Activity, state: Bundle?) = Unit
            override fun onActivityStarted(activity: Activity) = Unit
            override fun onActivityResumed(activity: Activity) = Unit
            override fun onActivityPaused(activity: Activity) = Unit
            override fun onActivityStopped(activity: Activity) = Unit
            override fun onActivitySaveInstanceState(activity: Activity, state: Bundle) = Unit
            override fun onActivityDestroyed(activity: Activity) = Unit
        }
        app.registerActivityLifecycleCallbacks(callbacks)
        try {
            val launch = checkNotNull(app.packageManager.getLaunchIntentForPackage(app.packageName))
            ActivityScenario.launch<MainActivity>(launch).use { scenario ->
                lateinit var activity: MainActivity
                scenario.onActivity { activity = it }
                val composer = compose.onNodeWithTag("composer")
                val card = compose.onNodeWithTag("composer-card")
                val settings = activity.getString(R.string.settings)
                val gear = compose.onNodeWithContentDescription(settings)
                compose.waitUntil(10_000) { composer.isDisplayed() }
                val root = (card.fetchSemanticsNode().root as ViewRootForTest).view
                fun keyboardVisible() =
                    ViewCompat.getRootWindowInsets(root)?.isVisible(WindowInsetsCompat.Type.ime()) == true
                fun back() = instrumentation.sendKeyDownUpSync(KeyEvent.KEYCODE_BACK)

                pause()
                composer.performClick()
                composer.performTextInput("Keyboard draft")
                compose.assertComposerAboveIme(activity, "home")
                pause()
                back()
                compose.waitUntil(8_000) { !keyboardVisible() }
                composer.assertTextContains("Keyboard draft").assertIsDisplayed()
                pause()
                composer.performClick()
                compose.assertComposerAboveIme(activity, "reopened")
                pause()
                gear.performClick()
                compose.waitUntil(8_000) { compose.onNodeWithText(settings).isDisplayed() && !keyboardVisible() }
                pause()
                back()
                compose.waitUntil(8_000) { composer.isDisplayed() }
                composer.assertTextContains("Keyboard draft")
                check(!keyboardVisible()) { "Returning from settings reopened the keyboard" }
                pause()
            }
        } finally {
            app.unregisterActivityLifecycleCallbacks(callbacks)
            instrumentation.runOnMainSync { app.chatModels.clear() }
            scope.cancel()
        }
    }
}
