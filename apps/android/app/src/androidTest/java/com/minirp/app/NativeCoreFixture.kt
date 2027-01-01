package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import androidx.test.core.app.ApplicationProvider
import com.minirp.app.core.CoreClient
import java.io.File
import java.util.UUID
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.flow.first
import org.junit.Assert.assertEquals
import org.junit.Rule
import org.junit.rules.TemporaryFolder

abstract class NativeCoreFixture {
    @get:Rule
    val temporary = TemporaryFolder(ApplicationProvider.getApplicationContext<Context>().cacheDir)

    protected val app: Context = ApplicationProvider.getApplicationContext()

    protected fun contextFor(directory: File): Context =
        object : ContextWrapper(app) {
            override fun getFilesDir() = directory
        }

    internal suspend fun seededPreset(core: CoreClient): String =
        withTimeout(10_000) { core.events.first { it.optString("kind") == "ready" } }
            .getString("preset")
            .also { assertEquals(it, UUID.fromString(it).toString()) }
}
