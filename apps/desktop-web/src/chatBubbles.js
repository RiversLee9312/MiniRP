import { publicMessage } from "./workspaceTranscript.js";

const eligible = scene => scene?.bubble_eligible === true && scene.id &&
  scene.player_joined !== false && !scene.private_participant;

export function bubbleScenes(scenes, visible, copilot) {
  if (!visible && copilot) return [];
  return (scenes || []).filter(scene => eligible(scene) && scene.id !== visible);
}

// Use the same small, public projection as PlayerOverview. Never retain tool
// payloads, attachment handles, traces or hidden mail in the floating window.
function preview(item) {
  if (!item?.id || item._harness_hidden || item.private_participant || !publicMessage(item)) return null;
  const { id, speaker = "", participant = "" } = item;
  const text = typeof item.content === "string" ? item.content : "";
  const content = text.length <= 360 ? text : text.slice(0, /[\uD800-\uDBFF]/.test(text[358]) ? 358 : 359) + "…";
  return { id, speaker, participant, role: item.role || item.kind, content };
}

export function bubbleSnapshot(scenes) {
  return scenes?.map(scene => {
    if (!Object.hasOwn(scene, "recent_messages")) return scene;
    const { recent_messages, ...metadata } = scene;
    if (!eligible(scene) || !Array.isArray(recent_messages)) return metadata;
    return { ...metadata, recent_messages: recent_messages.slice(-5).map(preview).filter(Boolean) };
  }) ?? scenes;
}

export function updateBubblePreview(state, event) {
  if (event.chat !== state.chat || event.preset && event.preset !== state.preset ||
      event.private_participant || !event.conversation) return state;
  const index = state.ensemble?.findIndex(scene => scene.id === event.conversation);
  const scene = state.ensemble?.[index];
  if (!eligible(scene)) return state;
  const message = preview(event.item);
  if (!message) return state;
  const recent = scene.recent_messages || [];
  const prior = recent.findIndex(item => item.id === message.id);
  const messages = prior < 0 ? [...recent.slice(-4), message] : recent.with(prior, message);
  return { ...state, ensemble: state.ensemble.with(index, { ...scene, recent_messages: messages }) };
}

const latestIncoming = scene => scene.recent_messages?.findLast(item => item.role !== "user")?.id || "";

// Seed a read cursor on entry. Leaving a chat drops its cursor, so rejoining
// never reports old history as new. The player's own replies cannot clear it.
export function readCursors(previous, scenes, visible, expanded) {
  const next = new Map();
  let changed = false;
  for (const scene of scenes || []) {
    if (!eligible(scene)) continue;
    const id = scene.id;
    const before = previous.get(id);
    const cursor = id === visible || id === expanded || before === undefined ? latestIncoming(scene) : before;
    if (cursor !== before) changed = true;
    next.set(id, cursor);
  }
  return changed || next.size !== previous.size ? next : previous;
}

export function hasUpdates(cursors, scene) {
  const latest = latestIncoming(scene);
  return Boolean(latest && cursors.has(scene.id) && latest !== cursors.get(scene.id));
}

export function bubbleReply(workspace, visible, id, value, locale, connected) {
  const { preset, chat, copilot, ensemble, roomPause } = workspace;
  const text = value.trim();
  if (!text || !connected || !preset || !chat || copilot.enabled || workspace.presetUpgrade ||
      roomPause?.room === chat && roomPause.paused || workspace.roomQuestion?.room === chat ||
      !bubbleScenes(ensemble, visible, false).some(scene => scene.id === id)) return null;
  return { preset, chat, conversation: id, agent: "chat", role: "user", text, quick_reply: true, locale };
}
