import type { MiniRPApi, HookField, AssetChangedEvent, AssetURL } from "../../../sdk/javascript/index.js"
import { countBytes, createSample } from "./lib/bytes.js";

type ResourceHooks = { readonly ready: HookField<{sample: AssetURL}> }

async function recordSize(api: MiniRPApi, id: string, key: string, bytes: number) {
    const container = await api.Storage.getContainerAssetURL("plugin", {});
    const file = await api.ContainerFS.getFile(container, "sizes.library", { create: true });
    const asset = await api.ContainerFS.open(file, ["read", "write"]);
    try {
        const view = await api.Library.read(asset);
        const version = view.schema().version;
        await view.finish();
        const allowed = { status: "allowed" } as const;
        await using edit = version === 0
            ? await api.Library.init(asset, {
                version: 1,
                access: { read: allowed, modify: allowed, upgrade: allowed, watch: allowed },
                tables: { sizes: { fields: {}, indexes: {}, access: { read: allowed, insert: allowed,
                    update: allowed, remove: allowed, removeAll: allowed, rows: Selector.all() } } }
            })
            : await api.Library.modify(asset);
        const name = id + "/" + key;
        const selected = Selector.where(Selector.key().eq(name)).select(edit.tables.sizes);
        if (!await Transform.set(Selector.value(), bytes).apply(selected))
            await Transform.insert(bytes, name).apply(edit.tables.sizes);
        await edit.finish();
    } finally { await api.ContainerFS.close(asset); }
}

const sample = createSample();

globalThis.handlers = {
    produce() {
        return sample.open();
    },

    async encodeAbout(_event: unknown, api: MiniRPApi) {
        const { text } = await api.Text.read(api.Assets.url("about"));
        return api.Text.encode("\uFEFF" + text, { encoding: "utf-16le" });
    },
};

globalThis.skills = {
    Updates: {
        async announce(_event: unknown, api: MiniRPApi) {
            const url = api.Assets.url("sample");
            sample.advance();
            await api.Assets.notifyChanged(url);
            const source = api.Hooks.source<ResourceHooks>({type: "skill", href: "minirp://skills/example.minichat.stream/Resources"});
            await source.ready.emit({sample: url});
        },

        async sampleChanged(event: AssetChangedEvent, api: MiniRPApi) {
            const { body } = await api.Assets.openRead(event.assets.asset);
            const bytes = await countBytes(body);
            if (api.environment.preset)
                await recordSize(api, api.environment.preset, "sample-size", bytes);
        },

        async consume(event: {sample: AssetURL}, api: MiniRPApi) {
            const { body } = await api.Assets.openRead(event.sample);
            const bytes = await countBytes(body);
            if (api.environment.chat)
                await recordSize(api, api.environment.chat, "last-size", bytes);
        },
    },
    Resources: {
        async sampleUrl(_, api) { return api.Assets.url("sample"); },
        async aboutUrl(_, api) { return api.Assets.url("about-utf16"); },
        async measure({url}: {url: AssetURL}, api) {
            const { body } = await api.Assets.openRead(url);
            return { bytes: await countBytes(body) };
        },
    },
};
