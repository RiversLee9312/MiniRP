import type { ActionURL, AssetURL, CodeModeApi, CheckpointCodeModeApi, HookField, LibraryKey, MiniRPApi } from "./index.js";
import { parseURL } from "./index.js";

declare const api: CodeModeApi;
declare const plugin: MiniRPApi;
declare const service: ActionURL;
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
const room = await api.Storage.getLibrary("chats", { view: "history", current: true, before: 4, limit: 2 });
const notes = await api.Storage.getLibrary("memory");
{
    await using view = await (await api.Skills.open("Library")).read(notes);
    await view.get("notes", "saved");
    const keys: LibraryKey[] = await view.getAllKeys("notes", undefined, 2);
    await view.store("notes").getAllKeys({lower:"a"});
}
await api.Ripgrep.search({ asset: room, pattern: "departure" });
await api.Harness.getExecution(api.Harness.callerExecution);
if (!api.Storage.getContainer) throw new Error("Read-only checkpoint");
const root = await api.Storage.getContainer("session");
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
const output = await plugin.Actions.publishOutput({text: "text"});
output.output.toUpperCase();
// @ts-expect-error publishOutput always returns complete text, not an Asset
output.assetUrl;
// @ts-expect-error threshold Asset options are removed from publishOutput
await plugin.Actions.publishOutput({text: "text", name: "tool-output.txt"});
const reader = await assets.openRead(file);
for await (const bytes of reader.body) await api.Text.decode(bytes);
await reader.close();
await new Blob([new Uint8Array([1])]).stream().pipeTo(await assets.openWrite(file));
await fs.close(file);
const client = api.Actions.stub<{ readonly tick: HookField<number> }>(service);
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
api.Storage.getLibrary("sessions", { view: "presets" });
// @ts-expect-error A plugin cannot request an Agent's private notes.
plugin.Storage.getLibrary("memory");
// @ts-expect-error Cross-room scopes are not accepted for world data.
api.Storage.getLibrary("world", { chat: "another" });
// @ts-expect-error Agent code cannot publish to the plugin's Hook source.
api.Hooks.source(service);
// @ts-expect-error Hook subscriptions use Communications.subscribeFlow.
api.Hooks.watch(client.tick);
// @ts-expect-error Asset streams are standard async iterables, not Hook fields.
api.Hooks.stateFlow(reader.body);

const curl = await api.Skills.open("Curl");
await curl.run({args: ["-V"]});
await (await api.Skills.open(parseURL("minirp://skills/minirp.api/Browser", "skill"))).browserSnapshot();
if (communications.sendMessage) await communications.sendMessage({to:"character",text:"Hello"});
const assetStub = api.Actions.stub(parseURL("minirp://actions/minirp.base/assets", "action"));
await assetStub.openRead(file);
const local = plugin.Actions.stub<MiniRPApi["Assets"]>(service);
const declaredUrl: AssetURL = local.url("document");
const library = plugin.Actions.stub<MiniRPApi["Library"]>(service);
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
(await api.Skills.open("Library")).transform(notes);
await checkpoint.Ripgrep.replace({string:"abc",edits:[{start:0,end:1,replace:"A"}]});
// @ts-expect-error Checkpoints cannot edit an Asset.
await checkpoint.Ripgrep.replace({asset:file,edits:[{start:0,end:1,replace:"A"}]});
// @ts-expect-error Checkpoints cannot open a writable container.
checkpoint.Storage.getContainer("session");
