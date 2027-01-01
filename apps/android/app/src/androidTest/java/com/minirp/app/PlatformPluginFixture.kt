package com.minirp.app

import org.json.JSONObject

internal object PlatformPluginFixture {
    private val cardProgram = """
        root = Col([Title("Gate monitor", "md"), Text(%line), Text("Steps " + %steps), slider, add, inspect, manual])
        slider = Slider(%steps, 0, 10, 1, "Step count")
        add = Button("Add step", @Set(%steps, %steps + 1))
        inspect = Button("Inspect gate", @ToAssistant("Check the gate", {steps: %steps}))
        manual = Link("Manual", "https://example.invalid/manual")
        %line = "Missing fixture"
        %steps = 0
    """.trimIndent().replace('%', '$')

    fun source(owner: String) = """
        import { defineHandlers } from "./lib/minirp-sdk.mjs";
        globalThis.skills = {Session: {
            async sessionInfo(_,api) { return await api.Sessions.getSessionInfo(); },
            async notes(_,api) { return await api.Assets.url("notes"); },
            async rollDice(input, api) {
                const { count, sides, modifier = 0 } = input;
                if (!Number.isInteger(count) || count < 1 || count > 30 ||
                        !Number.isInteger(sides) || sides < 2 || sides > 1000) {
                    throw new RangeError("Invalid dice limits.");
                }
                const draw = new Uint32Array(1);
                const limit = 2 ** 32 - (2 ** 32 % sides);
                const rolls = Array.from({ length: count }, () => {
                    do { crypto.getRandomValues(draw); } while (draw[0] >= limit);
                    return draw[0] % sides + 1;
                });
                const container = await api.Storage.getContainerAssetURL("workspace", {});
                const fs = api.ContainerFS;
                const file = await fs.getFile(container, "dice.library", {create:true});
                const empty = (await fs.stat(file)).size === 0;
                const url = await fs.open(file, ["read", "write"]);
                const allow = {status:"allowed"};
                await using library = empty ? await api.Library.init(url, {
                    version:1, access:{read:allow,modify:allow,upgrade:allow,watch:allow},
                    tables:{dice:{access:{read:allow,insert:allow,update:allow,remove:allow,
                        removeAll:allow,rows:Selector.all()},fields:{},indexes:{}}}
                })
                    : await api.Library.modify(url);
                const dice = library.tables.dice;
                if (empty) await Transform.insert(rolls.length, "count").apply(dice);
                else await Transform.set(Selector.value(), rolls.length)
                    .apply(Selector.where(Selector.key().eq("count")).select(dice));
                await library.finish();
                await fs.close(url);
                const check = await api.Workspace.shell({command:
                    "sqlite3 dice.library 'SELECT value FROM records' && printf ready > status"});
                if (check.exitCode !== 0) throw new Error("Workspace command failed");
                if (check.output.trim() !== "30") throw new Error("Workspace commit missing");
                const entry = (await fs.entries(container)).find(item => item.name === "status");
                const status = await fs.open(entry.url, ["read", "write"]);
                if (await api.Text.decode((await api.Assets.read(status)).bytes) !== "ready") throw new Error("Guest file not visible");
                await api.Assets.write(status, await api.Text.encode("done"));
                const result = await api.Workspace.shell({command:"cat status; printf changed > status"});
                if (result.exitCode !== 0) throw new Error("Workspace command failed");
                if (result.output !== "done") throw new Error("Workspace write missing");
                let conflict = false;
                try { await api.Assets.write(status, await api.Text.encode("stale")); } catch { conflict = true; }
                await fs.close(status);
                if (!conflict) throw new Error("Overwrote a newer shell edit");
                const source = api.Hooks.source(parseURL("minirp://skills/$owner/Session", "skill"));
                await source.rollCount.emit(rolls.length);
                return { rolls, total: rolls.reduce((sum, roll) => sum + roll, modifier) };
            }
        }};
        globalThis.handlers = defineHandlers({ probe: async (event, api) => {
            if (event.line) {
                // Preview mounts an isolated copy of the plugin's room state.
                const container = await api.Storage.getContainerAssetURL("plugin", {scope:"room"});
                const file = await api.ContainerFS.getFile(container, "state.library");
                const url = await api.ContainerFS.open(file, ["read", "write"]);
                try {
                    await using db = await api.Library.modify(url);
                    const gate = Selector.where(Selector.key().eq("gate")).select(db.tables.state);
                    const [current] = await gate.result();
                    await Transform.set(Selector.value(), {revision:current.revision, value:{line:event.line,steps:1}}).apply(gate);
                    await db.finish();
                } finally { await api.ContainerFS.close(url); }
            }
            return { echoed: event.message };
        } });
    """.trimIndent()

