package com.minirp.app

import android.app.Service
import android.content.Intent
import android.os.Bundle
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.Message
import android.os.Messenger
import android.os.ParcelFileDescriptor
import android.os.RemoteException

/** Only enabled in an isolated QA APK with the explicitly staged probe. */
class ProotFdProbeService : Service() {
    private val receiver = Messenger(Handler(Looper.getMainLooper()) { request ->
        val data = request.data
        val directory = data.getParcelable("directory", ParcelFileDescriptor::class.java)
        val file = data.getParcelable("file", ParcelFileDescriptor::class.java)
        val report = runCatching {
            if (data.getBoolean("ping")) {
                "alive"
            } else {
                requireNotNull(file)
                System.loadLibrary("minirp_proot_fd_probe")
                probe(directory?.fd ?: -1, file.fd, data.getString("outside") ?: error("Missing synthetic path"))
            }
        }.getOrElse { "probe_error=${it.javaClass.simpleName}" }
        directory?.close()
        file?.close()
        val response = Message.obtain(null, 1).apply {
            this.data = Bundle().apply {
                putInt("uid", android.os.Process.myUid())
                putString("report", report)
            }
        }
        try {
            request.replyTo.send(response)
        } catch (_: RemoteException) {
            // The requesting instrumentation process has already exited.
        }
        true
    })

    private external fun probe(directory: Int, file: Int, outside: String): String

    override fun onBind(intent: Intent?): IBinder = receiver.binder
}
