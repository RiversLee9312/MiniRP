package com.minirp.app

import org.json.JSONArray
import org.json.JSONObject
import org.junit.Assert.assertTrue

internal object CodeModeFixture {
    fun activeTools(body: JSONObject): Set<String> {
        val tools = body.optJSONArray("tools") ?: JSONArray()
        val functions = (0 until tools.length()).map {
            val declaration = tools.getJSONObject(it)
            declaration.optJSONObject("function") ?: declaration
        }
        assertTrue(functions.all { it.getString("name") in setOf("activate_skill", "exec") })
        val code = functions.firstOrNull { it.getString("name") == "exec" } ?: return emptySet()
        val catalog = JSONObject(code.getString("description").substringAfter("\nActive functions by skill: "))
        return catalog.keys().asSequence().flatMap { skill ->
            val active = catalog.getJSONArray(skill)
            (0 until active.length()).asSequence().map(active::getString)
        }.toSet()
    }

    fun editPreset(change: String, template: Boolean = false): String = """
        const fs = skills.containerFS;
        const container = await skills["preset-editing"].getContainer({});
        const store = "${if (template) "template" else "preset"}";
        const path = store === "template" ? "templates/chat.library" : "preset.library";
        const file = await fs.getFile({container,path});
        const url = await fs.open({file});
        try {
            const doc = (await skills.library.transaction({url,store,operations:[{op:"get",key:"root"}]})).results[0];
            $change
            await skills.library.transaction({url,store,mode:"readwrite",operations:[{op:"put",key:"root",value:doc}]});
            return {staged:true};
        } finally { await fs.close({url}); }
    """.trimIndent()

    fun function(name: String, args: JSONObject): JSONObject {
        if (name == "exec") return JSONObject().put("name", name).put("arguments", args.toString())
        if (name == "activate_skill") {
            val names = args.optJSONArray("names") ?: JSONArray(listOf(args.getString("name")))
            return JSONObject().put("name", name)
                .put("arguments", JSONObject().put("names", names).toString())
        }
        val tool = JSONObject.quote(name)
        val body = "const owner: string | undefined = Object.keys(skills).find(id => Object.hasOwn(skills[id], $tool)); " +
            "return await skills[owner][$tool]($args);"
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
