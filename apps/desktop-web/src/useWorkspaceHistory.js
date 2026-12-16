import { useCallback, useEffect, useRef } from "react";

function historyRoute() {
  const value = window.history.state?.minirp;
  if (!value) return null;
  const { preset, chat, conversation } = value;
  return { preset, chat, conversation };
}

export function useWorkspaceHistory({ preset, chat, conversation, connected, ready, navigate, opening, onError }) {
  const navigationTarget = useRef(historyRoute());
  const restoringNavigation = useRef(false);
  const navigationView = { preset, chat, conversation };
  const navigationKey = JSON.stringify(navigationView);
  const lastNavigationKey = useRef("");
  const restoreNavigation = useCallback(async (target) => {
    navigationTarget.current = target;
    restoringNavigation.current = true;
    try {
      await navigate(target, { restore: true });
    } catch (error) {
      if (navigationTarget.current !== target) return;
      navigationTarget.current = null;
      onError(error.message);
    }
  }, [navigate, onError]);
  useEffect(() => {
    if (!connected || !ready || opening) return;
    const target = navigationTarget.current;
    if (target) {
      if (JSON.stringify(target) === navigationKey || (restoringNavigation.current && target.chat)) navigationTarget.current = null;
      else {
        if (!restoringNavigation.current) restoreNavigation(target);
        return;
      }
    }
    const first = !lastNavigationKey.current || restoringNavigation.current;
    restoringNavigation.current = false;
    if (!first && lastNavigationKey.current === navigationKey) return;
    lastNavigationKey.current = navigationKey;
    window.history[first ? "replaceState" : "pushState"]({ minirp: navigationView }, "");
  }, [connected, ready, navigationKey, restoreNavigation, opening]);
  useEffect(() => {
    const back = () => {
      const target = historyRoute();
      if (target && (opening || JSON.stringify(target) !== lastNavigationKey.current)) restoreNavigation(target);
    };
    window.addEventListener("popstate", back);
    return () => window.removeEventListener("popstate", back);
  }, [restoreNavigation, opening]);
}
