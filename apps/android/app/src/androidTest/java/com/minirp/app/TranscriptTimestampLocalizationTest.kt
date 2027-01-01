package com.minirp.app

import com.minirp.app.ui.formatTranscriptTimestamp
import java.time.LocalDate
import java.time.ZoneId
import java.util.Locale
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class TranscriptTimestampLocalizationTest {
    @Test
    fun transcriptUsesLocalizedDigitsForTheDateAndTheSelectedClock() {
        val locale = Locale.forLanguageTag("ne-NP-u-nu-deva")
        val date = LocalDate.of(2026, 10, 16)
        val sentAt = date.atTime(17, 5).atZone(ZoneId.systemDefault()).toInstant().toEpochMilli()
        val today = LocalDate.of(2027, 1, 1)

        val clock24 = formatTranscriptTimestamp(sentAt, locale, today, is24Hour = true)
        val clock12 = formatTranscriptTimestamp(sentAt, locale, today, is24Hour = false)

        assertTrue(clock24, "२०२६" in clock24 && "१७:०५" in clock24)
        assertTrue(clock12, "२०२६" in clock12 && "५:०५" in clock12)
        assertFalse(clock12, "१७:०५" in clock12)
    }
}
