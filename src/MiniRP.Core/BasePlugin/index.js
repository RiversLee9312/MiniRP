async function retainResearch(input, api) {
    if (input.url) {
        const key = input.key || (await api.research.metadata({ url: input.url })).url;
        return api.research.retain({ key, page: true, urls: [input.url] });
    }
    return api.research.retain({ key: input.query, page: false, urls: input.urls });
}

async function fetchResearch({ url, backend = "auto" }, api) {
    if (backend === "auto") backend = await api.research.backend();
    if (!["api", "local", "api_then_local"].includes(backend)) throw new TypeError("Unknown page fetch backend.");
    const normalize = document => api.research.normalize({
        url, document: { ...document, resolved_url: document.url || url, url },
    });
    let page;
    if (backend !== "local") {
        try {
            page = await normalize(await api.research.request({ operation: "fetch", input: { url } }));
            if (!page.content?.trim()) throw new Error("The page fetch API returned no content.");
            page.completeness = "unknown";
        } catch (error) {
            if (backend !== "api_then_local") throw error;
            page = undefined;
        }
    }
    page ??= await normalize(await api.research.local({ url }));
    if (!page.content?.trim()) throw new Error("The fetched page contains no readable content.");
    return api.research.register({ document: page, page: true });
}

async function searchResearch(args, api) {
    const count = Number.isInteger(args.limit) ? Math.max(1, Math.min(50, args.limit)) : 8;
    const response = await api.research.request({ operation: "search", input: { query: args.query, count, browser_fallback: args.browser_fallback === true } });
    const documents = (response.results || []).filter(document => typeof document?.url === "string" && document.url.length > 0);
    return { results: await api.research.registerAll({ documents }) };
}

globalThis.handlers = {
    presetCreated(event) {
        return {
            text: "Activate the library skill and use read_manual for topics preset-creation and roleplay-dialogue to help the user create their preset. " +
                "Speak plainly and naturally in the user's language, or the app language (" + String(event.locale || "en") +
                ") before they write. Ask one question at a time.",
        };
    },
    manual(event, api) {
        return api.manual.read(event.arguments);
    },
    coordinate(event, api) {
        return api.subagents.run({ ...event.arguments, action: event.tool });
    },
    develop(event, api) {
        return api.development.run({ ...event.arguments, action: event.tool });
    },
    searchAsset(event, api) {
        return event.tool === "raw_grep" ? api.assetView.rawGrep(event.arguments) : api.assetView.grep(event.arguments);
    },
    editAsset(event, api) {
        return event.tool === "bin_patch" ? api.assetEdit.binPatch(event.arguments) : api.assetEdit.textEdit(event.arguments);
    },
    async research(event, api) {
        const args = event.arguments;
        switch (event.tool) {
            case "search": {
                const query = String(args.query ?? "").trim();
                const cached = await api.research.cached({ query });
                if (cached?.results?.length) return cached;
                const response = await searchResearch({ query }, api);
                if (response.results.length) {
                    await retainResearch({ query, urls: response.results.map(result => result.asset_url) }, api);
                }
                return response;
            }
            case "open_url": {
                const { url, backend } = args;
                const cached = !backend || backend === "auto" ? await api.research.cached({ url }) : undefined;
                if (cached) return cached;
                const page = await fetchResearch(args, api);
                await retainResearch({ key: url, url: page.asset_url }, api);
                return page;
            }
            case "real_search": return searchResearch(args, api);
            case "real_fetch": return fetchResearch(args, api);
            case "virtual_search": return api.research.recall(args);
            case "cache_search_results":
            case "cache_page":
                return retainResearch(await api.research.selection({ arguments: args, page: event.tool === "cache_page" }), api);
            default: throw new TypeError("Unknown research tool.");
        }
    },
    researchCache(event, api) {
        return retainResearch(event.input, api);
    },
    async viewAsset(event, api) {
        const { url, ...options } = event.arguments;
        const mode = event.tool.slice("view_".length);
        const asset = await api.assets.describe(url);
        switch (mode) {
            case "url_metadata": return asset;
            case "pdf_metadata": return { ...asset, metadata: await api.pdf.metadata(url) };
            case "image_metadata": return { ...asset, metadata: await api.image.metadata(url) };
            case "video_metadata": return { ...asset, metadata: await api.viewer.videoMetadata(url) };
            case "audio":
            case "video":
                if (!asset.mime.startsWith(mode + "/")) throw new TypeError("The Asset has a different media type.");
                return { ...asset, mode, ...await api.assetView.present(url) };
        }
        let sample;
        switch (mode) {
            case "image": sample = await api.image.preview(url, options); break;
            case "pdf_page": sample = await api.pdf.renderPage(url, options); break;
            case "video_frame": sample = await api.viewer.decodeFrame(url, options); break;
            case "video_audio_clip":
                if (!asset.mime.startsWith("video/")) throw new TypeError("Use a video Asset URL.");
                sample = await api.viewer.decodeAudio(url, options);
                break;
            default: throw new TypeError("Unknown Asset viewer.");
        }
        return { ...asset, mode, width: sample.width, height: sample.height,
            source_width: sample.source_width, source_height: sample.source_height,
            ...await api.assetView.present(url, sample) };
    },
};
