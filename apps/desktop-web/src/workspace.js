import { applyRoomEvent } from "./workspaceRoom.js";
import { applyTranscriptEvent, paneFor } from "./workspaceTranscript.js";

export { paneFor, prependHistory } from "./workspaceTranscript.js";

export const initial = {
  ready: false, busy: false, generating: {}, recoverableRuns: {}, preset: "", chat: "", conversation: "",
  roomLoading: null, roomNetwork: "", copilot: {}, ensembleCamera: false,
  config: {}, title: "", presets: [], chats: [], ensemble: null, participants: [],
  privateParticipant: "", ensembleActivity: {},
  templates: [], plugins: [], pluginSettings: [], interactions: {}, draft: null,
  opened: 0, panes: { chat: [], env: [], preset: [], ensemble: [] },
  history: {}, historyVersion: 0,
};

export function clearSubmittedDraft(drafts, key, submitted) {
  const current = drafts[key] || submitted;
  const sentFiles = new Set(submitted.files.map((file) => file.id));
  return { ...drafts, [key]: { ...current,
    text: current.text === submitted.text ? "" : current.text,
    files: current.files.filter((file) => !sentFiles.has(file.id)),
    action: current.action === submitted.action ? null : current.action,
  } };
}

export function applyEvents(state, events) {
  const editing = new WeakSet();
  for (const event of events) state = applyEvent(state, event, editing);
  return state;
}

function applyEvent(state, event, editing) {
  const room = applyRoomEvent(state, event);
  if (room !== undefined) return room;
  switch (event.kind) {
    case "ready":
      return { ...state, ready: true, preset: event.preset, config: event.config, templates: event.catalog || [] };
    case "presets":
      return { ...state, presets: event.items || [] };
    case "chats":
      return event.preset === state.preset ? { ...state, chats: event.items || [] } : state;
    case "preset_config":
      return !event.preset || event.preset === state.preset ? { ...state, config: event.config } : state;
    case "run_recovery":
      return event.preset === state.preset && (event.agent === "preset" || event.chat === state.chat)
        ? { ...state, recoverableRuns: { ...state.recoverableRuns, [event.agent]: event.available === true } } : state;
    case "busy":
      return { ...state, busy: event.value };
    case "room_loading":
      return { ...state, roomLoading: event.value ? event : null };
    case "generating":
      if (event.preset && event.preset !== state.preset ||
        paneFor(event.agent) !== "preset" && event.chat !== undefined && event.chat !== state.chat) return state;
      return { ...state, generating: { ...state.generating, [paneFor(event.agent)]: event.value } };
    case "plugins":
      return { ...state, plugins: event.items || [] };
    case "plugin_settings":
      return !event.preset || event.preset === state.preset ? { ...state, pluginSettings: event.items || [] } : state;
    case "web_picker":
    case "web_preview":
    case "web_browser_setup":
      return { ...state, interactions: { ...state.interactions, [event.id]: event } };
    case "web_interaction_closed": {
      const { [event.id]: _, ...interactions } = state.interactions;
      return { ...state, interactions };
    }
    default:
      return applyTranscriptEvent(state, event, editing);
  }
}
