package com.minirp.app.ui

// Shared wire contract with apps/android/genui/transport.mjs.
internal const val OpenUiWebMessageLimit = 40_000
internal const val OpenUiFrameType = "__minirp_frame"
internal const val OpenUiMaxReassembledChars = 8 * 1024 * 1024
internal const val OpenUiMaxFrames = 4096

internal sealed interface OpenUiFrameResult {
    data object Pending : OpenUiFrameResult
    data class Complete(val message: String) : OpenUiFrameResult
    data class Rejected(val code: String, val message: String) : OpenUiFrameResult
}

/**
 * Lossless, ordered reassembly for one authorized preview invocation.
 * It is intentionally independent of Android classes so the same bounds can
 * be exercised by local JVM tests.
 */
internal class OpenUiFrameAssembler(
    private val maxReassembledChars: Int = OpenUiMaxReassembledChars,
    private val maxFrames: Int = OpenUiMaxFrames,
) {
    private var activeStream: String? = null
    private var expectedTotal = 0
    private var nextIndex = 0
    private var retained = 0
    private val builder = StringBuilder()
    private var completedStream: String? = null

    fun accept(
        stream: String,
        index: Int,
        total: Int,
        data: String,
        frameChars: Int,
    ): OpenUiFrameResult {
        if (frameChars !in 1..OpenUiWebMessageLimit)
            return reject(
                "preview-frame-limit",
                "A preview message exceeded the $OpenUiWebMessageLimit-character WebView frame limit.",
            )
        if (stream.isEmpty() || stream.length > 160)
            return reject("preview-frame-invalid", "The preview frame stream identifier is invalid.")
        if (total !in 1..maxFrames)
            return reject("preview-frame-invalid", "The preview frame count is outside the supported range.")
        if (index !in 0 until total)
            return reject("preview-frame-invalid", "The preview frame index is invalid.")
        val streamActive = activeStream
        if (streamActive == null) {
            if (stream == completedStream)
                return reject("preview-frame-duplicate", "The preview frame stream was already completed.")
            if (index != 0)
                return reject("preview-frame-order", "The preview frame stream must start at index 0.")
            if (data.length > maxReassembledChars)
                return reject("preview-too-large", "The preview result exceeded the $maxReassembledChars-character reassembly limit.")
            try {
                builder.setLength(0)
                builder.ensureCapacity(minOf(maxReassembledChars, data.length + 64))
                builder.append(data)
            } catch (_: OutOfMemoryError) {
                return reject("resource_exhausted", "The preview result could not be assembled in memory.")
            }
            retained = data.length
            activeStream = stream
            expectedTotal = total
            nextIndex = 1
            if (total == 1) return complete()
            return OpenUiFrameResult.Pending
        }
        if (stream != streamActive)
            return reject(
                "preview-frame-order",
                "Preview frames from different messages were interleaved.",
                closeActive = true,
            )
        if (total != expectedTotal || index != nextIndex)
            return reject(
                "preview-frame-order",
                "Preview frames arrived out of order.",
                closeActive = true,
            )
        if (data.length > maxReassembledChars - retained)
            return reject(
                "preview-too-large",
                "The preview result exceeded the $maxReassembledChars-character reassembly limit.",
                closeActive = true,
            )
        try {
            builder.append(data)
        } catch (_: OutOfMemoryError) {
            return reject("resource_exhausted", "The preview result could not be assembled in memory.", closeActive = true)
        }
        retained += data.length
        nextIndex++
        if (nextIndex == expectedTotal) return complete()
        return OpenUiFrameResult.Pending
    }

    /** Closes any partial stream and forgets the completed stream identifier. */
    fun reset() {
        clearActive()
        completedStream = null
    }

    private fun complete(): OpenUiFrameResult {
        val text = builder.toString()
        completedStream = activeStream
        clearActive()
        return OpenUiFrameResult.Complete(text)
    }

    private fun clearActive() {
        activeStream = null
        expectedTotal = 0
        nextIndex = 0
        retained = 0
        builder.setLength(0)
    }

    private fun reject(code: String, message: String, closeActive: Boolean = false): OpenUiFrameResult {
        if (closeActive) clearActive()
        return OpenUiFrameResult.Rejected(code, message)
    }
}
