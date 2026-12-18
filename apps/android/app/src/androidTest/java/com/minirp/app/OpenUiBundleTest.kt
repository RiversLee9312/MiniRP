package com.minirp.app

import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.OpenUiPreview
import kotlinx.coroutines.runBlocking
import org.json.JSONObject
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class OpenUiBundleTest {
    @Test
    fun packagedRendererLoadsMarkdownInAnOfflinePreview() = runBlocking {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val preview = OpenUiPreview(context) { null }
        val program = "root = Markdown(\"Balance: **42**\")"
        val result = preview.render(JSONObject().put("open_ui", program).put("width", 320))
        assertTrue(result.toString(), result.optBoolean("ok"))
        val text = result.getJSONObject("view").getString("text")
        assertTrue(result.toString(), text.contains("Balance: 42"))
        assertFalse(result.toString(), text.contains("**42**"))
    }
}
