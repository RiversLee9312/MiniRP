import type { MiniRPApi, AsyncIterable, AssetChangedEvent, AssetUrl } from "../../../sdk/javascript/index.js"

interface Change {
    name: string
    url: string
    source: string
    sender: string
    assets: {asset: string}
    reason: string
    size?: number
}

interface Updates {
    /** Invalidate the current sample and publish a fresh sample URL. */
    announce(): Promise<void>
    /** Count the bytes after a change to the dynamic sample. */
    sampleChanged(input: Change): Promise<void>
    /** Record the current chat's sample size. */
    consume(input: {sample: string}): Promise<void>
}

interface Resources {
    /** A fresh sample is available as the sample Asset. */
    readonly ready: AsyncIterable<{sample: string}>
    /** The content of the sample Asset changed. */
    readonly "sample-changed": AsyncIterable<AssetChangedEvent>
    /** Return the URL of the generated sample. */
    sample_url(): Promise<string>
    /** Return the URL of the about text encoded as UTF-16LE. */
    about_url(): Promise<string>
    /** Count the bytes of a supplied Asset URL. */
    measure(input: {url: string}): Promise<{bytes: number}>
}

async function recordSize(api: MiniRPApi, id: string, key: string, bytes: number) {
    const container = await api.storage.plugin();
    const file = await api.containerFS.getFile(container, "sizes.library", { create: true });
    const asset = await api.containerFS.open(file, ["read", "write"]);
    try {
        const db = await api.library.open(asset, {
            version: 1, async upgrade(tx) { await tx.createObjectStore("sizes"); },
        });
        try {
            await db.transaction("sizes", "readwrite", tx =>
                tx.objectStore("sizes").put(bytes, id + "/" + key));
        } finally { await db.close(); }
    } finally { await api.containerFS.close(asset); }
}

import { countBytes, makeSample } from "./lib/bytes.js";

let sampleByte = 42;

globalThis.handlers = {
    produce() {
        return makeSample(sampleByte);
    },

    async encodeAbout(_event: unknown, api: MiniRPApi) {
        const { text } = await api.text.read(api.assets.url("about"));
        return api.text.encode("\uFEFF" + text, { encoding: "utf-16le" });
    },
};

globalThis.services = {
    updates: {
        async announce(_event: unknown, api: MiniRPApi) {
            const url = api.assets.url("sample");
            sampleByte = sampleByte === 42 ? 43 : 42;
            await api.assets.notifyChanged(url);
            const source = api.hooks.source<Resources>("minirp://actions/example.minichat.stream/resources");
            await source.ready.emit({sample: url});
        },

        async sampleChanged(event: Change, api: MiniRPApi) {
            const { body } = await api.assets.open(event.assets.asset as AssetUrl);
            const bytes = await countBytes(body);
            if (api.environment.preset)
                await recordSize(api, api.environment.preset, "sample-size", bytes);
        },

        async consume(event: {sample: string}, api: MiniRPApi) {
            const { body } = await api.assets.open(event.sample as AssetUrl);
            const bytes = await countBytes(body);
            if (api.environment.chat)
                await recordSize(api, api.environment.chat, "last-size", bytes);
        },
    },
    resources: {
        async sample_url(_, api) { return api.assets.url("sample"); },
        async about_url(_, api) { return api.assets.url("about-utf16"); },
        async measure({url}: {url: AssetUrl}, api) {
            const { body } = await api.assets.open(url);
            return { bytes: await countBytes(body) };
        },
    },
};
