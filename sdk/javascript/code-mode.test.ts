import type { SkillURL, AssetURL, CodeModeApi, CheckpointCodeModeApi, HookField, LibraryKey, LibrarySchema, MiniRPApi } from "./index.js";
import { parseURL } from "./index.js";

declare const api: CodeModeApi;
declare const plugin: MiniRPApi;
declare const skillUrl: SkillURL;
declare const checkpoint: CheckpointCodeModeApi;
const workers = await api.Skills.open("Subagents");
const worker = await workers.subagentSpawn({ template: parseURL("minirp://assets/minirp.base/agent-temporary", "asset"), name: "Test", message: "Check the fixture." });
for await (const update of await worker.watch()) {
    const text: string = update.result;
    if (update.status !== "running") break;
}
const workerHistory = await worker.readHistory({ limit: 2 });
workerHistory.items[0]?.run.toUpperCase();
(await worker.controller.cancel()).requested.valueOf();
// @ts-expect-error The worker run ID is a State field, not a Task property.
worker.run;
// @ts-expect-error Observation belongs to the returned ValueTask.
workers.watchRun({run: "old-run"});
const outbox = await api.Skills.open("Outbox");
for (const task of await outbox.listTasks()) {
    const reference = await outbox.getTask({id: task.id});
    reference.kind.toUpperCase();
    (await reference.controller.cancel()).requested.valueOf();
    if ("watch" in reference) {
        const page = await reference.readHistory();
        const values: unknown[] = page.items;
        for await (const value of await reference.watch()) {
            values.push(value);
            break;
        }
    }
}
// @ts-expect-error Private controller transport is not part of the Outbox Skill.
outbox.taskCall({id: worker.id, method: "cancel"});
const ensemble = await api.Skills.open("EnsembleChats");
if (ensemble.askQuestion) {
    const question = await ensemble.askQuestion({question: "Which route?", pauseType: "visible",
        options: [{id: "north", text: "North"}, {id: "south", text: "South"}]});
    const decision = await question.controller.waitForAnswer();
    if (decision.kind === "provided") decision.optionId.toUpperCase();
    await question.controller.proceed();
    // @ts-expect-error The pause type is required.
    await ensemble.askQuestion({question: "Which route?", options: [{id: "north", text: "North"}]});
    // @ts-expect-error Every option needs an ID and text.
    await ensemble.askQuestion({question: "Which route?", pauseType: "visible", options: [{text: "North"}]});
}
// @ts-expect-error Old RoomDecisions data does not have a public Skill.
api.RoomDecisions;
const room = await api.Storage.getLibraryAssetURL("chats", { view: "history", current: true, before: 4, limit: 2 });
const notes = await api.Storage.getLibraryAssetURL("memory", {});
const notifications: AssetURL = await api.Storage.getLibraryAssetURL("flows", {});
const containers = await api.Storage.listContainers();
for (const container of containers) container.title.toUpperCase();
// @ts-expect-error An explicit scope is required for every lookup.
api.Storage.getLibraryAssetURL("memory");
// @ts-expect-error Chat lookup requires a view.
api.Storage.getLibraryAssetURL("chats", {});
// @ts-expect-error Search results use searchCache.
api.Storage.getLibraryAssetURL("research", {});
// @ts-expect-error Room facts use knowledge.
api.Storage.getLibraryAssetURL("facts", {});
{
    await using view = await (await api.Skills.open("Library")).read(notes);
    const schema = view.schema();
    const version: number = schema.version;
    // @ts-expect-error The schema view is read-only.
    schema.version = version + 1;
    // @ts-expect-error Table definitions are also read-only.
    schema.tables.notes.primaryKey = "title";
    const selected = Selector.where(Selector.key().eq("saved")).select(view.tables.notes);
    const results: Record<string, unknown>[] = await selected.result();
    const keys: {key: LibraryKey | null}[] = await Selector.where(Selector.key().gte("a"))
        .orderBy(Selector.key()).limit(2).select(view.tables.notes).result({key: Selector.key()});
    const noLegacy: Extract<keyof typeof view, "store" | "get" | "getKey" | "getAll" | "getAllKeys" | "count"> extends never
        ? true : false = true;
    const score = Selector.field<number[]>("vector").cosineSimilarity([1, 0, 0]);
    const matches: {score: number | null}[] = await Selector.where(Selector.value().matchesText("notes"))
        .orderBy(score, "desc").select(view.tables.notes).result({score});
    const tagged = Selector.where(Selector.field<readonly string[]>("tags").contains("parts"));
    await tagged.select(view.tables.notes).result();
}
{
    type Resistor = { ohms: number; stock: number; name: string };
    const resistors: Resistor[] = [{ ohms: 100, stock: 5, name: "R1" }];
    const r = Selector.itemTemplate(resistors);
    const query = Selector.where(r.stock.gt(0)).where(r.name.startsWith("R")).orderBy(r.ohms, "desc").offset(0).limit(3);
    const selected = query.select(resistors);
    const records: Resistor[] = await selected.result();
    const dictionary: Record<string, Resistor> = await query.select({ r1: records[0] }).result();
    const matches: boolean = await query.eligible(dictionary.r1);
    const update = Transform.set(r.stock, r.stock.sub(1)).set(r.name, "R1B");
    const count: number = await update.apply(selected);
    for (const condition of query.plan.stages[0].where) {
        if (condition.op === "gt") condition.right.op;
    }
    for (const step of update.steps) {
        if (step.op === "set" && step.field.op === "field") step.field.name.toUpperCase();
    }
    // @ts-expect-error A collection cannot modify a Selector.
    query.plan.stages[0].where.pop();
    // @ts-expect-error A collection cannot change the stage sequence.
    query.plan.stages.pop();
    // @ts-expect-error A collection cannot rewrite a Transform step.
    update.steps[0].op = "delete";
    // @ts-expect-error Conjunctions require two predicate expressions.
    r.stock.gt(0).and(true);
    r.stock.gt(0).or(r.name.endsWith("1"));
    await Transform.insert({ ohms: 220, stock: 3, name: "R2" }).apply(resistors);
    await Transform.delete().apply(resistors, { all: true });
    // @ts-expect-error A selector requires a predicate, not a plain boolean.
    Selector.where(true);
    // @ts-expect-error A Selection is not an array. Read it with result().
    selected[0];
    // @ts-expect-error Numeric fields are compared with numbers.
    r.stock.gt("3");
    const allowed = { status: "allowed" } as const;
    const fieldAccess = { read: allowed, insert: allowed, update: allowed };
    const schema: LibrarySchema = {
        version: 1, access: { read: allowed, modify: allowed, upgrade: allowed, watch: allowed },
        tables: { resistors: {
            primaryKey: "name", indexes: {},
            access: { ...fieldAccess, remove: allowed, removeAll: allowed, rows: Selector.all() },
            fields: {
                name: { type: "string", optional: false, unique: true, access: fieldAccess, constraints: null },
                ohms: { type: "number", optional: false, unique: false, access: fieldAccess, constraints: null },
                stock: { type: "number", optional: false, unique: false, access: fieldAccess, constraints: null }
            }
        } }
    };
    await using db = await plugin.Library.init(notes, schema);
    const stock = Selector.field<number>("stock");
    await Transform.set(stock, stock.sub(1)).apply(query.select(db.tables.resistors));
    await db.finish();
    await using upgraded = await plugin.Library.upgrade(notes);
    upgraded.mutableSchema().tables.resistors.fields.stock.optional = true;
    await upgraded.cancel();
}
await api.Ripgrep.search({ asset: room, pattern: "departure" });
await api.Harness.getExecution(api.Harness.callerExecution);
if (!api.Storage.getContainerAssetURL) throw new Error("Read-only checkpoint");
const root = await api.Storage.getContainerAssetURL("session", {});
const fs = await api.Skills.open("ContainerFS");
const assets = await api.Skills.open(parseURL("minirp://skills/minirp.base/Assets", "skill"));
const path = await fs.getFile(root, "log.txt", { create: true, mime: "text/plain" });
const file: AssetURL = await fs.open(path);
const openUI = await api.Skills.open("OpenUI");
if (!openUI.preview) throw new Error("No active draft");
const preview = await openUI.preview({ id: "clock", screenshot: true });
if (preview.assetUrl) await (await assets.openRead(preview.assetUrl)).close();
// @ts-expect-error a preview must select a card
await openUI.preview({ screenshot: true });
const info = await api.Skills.inspect("Assets");
info.displayName.toUpperCase();
// @ts-expect-error the activation and inspect projections use the same camelCase name
info.display_name;
const page = await plugin.Text.read(file);
page.nextOffset?.toFixed();
// @ts-expect-error transport names must not appear on a public result
page.next_offset;
const image = await plugin.Pdf.renderPage(file);
image.sourceWidth.toFixed();
image.sourceHeight.toFixed();
// @ts-expect-error platform sampler fields are private
image.source_width;
const output = await plugin.Skills.publishOutput({text: "text"});
output.output.toUpperCase();
// @ts-expect-error publishOutput always returns complete text, not an Asset
output.assetUrl;
// @ts-expect-error threshold Asset options are removed from publishOutput
await plugin.Skills.publishOutput({text: "text", name: "tool-output.txt"});
const reader = await assets.openRead(file);
for await (const bytes of reader.body) await api.Text.decode(bytes);
await reader.close();
await new Blob([new Uint8Array([1])]).stream().pipeTo(await assets.openWrite(file));
await fs.close(file);
const client = await api.Skills.open<{ readonly tick: HookField<number> }>(skillUrl);
const communications = await api.Skills.open("Communications");
const subscription = await communications.subscribeFlow({ flow: api.Hooks.stateFlow(client.tick) });
await communications.unsubscribeFlow({ id: subscription.id });
// @ts-expect-error The Hook field must first be projected as a Flow.
communications.subscribeFlow({ flow: client.tick });
await api.Hooks.stateFlow(client.tick).current();
for (const skill of await api.Skills.list()) if (skill.active) {
    const member = (await api.Skills.inspect(skill.url)).actions.search;
    member?.argTypes;
}
const catalog = await plugin.Skills.list();
if (catalog[0]) {
    const reflected = await plugin.Skills.inspect(catalog[0].url);
    reflected.hooks.changed?.stateType;
}
// @ts-expect-error The Agent does not receive cross-session plugin projections.
api.Storage.getLibraryAssetURL("sessions", { view: "presets" });
// @ts-expect-error A plugin cannot request an Agent's private notes.
plugin.Storage.getLibraryAssetURL("memory", {});
// @ts-expect-error Cross-room scopes are not accepted for world data.
api.Storage.getLibraryAssetURL("world", { chat: "another" });
// @ts-expect-error Agent code cannot publish to the plugin's Hook source.
api.Hooks.source(skillUrl);
// @ts-expect-error Hook subscriptions use Communications.subscribeFlow.
api.Hooks.watch(client.tick);
// @ts-expect-error Asset streams are standard async iterables, not Hook fields.
api.Hooks.stateFlow(reader.body);

