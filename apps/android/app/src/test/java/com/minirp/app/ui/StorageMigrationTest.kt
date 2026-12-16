package com.minirp.app.ui

import org.junit.Assert.*
import org.junit.Test

class StorageMigrationTest {
    @Test fun progressIsBoundedEvenWithUnknownOrInvalidCounts() {
        assertNull(StorageMigration(0, 0, 0).progress)
        assertNull(StorageMigration(4, -1, 1).progress)
        assertEquals(0f, StorageMigration(-1, 4, 0).progress)
        assertEquals(.25f, StorageMigration(1, 4, 0).progress)
        assertEquals(1f, StorageMigration(Int.MAX_VALUE, 4, 0).progress)
    }
}
