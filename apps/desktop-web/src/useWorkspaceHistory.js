import { useCallback, useEffect, useRef } from "react";
import { send } from "./api.js";

function historyRoute() {
  const value = window.history.state?.minirp;
  if (!value) return null;
  const { preset, chat, conversation } = value;
  return { preset, chat, conversation };
}

export function useWorkspaceHistory({ preset, chat, conversation, connected, ready, locale, setRole, onError }) {
  const navigationTarget = useRef(historyRoute());
  const restoringNavigation = useRef(false);
  const navigationView = { preset, chat, conversation };
  const navigationKey = JSON.stringify(navigationView);
  const lastNavigationKey = useRef("");
  const restoreNavigation = useCallback(async (target) => {
    navigationTarget.current = target;
    restoringNavigation.current = true;
    setRole("chat");
    try {
      if (target.chat) {
        await send("select_chat", { preset: target.preset, id: target.chat, locale, restore: true });
        if (target.conversation) await send("select_ensemble_chat", {
          preset: target.preset, chat: target.chat, conversation: target.conversation, locale,
        });
      } else await send("home", { preset: target.preset, locale });
    } catch (error) {
      navigationTarget.current = null;
      onError(error.message);
    }
  }, [locale, onError]);
  useEffect(() => {
    if (!connected || !ready) return;
    const target = navigationTarget.current;
    if (target) {
      if (JSON.stringify(target) === navigationKey) navigationTarget.current = null;
      else {
        if (!restoringNavigation.current) restoreNavigation(target);
        return;
      }
    }
    const first = !lastNavigationKey.current || restoringNavigation.current;
    restoringNavigation.current = false;
    if (lastNavigationKey.current === navigationKey) return;
    lastNavigationKey.current = navigationKey;
    window.history[first ? "replaceState" : "pushState"]({ minirp: navigationView }, "");
  }, [connected, ready, navigationKey, restoreNavigation]);
  useEffect(() => {
    const back = () => {
      const target = historyRoute();
      if (target && JSON.stringify(target) !== lastNavigationKey.current) restoreNavigation(target);
    };
    window.addEventListener("popstate", back);
    return () => window.removeEventListener("popstate", back);
  }, [restoreNavigation]);
}
