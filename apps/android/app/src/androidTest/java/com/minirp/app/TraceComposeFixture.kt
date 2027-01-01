package com.minirp.app

import android.content.Context
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.test.core.app.ApplicationProvider
import org.junit.Rule

abstract class TraceComposeFixture {
    @get:Rule val compose = createComposeRule()

    protected fun label(id: Int) = ApplicationProvider.getApplicationContext<Context>().getString(id)
}
