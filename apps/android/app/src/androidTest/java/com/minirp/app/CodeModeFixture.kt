package com.minirp.app

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue

internal object CodeModeFixture {
    fun assetUrls(vararg hrefs: String): JSONArray = JSONArray(hrefs.map { href ->
        JSONObject().put("type", "asset").put("href", href)
    })

    fun assetHref(url: JSONObject): String {
        check(url.getString("type") == "asset" && url.length() == 2)
        return url.getString("href")
    }

    fun createFile(name: String, mime: String = "application/octet-stream", text: String = ""): String = """
        const root = await api.Storage.getContainerAssetURL("session", {});
        const file = await api.ContainerFS.getFile(root, ${JSONObject.quote(name)}, {create:true,mime:${JSONObject.quote(mime)}});
        const url = await api.ContainerFS.open(file, ["read", "write"]);
        await api.Assets.write(url, new Blob([${JSONObject.quote(text)}]));
        await api.ContainerFS.close(url);
        return {...await api.ContainerFS.stat(file),url};
    """.trimIndent()

    fun copyToWorkspace(asset: String, path: String): String = """
        const root = await api.Storage.getContainerAssetURL("workspace", {});
        const path = ${JSONObject.quote(path)};
        const file = await api.ContainerFS.getFile(root,path,{create:true});
        const output = await api.ContainerFS.open(file,["write"]);
        try {
            const input = await api.Assets.open(parseURL(${JSONObject.quote(asset)}, "asset"));
            try { await api.Assets.write(output,input.body); } finally { await input.close(); }
        } finally { await api.ContainerFS.close(output); }
        return {path};
    """.trimIndent()

    fun activeTools(body: JSONObject): Set<String> {
        val tools = body.optJSONArray("tools") ?: JSONArray()
        val functions = (0 until tools.length()).map {
            val declaration = tools.getJSONObject(it)
            declaration.optJSONObject("function") ?: declaration
        }
        assertTrue(functions.all { it.getString("name") in setOf("activateSkill", "exec", "reset") })
        val code = functions.firstOrNull { it.getString("name") == "exec" } ?: return emptySet()
        val catalog = JSONObject(code.getString("description").substringAfter("\nActive functions by skill: "))
        return catalog.keys().asSequence().flatMap { skill ->
            val active = catalog.getJSONArray(skill)
            (0 until active.length()).asSequence().map(active::getString)
        }.toSet()
    }

    fun activeSkills(body: JSONObject): Set<String> {
        val tools = body.optJSONArray("tools") ?: return emptySet()
        val exec = (0 until tools.length()).map { tools.getJSONObject(it).optJSONObject("function") ?: tools.getJSONObject(it) }
            .firstOrNull { it.optString("name") == "exec" } ?: return emptySet()
        return JSONObject(exec.getString("description").substringAfter("\nActive functions by skill: ")).keys().asSequence().toSet()
    }

    private fun dataCall(name: String, args: JSONObject): String? {
        val world = name == "set_room_title"
        val chats = name in setOf("my_chats", "chat_history", "chat_participation", "inspect_chats", "delete_ensemble_chat")
        if (!world && !chats) return null
        val scope = if (name == "chat_history") JSONObject(args.toString()).put("view", "history") else JSONObject()
        val store = if (world) "world" else "chats"
        val body = when (name) {
            "set_room_title" -> "doc.title = input.title; doc.replace_manual = !!input.replace_manual;"
            "my_chats" -> "return doc.chats;"
            "chat_history" -> "return doc.history;"
            "chat_participation" -> "return doc.participation;"
            "inspect_chats" -> "return doc.directory;"
            else -> "doc.directory.chats = doc.directory.chats.filter(c => c.id !== input.chat);"
        }
        val write = name == "set_room_title" || name == "delete_ensemble_chat"
        return """
            const input = $args;
            const url = await api.Storage.getLibraryAssetURL("$store", $scope);
            await using db = await api.Library.${if (write) "modify" else "read"}(url);
            const selected = Selector.where(Selector.key().eq("root")).select(db.tables["$store"]);
            const [doc] = await selected.result();
            $body
            ${if (write) "await Transform.set(Selector.value(),doc).apply(selected); await db.finish(); return {updated:true};" else ""}
        """.trimIndent()
    }

    fun editPreset(change: String, template: Boolean = false): String = """
        const fs = api.ContainerFS;
        const container = await api.Storage.getContainerAssetURL("preset", {});
        const store = "${if (template) "template" else "preset"}";
        const path = store === "template" ? "templates/chat.library" : "preset.library";
        const file = await fs.getFile(container, path);
        const url = await fs.open(file, ["read","write"]);
        try {
            await using db = await api.Library.modify(url);
            const selected = Selector.where(Selector.key().eq("root")).select(db.tables[store]);
            const [doc] = await selected.result();
            $change
            await Transform.set(Selector.value(),doc).apply(selected); await db.finish();
            return {committed:true};
        } finally { await fs.close(url); }
    """.trimIndent()

