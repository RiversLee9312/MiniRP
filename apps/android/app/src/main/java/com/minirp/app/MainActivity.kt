package com.minirp.app

import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.appcompat.app.AppCompatActivity
import androidx.lifecycle.ViewModelProvider
import com.minirp.app.ui.ChatViewModel
import androidx.compose.runtime.CompositionLocalProvider
import com.minirp.app.ui.LocalOpenUiWarmPool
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
        enableEdgeToEdge()
        setContent { CompositionLocalProvider(LocalOpenUiWarmPool provides openUiPages) { MiniRP(model) } }
    }

    override fun onStop() {
        openUiPages.stop()
        super.onStop()
    }

    override fun onResume() {
        super.onResume()
        window.decorView.postOnAnimation { if (!isFinishing && !isDestroyed && lifecycle.currentState.isAtLeast(androidx.lifecycle.Lifecycle.State.STARTED)) openUiPages.start() }
        app.turnProtection.updateService()
    }
}
