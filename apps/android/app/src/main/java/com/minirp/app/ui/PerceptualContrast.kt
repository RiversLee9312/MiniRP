package com.minirp.app.ui

import kotlin.math.pow

// APCA 0.0.98G reference equations for opaque sRGB and black or white title text.
internal object PerceptualContrast {
    const val titleMinimum = 60f
    private const val blackThreshold = .022f
    private val channels = FloatArray(256) { (it / 255f).pow(2.4f) }
    private val blackLightness = blackThreshold.pow(1.414f).pow(.57f)

    fun luminance(red: Int, green: Int, blue: Int): Float =
        .2126729f * channels[red] + .7151522f * channels[green] + .072175f * channels[blue]

    fun blackOn(background: Float): Float = lightnessContrast((softBlack(background).pow(.56f) - blackLightness) * 1.14f)

    fun whiteOn(background: Float): Float = lightnessContrast((1f - softBlack(background).pow(.65f)) * 1.14f)

    private fun softBlack(value: Float) =
        if (value < blackThreshold) value + (blackThreshold - value).pow(1.414f) else value

    private fun lightnessContrast(value: Float) = if (value < .1f) 0f else (value - .027f) * 100f
}
