import { localizedNumberFormatter } from "./locale-format.js";

// Scope the query to the transcript being read, even if Copilot subsequently
// changes scenes. A reply in the camera view belongs to the displayed scene.
export function conversationScope(scope, ensemble, camera = false) {
  if (!ensemble) return scope;
  if (camera || !scope.conversation)
    return { preset: scope.preset, room: scope.room, agent: camera ? "copilot" : "room" };
  return { ...scope, agent: "ensemble" };
}

export function researchScope(scope, projection) {
  const owner = scope.run ? "plugin" : scope.participant ? "member" : scope.agent;
  return { ...scope, owner, agent: projection === "plugin/browser" ? "browser" : projection };
}

export function detailsPath({ preset, room, agent, owner, run, participant, conversation, block }) {
  const query = new URLSearchParams({ agent });
  if (preset) query.set("preset", preset);
  if (room) query.set("room", room);
  if (owner) query.set("owner", owner);
  if (participant) query.set("participant", participant);
  if (run) query.set("run", run);
  if (conversation && ["archive", "ensemble"].includes(agent)) query.set("conversation", conversation);
  if (block) query.set("block", block);
  return "/api/conversation/details?" + query;
}

const known = value => Number.isSafeInteger(value) && value >= 0;

export function formatDetails(data, locale, reply = false) {
  const integer = localizedNumberFormatter(locale, { maximumFractionDigits: 0 });
  const count = value => known(value) ? integer.format(value) : null;
  const duration = ms => {
    if (!known(ms)) return null;
    const seconds = ms >= 1000;
    return localizedNumberFormatter(locale, {
      style: "unit", unit: seconds ? "second" : "millisecond", maximumFractionDigits: seconds ? 2 : 0,
    }).format(seconds ? ms / 1000 : ms);
  };
  // Cached input and reasoning output are subsets, never extra tokens.
  const tokens = [
    ["details_input", count(data.input_tokens), "details_cached", count(data.cached_tokens)],
    ["details_output", count(data.output_tokens), "details_reasoning", count(data.reasoning_tokens)],
  ].filter(([, value, , part]) => value || part);
  const total = known(data.input_tokens) && known(data.output_tokens)
    ? count(data.input_tokens + data.output_tokens) : null;
  const used = count(data.context_tokens);
  const capacity = data.context_window > 0 ? count(data.context_window) : null;
  const ratio = used && capacity ? data.context_tokens / data.context_window : null;
  const percent = ratio === null ? null : localizedNumberFormatter(locale, { style: "percent", maximumFractionDigits: 1 }).format(ratio);
  const rows = [
    ["details_model", data.model],
    ["details_messages", !reply && count(data.messages)],
    ["details_requests", (data.requests > 0 || tokens.length > 0) && count(data.requests)],
    ["details_tools", (data.tools > 0 || data.requests > 0) && count(data.tools)],
    ["details_duration", duration(data.duration_ms)],
    ["details_first_text", duration(data.first_text_ms)],
  ].filter(([, value]) => value);
  return { tokens, total, used, capacity, ratio, percent, rows };
}
