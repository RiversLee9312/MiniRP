import { subagentKind } from "./subagent-traces.js";

export function paneFor(agent, block = null) {
  if (block && (block.plugin_run || block.plugin_agent || block.plugin_status)) return "preset";
  if (agent === "env" || agent === "EnvAgent") return "env";
  if (["preset", "PresetAgent", "plugin", "PluginAgent"].includes(agent)) return "preset";
  return "chat";
}

export function splitPanes(blocks) {
  const panes = { chat: [], env: [], preset: [], ensemble: [] };
  for (const block of blocks || []) panes[paneFor(block.agent, block)].push(block);
  return panes;
}

const positions = new WeakMap();

export const publicMessage = (block) => ["user", "system", "assistant"].includes(block.kind || block.role) &&
  !block.tool && !block.compaction && !subagentKind(block);

export function publicMessages(blocks) {
  return blocks.filter(publicMessage).map(block => startReveal(withoutTrace(block)));
}

export function startReveal(message, previous) {
  if (!message) return message;
  if (previous?.reveal_started !== undefined && previous.id === message.id)
    return { ...message, reveal_started: previous.reveal_started };
  return message.reveal_ms > 0
    ? { ...message, reveal_started: performance.now() - (message.reveal_elapsed_ms || 0) }
    : message;
}

function withoutTrace(block) {
  if (!block.reasoning && !block.running && !block.streaming) return block;
  const { reasoning, running, streaming, ...message } = block;
  return message;
}

function blockPositions(blocks) {
  if (!positions.has(blocks)) positions.set(blocks, new Map(blocks.map((block, index) => [block.id, index])));
  return positions.get(blocks);
}

export function snapshotHistory(state, event, panes, reset = false) {
  const historyVersion = state.historyVersion + 1;
  const history = reset ? {} : { ...state.history };
  for (const pane of panes) history[pane] = { version: historyVersion, before: event.history?.[pane] || null,
    subagents: event.history?._subagents?.[pane] || [], ruler: event.history?._ruler?.[pane], pages: [] };
  return { history, historyVersion };
}

export function prependHistory(state, pane, version, requestedBefore, response) {
  const current = state.history[pane];
  if (!current || current.version !== version || current.before !== requestedBefore) return state;
  const existing = [...current.pages, state.panes[pane]].map(blockPositions);
  const received = new Set();
  const rows = pane === "ensemble" ? publicMessages(response.blocks) : response.blocks;
  const blocks = rows.filter((block) => {
    if (!block?.id || received.has(block.id) || existing.some((index) => index.has(block.id))) return false;
    received.add(block.id);
    return true;
  });
  const pages = blocks.length ? [blocks, ...current.pages] : current.pages;
  return { ...state, history: { ...state.history, [pane]: { ...current, pages, before: response.before } } };
}

function upsert(state, pane, id, change, editing, existingOnly = false) {
  if (!id) return state;
  const history = state.history[pane];
  const tail = state.panes[pane];
  const page = blockPositions(tail).has(id) ? -1 : (history?.pages.findIndex((blocks) => blockPositions(blocks).has(id)) ?? -1);
  const blocks = page < 0 ? tail : history.pages[page];
  const index = blockPositions(blocks).get(id) ?? -1;
  if (existingOnly && index < 0) return state;
  const next = change(index < 0 ? { id } : blocks[index]);
  if (next === blocks[index]) return state;
  const writable = editing.has(blocks);
  const items = writable ? blocks : blocks.slice();
  if (index < 0) {
    if (writable) blockPositions(items).set(id, items.length);
    items.push(next);
  } else items[index] = next;
  if (writable) return state;
  editing.add(items);
  if (page < 0) return { ...state, panes: { ...state.panes, [pane]: items } };
  const pages = history.pages.slice();
  pages[page] = items;
  return { ...state, history: { ...state.history, [pane]: { ...history, pages } } };
}

const toolMetadata = ["tool_title", "skill_title", "tool_arguments_ui", "tool_result_ui"];

