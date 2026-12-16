package com.minirp.app

import android.database.sqlite.SQLiteDatabase
import com.minirp.app.core.NativeBridge
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import org.json.JSONObject

/** Build a modern fixture through the production writer without installing its old JSON source. */
internal fun File.writePresetLibrary(preset: String, json: String) {
    val presets = resolve("presets").apply { mkdirs() }
    val seed = Files.createTempDirectory(toPath(), "preset-seed").toFile()
    try {
        val source = seed.resolve("presets").apply { mkdirs() }
        source.resolve("$preset.json").writeText(JSONObject(json).put("id", preset).toString())
        val engine = NativeBridge.create(seed.path.toByteArray(), false, preset.toByteArray())
        check(engine != 0L) { "Failed to create the preset fixture" }
        NativeBridge.destroy(engine)
        Files.move(source.resolve("$preset.library").toPath(), presets.resolve("$preset.library").toPath(),
            StandardCopyOption.REPLACE_EXISTING)
    } finally {
        seed.deleteRecursively()
    }
}

internal fun File.readPresetLibrary(): JSONObject = readLibraryRecord("preset", "root")

/** Read the committed room header without loading or altering message pages. */
internal fun File.readRoomHead(): JSONObject = readLibraryRecord("head", "current")

private fun File.readLibraryRecord(store: String, key: String): JSONObject =
    SQLiteDatabase.openDatabase(absolutePath, null, SQLiteDatabase.OPEN_READONLY, { _ ->
        error("Unable to read the fixture Library")
    }).use { db ->
        db.rawQuery(
            "SELECT value FROM records WHERE store = ? AND original = ?",
            arrayOf(store, JSONObject.quote(key)),
        ).use { rows ->
            check(rows.moveToFirst()) { "Missing $store record" }
            JSONObject(rows.getString(0))
        }
    }
