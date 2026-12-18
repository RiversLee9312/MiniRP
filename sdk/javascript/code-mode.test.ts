import type { ActionURL, AssetURL, CodeModeApi, HookField, MiniRPApi } from "./index.js";
import { parseURL } from "./index.js";

declare const api: CodeModeApi;
declare const plugin: MiniRPApi;
declare const service: ActionURL;
const workers = await api.Skills.open("Subagents");
const { run } = await workers.subagentSpawn({ template: parseURL("minirp://assets/minirp.base/agent-plugin", "asset"), name: "Test", message: "Check the draft." });
for await (const update of workers.watchRun({run})) {
    const text: string = update.result;
    if (update.status !== "running") break;
}
const room = await api.Storage.getLibrary("chats", { view: "history", current: true, before: 4, limit: 2 });
const notes = await api.Storage.getLibrary("memory");
{
    await using view = await api.Library.read(notes);
    await view.get("notes", "saved");
}
await api.Ripgrep.search({ asset: room, pattern: "departure" });
await api.Harness.getExecution(api.Harness.callerExecution);
const root = await api.Storage.getContainer("session");
const path = await api.ContainerFS.getFile(root, "log.txt", { create: true, mime: "text/plain" });
const file: AssetURL = await api.ContainerFS.open(path);
const preview = await api.OpenUI.preview({ id: "clock", screenshot: true });
if (preview.assetUrl) await (await api.Assets.open(preview.assetUrl)).close();
// @ts-expect-error a preview must select a card
await api.OpenUI.preview({ screenshot: true });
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
if ("assetUrl" in output) {
    await plugin.Assets.describe(output.assetUrl);
    // @ts-expect-error internal storage metadata is not the Action result
    output.asset_url;
}
const reader = await api.Assets.open(file);
for await (const bytes of reader.body) await api.Text.decode(bytes);
await reader.close();
await api.ContainerFS.close(file);
const client = api.Actions.stub<{ readonly tick: HookField<number> }>(service);
const subscription = await api.Communications.subscribeFlow({ flow: api.Hooks.stateFlow(client.tick) });
await (await api.Skills.open("Communications")).unsubscribeFlow({ id: subscription.id });
// @ts-expect-error The Hook field must first be projected as a Flow.
api.Communications.subscribeFlow({ flow: client.tick });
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
