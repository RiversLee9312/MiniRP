import { useCallback, useEffect, useRef, useState } from "react";

const compactLayout = matchMedia("(width < 840px)");

export function useWorkspaceLibrary() {
  const [sidebar, setSidebar] = useState(false);
  const [compact, setCompact] = useState(compactLayout.matches);
  const menuButton = useRef(null);
  const closeLibrary = useCallback(() => {
    setSidebar(false);
    requestAnimationFrame(() => menuButton.current?.focus({ preventScroll: true }));
  }, []);
  useEffect(() => {
    function layout(event) {
      setCompact(event.matches);
      if (!event.matches) setSidebar(false);
    }
    compactLayout.addEventListener("change", layout);
    return () => compactLayout.removeEventListener("change", layout);
  }, []);
  useEffect(() => {
    if (!sidebar || !compact) return;
    document.querySelector(".drawer-close")?.focus({ preventScroll: true });
    function back(event) {
      if (event.key === "Escape" && !document.querySelector("dialog[open]") && !event.defaultPrevented) closeLibrary();
    }
    document.addEventListener("keydown", back);
    return () => document.removeEventListener("keydown", back);
  }, [sidebar, compact, closeLibrary]);
  return { sidebar, setSidebar, compact, menuButton, closeLibrary };
}
