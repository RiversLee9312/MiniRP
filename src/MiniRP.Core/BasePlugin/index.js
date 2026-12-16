async function retainResearch(input, api) {
    if (input.url) {
        const key = input.key;
        return api.Research.retain({ key, page: true, urls: [input.url] });
    }
    return api.Research.retain({ key: input.query, page: false, urls: input.urls });
}

async function fetchResearch({ url, backend = "auto" }, api) {
    if (backend === "auto") backend = await api.Research.backend();
    if (!["api", "local", "api_then_local"].includes(backend)) throw new TypeError("Unknown page fetch backend.");
    const normalize = document => api.Research.normalize({
        url, document: { ...document, resolved_url: document.url || url, url },
    });
    let page;
    if (backend !== "local") {
        try {
            page = await normalize(await api.Research.request({ operation: "fetch", input: { url } }));
            if (!page.content?.trim()) throw new Error("The page fetch API returned no content.");
            page.completeness = "unknown";
        } catch (error) {
            if (backend !== "api_then_local") throw error;
            page = undefined;
        }
    }
    page ??= await normalize(await api.Research.local({ url }));
    if (!page.content?.trim()) throw new Error("The fetched page contains no readable content.");
    return api.Research.register({ document: page, page: true });
}

async function searchResearch(args, api) {
    const count = Number.isInteger(args.limit) ? Math.max(1, Math.min(50, args.limit)) : 8;
    const response = await api.Research.request({ operation: "search", input: { query: args.query, count, browserFallback: args.browserFallback === true } });
    const documents = (response.results || []).filter(document => typeof document?.url === "string" && document.url.length > 0);
    return { results: await api.Research.registerAll({ documents }) };
}

globalThis.handlers = {
    presetCreated(event) {
        return {
            text: "Start with a short welcome and ask what the user wants to play. No tool calls are needed for this greeting. Consult preset-creation and roleplay-dialogue later as needed. " +
                "Speak plainly and naturally in the user's language, or the app language (" + String(event.locale || "en") +
                ") before they write. Ask one question at a time.",
        };
    },
    async research(event, api) {
        const args = event.arguments;
        switch (event.tool) {
            case "search": {
                const query = String(args.query ?? "").trim();
                const cached = await api.Research.cached({ query });
                if (cached?.results?.length) return cached;
                const response = await searchResearch({ query }, api);
                if (response.results.length) {
                    await retainResearch({ query, urls: response.results.map(result => result.assetUrl) }, api);
                }
                return response;
            }
            case "openUrl": {
                const { url, backend } = args;
                const cached = !backend || backend === "auto" ? await api.Research.cached({ url }) : undefined;
                if (cached) return cached;
                const page = await fetchResearch(args, api);
                await retainResearch({ key: url, url: page.assetUrl }, api);
                return page;
            }
            case "realSearch": return searchResearch(args, api);
            case "realFetch": return fetchResearch(args, api);
            default: throw new TypeError("Unknown research tool.");
        }
    },
    async viewAsset(event, api) {
        const { url, ...options } = event.arguments;
        const mode = event.tool.slice(4).replace(/[A-Z]/g, letter => "_" + letter.toLowerCase()).slice(1);
        const asset = await api.Assets.describe(url);
        switch (mode) {
            case "url_metadata": return asset;
            case "pdf_metadata": return { ...asset, metadata: await api.Pdf.metadata(url) };
            case "image_metadata": return { ...asset, metadata: await api.Image.metadata(url) };
            case "video_metadata": return { ...asset, metadata: await api.Viewer.videoMetadata(url) };
            case "audio":
            case "video":
                if (!asset.mime.startsWith(mode + "/")) throw new TypeError("The Asset has a different media type.");
                return { ...asset, mode, ...await api.AssetView.present({ url }) };
        }
        let sample;
        switch (mode) {
            case "image": sample = await api.Image.preview(url, options); break;
            case "pdf_page": sample = await api.Pdf.renderPage(url, options); break;
            case "video_frame": sample = await api.Viewer.decodeFrame(url, options); break;
            case "video_audio_clip":
                if (!asset.mime.startsWith("video/")) throw new TypeError("Use a video Asset URL.");
                sample = await api.Viewer.decodeAudio(url, options);
                break;
            default: throw new TypeError("Unknown Asset viewer.");
        }
        return { ...asset, mode, width: sample.width, height: sample.height,
            sourceWidth: sample.sourceWidth, sourceHeight: sample.sourceHeight,
            ...await api.AssetView.present({ url, resource: sample }) };
    },
};
