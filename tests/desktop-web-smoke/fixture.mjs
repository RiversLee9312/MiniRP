import { catalog, codeCall, libraryScript, execCall } from "../code-mode-fixture.mjs";
import assert from "node:assert/strict";
import { once } from "node:events";
import { writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { join } from "node:path";
import { createSmokeWorkspace } from "../smoke-storage.mjs";

const workspace = await createSmokeWorkspace("minirp-desktop-qa-");
const reply = "A reply from the local test model.";
const mathReply = [
  "Math fixture follows.",
  "Inline $x^2$ and \\(\\sqrt{2}\\). Prices are $5 and $10.",
  "$$\\frac{1}{2}$$",
  "\\[\\sum_{i=1}^{n} i\\]",
  "```" + "math\n\\begin{pmatrix}a&b\\\\c&d\\end{pmatrix}\n```",
  "The literal `$x^2$` stays code.",
].join("\n\n");
const longProvider = "Fixture provider " + "LongProviderName".repeat(18);
const longModel = "org/" + "long-model-without-spaces".repeat(12);
const longModelName = "Fixture catalog model " + "LongDisplayName".repeat(12);
const generatedTitle = "灯塔巡查与夜间航道记录";
const regeneratedTitle = "مراجعة" + "الملاحظاتالمتتابعة".repeat(3);
const longManualTitle = "W".repeat(79) + "🧭" + " 航道与潮汐记录".repeat(9);
const titleRequests = [];
const automaticTitleRequests = [];
const conversationStartRequests = [];
const firstTurnNotification = "The first conversation turn in this room has completed. Review the current conversation context. No player response is expected for this notification.";
const titlePrompts = new Map([
  ["Update the room title to the new Arabic topic.", regeneratedTitle],
  ["Update the room title from the older transcript.", "Fixture chat"],
]);

async function verifyTravel(surface, property, edge, rest) {
  const positions = await surface.evaluate((element, { property, edge }) => {
    const slide = element.getAnimations().find((animation) => animation.transitionProperty === property);
    if (!slide) return [];
    const time = slide.currentTime;
    slide.pause();
    try {
      const duration = slide.effect.getTiming().duration;
      return Array.from({ length: 25 }, (_, index) => {
        slide.currentTime = duration * index / 24;
        return element.getBoundingClientRect()[edge];
      });
    } finally {
      slide.currentTime = time;
      slide.play();
    }
  }, { property, edge });
  assert.ok(positions.length, `Expected ${property} transition on ${surface}`);
  const end = positions.at(-1);
  if (rest !== undefined) assert.ok(Math.abs(end - rest) < 1, `Expected ${edge} to settle at ${rest}, got ${end}`);
  const direction = Math.sign(end - positions[0]);
  assert.notEqual(direction, 0, `Expected ${edge} to move during the transition`);
  assert.ok(positions.slice(1).every((position, index) => direction * (position - positions[index]) >= -.01),
    `Unexpected reversal of ${edge} during ${property}: ${positions.map((position) => position.toFixed(2)).join(", ")}`);
}

const createPresetRequest = Promise.withResolvers();
const presetInterview = Promise.withResolvers();
const presetEdit = Promise.withResolvers();
const extendScrollReply = Promise.withResolvers();
const finishScrollReply = Promise.withResolvers();
const configuredChatRequest = Promise.withResolvers();
const quotedModelRequest = Promise.withResolvers();
const readiness = { Ada: Promise.withResolvers(), Bryn: Promise.withResolvers() };
const readinessCalls = [];
const openings = [];
const ensembleSpeech = [];
const labOpening = Promise.withResolvers();
const labOpeningStarted = Promise.withResolvers();
const bridgeAnswerStarted = Promise.withResolvers();
const bridgeAnswer = Promise.withResolvers();
const labAnswered = Promise.withResolvers();
const roomWorkerStarted = Promise.withResolvers();
const roomWorkerStopped = Promise.withResolvers();
let roomStreamClosed = false;
let labSceneId;
let bridgeSceneId;
const modelFailures = [];
async function expectSignal(signal, message) {
  return Promise.race([signal.promise, new Promise((_, reject) => {
    setTimeout(() => reject(new Error(message)), 10000).unref();
  })]);
}
function assertSessionControls(request) {
  assert.deepEqual(request.tools.map(tool => tool.function.name).sort(), ["activateSkill", "exec", "reset"]);
  const active = catalog(request);
  assert.deepEqual(active.Communications?.sort() ?? [], ["inboxStatus"]);
  assert.ok(active.Outbox?.includes("getTask"), "The Outbox Skill must expose getTask.");
}

export { catalog };

function businessTool(call) {
  if (call?.function.name !== "exec") return call?.function.name;
  const { code } = JSON.parse(call.function.arguments);
  return /^return await \(await api\.Skills\.open\("[^"]+"\)\)\["([^"]+)"\]/.exec(code)?.[1]
    ?? /^fixture_(.+)_\d+$/.exec(call.id)?.[1];
}

const service = createServer(async (request, response) => {
  if (request.url.endsWith("/models")) {
    response.writeHead(200, { "content-type": "application/json" });
    response.end(JSON.stringify({ data: [{ id: "fixture-model", input_modalities: ["text"] },
      { id: longModel, display_name: longModelName, effort_levels: ["high", "low"], context_length: 32768,
        input_modalities: ["text"] },
      { id: "fixture-vision", input_modalities: ["text", "image"] },
      { id: "fixture-audio", input_modalities: ["text", "audio"] }] }));
    return;
  }
  if (!request.url.endsWith("/chat/completions")) {
    response.writeHead(404).end();
    return;
  }
  let body = "";
  for await (const chunk of request) body += chunk;
  const completion = JSON.parse(body);
  if (!completion.stream) {
    response.writeHead(200, { "content-type": "application/json" });
    response.end(JSON.stringify({ choices: [{ message: { content: "Fixture chat" }, finish_reason: "stop" }] }));
    return;
  }
  response.writeHead(200, { "content-type": "text/event-stream" });
  const chunk = (delta, finish_reason = null) => response.write("data: " + JSON.stringify({ choices: [{ index: 0, delta, finish_reason }] }) + "\n\n");
  const user = completion.messages.findLast((item) => item.role === "user");
  if (["fixture-vision", "fixture-audio"].includes(completion.model)) {
    const image = completion.model === "fixture-vision";
    const source = user.content[1];
    assert.equal(source.type, image ? "image_url" : "input_audio");
    assertSessionControls(completion);
    assert.ok(!body.includes("Hello from the desktop test."));
    chunk({ content: image ? "A small fixture image." : "A short fixture recording." }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  if (JSON.stringify(user?.content || "").includes("Hello from the desktop test."))
    configuredChatRequest.resolve({ model: completion.model, effort: completion.reasoning_effort, content: user.content });
  const prompts = JSON.stringify(completion.messages);
  const active = catalog(completion);
  const tools = Object.values(active).flat();
  const script = (name, code) => {
    const id = 'fixture_' + name + '_' + completion.messages.length;
    chunk(execCall(code, id), "tool_calls");
    response.end("data: [DONE]\n\n");
  };
  const library = (name, store, operation, write = true) => script(name, libraryScript(store, operation, write));
  const call = (name, args) => {
    const id = `fixture_${name}_${completion.messages.length}`;
    const delta = name === "activateSkill"
      ? { tool_calls: [{ index: 0, id, type: "function", function: { name, arguments: JSON.stringify({ names: [args.url] }) } }] }
      : codeCall(active, name, args, id);
    chunk(delta, "tool_calls");
    response.end("data: [DONE]\n\n");
  };
  const currentInbox = completion.messages.findLastIndex(item => item.role === "system" && String(item.content).startsWith("Process your inbox."));
  const notification = completion.messages.findLastIndex(item => item.role === "system" && item.content === firstTurnNotification);
  const automaticTitle = user?.content === "Apply the preceding system instruction and respond as appropriate." &&
    currentInbox >= 0 && notification > currentInbox;
  if (automaticTitle && completion.messages.at(-1)?.role !== "tool") conversationStartRequests.push(completion);
  const requestedTitle = titlePrompts.get(user?.content) || (automaticTitle && prompts.includes("Hello from the desktop test.") ? generatedTitle : null);
  if (automaticTitle && !requestedTitle) {
    chunk({ content: "" }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  if (requestedTitle) {
    assert.match(prompts, /You are EnvAgent/);
    assert.ok(Object.hasOwn(active, "WorldState"));
    if (completion.messages.at(-1)?.role !== "tool") {
      if (requestedTitle !== "Fixture chat") assert.match(prompts, /Hello from the desktop test\./);
      titleRequests.push(completion);
      if (automaticTitle) automaticTitleRequests.push(completion);
      return library("setTitle", "world", `doc.title = ${JSON.stringify(requestedTitle)};${automaticTitle ? "" : " doc.replace_manual = true;"}`);
    }
    chunk({ content: automaticTitle ? "" : "The room title is saved." }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  const titleFixtureReplies = {
    "Private words for the new branch draft.": "The untitled fixture turn is complete.",
    "A first turn in the already named manual fixture.": "The manually named fixture turn is complete.",
  };
  if (typeof user?.content === "string" && Object.hasOwn(titleFixtureReplies, user.content)) {
    chunk({ content: titleFixtureReplies[user.content] }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  // The setup prompt remains in prior messages. Resolve a pending edit from the
  // current turn, including its hidden resume instruction, before routing setup.
  const pendingEdit = completion.messages.findLastIndex(item =>
    item.role === "user" && item.content === "Hold this preset edit.");
  if (pendingEdit >= 0 && completion.messages.slice(pendingEdit + 1).every(item =>
    item.role !== "assistant" && (item.role !== "user" || String(item.content).includes("Continue the interrupted task")))) {
    await presetEdit.promise;
    chunk({ content: "The preset edit is complete." }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  if (prompts.includes("Draft setup.")) {
    if (!JSON.stringify(user?.content || "").includes("Confirm this fixture preset.")) {
      await presetInterview.promise;
      chunk({ content: "Choose the experience for this preset." }, "stop");
    } else {
      const used = name => completion.messages.some(message => message.tool_call_id?.startsWith("fixture_" + name + "_"));
      const marker = "The fixture bell rings at low tide.";
      if (!used("knowledgeWrite")) return script("knowledgeWrite", `
        await using db = await api.Library.modify(await api.Storage.getLibraryAssetURL("knowledge", {context:"preset"}));
        await Transform.insert({ category:"Locations", title:"Harbor handbook",
          body:"A dated sighting on the harbor pier.\\n".repeat(150) + "${marker}" }, "10aa1111-1111-4111-8111-111111111111").apply(db.tables.entries);
        await db.finish();
        return true;
      `);
      if (!used("knowledgeRead")) return script("knowledgeRead", `
        const url = await api.Storage.getLibraryAssetURL("knowledge", {context:"preset"});
        {
          await using db = await api.Library.read(url);
          const [entry] = await Selector.where(Selector.key().eq("10aa1111-1111-4111-8111-111111111111")).select(db.tables.entries).result();
          if (entry.category !== "Locations" || !entry.body.includes("${marker}")) throw Error("Missing entry");
        }
        return (await api.Ripgrep.search({asset:url, pattern:"${marker}"})).total;
      `);
      assert.equal(completion.messages.find(message => message.tool_call_id?.startsWith("fixture_knowledgeRead_")).content, "1");
      if (!used("preset")) {
        const code = `
          const fs = api.ContainerFS;
          const container = await api.Storage.getContainerAssetURL("preset", {});
          const file = await fs.getFile(container, "preset.library");
          const stat = await fs.stat(file);
          if (stat.kind !== "file" || stat.path !== "preset.library") throw Error("Unexpected preset file");
          const url = await fs.open(file, ["read","write"]);
          const store = "preset";
          try {
            async function save(update) {
              await using edit = await api.Library.modify(url);
              const root = Selector.where(Selector.key().eq("root")).select(edit.tables[store]);
              const [doc] = await root.result();
              update(doc);
              await Transform.set(Selector.value(), doc).apply(root);
              await edit.finish();
              if (edit.diagnostic) throw Error(edit.diagnostic);
            }
            await save(doc => {
              doc.chat_mode = "character";
              doc.search_enabled = true;
              doc.date_mode = "plugin";
              doc.sim_date = "2025-09-01";
              doc.name = "Fixture preset";
            });
            await save(doc => { doc.setup_status = "complete"; });
            await using saved = await api.Library.read(url);
            return (await Selector.where(Selector.key().eq("root")).select(saved.tables[store]).result())[0].setup_status;
          } finally { await fs.close(url); }
        `;
        chunk({ tool_calls: [{ index: 0, id: "fixture_preset_update", type: "function",
          function: {name:"exec", arguments:JSON.stringify({code})} }] }, "tool_calls");
        response.end("data: [DONE]\n\n");
        return;
      }
      assert.equal(completion.messages.find(message => message.tool_call_id === "fixture_preset_update").content, "complete");
      chunk({ content: "The fixture preset is ready." }, "stop");
    }
    response.end("data: [DONE]\n\n");
    return;
  }
  if (JSON.stringify(user?.content || "").includes("Exercise transcript scrolling.")) {
    const paragraphs = (from, count) => Array.from({ length: count }, (_, index) =>
      "Fixture paragraph " + (from + index) + ".").join("\n\n");
    chunk({ content: paragraphs(1, 45) + "\n\n" });
    await extendScrollReply.promise;
    chunk({ content: paragraphs(46, 20) + "\n\n" });
    await finishScrollReply.promise;
    chunk({ content: "    " + "wide_code_token_".repeat(48) + "\n\nEnd of the scrolling fixture." }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  if (prompts.includes("Open with the observatory bell.")) {
    chunk({ content: "The observatory bell rings." }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  if (JSON.stringify(user?.content || "").includes("The dock crew has finished unloading.")) {
    if (!prompts.includes("Decide whether to advance the story using the current request, conversation, established facts, and stage policy"))
      modelFailures.push("EnvAgent was not given the story advancement decision.");
    if (completion.messages.at(-1)?.role !== "tool") library("setPhase", "world", 'doc.phase = "The dock is ready for the next watch.";');
    else {
      chunk({ content: "The next watch has begun." }, "stop");
      response.end("data: [DONE]\n\n");
    }
    return;
  }
  if (tools.includes("roomProgress")) {
    const name = prompts.includes("Your character is Ada") ? "Ada" : "Bryn";
    const last = completion.messages.at(-1);
    const previous = businessTool(completion.messages.at(-2)?.tool_calls?.[0]);
    if (tools.includes("room_ready")) modelFailures.push("Room preparation offered a separate readiness tool.");
    if (last?.role !== "tool") {
      readinessCalls.push(name + " progress");
      return call("roomProgress", { percent: name === "Ada" ? 40 : 60 });
    }
    if (previous === "roomProgress") {
      await readiness[name].promise;
      openings.push(name);
      return library("listChats", "chats", "", false);
    }
    if (previous === "listChats") {
      const chosen = JSON.parse(last.content).find(chat => chat.name === (name === "Ada" ? "Bridge" : "Lab"));
      if (chosen.name === "Lab") {
        labSceneId = chosen.id;
        labOpeningStarted.resolve();
        await labOpening.promise;
      } else bridgeSceneId = chosen.id;
      return call("chatSend", { chat: chosen.id, text: name + " opened the " + chosen.name.toLowerCase() + "." });
    }
    readinessCalls.push(name + " ready");
    return call("roomProgress", { percent: 100 });
  }
  if (prompts.includes("Archive the bridge and open a workshop.")) {
    const previous = businessTool(completion.messages.at(-2)?.tool_calls?.[0]);
    if (completion.messages.at(-1)?.role !== "tool") return library("archiveChat", "chats", `doc.directory.chats = doc.directory.chats.filter(chat => chat.id !== ${JSON.stringify(bridgeSceneId)});`);
    if (previous === "archiveChat") return library("addChat", "chats", 'doc.directory.chats.push({name:"Workshop", members:["ada"]});');
    chunk({ content: "The bridge was archived and the workshop opened." }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  const ensemble = [...prompts.matchAll(/The triggering chat is ([^()]+) \(([0-9a-f-]+)\)/g)].at(-1);
  if (ensemble) {
    const [, scene, id] = ensemble;
    const name = prompts.includes("Your character is Ada") ? "Ada" : "Bryn";
    if (name === "Ada" && (scene === "Lab" || prompts.includes("Bryn carried the report to the lab.")))
      modelFailures.push("A character received a message from an unjoined scene.");
    if (completion.messages.at(-1)?.role !== "tool") {
      if (scene === "Bridge" && name === "Ada" && prompts.includes("Hold this room worker.")) {
        response.once("close", () => {
          roomStreamClosed = true;
          roomWorkerStopped.resolve();
        });
        chunk({ content: "Waiting for room departure." });
        roomWorkerStarted.resolve();
        return;
      }
      if (scene === "Bridge" && name === "Ada" && prompts.includes("Report to the bridge.") &&
          !prompts.includes("Ada reported from the bridge.")) {
        bridgeAnswerStarted.resolve();
        await bridgeAnswer.promise;
        ensembleSpeech.push("bridge report");
        return call("chatSend", { chat: id, text: "Ada reported from the bridge." });
      }
      if (scene === "Bridge" && name === "Bryn" && prompts.includes("Ada reported from the bridge.") &&
          !prompts.includes("Bryn carried the report to the lab.")) {
        ensembleSpeech.push("lab relay");
        return call("chatSend", { chat: labSceneId, text: "Bryn carried the report to the lab." });
      }
    }
    const sent = completion.messages.at(-2)?.tool_calls?.some((tool) =>
      businessTool(tool) === "chatSend" && tool.function.arguments.includes("Bryn carried the report to the lab."));
    if (sent && completion.messages.at(-1)?.role === "tool") labAnswered.resolve();
    chunk({ content: "Private fixture response." }, "stop");
    response.end("data: [DONE]\n\n");
    return;
  }
  if (JSON.stringify(user?.content || "").includes("Cancel this fixture turn.")) {
    chunk({ content: "Waiting for cancellation." });
    return;
  }
  if (JSON.stringify(user?.content || "").includes("Show a fixture card.")) {
    quotedModelRequest.resolve(user.content);
    if (completion.messages.at(-1)?.role !== "tool") {
      chunk({ tool_calls: [{ index: 0, id: "fixture_activate", type: "function",
        function: { name: "activateSkill", arguments: '{"names":[{"type":"skill","href":"minirp://skills/minirp.api/OpenUI"}]}' } }] }, "tool_calls");
    } else {
      const rows = Array.from({ length: 24 }, (_, i) => `Text("Row ${i}")`).join(", ");
      chunk({ content: [
        "```openui-lang", `root = Col([Title("Fixture card", "lg"), ${rows}])`, "```",
        "Additional detail follows.", "```openui-lang collapsed", 'root = Col([Text("Fixture detail")])', "```",
      ].join("\n") }, "stop");
    }
    response.end("data: [DONE]\n\n");
    return;
  }
  chunk({ reasoning_content: "Test trace", content: "A reply " });
  setTimeout(() => {
    chunk({ content: "from the local test model." });
    chunk({}, "stop");
    response.write("data: " + JSON.stringify({ choices: [], usage: { prompt_tokens: 2048, completion_tokens: 128,
      prompt_tokens_details: { cached_tokens: 512 }, completion_tokens_details: { reasoning_tokens: 32 } } }) + "\n\n");
    response.end("data: [DONE]\n\n");
  }, 200);
});
service.listen(0, "127.0.0.1");
await once(service, "listening");
await writeFile(join(workspace, ".env"), [
  "DEEPSEEK_BASE_URL=http://127.0.0.1:" + service.address().port,
  "DEEPSEEK_API_KEY=fixture",
  "DEEPSEEK_MODEL=fixture-model",
  "DEEPSEEK_THINKING=enabled",
].join("\n"));
await writeFile(join(workspace, ".minirp-desktop.json"), JSON.stringify({
  agents: { plugin: { provider: "environment", model: "fixture-model", options: { compact_at_percent: 60 } },
    title: { provider: "environment", model: "obsolete-title-model" } },
}));
function didRoomStreamClose() { return roomStreamClosed; }

export {
  workspace,
  service,
  modelFailures,
  createPresetRequest,
  presetInterview,
  presetEdit,
  extendScrollReply,
  finishScrollReply,
  readiness,
  longProvider,
  longModel,
  longModelName,
  verifyTravel,
  reply,
  generatedTitle,
  regeneratedTitle,
  longManualTitle,
  titleRequests,
  automaticTitleRequests,
  conversationStartRequests,
  configuredChatRequest,
  quotedModelRequest,
  expectSignal,
  readinessCalls,
  openings,
  ensembleSpeech,
  labOpening,
  labOpeningStarted,
  bridgeAnswerStarted,
  bridgeAnswer,
  labAnswered,
  roomWorkerStarted,
  didRoomStreamClose,
  mathReply,
  roomWorkerStopped,
};
