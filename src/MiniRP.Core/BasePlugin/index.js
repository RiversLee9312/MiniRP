globalThis.handlers = {
    presetCreated(event) {
        return {
            text: "Start with a short welcome. In this first reply, explicitly offer to import and adapt presets, setting documents, or character cards exported from SillyTavern, RisuAI, Talemate, or other roleplaying apps into MiniRP. Invite the user to attach the exported material here, then ask what they want to play. " +
                "No tool calls are needed for this greeting. Consult preset-creation and roleplay-dialogue later as needed. " +
                "Speak plainly and naturally in the user's language, or the app language (" + String(event.locale || "en") +
                ") before they write. Ask one question at a time.",
        };
    },
    async search(event, api) {
        const args = event.arguments;
        switch (event.tool) {
            case "search": return await api.Search.search(args);
            case "openUrl": {
                const { url, backend } = args;
                return await api.Search.fetch(backend ? { url, backend } : { url });
            }
            default: throw new TypeError("Unknown search tool.");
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
