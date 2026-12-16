package com.minirp.app.ui

import org.junit.Assert.*
import org.junit.Test

class RetryBranchTest {
    @Test
    fun invalidOrAmbiguousSiblingsCannotOfferSwitches() {
        fun parse(index: Int, vararg ids: String?) = RetryBranches.parse(ids.size, index) { ids[it] }
        assertNull(parse(0))
        assertNull(parse(0, "only"))
        assertNull(parse(-1, "a", "b"))
        assertNull(parse(2, "a", "b"))
        assertNull(parse(0, "a", null))
        assertNull(parse(0, "a", " "))
        assertNull(parse(0, "a", "b", "a"))
    }

    @Test
    fun preservesServerOrderAcrossEveryPosition() {
        val ids = listOf("original", "z-retry", "a-retry")
        for (index in ids.indices) {
            val branches = requireNotNull(RetryBranches.parse(ids.size, index, ids::get))
            assertEquals(ids, branches.ids)
            assertEquals(index, branches.index)
        }
    }
}