function updateTrace(state, event, editing) {
  if (event.preset && event.preset !== state.preset) return state;
  if (event.conversation && (event.conversation !== state.conversation || event.chat !== state.chat)) return state;
  const pane = event.conversation ? "ensemble" : paneFor(event.agent, event);
  if (pane === "ensemble" && event.kind !== "open_ui_card_update") return state;
  if (pane !== "preset" && event.chat && event.chat !== state.chat) return state;
  const refresh = event.kind === "tool_trace_update";
  const id = event.block || event.id;
  return upsert(state, pane, id, (block) => {
    if (refresh) {
      // A metadata refresh can repeat the recorded tool event's sequence number.
      const changed = toolMetadata.filter((key) => Object.hasOwn(event, key) && block[key] !== event[key]);
      return changed.length ? { ...block, ...Object.fromEntries(changed.map((key) => [key, event[key]])) } : block;
    }
    if (event.plugin_sequence && block.plugin_sequence >= event.plugin_sequence) return block;
    const next = { ...block, agent: event.agent ?? block.agent, speaker: event.speaker ?? block.speaker };
    for (const key of ["plugin_agent", "plugin_run", "plugin_agent_name", "plugin_sequence", "parent_agent"])
      if (event[key] !== undefined) next[key] = event[key];
    switch (event.kind) {
      case "user":
      case "system":
        return { ...next, kind: event.kind, content: event.text, version: event.version, attachments: event.attachments,
          retry_branches: event.retry_branches, retry_index: event.retry_index,
          speaker: event.speaker ?? block.speaker,
          sent_at_ms: event.sent_at_ms ?? block.sent_at_ms,
          interjection: event.interjection ?? block.interjection };
      case "delta": {
        const key = event.type === "reasoning" ? "reasoning" : "content";
        return { ...next, [key]: (block[key] || "") + event.text, streaming: true };
      }
      case "open_ui_delta":
        return { ...next, open_ui_collapsed: event.open_ui_collapsed ?? block.open_ui_collapsed, open_ui: (block.open_ui || "") + event.text, streaming: true };
      case "open_ui_card":
      case "open_ui_card_update":
        return { ...next, open_ui: event.open_ui || block.open_ui, open_ui_state: event.open_ui_state,
          open_ui_revision: event.open_ui_revision, open_ui_title: event.open_ui_title,
          open_ui_host_action: event.open_ui_host_action || block.open_ui_host_action };
      case "tool_start":
      case "tool_end":
        for (const key of toolMetadata) if (Object.hasOwn(event, key)) next[key] = event[key];
        return event.kind === "tool_start"
          ? { ...next, tool: event.name, arguments: event.arguments, running: !Object.hasOwn(block, "result") }
          : { ...next, tool: event.name, result: event.text, running: false };
      case "context_trace":
        return { ...next, compaction: true, compaction_failed: Boolean(event.compaction_failed), result: event.text,
          running: Boolean(event.running), streaming: Boolean(event.running) };
      case "plugin_agent_status":
        return { ...next, plugin_status: event.status, content: event.text };
      case "reply_end":
        return { ...next, ...event, id };
      case "open_ui_end":
      case "turn_end":
        return { ...next, streaming: false, running: false, version: event.version || block.version,
          asset_links: event.asset_links || block.asset_links };
      default:
        return block;
    }
  }, editing, refresh || event.kind === "open_ui_card_update");
}

export function applyTranscriptEvent(state, event, editing) {
  switch (event.kind) {
    case "steer_queued":
    case "ensemble_message": {
      if (event.chat !== state.chat || (event.preset && event.preset !== state.preset) ||
        (event.conversation && event.conversation !== state.conversation)) return state;
      const message = event.kind === "ensemble_message" ? withoutTrace(event.item) : event.item;
      const item = startReveal(message);
      if (event.kind === "ensemble_message" && !publicMessage(item)) return state;
      return upsert(state, event.conversation ? "ensemble" : paneFor(item.agent), item.id, () =>
        event.kind === "steer_queued" && item.kind === "user" && item.interjection === undefined
          ? { ...item, interjection: true } : item, editing);
    }
    case "user": case "system": case "delta": case "tool_start": case "tool_end": case "tool_trace_update": case "context_trace":
    case "open_ui_delta": case "open_ui_end": case "open_ui_card": case "open_ui_card_update":
    case "plugin_agent_status": case "reply_end": case "turn_end":
      return updateTrace(state, event, editing);
    default:
      return state;
  }
}
