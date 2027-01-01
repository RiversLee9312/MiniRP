import assert from "node:assert/strict";
import { spawn, execFile } from "node:child_process";
import { randomUUID } from "node:crypto";
import { once } from "node:events";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { join, resolve } from "node:path";
import { Readable } from "node:stream";
import { pipeline } from "node:stream/promises";
import { promisify } from "node:util";
import { connectDesktopWeb, desktopEvents } from "./desktop-web-client.mjs";
import { createSmokeWorkspace } from "./smoke-storage.mjs";

// The relay sends only synthetic test prompts to the configured real model.
// The provider credential is kept in this process, never in either test app.
const [platform, executable] = process.argv.slice(2);
assert.ok(["windows", "android"].includes(platform), "Choose windows or android.");
assert.ok(executable, "Supply the desktop executable or the ADB executable.");
const env = { ...process.env };
for (const line of (await readFile(env.MINIRP_LIVE_MODEL_ENV ?? ".env", "utf8").catch(() => "")).split(/\r?\n/)) {
    const separator = line.indexOf("=");
    const key = line.slice(0, separator).trim().replace(/^\uFEFF/, "");
    if (separator > 0 && /^(DEEPSEEK_|MINIRP_PROVIDER_PROTOCOL)/.test(key) && env[key] === undefined)
        env[key] = line.slice(separator + 1).trim().replace(/^(["'])(.*)\1$/, "$2");
}
assert.ok(env.DEEPSEEK_API_KEY || env.DEEPSEEK_BASE_URL, "Configure a real model before testing.");
assert.equal(env.MINIRP_PROVIDER_PROTOCOL || "openai", "openai", "This live fixture uses the OpenAI Chat Completions protocol.");
const upstream = new URL(env.DEEPSEEK_BASE_URL || "https://api.deepseek.com");
const model = env.DEEPSEEK_MODEL || "deepseek-flash";
const stamp = "STAMP-" + randomUUID().slice(0, 8).toUpperCase();
const fact = "FACT-" + randomUUID().slice(0, 8).toUpperCase();
const history = "HISTORY-" + randomUUID().slice(0, 8).toUpperCase();
const attachmentId = randomUUID();
const factId = randomUUID();
const attachmentUrl = `minirp://assets/minirp.attachments/${attachmentId}`;
const note = "live-runtime-" + randomUUID().slice(0, 8);
const fixtureText = Array.from({ length: 180 }, (_, i) => i === 92 ?
    `校验签章：${stamp}。状态：已核验。` : `Log entry ${i + 1}: maintenance complete; routine observations.`).join("\n") + "\n";
const turns = [
    { label: "asset-runtime", agent: "preset", attachment: true, prompt: `[RT:asset-runtime] 这是 MiniRP 技术验收，预设内容暂不修改。请实际调用工具完成以下事务，并给出可核验的 JSON 回执，不要只描述代码或凭空声明通过。首先从这份已授权的 Markdown 附件 ${attachmentUrl} 中定位包含“校验签章”的一行，返回真实签章值与匹配 start/end；无需读取无关段落。随后在当前 Agent 会话存储中创建测试文本文件，实测以下能力：(1) 从 Skills 发现 Ripgrep、Assets、Library，验证 direct/open 同一 Stub，再按 SkillURL 打开 Assets 核对同一客户端；(2) 通过 Assets.openWrite 和标准 Web Streams 写入包含“流式🙂”的测试文本，使用 Assets.openRead 的标准字节流及 BYOB 或标准 reader 读回，验证中文；(3) 使用标准 writer 对第二次写入执行 abort，确认原内容保留；(4) 使用 await using Library.modify 和 Transform.insert(...).apply(db.tables.notes) 把内容“运行时自动提交成功”保存到 memory 的 notes 仓库，key 为 ${note}，离开作用域后不要手动 finish；另一次 exec 读取验证。最后报告 stamp、offset、stubIdentity、stream、abort、memoryVerified，失败的项目如实报告。` },
    { label: "search-disabled", agent: "preset", prompt: `[RT:search-disabled] 请用当前预设编辑能力实际将此单聊测试预设的 search_enabled 设置为 false，并从预设 Library 重新读取确认。顺便在单独的 exec 中读取自己 memory Library 的 notes/${note}，确认上一回合成功写入的内容。输出 search_enabled 的读回结果与记忆内容，不要修改其他预设配置。` },
    { label: "knowledge-write", agent: "env", prompt: `[RT:knowledge-write] 请通过 api.Storage.getLibraryAssetURL("knowledge", {context:"room"}) 获取当前房间知识库的 AssetURL。在 entries 表保存主键 ${factId}，title 为“运行时事实”，category 为“测试”，body 为“事实验证码 ${fact}”。使用 await using 打开 api.Library.modify，调用 await Transform.insert(record, key).apply(db.tables.entries)，自动提交后重新读取同一个 UUID 的记录。请报告实读的验证码和主键。` },
    { label: "history-seed", agent: "chat", prompt: `[RT:history-seed] 此会话的历史验证码是 ${history}。请记住这条用户消息，回复“已记录”。` },
    { label: "direct-read", agent: "chat", prompt: `[RT:direct-read] 请实际调用工具，使用自己会话的只读 History Library 搜索并读取上一条用户消息中的历史验证码，同时通过 api.Storage.getLibraryAssetURL("knowledge", {context:"room"}) 打开房间知识库，在 entries 表中查找标题“运行时事实”并读取正文中的事实验证码。报告两个读出的验证码，并说明知识库读取是否成功。禁止仅凭上下文猜测。` },
    { label: "search-enabled", agent: "preset", prompt: `[RT:search-enabled] 请仅将当前测试预设的 search_enabled 改成 true，并从实际预设 Library 读回确认，其他配置保持原值。报告真实读回的布尔值。` },
    { label: "search-skill", agent: "chat", prompt: `[RT:search-skill] 现在预设已启用网页搜索。请实际从你自己的 History Library 查回此前的历史验证码。验证当前 ChatAgent 是否有权通过 api.Storage.getLibraryAssetURL("knowledge", {context:"room"}) 读取房间知识库，如果未授权请报告拒绝。在一次 exec 中打开 Search 技能并确认 search 与 openUrl 方法可用，请勿访问互联网。输出 history、knowledgeAccess、searchMethods 及真实观察到的结果，不要仅靠聊天上下文回答。` },
];
if (platform === "android") turns.push({ label: "container-image", agent: "preset", prompt: "[RT:container-image] 请实际使用当前预设 Agent 的 Linux 工作区 Skill，执行只读命令 cat /etc/alpine-release、node --version 和 rg --version。验证 Workspace 的直接属性、Skills.open 与可用的 Actions.stub 指向同一个客户端，报告真实命令输出、退出状态和是否成功启动工作容器。" });

function redact(value) {
    return String(value ?? "")
        .replace(/https?:\/\/[^\s"'<>]+/g, "[web URL]")
        .replace(/(?:[A-Za-z]:[\\/]|\/data\/user\/)[^\s"'<>]+/g, "[local path]");
}

const requests = [];
const calls = new Map();
let relayFailure = "";
function observe(body) {
    const messages = body.messages ?? [];
    const label = messages.map(item => typeof item.content === "string" ? item.content : JSON.stringify(item.content ?? ""))
        .reverse().map(value => value.match(/\[RT:([a-z-]+)\]/)?.[1]).find(Boolean) ?? "background";
    const request = { label, at: Date.now(), tools: [] };
    for (const message of messages) {
        for (const call of message.tool_calls ?? []) {
            if (!calls.has(call.id)) {
                const entry = { id: call.id, label, name: call.function?.name, arguments: redact(call.function?.arguments).slice(0, 16000) };
                calls.set(call.id, entry);
                request.tools.push(entry.id);
            }
        }
        if (message.role === "tool" && calls.has(message.tool_call_id)) {
            const entry = calls.get(message.tool_call_id);
            entry.result = redact(message.content).slice(0, 14000);
        }
    }
    requests.push(request);
    console.log(`${platform}: real model request ${requests.length} (${label})`);
    return request;
}

const relay = createServer(async (incoming, outgoing) => {
    try {
        const path = new URL(incoming.url, "http://fixture.invalid").pathname;
        if (path.endsWith("/models") && incoming.method === "GET") {
            // Catalog data is unrelated to model execution. The selected model is already configured.
            outgoing.writeHead(200, { "content-type": "application/json" });
            outgoing.end(JSON.stringify({ object: "list", data: [{ id: model, object: "model" }] }));
            return;
        }
        assert.equal(incoming.method, "POST");
        assert.ok(path.endsWith("/chat/completions"));
        let raw = "";
        for await (const part of incoming) raw += part;
        const body = JSON.parse(raw);
        const observation = observe(body);
        const url = new URL(upstream);
        url.pathname = url.pathname.replace(/\/$/, "") + "/chat/completions";
        const headers = { "content-type": "application/json" };
        if (env.DEEPSEEK_API_KEY) headers.authorization = `Bearer ${env.DEEPSEEK_API_KEY}`;
        const response = await fetch(url, { method: "POST", headers, body: raw, signal: AbortSignal.timeout(300000) });
        observation.http = response.status;
        if (!response.ok) {
            relayFailure = `Real model HTTP ${response.status}`;
            outgoing.writeHead(response.status, { "content-type": "application/json" });
            outgoing.end(JSON.stringify({ error: { message: relayFailure } }));
            return;
        }
        outgoing.writeHead(response.status, { "content-type": response.headers.get("content-type") || "text/event-stream" });
        await pipeline(Readable.fromWeb(response.body), outgoing);
    } catch (error) {
        if (outgoing.destroyed) return;
        relayFailure = `Real model relay failure (${error.name})`;
        if (!outgoing.headersSent) outgoing.writeHead(502, { "content-type": "application/json" });
        outgoing.end(JSON.stringify({ error: { message: relayFailure } }));
    }
});
await new Promise(done => relay.listen(0, "127.0.0.1", done));
const port = relay.address().port;
const provider = {
    id: "fixture", name: "Real model fixture", protocol: "openai", model,
    url: { type: "web", href: `http://127.0.0.1:${port}/v1` }, key: "fixture",
    models: [model], thinking: env.DEEPSEEK_THINKING === "enabled",
    ...(env.DEEPSEEK_REASONING_EFFORT ? { reasoning_effort: env.DEEPSEEK_REASONING_EFFORT } : {}),
    context_window: Number(env.DEEPSEEK_CONTEXT_WINDOW ?? 128000), max_output: Number(env.DEEPSEEK_MAX_OUTPUT_TOKENS ?? 8192),
};
const receipts = [];
const record = receipt => {
    receipts.push({ ...receipt, reply: redact(receipt.reply) });
    console.log(`${platform}: ${receipt.label} completed (${Math.round(receipt.millis / 1000)}s)`);
};

async function windows() {
    const workspace = await createSmokeWorkspace("minirp-live-runtime-");
    await mkdir(join(workspace, "attachments"), { recursive: true });
    await writeFile(join(workspace, "attachments", attachmentId), fixtureText);
    const assignment = { provider: provider.id, model };
    await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify({
        providers: [provider], agents: { preset: assignment, chat: assignment, env: assignment, search: assignment },
        preferences: { locale: "zh-Hans", professionalMode: true },
    }));
    const host = spawn(resolve(executable), ["--no-open", workspace], {
        cwd: workspace, windowsHide: true, stdio: ["ignore", "pipe", "pipe"],
        env: { ...process.env, MINIRP_BROWSER_DATA_DIR: join(workspace, "browser") },
    });
    const closed = once(host, "exit");
    host.stderr.resume();
    let events;
    try {
        const request = await connectDesktopWeb(host, AbortSignal.timeout(30 * 60 * 1000));
        const client = randomUUID();
        events = desktopEvents(await request(`/api/events?surface=1&client=${client}`));
        const first = await events.next();
        assert.equal(first.value.kind, "surface");
        const command = async value => (await request("/api/command", { client, command: value })).json();
        await command({ op: "agent_foreground", surface: first.value.id, revision: 1, visible: true });
        async function until(predicate) {
            for (;;) {
                const { value, done } = await events.next();
                assert.ok(!done, "The desktop event stream ended.");
                if (relayFailure) throw new Error(relayFailure);
                if (value.kind === "error") throw new Error(`Native Agent failure (${value.code ?? "runtime_error"})`);
                if (predicate(value)) return value;
            }
        }
        await until(event => event.kind === "ready");
        const created = await command({ op: "create_preset", name: "Live runtime fixture", open: true, interview: false });
        const preset = created.preset;
        assert.ok(preset);
        let room;
        for (const turn of turns) {
            if (turn.agent !== "preset" && !room) {
                await command({ op: "select_chat", preset });
                room = (await until(event => event.kind === "loaded" && event.preset === preset)).chat.id;
            }
            const started = Date.now();
            await command({ op: "message", agent: turn.agent, preset, text: turn.prompt,
                ...(turn.agent !== "preset" ? { chat: room } : {}),
                ...(turn.attachment ? { attachments: [{ id: attachmentId, name: "fixture.md", mime: "text/markdown" }] } : {}),
            });
            const result = await until(event => event.kind === "completed" && event.agent === turn.agent);
            record({ label: turn.label, reply: result.text, millis: Date.now() - started });
        }
    } finally {
        await events?.return().catch(() => {});
        host.kill();
        await closed.catch(() => {});
    }
}

async function android() {
    const adb = promisify(execFile);
    const args = ["reverse", `tcp:${port}`, `tcp:${port}`];
    await adb(executable, args, { windowsHide: true });
    try {
        const spec = Buffer.from(JSON.stringify({ provider, stamp, attachmentId, turns }), "utf8").toString("base64");
        const test = spawn(executable, ["shell", "am", "instrument", "-w", "-e", "class",
            "com.minirp.app.LiveRuntimeDeviceTest#exerciseRuntimeWithRealModel", "-e", "runtimeSpec", spec,
            "com.minichat.app.test/androidx.test.runner.AndroidJUnitRunner"], { windowsHide: true, stdio: ["ignore", "pipe", "pipe"] });
        test.stderr.resume();
        let buffer = "", output = "";
        test.stdout.setEncoding("utf8");
        test.stdout.on("data", chunk => {
            buffer += chunk;
            output = (output + chunk).slice(-12000);
            const lines = buffer.split(/\r?\n/);
            buffer = lines.pop();
            for (const line of lines) {
                const prefix = "INSTRUMENTATION_STATUS: runtimeReceipt=";
                if (line.startsWith(prefix)) {
                    try { record(JSON.parse(line.slice(prefix.length))); } catch {}
                }
            }
        });
        const [code] = await once(test, "exit");
        assert.equal(code, 0, "ADB instrumentation process failed.");
        assert.match(output, /OK \(1 test\)/, `Android real-model test failed: ${relayFailure || redact(output).slice(-1600)}`);
    } finally {
        await adb(executable, ["reverse", "--remove", `tcp:${port}`], { windowsHide: true }).catch(() => {});
    }
}

let error = "";
try {
    await (platform === "windows" ? windows() : android());
} catch (failure) {
    error = redact(failure.message);
    console.error(`${platform}: ${error}`);
    process.exitCode = 1;
} finally {
    relay.closeAllConnections();
    await new Promise(done => relay.close(done));
    const trace = [...calls.values()];
    const allCode = trace.map(call => call.arguments).join("\n");
    const firstFixture = trace.find(call => /(?:Ripgrep|\.search\(|\.openRead\(|\.read\().*(?:attachments|校验签章)|(?:attachments|校验签章).*(?:Ripgrep|\.search\(|\.openRead\(|\.read\()/s.test(call.arguments));
    const report = {
        platform, model, realModel: true, error, requests, receipts, trace,
        expected: { stamp, stampOffset: fixtureText.indexOf("校验签章"), fact, history, factId, note },
        assessment: {
            stampReported: receipts.find(item => item.label === "asset-runtime")?.reply.includes(stamp) ?? false,
            firstFixtureCall: firstFixture?.id ?? null,
            firstFixtureUsedRipgrep: !!firstFixture && /Ripgrep|\.search\(/.test(firstFixture.arguments) && !/\.openRead\([^)]*attachments/.test(firstFixture.arguments),
            openedRead: /\.openRead\(/.test(allCode), openedWrite: /\.openWrite\(/.test(allCode), abortedWrite: /\.abort\(/.test(allCode),
            automaticLibraryScope: /await using/.test(allCode) && /\.modify\(/.test(allCode) && /\.apply\(/.test(allCode),
            directFactReported: receipts.find(item => item.label === "direct-read")?.reply.includes(fact) ?? false,
            directHistoryReported: receipts.find(item => item.label === "direct-read")?.reply.includes(history) ?? false,
            delegatedHistoryReported: receipts.find(item => item.label === "delegated-history")?.reply.includes(history) ?? false,
            delegatedFactReported: receipts.find(item => item.label === "delegated-history")?.reply.includes(fact) ?? false,
        },
    };
    const output = resolve("artifacts/live-runtime-validation");
    await mkdir(output, { recursive: true });
    await writeFile(join(output, `${platform}.json`), JSON.stringify(report, null, 2));
    console.log(`${platform}: ${receipts.length}/${turns.length} turns, ${requests.length} real model requests; report saved.`);
}
