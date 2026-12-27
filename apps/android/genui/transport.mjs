// Shared wire contract with apps/android/app/src/main/java/com/minirp/app/ui/OpenUiFrame.kt.
export const FRAME_TYPE = "__minirp_frame";
export const WEBVIEW_MESSAGE_LIMIT = 40000;

function codeUnitCost(message, index) {
    const code = message.charCodeAt(index);
    if (code >= 0xd800 && code <= 0xdbff && index + 1 < message.length) {
        const low = message.charCodeAt(index + 1);
        if (low >= 0xdc00 && low <= 0xdfff) return [2, 2];
    }
    if (code === 0x22 || code === 0x5c || code === 0x08 || code === 0x09 ||
        code === 0x0a || code === 0x0c || code === 0x0d) return [2, 1];
    if (code < 0x20 || (code >= 0xd800 && code <= 0xdfff)) return [6, 1];
    return [1, 1];
}

function envelope(document, previewInvocation, stream, index, total, data) {
    return JSON.stringify({
        type: FRAME_TYPE,
        document,
        previewInvocation,
        stream,
        index,
        total,
        data,
    });
}

/**
 * Splits one already-serialized surface message into bounded, lossless
 * same-origin frames. Short messages stay exactly as before.
 */
export function frameMessage(message, context, limit = WEBVIEW_MESSAGE_LIMIT) {
    if (message.length <= limit) return [message];
    if (!context || typeof context.document !== "string" ||
        typeof context.previewInvocation !== "string" || !context.previewInvocation ||
        typeof context.stream !== "string" || !context.stream) {
        throw new Error("A fragmented preview needs an authorized document, invocation and stream.");
    }
    // Reserve the largest numeric index/total width so the actual frames never
    // exceed the fixed per-frame limit.
    const reserved = envelope(context.document, context.previewInvocation, context.stream,
        Number.MAX_SAFE_INTEGER, Number.MAX_SAFE_INTEGER, "").length;
    const available = limit - reserved;
    if (available < 1) throw new Error("The preview frame envelope exceeds the WebView message limit.");
    const chunks = [];
    let offset = 0;
    while (offset < message.length) {
        let end = offset;
        let used = 0;
        while (end < message.length) {
            const [cost, width] = codeUnitCost(message, end);
            if (used + cost > available) break;
            used += cost;
            end += width;
        }
        if (end === offset) throw new Error("The preview frame data cannot fit in the WebView message limit.");
        chunks.push(message.slice(offset, end));
        offset = end;
    }
    const total = chunks.length;
    return chunks.map((data, index) => {
        const frame = envelope(context.document, context.previewInvocation, context.stream, index, total, data);
        if (frame.length > limit) throw new Error("The preview frame exceeded the WebView message limit.");
        return frame;
    });
}