    fun search(asset: String, pattern: String, regex: Boolean = false, before: Int = 0, after: Int = 0): JSONObject =
        JSONObject().put("code", "return await api.Ripgrep.search({asset:parseURL(${JSONObject.quote(asset)}, 'asset'), " +
            "pattern:${JSONObject.quote(pattern)}, regex:$regex, before:$before, after:$after});")

    fun searchBytes(asset: String, bytes: List<Int>): JSONObject = JSONObject().put("code",
        "const hits = await api.Ripgrep.search({asset:parseURL(${JSONObject.quote(asset)}, 'asset'), pattern:new Uint8Array(${JSONArray(bytes)})}); " +
            "return {total:hits.total, matches:hits.matches.map(m => ({start:m.start,end:m.end}))};")

    fun replace(asset: String, find: String, replacement: String): JSONObject = JSONObject().put("code",
        "return await api.Ripgrep.replace({asset:parseURL(${JSONObject.quote(asset)}, 'asset'), edits:[{find:${JSONObject.quote(find)}, replace:${JSONObject.quote(replacement)}}]});")

    fun libraryTransaction(url: String, store: String, operations: JSONArray, write: Boolean = false): JSONObject =
        JSONObject().put("code", """
            await using db = await api.Library.${if (write) "modify" else "read"}(parseURL(${JSONObject.quote(url)}, "asset"));
            const table = db.tables[${JSONObject.quote(store)}];
            const results = [];
            for (const op of $operations) {
                const selected = Selector.where(Selector.key().eq(op.key)).select(table);
                if (op.op === "get") {
                    const [value] = await selected.result();
                    results.push(value);
                }
                else if (op.op === "put") {
                    if (!await Transform.set(Selector.value(), op.value).apply(selected))
                        await Transform.insert(op.value, op.key).apply(table);
                    results.push(op.key);
                }
                else throw new Error("Unsupported fixture operation");
            }
            await db.finish(); return {results};
        """.trimIndent())

    fun function(name: String, args: JSONObject): JSONObject {
        if (name == "exec") return JSONObject().put("name", name).put("arguments", args.toString())
        if (name == "activateSkill") {
            val names = args.optJSONArray("names") ?: JSONArray(listOf(args.getString("name")))
            val urls = JSONArray()
            repeat(names.length()) { index ->
                val value = names.get(index)
                val url = if (value is JSONObject) value else {
                    val target = value as String
                    val href = if (target.startsWith("minirp://")) target else {
                        val owner = if (target in setOf("Assets", "Library", "PluginDev", "Subagents", "Search",
                                "CodeMode", "PresetEditing", "WorldState", "Skills")) "minirp.base" else "minirp.api"
                        "minirp://skills/$owner/$target"
                    }
                    JSONObject().put("type", "skill").put("href", href)
                }
                urls.put(url)
            }
            return JSONObject().put("name", name)
                .put("arguments", JSONObject().put("names", urls).toString())
        }
        if (name in setOf("Curl", "FFmpeg", "FFprobe", "shell")) {
            val target = if (name in setOf("Curl", "FFmpeg", "FFprobe")) "$name.run" else "Workspace.$name"
            val code = "return await api.$target($args);"
            return JSONObject().put("name", "exec").put("arguments", JSONObject().put("code", code).toString())
        }
        val data = dataCall(name, args)
        if (data != null) return JSONObject().put("name", "exec")
            .put("arguments", JSONObject().put("code", data).toString())
        val tool = JSONObject.quote(name)
        val body = "for (const {url,callable} of await api.Skills.listActive()) { if (!callable) continue; const owner = await api.Skills.open(url); " +
            "if (Object.hasOwn(owner, $tool)) return await owner[$tool]($args); } throw new Error('tool_unavailable');"
        return JSONObject().put("name", "exec")
            .put("arguments", JSONObject().put("code", body).toString())
    }

    fun call(id: String, name: String, args: JSONObject = JSONObject()) = JSONObject()
        .put("index", 0).put("id", id).put("type", "function").put("function", function(name, args))

    fun delta(id: String, name: String, args: JSONObject = JSONObject()) =
        JSONObject().put("tool_calls", JSONArray().put(call(id, name, args)))

    fun responseCall(id: String, name: String, arguments: JSONObject): MockFunctionCall {
        val call = function(name, arguments)
        return MockFunctionCall(id, call.getString("name"), call.getString("arguments"))
    }
}
