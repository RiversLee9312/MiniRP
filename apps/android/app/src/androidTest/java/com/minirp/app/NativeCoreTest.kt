package com.minirp.app

import android.content.ContextWrapper
import android.database.sqlite.SQLiteDatabase
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import com.minirp.app.core.CoreClient
import com.minirp.app.core.NativeBridge
import java.io.File
import java.util.UUID
import java.util.zip.ZipFile
import kotlinx.coroutines.*
import kotlinx.coroutines.flow.first
import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class NativeCoreTest : NativeCoreFixture() {
    @Test
    fun readyStartsOnSavedPresetWithoutShowingAnotherPresetFirst() = runBlocking {
        val root = temporary.newFolder()
        val presets = root.resolve("presets").apply { mkdirs() }
        val ids = List(2) { UUID.randomUUID().toString() }
        ids.forEach { id -> presets.resolve("$id.json").writeText(JSONObject().put("name", "Title $id").toString()) }
        suspend fun ready(preferred: String): JSONObject {
            val handle = NativeBridge.create(root.path.toByteArray(), false, preferred.toByteArray())
            assertNotEquals(0L, handle)
            try {
                return withTimeout(10_000) {
                    var result: JSONObject? = null
                    while (result == null) {
                        val batch = JSONArray(NativeBridge.poll(handle).decodeToString())
                        for (i in 0 until batch.length()) {
                            val event = batch.getJSONObject(i)
                            if (event.optString("kind") == "ready") result = event
                        }
                        if (result == null) delay(10)
                    }
                    checkNotNull(result)
                }
            } finally { NativeBridge.destroy(handle) }
        }
        val first = ready("").getString("preset")
        val target = ids.single { it != first }
        val restored = ready(target)
        assertEquals(target, restored.getString("preset"))
        assertEquals("Title $target", restored.getString("preset_name"))
        assertTrue(ready(UUID.randomUUID().toString()).getString("preset") in ids)
    }

    @Test
    fun nativeCoreRestoresPresetAndRoomFromPortableFiles() = runBlocking {
        val directory = temporary.newFolder()
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        fun client(name: String) = CoreClient(
            object : ContextWrapper(app) {
                override fun getFilesDir() = directory.resolve(name).apply { mkdirs() }
            },
            scope,
        )
        fun command(op: String) = JSONObject().put("op", op)
        val source = client("source")
        val target = client("target")
        try {
            val preset = source.query(command("create_preset").put("name", "Portable fixture")
                .put("open", true).put("interview", false)).getString("preset")
            source.send(command("select_chat").put("preset", preset))
            val loaded = withTimeout(10_000) { source.events.first { it.optString("kind") == "loaded" } }
            val room = loaded.getJSONObject("chat").getString("id")
            source.send(command("system_message").put("chat", room).put("preset", preset).put("text", "Persistent Room note"))
            withTimeout(10_000) { source.events.first { it.optString("kind") == "system" } }

            suspend fun export(type: String): File {
                val file = directory.resolve("portable.minirp-$type")
                val result = source.query(
                    command("archive_export").put("type", type).put("preset", preset)
                        .put("room", room).put("path", file.path),
                )
                assertEquals("archive_exported", result.getString("kind"))
                return file
            }
            val roomFile = export("room")
            val db = "conversations/$preset/$room/agents/chat.sqlite"
            ZipFile(roomFile).use {
                assertNotNull(it.getEntry("conversations/$preset/$room.json"))
                assertNotNull(it.getEntry(db))
            }
            suspend fun restore(type: String) {
                val file = export(type)
                val result = target.query(command("archive_import").put("type", type).put("path", file.path))
                assertEquals("archive_imported", result.getString("kind"))
                assertEquals(preset, result.getString("preset"))
            }
            restore("preset")
            assertFalse(directory.resolve("target/workspace/$db").exists())
            restore("save")
            assertTrue(directory.resolve("target/workspace/$db").isFile)
            // Pre-block archives held a full world document per revision. Exercise the first
            // export on device before opening this ordinary (non-ensemble) conversation.
            val root = directory.resolve("target/workspace")
            val restoredLibrary = root.resolve("conversations/$preset/$room.library")
            assertEquals(room, restoredLibrary.readRoomHead().getJSONObject("room").getString("id"))
            // Seed a different, not-yet-migrated room from the portable export.
            // Never patch a live Library or copy an open SQLite database.
            val historyRoom = UUID.randomUUID().toString()
            val record = root.resolve("conversations/$preset/$historyRoom.json")
            val document = ZipFile(roomFile).use { zip ->
                val path = "conversations/$preset/$room.json"
                zip.getInputStream(checkNotNull(zip.getEntry(path))).bufferedReader().use {
                    JSONObject(it.readText()).put("id", historyRoom)
                }
            }
            assertEquals("Persistent Room note", document.getJSONArray("blocks").getJSONObject(0).getString("content"))
            val random = ByteArray(768 * 1024).also { java.util.Random(1500).nextBytes(it) }
            val shared = android.util.Base64.encodeToString(random, android.util.Base64.NO_WRAP)
            // Many revisions reference one incompressible file. Count it once and check every byte.
            val attachmentId = UUID.randomUUID().toString()
            val attachment = root.resolve("attachments/$attachmentId")
            attachment.parentFile!!.mkdirs()
            val large = InstrumentationRegistry.getArguments().getString("largeRoomAttachment") == "true"
            attachment.outputStream().buffered().use { output ->
                val rng = java.util.Random(1501)
                val chunk = ByteArray(64 * 1024)
                repeat(if (large) 256 else 8) {
                    rng.nextBytes(chunk)
                    output.write(chunk)
                }
            }
            val revisions = 32
            val agentDirectory = root.resolve("conversations/$preset/$historyRoom/agents").apply { mkdirs() }
            val sessions = ZipFile(roomFile).use { zip ->
                listOf("chat", "env", "search", "fetch").mapNotNull { role ->
                    val entry = zip.getEntry("conversations/$preset/$room/agents/$role.sqlite") ?: return@mapNotNull null
                    agentDirectory.resolve("$role.sqlite").also { file ->
                        zip.getInputStream(entry).use { input -> file.outputStream().use { output -> input.copyTo(output) } }
                    }
                }
            }
            assertTrue(sessions.any { it.name == "chat.sqlite" })
            repeat(revisions) { index ->
                val revision = index.toString(16).padStart(12, '0')
                val world = root.resolve("versions/$revision/world.json")
                world.parentFile!!.mkdirs()
                sessions.forEach { it.copyTo(world.resolveSibling(it.name)) }
                world.writeText("""{"payload":"$shared","revision":$index}""")
                document.getJSONArray("blocks").put(JSONObject().put("kind", "user")
                    .put("id", "fixture-$index").put("content", "History $index").put("version", revision)
                    .put("attachments", JSONArray().put(JSONObject().put("id", attachmentId)
                        .put("name", "sample.bin").put("mime", "application/octet-stream").put("size", attachment.length()))))
            }
            record.writeText(document.toString())
            val archive = directory.resolve("history.minirp-room")
            val started = android.os.SystemClock.elapsedRealtime()
            val exported = target.query(command("archive_export").put("type", "room").put("preset", preset)
                .put("room", historyRoom).put("path", archive.path), timeoutMillis = 90_000)
            assertEquals("archive_exported", exported.getString("kind"))
            val elapsed = android.os.SystemClock.elapsedRealtime() - started
            androidx.test.platform.app.InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                putString("stream", "Ordinary room history: $elapsed ms, " + archive.length() + " bytes")
            })
            assertTrue(archive.length() < attachment.length() + shared.length.toLong() * revisions / 4)
            ZipFile(archive).use { zip ->
                val entries = zip.entries().asSequence().map { it.name }.toList()
                val portablePath = "conversations/$preset/$historyRoom.json"
                assertNull(zip.getEntry("conversations/$preset/$historyRoom.library"))
                zip.getInputStream(checkNotNull(zip.getEntry(portablePath))).bufferedReader().use {
                    assertEquals(revisions + 1, JSONObject(it.readText()).getJSONArray("blocks").length())
                }
                assertEquals(1, entries.count { it == "attachments/$attachmentId" })
                assertEquals(revisions, entries.count { it.startsWith("versions/") && it.endsWith("/world.json") })
                assertEquals(revisions, entries.count { it.startsWith("versions/") && it.endsWith("/chat.sqlite") })
                assertTrue(entries.count { it.startsWith("version-blocks/") } in 1..(70 + sessions.sumOf { (it.length() + 32767) / 32768 }.toInt()))
            }
            val imported = client("history")
            try {
                val importStarted = android.os.SystemClock.elapsedRealtime()
                val result = imported.query(command("archive_import").put("type", "room").put("path", archive.path),
                    timeoutMillis = 90_000)
                assertEquals("archive_imported", result.getString("kind"))
                val importElapsed = android.os.SystemClock.elapsedRealtime() - importStarted
                androidx.test.platform.app.InstrumentationRegistry.getInstrumentation().sendStatus(2, android.os.Bundle().apply {
                    putString("stream", "Imported $revisions revisions in $importElapsed ms")
                })
                val restoredRoot = directory.resolve("history/workspace")
                val restoredFile = restoredRoot.resolve("attachments/$attachmentId")
                assertEquals(attachment.length(), restoredFile.length())
                attachment.inputStream().use { input ->
                    restoredFile.inputStream().use { output ->
                        val chunk = ByteArray(64 * 1024)
                        val copy = ByteArray(chunk.size)
                        val reader = java.io.DataInputStream(output)
                        while (true) {
                            val count = input.read(chunk)
                            if (count < 0) break
                            reader.readFully(copy, 0, count)
                            assertTrue(chunk.contentEquals(copy))
                        }
                    }
                }
                val restoredRoom = restoredRoot.resolve("conversations/$preset/$historyRoom.library").readRoomHead()
                assertEquals(revisions + 1, restoredRoom.getInt("blocks"))
                repeat(revisions) { index ->
                    val revision = index.toString(16).padStart(12, '0')
                    assertTrue(restoredRoot.resolve("versions/$revision/world.json.blocks").isFile)
                    assertFalse(restoredRoot.resolve("versions/$revision/world.json").exists())
                }
                suspend fun loadedAfter(request: JSONObject? = null): JSONObject {
                    if (request != null) imported.send(request)
                    val event = withTimeout(15_000) {
                        imported.events.first { it.optString("kind") in setOf("loaded", "error") }
                    }
                    assertEquals(event.optString("message"), "loaded", event.getString("kind"))
                    return event
                }
                // Import already selected the room before completing archive_import.
                val points = listOf(16, 0, revisions - 1)
                for (index in points) {
                    val original = if (index == points.first()) loadedAfter()
                        else loadedAfter(command("select_chat").put("preset", preset).put("id", historyRoom))
                    assertEquals(historyRoom, original.getJSONObject("chat").getString("id"))
                    val fork = loadedAfter(command("branch").put("preset", preset).put("chat", historyRoom)
                        .put("mode", "edit").put("block", "fixture-$index"))
                    assertEquals("History $index", fork.getJSONObject("draft").getString("text"))
                    val forkId = fork.getJSONObject("chat").getString("id")
                    assertNotEquals(historyRoom, forkId)
                    val snapshot = directory.resolve("branch-$index.minirp-room")
                    val exportedBranch = imported.query(command("archive_export").put("type", "room")
                        .put("preset", preset).put("room", forkId).put("path", snapshot.path))
                    assertEquals("archive_exported", exportedBranch.getString("kind"))
                    val stored = ZipFile(snapshot).use { zip ->
                        val entry = checkNotNull(zip.getEntry("conversations/$preset/$forkId.json"))
                        zip.getInputStream(entry).bufferedReader().use { JSONObject(it.readText()) }
                    }
                    assertEquals(index, stored.getJSONObject("world").getInt("revision"))
                    assertEquals(shared, stored.getJSONObject("world").getString("payload"))
                    assertTrue(restoredRoot.resolve("conversations/$preset/$forkId/agents/chat.sqlite").isFile)
                }
            } finally { imported.close() }
            target.send(command("select_chat").put("preset", preset).put("id", room))
            val restored = withTimeout(10_000) { target.events.first { it.optString("kind") == "loaded" } }
            assertEquals("Persistent Room note",
                restored.getJSONObject("chat").getJSONArray("blocks").getJSONObject(0).getString("content"))
        } finally {
            source.close()
            target.close()
            scope.cancel()
            directory.deleteRecursively()
        }
    }

    @Test
    fun renamedAppKeepsItsLauncherComponent() {
        val launcher = app.packageManager.getLaunchIntentForPackage(app.packageName)
        assertEquals("MiniRP", app.getString(R.string.app_name))
        assertEquals("com.minichat.app.MainActivity", launcher?.component?.className)
    }

    @Test
    fun presetEditorUsesItsOwnSessionWithoutCreatingAChat() = runBlocking {
        val directory = temporary.newFolder()
        val root =
            contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(root, scope)
        try {
            val initial =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "ready" } }
            assertEquals("", initial.getString("preset"))
            val created =
                core.query(
                    JSONObject()
                        .put("op", "create_preset")
                        .put("open", true)
                        .put("name", "Preset fixture")
                )
            assertEquals("preset_opened", created.getString("kind"))
            assertTrue(created.getBoolean("created"))
            val preset = created.getString("preset")
            assertEquals(preset, UUID.fromString(preset).toString())
            core.send(
                JSONObject()
                    .put("op", "system_message")
                    .put("agent", "preset")
                    .put("preset", preset)
                    .put("text", "Preset-only note")
            )
            withTimeout(10_000) { core.events.first { it.optString("kind") == "system" } }
            val reopened = core.query(JSONObject().put("op", "open_preset").put("preset", preset))
            assertEquals(
                "Preset-only note",
                reopened.getJSONArray("blocks").getJSONObject(0).getString("content"),
            )
            assertFalse(directory.resolve("workspace/conversations").exists())
            core.query(
                JSONObject().put("op", "delete_preset").put("id", preset).put("preset", preset)
            )
            val home = withTimeout(10_000) { core.events.first { it.optString("kind") == "home" } }
            assertEquals("", home.getString("preset"))
            val page = core.query(JSONObject().put("op", "library_page"))
            assertEquals(0, page.getJSONArray("items").length())
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun nativeCoreLoadsLegacyChatAndRunsBuiltInV8Plugin() = runBlocking {
        val directory = temporary.newFolder()
        File(directory, "workspace/presets")
            .apply { mkdirs() }
            .resolve("default.json")
            .writeText("""{"name":"Default"}""")
        val parent = File(directory, "workspace/conversations/default").apply { mkdirs() }
        File(parent, "legacy.json")
            .writeText(
                """{"name":"Old","chat":{"history":[{"role":"user","content":"旧记录🙂"}]},"trace":[false,null],"blocks":{}}"""
            )
        val context =
            contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope, seedDefaultPreset = true)
        try {
            val preset = seededPreset(core)
            val migrated =
                core
                    .query(JSONObject().put("op", "library_page").put("preset", preset))
                    .getJSONArray("items")
                    .getJSONObject(0)
                    .getString("id")
            assertEquals(migrated, UUID.fromString(migrated).toString())
            core.send(
                JSONObject().put("op", "select_chat").put("preset", preset).put("id", migrated)
            )
            val loaded =
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            assertEquals(
                "旧记录🙂",
                loaded
                    .getJSONObject("chat")
                    .getJSONArray("blocks")
                    .getJSONObject(0)
                    .getString("content"),
            )
        } finally {
            core.close()
            scope.cancel()
        }
    }

    @Test
    fun packagedCoreRepairsAnOldPreviewInAStoredRetryBranch() = runBlocking {
        val directory = temporary.newFolder()
        val workspace = directory.resolve("workspace")
        val preset = UUID.randomUUID().toString()
        workspace.resolve("presets").apply { mkdirs() }.resolve("$preset.json")
            .writeText("""{"name":"Legacy title fixture","chat_mode":"ensemble"}""")
        val rooms = workspace.resolve("conversations/$preset").apply { mkdirs() }
        val message = "Synthetic conversation material that must never become a branch title."
        val pollutedName = "Branch of $message"
        fun createRoom(name: String, source: String? = null, parent: String? = null,
            withMessage: Boolean = false, ensemble: Boolean? = false): String {
            val id = UUID.randomUUID().toString()
            val room = JSONObject().put("id", id).put("name", name).put("blocks", JSONArray())
                .put("messages", if (withMessage) JSONArray().put(JSONObject().put("role", "user").put("content", message)) else JSONArray())
            if (ensemble != null) room.put("mode", if (ensemble) "ensemble" else "character")
            if (source != null) room.put("title_source", source)
            if (parent != null) room.put("parent_chat", parent)
            rooms.resolve("$id.json").writeText(room.toString())
            return id
        }
        val original = createRoom("", withMessage = true)
        val branch = createRoom(pollutedName, "branch", original)
        val retry = createRoom(pollutedName, "branch", branch)
        val manual = createRoom(message, "manual")
        val ensemble = createRoom("", ensemble = true)
        val legacyEnsemble = createRoom("", ensemble = null)
        SQLiteDatabase.openOrCreateDatabase(workspace.resolve("catalog-uuid.sqlite"), null).use { db ->
            db.execSQL("CREATE TABLE retry_lineage(scope TEXT NOT NULL,parent TEXT NOT NULL,child TEXT NOT NULL,PRIMARY KEY(scope,child))")
            db.execSQL("INSERT INTO retry_lineage(scope,parent,child) VALUES(?,?,?)", arrayOf(preset, branch, retry))
        }
        val context = contextFor(directory)
        val scope = CoroutineScope(SupervisorJob() + Dispatchers.IO)
        val core = CoreClient(context, scope)
        try {
            val entries = core.query(JSONObject().put("op", "library_page").put("preset", preset).put("limit", 100))
                .getJSONArray("items")
            val rows = (0 until entries.length()).map(entries::getJSONObject)
            assertEquals(message, rows.single { it.getString("id") == manual }.getString("name"))
            assertTrue(rows.single { it.getString("id") == ensemble }.getBoolean("ensemble"))
            assertTrue(rows.single { it.getString("id") == legacyEnsemble }.getBoolean("ensemble"))
            assertFalse(rows.single { it.getString("id") == original }.getBoolean("ensemble"))
            val branchRow = rows.single { it.getString("id") in setOf(branch, retry) }
            assertEquals("", branchRow.getString("name"))
            assertTrue(branchRow.getBoolean("untitled_branch"))
            assertFalse(branchRow.getBoolean("ensemble"))
            val loaded = async(start = CoroutineStart.UNDISPATCHED) {
                withTimeout(10_000) { core.events.first { it.optString("kind") == "loaded" } }
            }
            core.send(JSONObject().put("op", "select_chat").put("preset", preset).put("id", retry))
            val selected = loaded.await().getJSONObject("chat")
            assertEquals(retry, selected.getString("id"))
            assertEquals("", selected.getString("name"))
            assertTrue(selected.getBoolean("untitled_branch"))
            assertFalse(selected.getBoolean("ensemble"))
        } finally {
            core.close()
            scope.cancel()
        }
    }
}
