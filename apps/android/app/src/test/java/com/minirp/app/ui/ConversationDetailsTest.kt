package com.minirp.app.ui

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class ConversationDetailsTest {
    @Test
    fun cachedAndReasoningTokensAreSubsetsOfInputAndOutput() {
        val usage = ConversationDetails(inputTokens = 300, outputTokens = 40, cachedTokens = 125, reasoningTokens = 20)
        assertEquals(340L, usage.totalTokens)
        assertEquals(0L, ConversationDetails(inputTokens = 0, outputTokens = 0).totalTokens)
        assertNull(usage.copy(inputTokens = null).totalTokens)
        assertNull(usage.copy(outputTokens = null).totalTokens)
        assertNull(usage.copy(inputTokens = Long.MAX_VALUE).totalTokens)
    }

    @Test
    fun contextRatioUsesOnlyTheLatestInputAndRequiresAKnownLimit() {
        val usage = ConversationDetails(inputTokens = 6000, outputTokens = 1000, contextTokens = 500, contextWindow = 2000)
        assertEquals(.25, usage.contextRatio!!, .0001)
        assertEquals(1.25, usage.copy(contextTokens = 2500, estimated = true).contextRatio!!, .0001)
        assertNull(usage.copy(contextTokens = null).contextRatio)
        assertNull(usage.copy(contextWindow = 0).contextRatio)
        assertNull(usage.copy(contextWindow = null).contextRatio)
    }
}
