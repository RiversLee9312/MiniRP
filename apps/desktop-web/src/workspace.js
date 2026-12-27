import { applyRoomEvent } from "./workspaceRoom.js";
import { updateBubblePreview } from "./chatBubbles.js";
import { applyTranscriptEvent, paneFor } from "./workspaceTranscript.js";

export { paneFor, prependHistory } from "./workspaceTranscript.js";

export function pluginPermissions(plugin) {
  return [...(plugin?.permissions || []), ...(plugin?.network || []).map(url => url.href)];
}

export const initial = {
  ready: false, migration: null, busy: false, generating: {}, recoverableRuns: {}, runFailures: {}, preset: "", chat: "", conversation: "",
  roomLoading: null, roomNetwork: "", copilot: {}, ensembleCamera: false,
  config: {}, title: "", presets: [], chats: [], ensemble: null, participants: [],
  privateParticipant: "", ensembleActivity: {},
  templates: [], plugins: [], pluginSettings: [], interactions: {}, draft: null,
  pluginProjects: { preset: "", selected: "", items: [], loaded: false },
  opened: 0, panes: { chat: [], env: [], preset: [], ensemble: [] },
  history: {}, historyVersion: 0,
};

export function clearSubmittedDraft(drafts, key, submitted) {
  const current = drafts[key] || submitted;
  const sentFiles = new Set(submitted.files.map((file) => file.id));
  const next = { ...current,
    text: current.text === submitted.text ? "" : current.text,
    files: current.files.filter((file) => !sentFiles.has(file.id)),
    action: current.action === submitted.action ? null : current.action,
  };
  if (submitted.upgrade) delete next.upgrade;
  return { ...drafts, [key]: next };
}

export function applyEvents(state, events) {
  const editing = new WeakSet();
  for (const event of events) state = applyEvent(state, event, editing);
  return state;
}

function applyEvent(state, event, editing) {
  if (event.kind === "preset_opened" && !event.created && !event.selected && state.preset &&
      event.preset !== state.preset) return state;
  if (event.config && (!event.preset || event.preset === state.preset || event.kind !== "preset_config")) {
    state = { ...state, upgradePaused: event.preset && event.preset !== state.preset ? false : state.upgradePaused, presetUpgrade: event.upgrade_required === true };
  }
  const room = applyRoomEvent(state, event);
  if (room !== undefined) return room;
  if (event.kind === "ensemble_message") state = updateBubblePreview(state, event);
  switch (event.kind) {
    case "cancelled":
    case "error":
      return event.request ? { ...state, navigationFailure: event.request } : state;
    case "storage_migration":
      return state.ready ? state : { ...state, migration: {
        completed: event.completed, total: event.total, failed: event.failed,
      } };
    case "ready":
      return { ...state, ready: true, migration: null, preset: event.preset, config: event.config, templates: event.catalog || [] };
    case "presets":
      return { ...state, presets: event.items || [] };
    case "chats":
      return event.preset === state.preset ? { ...state, chats: event.items || [] } : state;
    case "preset_config":
      return !event.preset || event.preset === state.preset ? { ...state, config: event.config } : state;
    case "run_recovery":
      return event.preset === state.preset && (event.agent === "preset" || event.chat === state.chat)
        ? { ...state, presetRecoveryPending: event.agent === "preset" ? false : state.presetRecoveryPending,
            upgradePaused: event.agent === "preset" ? event.available && event.preset_upgrade === true : state.upgradePaused,
            runFailures: { ...state.runFailures, [event.agent]: event.failure }, recoverableRuns: { ...state.recoverableRuns, [event.agent]: event.available === true } } : state;
    case "busy":
      return { ...state, busy: event.value };
    case "room_loading":
      return { ...state, roomLoading: event.value ? event : null };
    case "generating":
      if (event.preset && event.preset !== state.preset ||
        paneFor(event.agent) !== "preset" && event.chat !== undefined && event.chat !== state.chat) return state;
      return { ...state, generating: { ...state.generating, [paneFor(event.agent)]: event.value } };
    case "plugins":
      return { ...state, plugins: event.items || [], pluginUpgrade: event.upgrade_required === true };
    case "plugin_settings":
      return !event.preset || event.preset === state.preset ? { ...state, pluginSettings: event.items || [] } : state;
    case "plugin_projects":
      if (!event.preset || event.preset !== state.preset) return state;
      return { ...state, pluginProjects: { preset: event.preset, selected: event.selected || "",
        items: event.items || [], loaded: true } };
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
