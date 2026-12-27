package com.minirp.app.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class PerceptualContrastTest {
    @Test fun purpleChoosesTheLegiblePolarity() {
        val purple = PerceptualContrast.luminance(167, 89, 251)
        assertEquals(38.80f, PerceptualContrast.blackOn(purple), .02f)
        assertEquals(70.78f, PerceptualContrast.whiteOn(purple), .02f)
        assertTrue(PerceptualContrast.whiteOn(purple) >= PerceptualContrast.titleMinimum)
    }

    @Test fun resultsPreserveDarkAndLightPolarity() {
        assertEquals(0f, PerceptualContrast.blackOn(0f), 0f)
        assertEquals(0f, PerceptualContrast.whiteOn(1f), 0f)
        assertEquals(106.04f, PerceptualContrast.blackOn(1f), .02f)
        assertEquals(107.88f, PerceptualContrast.whiteOn(0f), .02f)
    }
}
