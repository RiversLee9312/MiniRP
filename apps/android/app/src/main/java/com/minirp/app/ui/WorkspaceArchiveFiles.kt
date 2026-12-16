package com.minirp.app.ui

import android.app.Application
import android.net.Uri
import com.minirp.app.core.CoreClient
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.util.UUID
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import org.json.JSONObject

internal class WorkspaceArchiveFiles(
    private val application: Application,
    private val client: suspend () -> CoreClient,
) {
    suspend fun export(uri: Uri, request: JSONObject, progress: suspend (Int) -> Unit) = stagingFile { file ->
        client().exportArchive(request.put("path", file.path)) { percent ->
            withContext(Dispatchers.Main.immediate) { progress(percent) }
        }
        withContext(Dispatchers.IO) {
            val resolver = application.contentResolver
            checkNotNull(resolver.openOutputStream(uri, "wt")) { "Could not open the export destination." }.use { output ->
                file.inputStream().use { input -> copyArchive(input, output, Long.MAX_VALUE, file.length()) {
                    progress(90 + it / 10)
                } }
            }
        }
    }

    suspend fun import(uri: Uri, type: String) = stagingFile { file ->
        withContext(Dispatchers.IO) {
            val resolver = application.contentResolver
            checkNotNull(resolver.openInputStream(uri)) { "Could not open the archive." }.use { input ->
                file.outputStream().use { output -> copyArchive(input, output, 9L * 1024 * 1024 * 1024) }
            }
        }
        client().query(JSONObject().put("op", "archive_import").put("type", type).put("path", file.path), timeoutMillis = null)
    }

    private suspend fun stagingFile(operation: suspend (File) -> Unit) {
        val file = application.cacheDir.resolve("transfer-"+UUID.randomUUID())
        try {
            operation(file)
        } finally {
            file.delete()
        }
    }

    private suspend fun copyArchive(input: InputStream, output: OutputStream, limit: Long,
        total: Long = 0, progress: suspend (Int) -> Unit = {}) {
        var reported = -1
        val buffer = ByteArray(65536)
        var size = 0L
        while (true) {
            currentCoroutineContext().ensureActive()
            val count = input.read(buffer)
            if (count < 0) return
            size += count
            check(size <= limit) { "The workspace archive exceeds its size limit." }
            output.write(buffer, 0, count)
            if (total > 0) {
                val percent = (size * 100 / total).toInt().coerceAtMost(99)
                if (percent != reported) {
                    reported = percent
                    withContext(Dispatchers.Main.immediate) { progress(percent) }
                }
            }
        }
    }
}
