package com.minirp.app

import java.util.concurrent.atomic.AtomicInteger

// Model requests arrive on MockWebServer threads. Each consumes one named step.
internal class ModelReplySequence<T : Enum<T>>(private val steps: List<T>) {
    private val index = AtomicInteger()
    val count get() = index.get()
    val complete get() = count >= steps.size

    fun next(): T = steps.getOrNull(index.getAndIncrement())
        ?: error("Unexpected model request after ${steps.last()}")

    override fun toString() = steps.getOrNull(count)?.name ?: "complete"
}
