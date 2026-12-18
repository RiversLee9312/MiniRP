import { startTransition, useCallback, useEffect, useRef, useState } from "react";
import { send, workspaceClient } from "./api.js";
import { applyEvents, initial, prependHistory } from "./workspace.js";
import { displayEvent } from "./displayLocale.js";
import { interfaceMessage } from "./interfaceMessages.js";

const traceUpdates = new Set(["delta", "open_ui_delta", "tool_start", "tool_end", "tool_trace_update", "context_trace"]);

export function useWorkspace(onError, onLink, modelHelpEvent, locale) {
  const [workspace, setWorkspace] = useState(initial);
  const [connected, setConnected] = useState(false);
  const [surface, setSurface] = useState("");
  const revision = useRef(0);
  const displayLocale = useRef(locale);
  displayLocale.current = locale;
  useEffect(() => {
    if (!surface) return;
    const report = () => send("agent_foreground", { surface, revision: ++revision.current, visible: !document.hidden }).catch(() => {});
    report();
    document.addEventListener("visibilitychange", report);
    return () => document.removeEventListener("visibilitychange", report);
  }, [surface]);
  useEffect(() => {
    const source = new Worker(new URL("./workspace-events.js", import.meta.url), { type: "module" });
    source.postMessage(workspaceClient);
    source.onerror = () => setConnected(false);
    source.onmessage = (message) => {
      if (message.data.surface) { setSurface(message.data.surface); return; }
      const { events, restart, connected } = message.data;
      if (!events) { setConnected(connected); return; }
      const locale = displayLocale.current;
      const visible = events.filter((event) => (!event.web_locale || event.web_locale === locale) &&
        (restart || !event.web_client || event.web_client === workspaceClient)).map((event) => displayEvent(event, locale));
      const apply = () => setWorkspace((current) => {
        if (!restart) return applyEvents(current, visible);
        const restored = applyEvents({ ...initial, migration: current.migration, historyVersion: current.historyVersion }, visible);
        if (restored.migration) return restored;
        return current.ready && (current.preset !== restored.preset || current.chat !== restored.chat ||
          current.conversation !== restored.conversation) ? { ...current, busy: restored.busy } : restored;
      });
      if (!restart && visible.every((event) => traceUpdates.has(event.kind))) startTransition(apply);
      else apply();
      if (restart) setConnected(connected);
      for (const event of visible) {
        if (event.kind === "model_help_delta" || event.kind === "model_help_done") modelHelpEvent(event);
        if (event.kind === "error" || (event.kind === "plugin_error" && !event.upgrade_required))
          onError(interfaceMessage(locale, event,
            event.model_turn && /^HTTP (401|403)\b/.test(event.message) ? "provider_authorization_failed" : event.message));
        if (event.kind === "copilot_state" && event.notice) onError(interfaceMessage(locale, event, event.notice));
        if (event.kind === "player_agent_message") onError(event.sender + "\n" + event.text);
        if (event.kind === "plugin_action" && event.url?.type === "hook" && typeof event.url.href === "string")
          onLink(event.url.href);
      }
    };
    return () => source.terminate();
  }, [onError, onLink, modelHelpEvent]);
  const addHistory = useCallback((pane, version, before, page) =>
    setWorkspace((current) => prependHistory(current, pane, version, before, page)), []);
  return { workspace, connected, addHistory };
}
