import { useCallback, useLayoutEffect, useRef, useState } from "react";
import { createNavigationRequest } from "./navigationRequest.js";
import { send } from "./api.js";
import { surfaceFrameMotion } from "./CopilotWindow.jsx";
import { closeSurface } from "./useCopilotNavigation.js";

export function useConversationNavigation({ workspace, sending, connected, locale, t, run, workspacePane, setSidebar, compact }) {
  const { preset, chat, conversation, config, generating, busy } = workspace;
  const [selectedRole, setRole] = useState("chat");
  const [creatingPreset, setCreatingPreset] = useState(false);
  const [presetOpening, setPresetOpening] = useState(null);
  const [opening, setOpening] = useState(null);
  const [chatRequest] = useState(() => createNavigationRequest(setOpening));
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
  const [editorRequest] = useState(() => createNavigationRequest(setPresetOpening, () => {
    homePresetAnchor.current = null;
  }));
  useLayoutEffect(() => () => {
    chatRequest.dispose();
    editorRequest.dispose();
  }, [chatRequest, editorRequest]);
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
      editorRequest.complete(presetOpening);
    } else if (!connected || workspace.navigationFailure === presetOpening.request ||
        preset !== presetOpening.preset || chat !== presetOpening.chat) {
      editorRequest.cancel(presetOpening);
    }
  }, [editorRequest, presetOpening, connected, preset, chat, workspace.presetRequest, workspace.navigationFailure]);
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
      chatRequest.cancel(opening);
      return;
    }
    if (!ready || workspace.roomLoading) return;
    // The command acknowledgement only queues navigation. Wait for the matching
    // snapshot and the first layout (including Transcript's scroll restoration).
    let frame = requestAnimationFrame(() => {
      frame = requestAnimationFrame(() => {
        chatRequest.complete(opening);
      });
    });
    return () => cancelAnimationFrame(frame);
  }, [opening, ready, version, connected, role, preset, workspace.navigationFailure, workspace.presetUpgrade,
    workspace.roomLoading, chatRequest]);
  const navigate = useCallback(async (target, { restore = false, sceneOnly = false } = {}) => {
    setRole("chat");
    if (!target.chat) {
      chatRequest.cancel();
      return send("home", { preset: target.preset, locale });
    }
    const request = crypto.randomUUID();
    const scene = sceneOnly || Boolean(target.conversation);
    const next = { ...target, request, scene, version: scene ? ensembleVersion : chatVersion };
    return chatRequest.start(next, async signal => {
      if (!sceneOnly) {
        const result = await send("select_chat", { preset: target.preset, id: target.chat, restore, locale, request }, signal);
        if (!target.conversation || chatRequest.current !== next) return result;
      }
      return await send("select_ensemble_chat", { ...target, locale, request }, signal);
    });
  }, [locale, chatRequest, chatVersion, ensembleVersion]);
  const select = (op, args = {}) => run(async () => {
    if (op === "select_chat" && args.id)
      return navigate({ preset: args.preset, chat: args.id, conversation: "" });
    chatRequest.cancel();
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
    if (navigationBusy || chatRequest.current?.creating) return;
    setRole("chat");
    const request = crypto.randomUUID();
    const next = { preset, chat, conversation: "", request, creating: true, version: chatVersion };
    return chatRequest.start(next, signal =>
      send(roomPreset ? "select_chat" : "start_chat", { preset, locale, request }, signal));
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
    if (editorRequest.current) return;
    homePresetAnchor.current = anchor;
    return run(() => editorRequest.start({ preset, chat, request }, signal =>
      send("open_preset", context({ locale, request }), signal)));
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
