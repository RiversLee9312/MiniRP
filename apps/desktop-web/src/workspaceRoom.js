import { publicMessages, snapshotHistory, splitPanes, startReveal } from "./workspaceTranscript.js";
import { bubbleSnapshot } from "./chatBubbles.js";

export function roomDisplayTitle(name, ensemble, untitledBranch, t) {
  if (name) return name;
  const placeholder = t(ensemble ? "new_room" : "new_chat");
  return untitledBranch ? t("branch_title", placeholder) : placeholder;
}

function updateEnsembleActivity(activity, event) {
  const { conversation, participant, speaker, running } = event;
  if (typeof conversation !== "string" || !participant) return activity;
  const prior = activity[conversation] || {};
  if (running ? Object.hasOwn(prior, participant) && prior[participant].speaker === speaker : !Object.hasOwn(prior, participant))
    return activity;
  const next = { ...activity };
  const { [participant]: _, ...remaining } = prior;
  if (running) next[conversation] = { ...remaining, [participant]: { participant, speaker, conversation } };
  else if (Object.keys(remaining).length) next[conversation] = remaining;
  else delete next[conversation];
  return next;
}

function snapshotEnsembleActivity(state, event) {
  if (!Array.isArray(event.activity)) return state.ensembleActivity;
  const next = { ...state.ensembleActivity };
  if (event.conversation) delete next[event.conversation];
  return event.activity.reduce(updateEnsembleActivity, next);
}

