package com.minirp.app

import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.ui.OpenUiPreview
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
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

    @Test
    fun longPreviewResultUsesLosslessAndroidBridgeFrames() = runBlocking {
        val context = InstrumentationRegistry.getInstrumentation().targetContext
        val preview = OpenUiPreview(context) { null }
        val longText = "长状态" + "状".repeat(45_000) + "😀尾部"
        val label = "控件" + "标".repeat(150) + "😀"
        val program = "root = Col([Title(\"Long preview\"), Text(\$blob), " +
            "Button(${JSONObject.quote(label)}, @Set(\$blob, ${JSONObject.quote(longText)}))])\n" +
            "\$blob = \"初始\""
        val request = JSONObject()
            .put("open_ui", program)
            .put("steps", JSONArray().put(JSONObject().put("control", label)))
            .put("width", 320)
        val result = preview.render(request)
        assertTrue(result.optJSONArray("diagnostics")?.toString() ?: result.optString("error", "preview failed"),
            result.optBoolean("ok"))
        val viewText = result.getJSONObject("view").getString("text")
        assertTrue("view text length ${viewText.length}", viewText.contains(longText))
        val state = result.getJSONObject("state")
        assertTrue("state keys ${state.keys().asSequence().toList()}",
            state.optString("\$blob").contains("尾部"))
    }
}
