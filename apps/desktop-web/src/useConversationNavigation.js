import { useLayoutEffect, useRef, useState } from "react";
import { send } from "./api.js";
import { surfaceFrameMotion } from "./CopilotWindow.jsx";
import { closeSurface } from "./useCopilotNavigation.js";

export function useConversationNavigation({ workspace, sending, connected, locale, t, run, workspacePane, setSidebar }) {
  const { preset, chat, conversation, config, generating, busy } = workspace;
  const [selectedRole, setRole] = useState("chat");
  const [creatingPreset, setCreatingPreset] = useState(false);
  const [openingScene, setOpeningScene] = useState(null);
  const [presenceUpdating, setPresenceUpdating] = useState(false);
  const seenOpened = useRef(0);
  const setupPending = config.setup_status === "draft";
  const role = setupPending ? "preset" : selectedRole;
  const presetRunning = generating.preset ||
    workspace.panes.preset.some((block) => block.plugin_status === "running");
  const presetWorking = presetRunning || role === "preset" && sending;
  const navigationBusy = !connected || !workspace.ready || busy || presetWorking || creatingPreset;
  const presetExitLocked = setupPending || navigationBusy;
  const context = (extra) => ({ preset, chat, conversation: role === "chat" ? conversation : "", ...extra });

  const homePresetAnchor = useRef(null);
  const homePresetMotion = useRef(null);
  useLayoutEffect(() => {
    if (role !== "preset" || !homePresetAnchor.current) return;
    const animation = surfaceFrameMotion(workspacePane.current, homePresetAnchor.current, true);
    const opening = { animation };
    homePresetMotion.current = opening;
    animation?.finished.then(() => {
      if (homePresetMotion.current === opening) {
        animation.cancel();
        homePresetMotion.current = null;
      }
    }, () => {});
    return () => {
      homePresetMotion.current?.animation?.cancel();
      homePresetMotion.current = null;
    };
  }, [role]);
  useLayoutEffect(() => {
    const opened = workspace.opened !== seenOpened.current && workspace.opened > 0;
    if (opened) setRole("preset");
    if (opened || presetWorking) setSidebar(false);
    seenOpened.current = workspace.opened;
  }, [workspace.opened, presetWorking]);
  const select = (op, args = {}) => run(async () => {
    setRole("chat");
    await send(op, { locale, ...args });
  });
  const openScene = (id) => run(async () => {
    const opening = id ? { chat, id } : null;
    setOpeningScene(opening);
    try {
      setRole("chat");
      return await send("select_ensemble_chat", { preset, chat, conversation: id, locale });
    } finally { setOpeningScene(current => current === opening ? null : current); }
  });
  function setPresence(join, note = "") {
    if (presenceUpdating) return;
    setPresenceUpdating(true);
    return run(async () => {
      try {
        await send("set_ensemble_presence", { preset, chat, conversation, join, note, locale });
        return true;
      } finally { setPresenceUpdating(false); }
    });
  }
  const roomPreset = config.chat_mode === "ensemble";
  const startConversation = () => select(roomPreset ? "select_chat" : "start_chat", { preset });
  function createPreset() {
    if (navigationBusy) return;
    setCreatingPreset(true);
    setSidebar(false);
    run(async () => {
      try { await send("create_preset", { name: t("untitled_preset"), locale, open: true }); }
      finally { setCreatingPreset(false); }
    });
  }
  const openPreset = () => run(() => send("open_preset", context({ locale })));
  function openHomePreset(event) {
    homePresetAnchor.current = event.currentTarget.getBoundingClientRect();
    openPreset();
  }
  async function closeAgentPage() {
    if (role === "preset" && homePresetAnchor.current) {
      const closing = closeSurface(homePresetMotion, workspacePane.current, homePresetAnchor.current);
      if (!closing) return;
      try { await closing.animation?.finished; } catch { return; }
      if (homePresetMotion.current !== closing) return;
      homePresetAnchor.current = null;
    }
    setRole("chat");
  }
  return { role, setRole, setupPending, presetWorking, navigationBusy, presetExitLocked, roomPreset, context, openingScene,
    openScene, select, presenceUpdating, setPresence, startConversation, createPreset, openPreset, openHomePreset, closeAgentPage };
}
