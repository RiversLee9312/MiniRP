package com.minirp.app.core

import android.content.Context
import androidx.core.content.ContextCompat
import java.util.Locale

internal fun Context.localizedAppContext(): Context = ContextCompat.getContextForLanguage(this)

internal fun Context.appLocale(): Locale = localizedAppContext().resources.configuration.locales[0]
