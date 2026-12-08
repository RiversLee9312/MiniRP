package com.minirp.app

import android.os.Bundle
import android.view.WindowManager.LayoutParams
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.lifecycleScope
import androidx.lifecycle.repeatOnLifecycle
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import com.minirp.app.ui.ChatViewModel
import com.minirp.app.ui.OpenUiWarmPool
import com.minirp.app.ui.MiniRP

class MainActivity : AppCompatActivity() {
    private val openUiPages by lazy { OpenUiWarmPool(this) }
    private val app get() = application as MiniRPApplication
    private val model by lazy {
        ViewModelProvider.create(
            app.chatModels, defaultViewModelProviderFactory, defaultViewModelCreationExtras,
        )[ChatViewModel::class.java]
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        configureMiniRPWindow()
        setContent { MiniRP(model) }
        lifecycleScope.launch {
            repeatOnLifecycle(Lifecycle.State.RESUMED) {
                model.state.map { it.chatId.isNotBlank() }.distinctUntilChanged().collect { visibleChat ->
                    if (visibleChat) openUiPages.start() else openUiPages.stop()
                }
            }
        }
    }

    override fun onStop() {
        openUiPages.stop()
        super.onStop()
    }

    override fun onResume() {
        super.onResume()
        app.turnProtection.updateService()
    }
}

@Suppress("DEPRECATION") // adjustResize supplies the IME insets to edge-to-edge windows on older Android versions.
internal fun ComponentActivity.configureMiniRPWindow() {
    enableEdgeToEdge()
    val mode = window.attributes.softInputMode
    if (mode and LayoutParams.SOFT_INPUT_MASK_ADJUST != LayoutParams.SOFT_INPUT_ADJUST_RESIZE) {
        window.setSoftInputMode((mode and LayoutParams.SOFT_INPUT_MASK_ADJUST.inv()) or LayoutParams.SOFT_INPUT_ADJUST_RESIZE)
    }
}
