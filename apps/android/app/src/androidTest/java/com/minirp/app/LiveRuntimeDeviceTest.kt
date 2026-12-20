package com.minirp.app

import android.content.Context
import android.content.ContextWrapper
import android.os.Bundle
import android.util.Base64
import androidx.test.core.app.ApplicationProvider
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.CoreClient
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith

/** Live-model acceptance against the installed ARM64 app, using an isolated workspace. */
@RunWith(AndroidJUnit4::class)
class LiveRuntimeDeviceTest {
    @get:Rule
    val temporary = TemporaryFolder(ApplicationProvider.getApplicationContext<Context>().cacheDir)

    @Test
    fun exerciseRuntimeWithRealModel() = runBlocking<Unit> {
        val instrumentation = InstrumentationRegistry.getInstrumentation()
        val supplied = InstrumentationRegistry.getArguments().getString("runtimeSpec")
        assumeTrue("Pass the live-model fixture from the host coordinator", supplied != null)
        val spec = JSONObject(String(Base64.decode(supplied, Base64.DEFAULT), Charsets.UTF_8))
        val app = ApplicationProvider.getApplicationContext<Context>()
        val directory = temporary.newFolder()
        val context = object : ContextWrapper(app) { override fun getFilesDir() = directory }
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val workspace = directory.resolve("workspace")
        val attachmentId = spec.getString("attachmentId")
        workspace.resolve("attachments").apply { mkdirs() }.resolve(attachmentId).writeText(
            (1..180).joinToString("\n", postfix = "\n") { index ->
                if (index == 93) "校验签章：${spec.getString("stamp")}。状态：已核验。"
                else "Log entry $index: maintenance complete; routine observations."
            },
        )
        try {
            CoreClient(context, scope).use { core ->
                core.send(JSONObject().put("op", "configure").put("provider", spec.getJSONObject("provider")))
                val preset = core.query(JSONObject().put("op", "create_preset").put("name", "Live runtime fixture")
                    .put("open", true).put("interview", false)).getString("preset")
                var room = ""
                val turns = spec.getJSONArray("turns")
                for (index in 0 until turns.length()) {
                    val turn = turns.getJSONObject(index)
                    val role = turn.getString("agent")
                    if (role != "preset" && room.isEmpty()) {
                        core.send(JSONObject().put("op", "select_chat").put("preset", preset))
                        room = withTimeout(20_000) {
                            core.events.first { it.optString("kind") == "loaded" }
                                .getJSONObject("chat").getString("id")
                        }
                    }
                    val command = JSONObject().put("op", "message").put("agent", role)
                        .put("preset", preset).put("text", turn.getString("prompt"))
                    if (role != "preset") command.put("chat", room)
                    if (turn.optBoolean("attachment")) command.put("attachments", JSONArray().put(
                        JSONObject().put("id", attachmentId).put("name", "fixture.md").put("mime", "text/markdown"),
                    ))
                    val started = System.currentTimeMillis()
                    core.send(command)
                    val result = withTimeout(300_000) {
                        core.events.first { item ->
                            val kind = item.optString("kind")
                            check(kind != "error") { "Native Agent turn failed: ${item.optString("code", "runtime_error")}" }
                            kind == "completed" && item.optString("agent") == role
                        }
                    }
                    val receipt = Bundle().apply {
                        putString("runtimeReceipt", JSONObject().put("label", turn.getString("label"))
                            .put("reply", result.optString("text"))
                            .put("millis", System.currentTimeMillis() - started).toString())
                    }
                    instrumentation.sendStatus(0, receipt)
                    assertTrue("The Agent completed without a reply", result.optString("text").isNotBlank())
                }
            }
        } finally {
            scope.cancel()
        }
    }
}