export function applyRoomEvent(state, event) {
  switch (event.kind) {
    case "home":
      return { ...state, generating: {}, chats: state.preset === event.preset ? state.chats : [], preset: event.preset,
        config: event.config, chat: "", title: "", untitledBranch: false, conversation: "", ensemble: null, participants: [], copilot: {}, ensembleCamera: false,
        privateParticipant: "", ensembleActivity: {}, roomNetwork: "", recoverableRuns: {},
        pluginProjects: state.preset === event.preset ? state.pluginProjects
          : { preset: event.preset, selected: "", items: [], loaded: false },
        panes: splitPanes(), history: {}, draft: null, presetDraft: null };
    case "loaded":
      return { ...state, generating: {}, chats: state.preset === event.preset ? state.chats : [], preset: event.preset, config: event.config, chat: event.chat.id, avatar: event.avatar ?? event.chat.avatar ?? null, title: event.chat.name, untitledBranch: event.chat.untitled_branch === true,
        conversation: "", copilot: { enabled: event.copilot_enabled === true }, ensembleCamera: false, ensemble: bubbleSnapshot(event.ensemble_chats ?? null), ensembleGroups: event.ensemble_groups || [], participants: event.participants || [],
        privateParticipant: "", roomNetwork: "", recoverableRuns: {},
        pluginProjects: state.preset === event.preset ? state.pluginProjects
          : { preset: event.preset, selected: "", items: [], loaded: false },
        ensembleActivity: (event.activity || []).reduce(updateEnsembleActivity, {}),
        panes: splitPanes(event.chat.blocks), ...snapshotHistory(state, event, ["chat", "env", "preset"], true),
        draft: event.draft || null, presetDraft: null };
    case "preset_opened": {
      const selected = event.selected || event.created;
      const pluginProjects = state.preset === event.preset ? state.pluginProjects
        : { preset: event.preset, selected: "", items: [], loaded: false };
      const current = selected ? { ...state, chat: "", conversation: "", ensemble: null, participants: [], title: "", untitledBranch: false, draft: null, copilot: {}, ensembleCamera: false,
        privateParticipant: "", ensembleActivity: {}, roomNetwork: "", recoverableRuns: {}, pluginProjects,
        panes: splitPanes(), chats: state.preset === event.preset ? state.chats : [] } : { ...state, pluginProjects };
      return { ...current, preset: event.preset, config: event.config || state.config, opened: state.opened + 1,
        presetRequest: event.request, presetRecoveryPending: true,
        presetDraft: event.draft || null,
        panes: { ...current.panes, preset: event.blocks || [] },
        ...snapshotHistory(state, event, ["preset"], selected) };
    }
    case "copilot_state":
      if (event.chat !== state.chat || event.preset !== state.preset) return state;
      return { ...state, copilot: { ...event,
        question: startReveal(event.question, state.copilot.question),
        statusStarted: event.status_id && event.status_id === state.copilot.status_id
          ? state.copilot.statusStarted : performance.now() - (event.status_elapsed_ms || 0),
        previewStarted: event.preview_id && event.preview_id === state.copilot.preview_id
          ? state.copilot.previewStarted : performance.now() - (event.preview_elapsed_ms || 0),
      }, ensembleCamera: event.enabled && state.ensembleCamera };
    case "ensemble_branch_opened":
      return event.chat === state.chat && state.draft ? { ...state, draft: { ...state.draft, conversation: event.conversation } } : state;
    case "message_accepted":
      return event.chat === state.chat && event.consumed_branch_draft ? { ...state, draft: null } : state;
    case "room_question":
      if (event.chat !== state.chat || event.preset !== state.preset) return state;
      return { ...state, roomQuestion: event.question
        ? { ...startReveal(event.question, state.roomQuestion), speaker: event.speaker, room: event.chat }
        : null };
    case "room_pause":
      return event.chat === state.chat && event.preset === state.preset
        ? { ...state, roomPause: { room: event.chat, paused: event.paused } } : state;
    case "room_network":
      return event.chat === state.chat && event.preset === state.preset
        ? { ...state, roomNetwork: event.state } : state;
    case "title":
      return { ...state, ...(event.id === state.chat && { title: event.name, untitledBranch: false }),
        chats: state.chats.map((chat) => chat.id === event.id ? { ...chat, name: event.name, untitled_branch: false } : chat) };
    case "chat_avatar_changed": {
      if (event.preset !== state.preset) return state;
      if (!event.conversation) return { ...state,
        avatar: state.chat === event.chat ? event.avatar : state.avatar,
        chats: state.chats.map(chat => chat.id === event.chat ? { ...chat, avatar: event.avatar } : chat) };
      if (event.chat !== state.chat || !state.ensemble) return state;
      return { ...state, ensemble: state.ensemble.map(scene =>
        scene.id === event.conversation ? { ...scene, avatar: event.avatar } : scene) };
    }
    case "ensemble_chats": {
      if (event.chat !== state.chat || event.preset && event.preset !== state.preset) return state;
      const ensembleGroups = event.groups || state.ensembleGroups;
      const ensemble = bubbleSnapshot(event.items || []);
      if (!event.removed) return { ...state, ensemble, ensembleGroups };
      const { [event.removed]: _, ...ensembleActivity } = state.ensembleActivity;
      return { ...state, ensemble, ensembleGroups, ensembleActivity };
    }
    case "ensemble_chat_loaded": {
      if (event.chat !== state.chat || event.preset && event.preset !== state.preset) return state;
      const privateParticipant = event.private_participant || "";
      const ensemble = Object.hasOwn(event, "avatar") && event.conversation && state.ensemble ?
        state.ensemble.map(scene => scene.id === event.conversation ? { ...scene, avatar: event.avatar } : scene) : state.ensemble;
      return { ...state, ensemble, conversation: event.conversation, privateParticipant, ensembleCamera: event.copilot_camera === true,
        ensembleActivity: snapshotEnsembleActivity(state, event),
        panes: { ...state.panes, ensemble: publicMessages(event.blocks || []) },
        ...snapshotHistory(state, event, ["ensemble"]) };
    }
    case "ensemble_activity": {
      if (event.chat !== state.chat || event.preset && event.preset !== state.preset || state.ensemble == null) return state;
      const ensembleActivity = updateEnsembleActivity(state.ensembleActivity, event);
      return ensembleActivity === state.ensembleActivity ? state : { ...state, ensembleActivity };
    }
    default:
      return undefined;
  }
}
