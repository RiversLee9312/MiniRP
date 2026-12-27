import { useCallback, useLayoutEffect, useRef, useState } from "react";
import { send } from "./api.js";
import { surfaceFrameMotion } from "./CopilotWindow.jsx";
import { closeSurface } from "./useCopilotNavigation.js";

export function useConversationNavigation({ workspace, sending, connected, locale, t, run, workspacePane, setSidebar, compact }) {
  const { preset, chat, conversation, config, generating, busy } = workspace;
  const [selectedRole, setRole] = useState("chat");
  const [creatingPreset, setCreatingPreset] = useState(false);
  const [presetOpening, setPresetOpening] = useState(null);
  const [opening, setOpening] = useState(null);
  const pending = useRef(null);
  const [presenceUpdating, setPresenceUpdating] = useState(false);
  const seenOpened = useRef(0);
  const setupPending = config.setup_status === "draft" && !workspace.presetUpgrade;
  const role = setupPending ? "preset" : selectedRole;
  const presetRunning = Boolean(generating.preset);
  const presetWorking = presetRunning || role === "preset" && sending;
  const navigationBusy = !connected || !workspace.ready || busy || presetWorking || creatingPreset || Boolean(presetOpening || opening?.creating);
  const presetExitLocked = !connected || creatingPreset || Boolean(presetOpening);
  const presetSwitchBusy = !connected || !workspace.ready || creatingPreset || sending || Boolean(presetOpening) || (busy && !presetRunning);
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
    if (opened) setSidebar(false);
    seenOpened.current = workspace.opened;
  }, [workspace.opened, presetWorking]);
  useLayoutEffect(() => {
    if (!presetOpening) return;
    if (workspace.presetRequest === presetOpening.request) {
      setPresetOpening(null);
    } else if (!connected || workspace.navigationFailure === presetOpening.request ||
        preset !== presetOpening.preset || chat !== presetOpening.chat) {
      homePresetAnchor.current = null;
      setPresetOpening(null);
    }
  }, [presetOpening, connected, preset, chat, workspace.presetRequest, workspace.navigationFailure]);
  const cancelOpening = useCallback(() => {
    pending.current?.controller.abort();
    pending.current = null;
    setOpening(null);
  }, []);
  useLayoutEffect(() => () => pending.current?.controller.abort(), []);
  const chatVersion = workspace.history.chat?.version;
  const ensembleVersion = workspace.history.ensemble?.version;
  const version = opening?.scene ? ensembleVersion : chatVersion;
  const matchingChat = opening?.creating ? Boolean(chat && chat !== opening.chat) : opening?.chat === chat;
  const ready = opening && workspace.ready && opening.preset === preset && matchingChat &&
    opening.conversation === conversation && version != null && version !== opening.version;
  useLayoutEffect(() => {
    if (!opening) return;
    if (!connected || role !== "chat" || workspace.navigationFailure === opening.request ||
        (workspace.presetUpgrade && preset === opening.preset)) {
      cancelOpening();
      return;
    }
    if (!ready || workspace.roomLoading) return;
    // The command acknowledgement only queues navigation. Wait for the matching
    // snapshot and the first layout (including Transcript's scroll restoration).
    let frame = requestAnimationFrame(() => {
      frame = requestAnimationFrame(() => {
        if (pending.current !== opening) return;
        pending.current = null;
        setOpening(null);
      });
    });
    return () => cancelAnimationFrame(frame);
  }, [opening, ready, version, connected, role, preset, workspace.navigationFailure, workspace.presetUpgrade,
    workspace.roomLoading, cancelOpening]);
  const navigate = useCallback(async (target, { restore = false, sceneOnly = false } = {}) => {
    cancelOpening();
    setRole("chat");
    if (!target.chat) return send("home", { preset: target.preset, locale });
    const controller = new AbortController();
    const request = crypto.randomUUID();
    const scene = sceneOnly || Boolean(target.conversation);
    const next = { ...target, controller, request, scene, version: scene ? ensembleVersion : chatVersion };
    pending.current = next;
    setOpening(next);
    try {
      if (!sceneOnly) {
        const result = await send("select_chat", { preset: target.preset, id: target.chat, restore, locale, request }, controller.signal);
        if (!target.conversation || pending.current !== next) return result;
      }
      return await send("select_ensemble_chat", { ...target, locale, request }, controller.signal);
    } catch (error) {
      if (pending.current !== next) return;
      cancelOpening();
      throw error;
    }
  }, [locale, cancelOpening, chatVersion, ensembleVersion]);
  const select = (op, args = {}) => run(async () => {
    if (op === "select_chat" && args.id)
      return navigate({ preset: args.preset, chat: args.id, conversation: "" });
    cancelOpening();
    setRole("chat");
    return send(op, { locale, ...args });
  });
  const openScene = (id) => run(() => navigate({ preset, chat, conversation: id }, { sceneOnly: true }));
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
  const startConversation = () => run(async () => {
    if (navigationBusy || pending.current?.creating) return;
    cancelOpening();
    setRole("chat");
    const controller = new AbortController();
    const request = crypto.randomUUID();
    const next = { preset, chat, conversation: "", controller, request, creating: true, version: chatVersion };
    pending.current = next;
    setOpening(next);
    try {
      return await send(roomPreset ? "select_chat" : "start_chat", { preset, locale, request }, controller.signal);
    } catch (error) {
      if (pending.current !== next) return;
      cancelOpening();
      throw error;
    }
  });
  function createPreset() {
    if (navigationBusy) return;
    setCreatingPreset(true);
    setSidebar(false);
    run(async () => {
      try { await send("create_preset", { name: t("untitled_preset"), locale, open: true }); }
      finally { setCreatingPreset(false); }
    });
  }
  function requestPresetEditor(request, anchor) {
    if (presetOpening) return;
    homePresetAnchor.current = anchor;
    const attempt = { preset, chat, request };
    setPresetOpening(attempt);
    return run(async () => {
      try {
        return await send("open_preset", context({ locale, request }));
      } catch (error) {
        homePresetAnchor.current = null;
        setPresetOpening(current => current === attempt ? null : current);
        throw error;
      }
    });
  }
  const openPreset = () => requestPresetEditor(crypto.randomUUID(), null);
  function openHomePreset(event, request) {
    return requestPresetEditor(typeof request === "string" ? request : crypto.randomUUID(), event.currentTarget.getBoundingClientRect());
  }
  async function closeAgentPage() {
    // A draft has no playable home. Return to the preset list without
    // starting another interview, discarding a draft, or cancelling a turn.
    if (setupPending) {
      if (compact) setSidebar(true);
      else document.getElementById("preset-list-title")?.focus();
      return;
    }
    if (role === "preset" && homePresetAnchor.current) {
      const closing = closeSurface(homePresetMotion, workspacePane.current, homePresetAnchor.current);
      if (!closing) return;
      try { await closing.animation?.finished; } catch { return; }
      if (homePresetMotion.current !== closing) return;
      homePresetAnchor.current = null;
    }
    setRole("chat");
  }
  return { role, setRole, presetSwitchBusy, setupPending, presetWorking, navigationBusy, presetExitLocked, roomPreset, context, opening, presetOpening, navigate,
    openScene, select, presenceUpdating, setPresence, startConversation, createPreset, openPreset, openHomePreset, closeAgentPage };
}
