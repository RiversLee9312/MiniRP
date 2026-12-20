package com.minirp.app.core

import android.content.Context
import java.io.InputStream
import java.security.MessageDigest

/** The Android rootfs keeps the shared Alpine image identity used by the
 * desktop checkpoint format, without shipping its virtual-machine boot files. */
internal class ContainerImages(private val context: Context) {
    private val manifest by lazy {
        context.assets.open("proot/image.sha256").use { input -> input.readBytes() }.also { bytes ->
            check(bytes.size in 1..1024)
            val lines = bytes.toString(Charsets.US_ASCII).lineSequence().filter(String::isNotEmpty).toList()
            val names = listOf("kernel", "initrd.img", "root.squashfs")
            check(lines.size == names.size && lines.zip(names).all { (line, name) ->
                line.matches(Regex("[0-9a-f]{64}  ${Regex.escape(name)}"))
            }) { "Invalid shared Alpine image manifest." }
        }
    }

    val id: String by lazy { hash(manifest.inputStream()) }

    fun verify() {
        val expected = context.assets.open("proot/rootfs.sha256").bufferedReader(Charsets.US_ASCII).use { it.readText().trimEnd() }
        check(expected.matches(Regex("[0-9a-f]{64}  rootfs\\.tar"))) { "Invalid PRoot image manifest." }
        val actual = context.assets.open("proot/rootfs.tar").use(::hash)
        check(expected == "$actual  rootfs.tar") { "PRoot Linux image checksum mismatch." }
    }

    private fun hash(input: InputStream): String {
        val digest = MessageDigest.getInstance("SHA-256")
        val buffer = ByteArray(65536)
        while (true) {
            val size = input.read(buffer)
            if (size < 0) break
            digest.update(buffer, 0, size)
        }
        return digest.digest().joinToString("") { "%02x".format(it) }
    }
}
