package com.minirp.app.core

import kotlin.coroutines.resume
import kotlinx.coroutines.suspendCancellableCoroutine

/** Wait on an IO thread and latch the core's stop signal on coroutine cancellation. */
internal suspend fun awaitNativeEvents(wait: () -> Boolean, stop: () -> Unit): Boolean =
    suspendCancellableCoroutine { waiting ->
        // A parent can cancel before the native wait starts. The stop signal
        // is latched, so that reader can still return and join before destroy.
        waiting.invokeOnCancellation { stop() }
        if (waiting.isActive) waiting.resume(wait())
    }
