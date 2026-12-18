package com.minirp.app.ui

import com.minirp.app.data.AssetUrl
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class AssetUrlTest {
    @Test fun canonicalAssetUrlHasAnExplicitType() {
        val href = "minirp://assets/test.fixture/guide-1.txt"
        val url = requireNotNull(AssetUrl.parse(href))
        assertEquals("asset", url.type)
        assertEquals(href, url.href)
    }

    @Test fun rejectsInvalidSchemesAuthoritiesAndPaths() {
        for (href in listOf(
            "minichat://assets/test.fixture/guide", "https://example.invalid/guide",
            "minirp://assets/test/guide", "minirp://assets/test.fixture/.secret",
            "minirp://assets/test.fixture/sub/guide", "minirp://assets/test.fixture/guide?query=1",
            "minirp://assets/Test.fixture/guide", "minirp://assets/test.fixture/../guide",
        )) assertNull(href, AssetUrl.parse(href))
    }
}
