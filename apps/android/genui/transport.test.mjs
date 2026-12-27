import assert from "node:assert/strict";
import { test } from "node:test";
import { frameMessage, FRAME_TYPE, WEBVIEW_MESSAGE_LIMIT } from "./transport.mjs";

test("short surface messages stay unframed", () => {
    const message = JSON.stringify({ type: "preview_result", result: { ok: true } });
    assert.deepEqual(frameMessage(message, { document: "2", previewInvocation: "inv", stream: "inv:1" }), [message]);
});

test("long preview results split losslessly within the fixed frame limit", () => {
    const message = JSON.stringify({
        type: "preview_result",
        document: "7",
        previewInvocation: "inv-😀",
        result: {
            state: { text: "长状态" + "状".repeat(24_000) + "😀尾部" },
            actions: [{ type: "reply", text: "动作" + "动".repeat(16_000) + "🌒尾" }],
            escaped: "\"\\".repeat(2_000) + "\u0001".repeat(300),
            diagnostics: Array.from({ length: 80 }, (_, index) => ({
                source: "parse", code: `c${index}`, message: `诊断${index}` + "讯".repeat(700) + "😀",
            })),
        },
    });
    assert.ok(message.length > WEBVIEW_MESSAGE_LIMIT * 2);
    const context = { document: "7", previewInvocation: "inv-😀", stream: "inv-😀:1" };
    const frames = frameMessage(message, context);
    assert.ok(frames.length > 2);
    let rebuilt = "";
    for (const [index, raw] of frames.entries()) {
        assert.ok(raw.length <= WEBVIEW_MESSAGE_LIMIT, `frame ${index} is ${raw.length} characters`);
        const frame = JSON.parse(raw);
        assert.equal(frame.type, FRAME_TYPE);
        assert.deepEqual(
            { document: frame.document, previewInvocation: frame.previewInvocation, stream: frame.stream },
            context,
        );
        assert.equal(frame.index, index);
        assert.equal(frame.total, frames.length);
        assert.ok(!/[\uD800-\uDBFF]$/.test(frame.data), `frame ${index} split a surrogate pair`);
        assert.ok(!/^[\uDC00-\uDFFF]/.test(frame.data), `frame ${index} started on a low surrogate`);
        rebuilt += frame.data;
    }
    assert.equal(rebuilt, message);
});

test("fragmented preview messages require the authorized invocation and stream", () => {
    const message = JSON.stringify({ type: "preview_result", result: { text: "x".repeat(WEBVIEW_MESSAGE_LIMIT) } });
    assert.throws(() => frameMessage(message, { document: "1", stream: "1" }), /authorized document, invocation and stream/);
    assert.throws(() => frameMessage(message, { document: "1", previewInvocation: "inv" }), /authorized document, invocation and stream/);
    assert.throws(() => frameMessage(message, null), /authorized document, invocation and stream/);
});
