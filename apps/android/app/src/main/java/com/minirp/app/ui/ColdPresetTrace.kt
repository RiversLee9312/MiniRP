package com.minirp.app.ui

import android.os.Trace

internal inline fun <T> presetTrace(section: String, block: () -> T): T {
    Trace.beginSection(section)
    try {
        return block()
    } finally {
        Trace.endSection()
    }
}
