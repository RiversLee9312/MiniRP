package com.minirp.app.core

import android.content.Context
import java.io.File
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import org.json.JSONObject

internal class ContainerHost(context: Context, private val workspace: File) {
    private val gate = Mutex()
    private val images = ContainerImages(context)
    private val store = LayerFsHost(context, workspace)
    private val proot = ProotContainerRunner(context, workspace, store)
    private var verified = false

    suspend fun handle(event: JSONObject): JSONObject {
        val kind = event.getString("kind")
        if (kind == "layerfs_store") return store.handle(event)
        if (kind in setOf("container_opened", "container_checkpoint", "container_published", "container_stop")) return proot.control(event)
        proot.requireAvailable()
        val id = images.id
        check(event.optString("image").ifBlank { id } == id) { "This workspace was created with a different container image." }
        gate.withLock {
            if (!verified) {
                images.verify()
                verified = true
            }
        }
        if (event.getString("kind") == "container_runtime") return JSONObject().put("image", id)
            .put("room_vm", true).put("guest_arch", "aarch64").put("backend", "proot").put("workspace_storage", "layerfs")
        check(event.getString("backend") == "proot") { "The Android workspace requires PRoot." }
        val run = event.getString("run")
        require(run.matches(Regex("[0-9a-f]{12}")))
        return proot.run(workspace.resolve("container-runs").resolve(run), event)
    }
}