const curl = await api.Skills.open("Curl");
await curl.run({args: ["-V"]});
await (await api.Skills.open(parseURL("minirp://skills/minirp.api/Browser", "skill"))).browserSnapshot();
if (communications.sendMessage) await communications.sendMessage({to:"character",text:"Hello"});
const assetStub = await api.Skills.open(parseURL("minirp://skills/minirp.base/Assets", "skill"));
await assetStub.openRead(file);
const local = await plugin.Skills.open<MiniRPApi["Assets"]>(skillUrl);
const declaredUrl: AssetURL = local.url("document");
const library = await plugin.Skills.open<MiniRPApi["Library"]>(skillUrl);
if (library.embed) {
    await library.embed("text");
    await library.embed(declaredUrl, "image");
}
const workspace = await api.Skills.open("Workspace");
if (workspace.startShell) {
    const task = await workspace.startShell({command:"pwd"});
    const history = await task.readHistory({cursor:"0", limit:1});
    history.items[0]?.exitCode?.toFixed();
    const flow = await task.watch();
    for await (const state of flow) {
        state.output?.trim();
        if (state.status !== "running") break;
    }
    // @ts-expect-error Task watches are SharedFlows and have no StateFlow snapshot method.
    flow.current();
    await task.controller.cancel();
}
// @ts-expect-error PluginDev's preview Action belongs to OpenUI.
(await api.Skills.open("PluginDev")).preview({id:"card"});
// @ts-expect-error Library mutation may be unavailable in a checkpoint.
(await api.Skills.open("Library")).modify(notes);
await checkpoint.Ripgrep.replace({string:"abc",edits:[{start:0,end:1,replace:"A"}]});
// @ts-expect-error Checkpoints cannot edit an Asset.
await checkpoint.Ripgrep.replace({asset:file,edits:[{start:0,end:1,replace:"A"}]});
// @ts-expect-error Checkpoints cannot open a writable container.
checkpoint.Storage.getContainerAssetURL("session", {});
