package com.minirp.app

import android.os.ParcelFileDescriptor
import android.os.Bundle
import android.os.SystemClock
import android.util.Log
import androidx.test.platform.app.InstrumentationRegistry

internal fun profileFrames(packageName: String, tag: String, phase: String, action: () -> Unit) {
    val instrumentation = InstrumentationRegistry.getInstrumentation()
    val automation = instrumentation.uiAutomation
    fun sample(reset: Boolean): String {
        val command = "dumpsys gfxinfo $packageName" + if (reset) " reset" else ""
        return ParcelFileDescriptor.AutoCloseInputStream(automation.executeShellCommand(command))
            .bufferedReader().use { it.readText() }
    }
    sample(reset = true)
    action()
    SystemClock.sleep(400) // Allow render-thread counters to arrive before reading them.
    val stats = sample(reset = false)
    fun metric(pattern: String) = Regex(pattern).find(stats)?.groupValues?.get(1)?.toInt()
    val frames = metric("Total frames rendered: (\\d+)")
    val late = metric("Janky frames: (\\d+)")
    val p95 = metric("95th percentile: (\\d+)ms")
    check(frames != null && frames > 0 && late != null && p95 != null) { "No frame sample for $phase" }
    val result = "$phase frames=$frames late=$late p95Ms=$p95"
    Log.i(tag, result)
    instrumentation.sendStatus(0, Bundle().apply { putString("stream", "\n$result\n") })
}
