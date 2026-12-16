import type { ActionURL, AssetURL, AsyncIterable, CodeModeApi, MiniRPApi } from "./index.js";

declare const api: CodeModeApi;
declare const plugin: MiniRPApi;
declare const service: ActionURL;
const workers = await api.Skills.open("subagents");
const { run } = await workers.subagentSpawn({ template: "minirp://assets/minirp.base/agent-plugin", name: "Test", message: "Check the draft." });
for await (const updates of api.Hooks.stateFlow(workers.runUpdates)) {
    const update = updates.find(item => item.run === run);
    if (!update) continue;
    const text: string = update.result;
    if (update.status !== "running" && update.status !== "message") break;
}
const room = await api.Storage.getLibrary("chats", { chat: "current", before: 4, limit: 2 });
const notes = await api.Storage.getLibrary("memory");
const db = await api.Library.openDB(notes);
await db.get("notes", "saved");
await db.close();
await api.Ripgrep.search({ asset: room, pattern: "departure" });
await api.Harness.getExecution(api.Harness.callerExecution);
const root = await api.Storage.getContainer("session");
const path = await api.ContainerFS.getFile(root, "log.txt", { create: true, mime: "text/plain" });
const file: AssetURL = await api.ContainerFS.open(path);
const preview = await api.OpenUI.preview({ id: "clock", screenshot: true });
if (preview.assetUrl) await (await api.Assets.open(preview.assetUrl)).close();
// @ts-expect-error a preview must select a card
await api.OpenUI.preview({ screenshot: true });
const info = await api.Skills.inspect("assets");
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
if ("assetUrl" in output) {
    await plugin.Assets.describe(output.assetUrl);
    // @ts-expect-error internal storage metadata is not the Action result
    output.asset_url;
}
const reader = await api.Assets.open(file);
for await (const bytes of reader.body) await api.Text.decode(bytes);
await reader.close();
await api.ContainerFS.close(file);
const client = api.Actions.stub<{ readonly tick: AsyncIterable<number> }>(service);
await api.Hooks.watch(client.tick);
await api.Hooks.stateFlow(client.tick).current();
await api.Hooks.unwatch(client.tick);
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
// @ts-expect-error Asset streams are standard async iterables, not Skill fields.
api.Hooks.watch(reader.body);
