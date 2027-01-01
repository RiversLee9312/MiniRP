import { useRef, useState } from "react";
import { isRightToLeft } from "./locale-format.js";

// Shared edge docking, pointer capture and keyboard movement for the two
// floating controls in the conversation viewport.
export function useFloatingButton(open, end = false, locale) {
  const frameMargin = 16;
  const [dockedCorner, setCorner] = useState(null);
  const rtl = locale ? isRightToLeft(locale) : document.documentElement.dir === "rtl";
  const corner = dockedCorner ?? { right: rtl ? !end : end, bottom: true };
  const [position, setPosition] = useState(null);
  const drag = useRef(null);
  const ignoreClick = useRef(false);

  function pointerDown(event) {
    if (event.button !== 0 || !event.isPrimary) return;
    ignoreClick.current = false;
    const bounds = event.currentTarget.getBoundingClientRect();
    const parent = event.currentTarget.offsetParent;
    const frame = parent.getBoundingClientRect();
    const footer = Number.parseFloat(getComputedStyle(parent).getPropertyValue("--composer-height")) || 0;
    drag.current = { frame, bounds, footer, startX: event.clientX, startY: event.clientY, pointer: event.pointerId };
    event.currentTarget.setPointerCapture(event.pointerId);
  }

  function pointerMove(event) {
    const current = drag.current;
    if (!current || current.pointer !== event.pointerId) return;
    const dx = event.clientX - current.startX;
    const dy = event.clientY - current.startY;
    if (!current.position && Math.hypot(dx, dy) < 8) return;
    const { bounds, frame, footer } = current;
    current.position = {
      x: Math.min(Math.max(bounds.left - frame.left + dx, frameMargin), Math.max(frameMargin, frame.width - bounds.width - frameMargin)),
      y: Math.min(Math.max(bounds.top - frame.top + dy, frameMargin), Math.max(frameMargin, frame.height - footer - bounds.height - frameMargin)),
    };
    setPosition(current.position);
  }

  function endDrag(event, cancelled = false) {
    const current = drag.current;
    if (!current || current.pointer !== event.pointerId) return;
    drag.current = null;
    if (!current.position) return;
    ignoreClick.current = !cancelled;
    const popup = event.currentTarget;
    const before = popup.getBoundingClientRect();
    if (!cancelled) setCorner({
      right: current.position.x + current.bounds.width / 2 > current.frame.width / 2,
      bottom: current.position.y + current.bounds.height / 2 > (current.frame.height - current.footer) / 2,
    });
    setPosition(null);
    requestAnimationFrame(() => {
      if (!popup.isConnected || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
      const after = popup.getBoundingClientRect();
      popup.animate([
        { transform: `translate(${before.x - after.x}px, ${before.y - after.y}px)` },
        { transform: "translate(0, 0)" },
      ], { duration: 220, easing: "cubic-bezier(.2,.8,.2,1)" });
    });
  }

  return {
    "data-right": corner.right,
    "data-bottom": corner.bottom,
    "data-dragging": Boolean(position),
    style: position ? { left: position.x, top: position.y, right: "auto", bottom: "auto" } : undefined,
    onClick(event) {
      if (ignoreClick.current && event.detail !== 0) event.preventDefault();
      else open?.();
    },
    onPointerDown: pointerDown,
    onPointerMove: pointerMove,
    onPointerUp: endDrag,
    onPointerCancel: event => endDrag(event, true),
    onLostPointerCapture: event => endDrag(event, true),
    onKeyDown(event) {
      if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)) return;
      event.preventDefault();
      setCorner({
        right: event.key === "ArrowLeft" ? false : event.key === "ArrowRight" ? true : corner.right,
        bottom: event.key === "ArrowUp" ? false : event.key === "ArrowDown" ? true : corner.bottom,
      });
    },
  };
}
