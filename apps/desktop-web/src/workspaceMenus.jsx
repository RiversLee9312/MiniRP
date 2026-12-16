import { send } from "./api.js";
import { SubagentButton } from "./SubagentActivity.jsx";

export function buildWorkspaceMenus({
  t, config, exportType, confirmDelete, canShareRoom, setDialog, chat, role, setRole, home, openPreset, navigationBusy,
  editChat, contextSettingsTitle, prepareUpgrade,
  ensembleRoom, conversation, preset, canExportTranscript, presenceScene, presenceUpdating, show, roomPaused, run, context,
  copilotInput, professionalMode, privateChat, subagents, transcriptKey, privateParticipant, setPresence, settings, showDetails,
}) {
  const action = (key, icon, select, options) => ({ label: t(key), icon, select, ...options });
  const roomActions = (item) => [
    item.ensemble || config.chat_mode === "ensemble" ? [] :
      [action("export_chat", "share", () => exportType("room", { room: item.id, conversation: "", agent: "chat", name: item.name }))],
    [action("delete_chat", "delete", () => confirmDelete({ ...item, name: item.name || t("chat") }, "chat"), { danger: true })],
  ];
  const conversationActions = [
    canShareRoom ? [action("share_room", "share", () => setDialog({ type: "roomShare", chat }), { next: true })] : [],
    [
      role === "chat" && chat && action("world", "public", () => setRole("env"), { next: true }),
      role !== "preset" && !home && action("edit_preset", "edit", openPreset, { next: true, disabled: navigationBusy }),
      ensembleRoom && !conversation && action("ensemble_archived_chats", "archive",
        () => setDialog({ type: "ensembleArchive", preset, chat }), { next: true }),
    ].filter(Boolean),
    [
      role === "chat" && chat && action("chat_settings", "image", () => editChat(), { dialog: true, disabled: !editChat }),
      professionalMode && (chat || role === "preset") && action("conversation_details", "info", showDetails, { dialog: true }),
      canExportTranscript && action("export_transcript", "share", () => exportType("transcript"), { disabled: navigationBusy }),
      presenceScene && action("ensemble_presence_note", "edit", () => setDialog({ type: "presenceNote", conversation }),
        { disabled: navigationBusy || presenceUpdating }),
    ].filter(Boolean),
    [
      chat && role !== "preset" && action("settings", "tune", () => show("contextSettings"),
        { next: true, label: contextSettingsTitle }),
      action("preset_management", "more_horiz", () => show("presetManagement"), { next: true, disabled: navigationBusy }),
    ].filter(Boolean),
  ];
  const toolbarActions = [
    ensembleRoom && action(roomPaused ? "room_resume" : "room_pause", roomPaused ? "play_arrow" : "pause",
      () => run(() => send("set_room_paused", context({ paused: !roomPaused }))), { primary: true }),
    copilotInput && action("copilot_history", "schedule", () => setDialog({ type: "copilotHistory", chat, trace: false }), { primary: true }),
    copilotInput && professionalMode && action("copilot_trace", "visibility",
      () => setDialog({ type: "copilotHistory", chat, trace: true })),
    preset && (role === "preset" || chat && (!ensembleRoom || privateChat)) && action("subagents", "account_tree",
      () => setDialog({ type: "subagents", key: transcriptKey }), { primary: role === "preset", count: subagents.count,
        button: () => <SubagentButton count={subagents.count} t={t} onClick={() => setDialog({ type: "subagents", key: transcriptKey })} /> }),
    privateChat && action("ensemble_member_trace", "visibility",
      () => setDialog({ type: "ensembleTrace", chat, participant: privateParticipant }), { primary: true }),
    presenceScene?.player_joined && action("ensemble_leave_chat", "logout", () => setPresence(false),
      { primary: true, className: "ensemble-leave", disabled: navigationBusy || presenceUpdating }),
    prepareUpgrade && action("preset_upgrade", "extension", prepareUpgrade, { primary: true }),
    action("settings", "settings", () => show("settings"), { primary: !ensembleRoom && !copilotInput, disabled: !settings }),
  ].filter(Boolean);
  return { roomActions, conversationActions, toolbarActions };
}
