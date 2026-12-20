import type { MiniRPApi, HookField, AssetChangedEvent, AssetURL, HookURL } from "../../../sdk/javascript/index.js"

interface Change {
    name: string
    url: AssetURL
    source: HookURL
    sender: string
    assets: {asset: AssetURL}
    reason: string
    size?: number
}

interface Updates {
    /** Invalidate the current sample and publish a fresh sample URL. */
    announce(): Promise<void>
    /** Count the bytes after a change to the dynamic sample. */
    sampleChanged(input: Change): Promise<void>
    /** Record the current chat's sample size. */
    consume(input: {sample: AssetURL}): Promise<void>
}

interface Resources {
    /** A fresh sample is available as the sample Asset. */
    readonly ready: HookField<{sample: AssetURL}>
    /** The content of the sample Asset changed. */
    readonly sampleChanged: HookField<AssetChangedEvent>
    /** Return the URL of the generated sample. */
    sampleUrl(): Promise<AssetURL>
    /** Return the URL of the about text encoded as UTF-16LE. */
    aboutUrl(): Promise<AssetURL>
    /** Count the bytes of a supplied Asset URL. */
    measure(input: {url: AssetURL}): Promise<{bytes: number}>
}

async function recordSize(api: MiniRPApi, id: string, key: string, bytes: number) {
    const container = await api.Storage.getContainer("plugin");
    const file = await api.ContainerFS.getFile(container, "sizes.library", { create: true });
    const asset = await api.ContainerFS.open(file, ["read", "write"]);
    try {
        await using edit = await api.Library.transform(asset);
        if (edit.version === 0) await (await edit.upgrade(1)).createStore("sizes");
        await edit.put("sizes", bytes, id + "/" + key);
        await edit.finish();
    } finally { await api.ContainerFS.close(asset); }
}

import { countBytes, makeSample } from "./lib/bytes.js";

let sampleByte = 42;

globalThis.handlers = {
    produce() {
        return makeSample(sampleByte);
    },

    async encodeAbout(_event: unknown, api: MiniRPApi) {
        const { text } = await api.Text.read(api.Assets.url("about"));
        return api.Text.encode("\uFEFF" + text, { encoding: "utf-16le" });
    },
};

globalThis.services = {
    updates: {
        async announce(_event: unknown, api: MiniRPApi) {
            const url = api.Assets.url("sample");
            sampleByte = sampleByte === 42 ? 43 : 42;
            await api.Assets.notifyChanged(url);
            const source = api.Hooks.source<Resources>({type: "action", href: "minirp://actions/example.minichat.stream/resources"});
            await source.ready.emit({sample: url});
        },

        async sampleChanged(event: Change, api: MiniRPApi) {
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
    resources: {
        async sampleUrl(_, api) { return api.Assets.url("sample"); },
        async aboutUrl(_, api) { return api.Assets.url("about-utf16"); },
        async measure({url}: {url: AssetURL}, api) {
            const { body } = await api.Assets.openRead(url);
            return { bytes: await countBytes(body) };
        },
    },
};
