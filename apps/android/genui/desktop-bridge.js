import { toCanvas } from "html-to-image";

const assetUrls = new Map();
const pendingAssets = new Set();
let state;

function post(message) {
    window.parent.postMessage({ minirp: message }, location.origin);
}

async function capture(result, request) {
    const host = document.getElementById("surface");
    if (!result.rendered || !host) return { captured: false, reason: "The card did not render." };
    const source_width = Math.ceil(host.clientWidth);
    const source_height = Math.min(1500, Math.ceil(host.getBoundingClientRect().height));
    const { x = 0, y = 0, width = source_width, height = source_height } = request.viewport || {};
    if (x < 0 || y < 0 || width < 1 || height < 1 || x + width > source_width || y + height > source_height)
        return { captured: false, reason: "The viewport is outside the card." };
    try {
        await document.fonts.ready;
        const source = await toCanvas(host, { width: source_width, height: source_height, pixelRatio: 1, preferredFontFormat: "woff2" });
        const frame = document.createElement("canvas");
        frame.width = width;
        frame.height = height;
        frame.getContext("2d").drawImage(source, x, y, width, height, 0, 0, width, height);
        const image = frame.toDataURL("image/png").split(",")[1];
        if (image.length > 2_666_668) return { captured: false, reason: "The screenshot exceeded the image limit." };
        return { captured: true, width, height, source_width, source_height, cropped: Boolean(request.viewport), image };
    } catch {
        return { captured: false, reason: "The browser could not capture the card." };
    }
}

window.MiniRPSurface = {
    postMessage: (message) => {
        const data = JSON.parse(message);
        if (data.type !== "preview_result" || !state?.captureImage) return post(data);
        capture(data.result, state.captureImage).then(({ image, ...screenshot }) =>
            post({ ...data, result: { ...data.result, screenshot, image_base64: image } }));
    },
    assetUrl: (url) => {
        if (!state || state.previewSteps || document.documentElement.dataset.surface === "tool-presentation") return "";
        if (assetUrls.has(url)) return assetUrls.get(url);
        if (!pendingAssets.has(url)) {
            pendingAssets.add(url);
            post({ type: "asset", url });
        }
        return "";
    },
};

window.addEventListener("message", (event) => {
    if (event.origin !== location.origin || event.source !== window.parent) return;
    if (event.data?.minirpRender) {
        state = event.data.minirpRender.state;
        window.renderOpenUi?.(state);
    } else if (event.data?.minirpAsset) {
        const { url, blob } = event.data.minirpAsset;
        if (!pendingAssets.delete(url)) return;
        assetUrls.set(url, blob ? URL.createObjectURL(blob) : "");
        window.renderOpenUi?.(state);
    }
});
