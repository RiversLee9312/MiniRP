import { useRef, useState } from "react";

export function useRulerPointer(track, indexAt, goTo, alreadySelected) {
  const position = useRef(null);
  const captured = useRef(null);
  const frame = useRef(0);
  const [hover, setHover] = useState(null);

  function clearPreview() {
    position.current = null;
    setHover(null);
  }

  function move(event) {
    if (event.pointerType === "touch") return;
    position.current = event.clientY;
    if (frame.current) return;
    frame.current = requestAnimationFrame(() => {
      frame.current = 0;
      if (position.current === null) return;
      const index = indexAt(position.current, captured.current !== null);
      if (index === null) {
        clearPreview();
        return;
      }
      if (captured.current !== null && !alreadySelected(index)) goTo(index);
      setHover(index);
    });
  }

  function capture(event) {
    if (event.pointerType === "touch" || !event.isPrimary || event.button !== 0) return;
    event.preventDefault();
    event.currentTarget.setPointerCapture(event.pointerId);
    captured.current = event.pointerId;
    move(event);
  }

  function release(event) {
    if (captured.current !== event.pointerId) return;
    if (event.type === "pointerup") goTo(indexAt(event.clientY, true));
    captured.current = null;
    const bounds = track.current.getBoundingClientRect();
    if (event.pointerType === "touch" || event.type === "pointercancel" ||
        event.clientX < bounds.left || event.clientX > bounds.right || indexAt(event.clientY) === null)
      clearPreview();
  }

  return {
    hover, clearPreview,
    hasPreview: () => position.current !== null,
    remeasure: visible => setHover(visible && position.current !== null ? indexAt(position.current) : null),
    cancelFrame: () => { cancelAnimationFrame(frame.current); frame.current = 0; },
    handlers: {
      onPointerMove: move,
      onPointerLeave: () => { if (captured.current === null) clearPreview(); },
      onPointerDown: capture,
      onPointerUp: release,
      onPointerCancel: release,
      onLostPointerCapture: release,
      onClick: event => { if (event.nativeEvent.pointerType === "touch") goTo(indexAt(event.clientY)); },
    },
  };
}