    fun prepareDraft(owner: String, indexUrl: String, notes: String): String {
        val program = JSONObject.quote(cardProgram.replace("Title(", "WrongTitle("))
        return """
            const container = await api.Storage.getContainerAssetURL("pluginDraft", {});
            const fs = api.ContainerFS;
            const copy = async (path,source) => { const file=await fs.getFile(container,path,{create:true}); const out=await fs.open(file,["read","write"]); const input=await api.Assets.open(source); try { await api.Assets.write(out,input.body); } finally { await input.close(); await fs.close(out); } };
            const guide = await fs.getFile(container,"guide.library",{create:true});
            const url = await fs.open(guide,["read","write"]);
            const allow = {status:"allowed"};
            const access = {read:allow,modify:allow,upgrade:allow,watch:allow};
            const table = {access:{read:allow,insert:allow,update:allow,remove:allow,
                removeAll:allow,rows:Selector.all()},fields:{},indexes:{}};
            const contractTables = Object.fromEntries(
                ["metadata","exportedTypes","importedTypes","actions","hooks","cards"].map(name => [name,table]));
            await using guideDb = await api.Library.init(url, {version:1,access,tables:contractTables});
            const tables = guideDb.tables;
            await Transform.insert({
                name:"Session", version:1, title:"Session fixture", summary:"Roll dice and inspect the current session.",
                access:{agents:["chat"]}, stateEntries:["gate"],
                guide:{library:parseURL("minirp://assets/$owner/knowledge","asset"), table:"knowledge"}
            }, "root").apply(tables.metadata);
            const typeId = "minirp.api.Assets.AssetURL";
            await Transform.insert({id:typeId}, typeId)
                .apply(tables.importedTypes);
            const action = async (name,title,desc,type,args,call,extra={}) =>
                Transform.insert({name,title,desc,arguments:args,result:{type,desc},
                    availableIn:["codemode"],example:{codemode:'await (await api.Skills.open("Session")).'+call},...extra
                },name).apply(tables.actions);
            await action("sessionInfo", "Session info", "Return session model and context usage.",
                "{model:string,provider:string,contextWindow:number,usedTokens:number,remainingTokens:number}",
                [], "sessionInfo()");
            await action("notes", "Read notes", "Return the text fixture.", typeId,
                [], "notes()", {assetResult:true});
            await action("rollDice", "Roll dice", "Roll bounded dice with an optional modifier.",
                "{rolls:number[],total:number}", [
                    {name:"count",type:"number",desc:"Number of dice, from 1 to 30.",optional:false},
                    {name:"sides",type:"number",desc:"Sides on each die, from 2 to 1000.",optional:false},
                    {name:"modifier",type:"number",desc:"Add this number to the total.",optional:true}
                ], "rollDice({count:2,sides:6})");
            await Transform.insert({name:"rollCount",type:"number",summary:"Latest number of dice rolled.",
                desc:"Receive the count after each roll.",availableIn:["codemode"]}, "rollCount").apply(tables.hooks);
            await Transform.insert({id:"gate",title:"Gate",desc:"Display the gate and select a step count.",
                showable:true,state:"gate",program:$program}, "gate").apply(tables.cards);
            await guideDb.finish();
            await fs.close(url);
            const manual = await fs.open(await fs.getFile(container,"knowledge.library",{create:true}),["read","write"]);
            await using knowledge = await api.Library.init(manual, {version:1,access,tables:{knowledge:table}});
            await Transform.insert({id:"overview",title:"Use the Session Skill",summary:"Roll fixture dice.",
                content:'Call rollDice({count:2,sides:6}) on the Session Skill and read the total.'
            }, "overview").apply(knowledge.tables.knowledge);
            await knowledge.finish();
            await fs.close(manual);
            await copy("index.mts", parseURL(${JSONObject.quote(indexUrl)}, "asset"));
            await copy("lib/minirp-sdk.mjs", parseURL("minirp://assets/minirp.library/sdk-runtime", "asset"));
            await copy("notes.txt", parseURL(${JSONObject.quote(notes)}, "asset"));
            return await fs.entries(container);
        """.trimIndent()
    }
}
