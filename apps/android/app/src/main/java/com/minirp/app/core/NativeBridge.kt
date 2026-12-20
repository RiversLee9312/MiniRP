package com.minirp.app.core

internal object NativeBridge {
    init {
        System.loadLibrary("minirpbridge")
    }

    external fun create(root: ByteArray, seedDefaultPreset: Boolean, preferredPreset: ByteArray = byteArrayOf()): Long
    external fun enableCodeModeRunVm(handle: Long): Boolean
    external fun supportsEventWait(): Boolean
    external fun waitForEvents(handle: Long): Boolean
    external fun stopWaitingForEvents(handle: Long)

    external fun dispatch(handle: Long, json: ByteArray): ByteArray

    external fun poll(handle: Long): ByteArray

    external fun takeBinary(handle: Long, nonce: ByteArray): ByteArray?

    external fun writeBinary(handle: Long, nonce: ByteArray, value: ByteArray): Boolean

    external fun destroy(handle: Long)
}
