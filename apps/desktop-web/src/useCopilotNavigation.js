import { useCallback, useEffect, useLayoutEffect, useRef } from "react";
import { request, send } from "./api.js";
import { surfaceFrameMotion } from "./CopilotWindow.jsx";

export function closeSurface(motion, element, anchor) {
  if (motion.current?.closing) return null;
  const opening = motion.current?.animation;
  const reversing = opening?.playState === "running";
  const animation = reversing ? opening : surfaceFrameMotion(element, anchor, false);
  const closing = { animation, closing: true };
  motion.current = closing;
  if (reversing) animation.reverse();
  return closing;
}

export function useCopilotNavigation({
  preset, chat, conversation, loadedEnsemble, camera, scenes, workspacePane,
  autoOpen, openScene, run, onError, setNotice, t,
}) {
  const copilotReturn = useRef(null);
  const copilotFrame = useRef(null);
  const copilotMotion = useRef(null);
  const copilotMinimizeHintSeen = useRef(false);
  const roomVisit = useRef({ key: "", opened: false });
  const roomVisitKey = loadedEnsemble ? JSON.stringify([preset, chat]) : "";
  useLayoutEffect(() => {
    if (camera) {
      const animation = surfaceFrameMotion(workspacePane.current, copilotFrame.current, true);
      const opening = { animation };
      copilotMotion.current = opening;
      animation?.finished.then(() => {
        if (copilotMotion.current === opening) {
          animation.cancel();
          copilotMotion.current = null;
        }
      }, () => {});
      return () => { copilotMotion.current?.animation?.cancel(); copilotMotion.current = null; };
    }
  }, [camera]);
  const openCopilot = useCallback(() => run(async () => {
    roomVisit.current = { key: roomVisitKey, opened: true };
    copilotReturn.current = { chat, conversation };
    copilotFrame.current = workspacePane.current?.querySelector(".copilot-window")?.getBoundingClientRect();
    await send("show_copilot", { preset, chat });
  }), [roomVisitKey, chat, conversation, preset, run]);
  useEffect(() => {
    if (roomVisit.current.key !== roomVisitKey) roomVisit.current = { key: roomVisitKey, opened: false };
    if (camera) roomVisit.current.opened = true;
    else if (autoOpen && !roomVisit.current.opened) openCopilot();
  }, [roomVisitKey, camera, autoOpen, openCopilot]);
  async function closeCopilot() {
    const popup = workspacePane.current?.querySelector(".copilot-window");
    const anchor = popup?.getBoundingClientRect();
    const closing = closeSurface(copilotMotion, workspacePane.current, anchor?.width ? anchor : copilotFrame.current);
    if (!closing) return;
    const previous = copilotReturn.current?.chat === chat ? copilotReturn.current : null;
    try {
      await closing.animation?.finished;
      if (copilotMotion.current !== closing) return;
      const selected = await openScene(scenes.some(scene => scene.id === previous?.conversation) ? previous.conversation : "");
      if (selected && roomVisit.current.key === roomVisitKey && !copilotMinimizeHintSeen.current) {
        const { show } = await request("/api/preferences/copilot-minimize-hint", {});
        copilotMinimizeHintSeen.current = true;
        if (show && roomVisit.current.key === roomVisitKey) setNotice(t("copilot_minimize_hint"));
      }
    } catch (error) {
      if (error?.name !== "AbortError") onError(error.message);
    } finally {
      if (copilotMotion.current === closing) {
        closing.animation?.cancel();
        copilotMotion.current = null;
      }
    }
  }
  return { openCopilot, closeCopilot };
}
