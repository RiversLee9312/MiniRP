package com.minirp.app

import android.database.sqlite.SQLiteDatabase
import java.io.File
import org.json.JSONObject

internal fun File.readPresetLibrary(): JSONObject =
    SQLiteDatabase.openDatabase(absolutePath, null, SQLiteDatabase.OPEN_READONLY).use { db ->
        db.rawQuery(
            "SELECT value FROM records WHERE store = ? AND original = ?",
            arrayOf("preset", JSONObject.quote("root")),
        ).use { rows ->
            check(rows.moveToFirst()) { "Missing preset document" }
            JSONObject(rows.getString(0))
        }
    }
