




let value = "before";
let received = null;

globalThis.handlers = {
    grant(_event, api) {
        return api.Assets.url("current");
    },
    async update(_event, api) {
        const url = api.Assets.url("current");
        const metadata = await api.Assets.describe(url);
        let reserved = false;
        try { await api.Hooks.source(parseURL("minirp://actions/test.asset_watch/updates", "action"))["current-changed"].emit({}); }
        catch { reserved = true; }
        value = value === "before" ? "after" : "before";
        const result = await api.Assets.notifyChanged(url);
        return api.Text.encode(JSON.stringify({ result, listenable: metadata.listenable, reserved }));
    },
    current(_event, api) {
        return api.Text.encode(value);
    },
    async listen(event, api) {
        const { text } = await api.Text.read(event.assets.asset);
        received = { name: event.name, url: event.url, source: event.source, reason: event.reason, text };
    },
    receipt(_event, api) {
        return api.Text.encode(JSON.stringify({ received }));
    },
};

globalThis.services = {
    updates: {
        grant: async (input, api) => globalThis.handlers.grant({arguments: input}, api),
        listen: async (event, api) => globalThis.handlers.listen(event, api),
    },
}
