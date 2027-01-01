package com.minirp.app

import com.minirp.app.core.PluginSigner
import android.database.sqlite.SQLiteDatabase
import android.content.res.AssetManager
import java.io.File
import java.security.MessageDigest
import java.util.Base64
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream
import org.json.JSONObject

internal fun assetWatchFixtureFiles(assets: AssetManager): Map<String, ByteArray> = buildMap {
    put("manifest.library", assets.open("asset-watch-android/manifest.library").use { it.readBytes() })
    put("guide.library", assets.open("asset-watch-android/guide.library").use { it.readBytes() })
    put("index.js", assets.open("asset-watch/index.js").use { it.readBytes() })
}

internal fun fixtureManifest(directory: File, json: String): ByteArray {
    directory.mkdirs()
    val file = File.createTempFile("fixture", ".library", directory)
    try {
        SQLiteDatabase.openOrCreateDatabase(file, null).use { db ->
            db.execSQL("PRAGMA application_id = 0x4D52504C")
            db.version = 1
            db.execSQL("CREATE TABLE stores(name TEXT PRIMARY KEY, options TEXT, next_key INTEGER)")
            db.execSQL("INSERT INTO stores VALUES('manifest','{}',1)")
            db.execSQL("CREATE TABLE records(id INTEGER PRIMARY KEY,store TEXT,key TEXT,original TEXT,value TEXT)")
            db.execSQL("INSERT INTO records VALUES(1,'manifest','S0072006F006F0074',?,?)",
                arrayOf(JSONObject.quote("root"), JSONObject(json).put("skillContractVersion", 4).toString()))
        }
        return file.readBytes()
    } finally {
        SQLiteDatabase.deleteDatabase(file)
    }
}

internal fun writeSignedPlugin(
    workspace: File,
    preset: String,
    id: String,
    files: Map<String, ByteArray>,
    archive: File = workspace.resolve("plugins/$id.plugin"),
): File {
    val entries = files.toSortedMap()
    val digest = MessageDigest.getInstance("SHA-256")
    val payload = buildString {
        append("MCPLUGIN/2\n")
        for ((path, bytes) in entries) {
            append(digest.digest(bytes).joinToString("") { "%02X".format(it.toInt() and 0xff) })
            append('\t').append(path).append('\n')
        }
    }
    val signer = workspace.resolve("preset_sessions/$preset/plugin_projects/$id").apply { mkdirs() }.resolve("signer.json")
    val request = JSONObject().put("path", signer.path)
        .put("payload", Base64.getEncoder().encodeToString(payload.toByteArray()))
    val signature = PluginSigner.sign(workspace, request).getString("signature")
    entries["META-INF/minichat.p7s"] = Base64.getDecoder().decode(signature)
    archive.parentFile?.mkdirs()
    ZipOutputStream(archive.outputStream()).use { zip ->
        for ((path, bytes) in entries) {
            zip.putNextEntry(ZipEntry(path))
            zip.write(bytes)
            zip.closeEntry()
        }
    }
    return archive
}
