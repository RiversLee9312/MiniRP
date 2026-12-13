import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { useRulerPointer } from "./useRulerPointer.js";
import "./TranscriptRuler.css";

const clamp = (value, min, max) => Math.min(max, Math.max(min, value));
const scrollRange = (element) => Math.max(0, element.scrollHeight - element.clientHeight);
const tickInset = 12;
const tickGap = 16;
const tickOffset = (index) => tickInset + index * tickGap;
const tickTrackHeight = (count) => count ? tickOffset(count - 1) + tickInset : 0;

function rowOffset(element, row, top = element.getBoundingClientRect().top) {
  if (!row) return null;
  const chunk = row.parentElement;
  if (chunk.checkVisibility?.({ contentVisibilityAuto: true }) === false) {
    const bounds = chunk.getBoundingClientRect();
    const index = Array.prototype.indexOf.call(chunk.children, row);
    return bounds.top + index * bounds.height / chunk.childElementCount - top + element.scrollTop;
  }
  return row.getBoundingClientRect().top - top + element.scrollTop;
}

function atTarget(element, row, target) {
  if (Math.abs(element.scrollTop - target.offset) < 3) return true;
  const offset = rowOffset(element, row);
  return offset !== null && Math.abs(offset - element.scrollTop - target.relative) < 3;
}

function turnBefore(element, turns, rowFor, top, edge) {
  let low = 0;
  let high = turns.length;
  while (low < high) {
    const index = (low + high) >>> 1;
    const offset = rowOffset(element, rowFor(turns[index]), top);
    if (offset != null && offset > edge) high = index;
    else low = index + 1;
  }
  return Math.max(0, low - 1);
}

function visibleTurns(element, turns, rowFor) {
  const top = element.getBoundingClientRect().top;
  let first = turnBefore(element, turns, rowFor, top, element.scrollTop);
  const last = turnBefore(element, turns, rowFor, top, element.scrollTop + element.clientHeight - 1);
  // A partially loaded turn is visible only if its continuation is also loaded.
  if (first < last && !rowFor(turns[first]) &&
      rowFor(turns[first + 1]) === element.querySelector("[data-transcript-row]")) first++;
  return [first, last];
}

function visibleTicks(count, scrollTop, height) {
  const first = Math.max(0, Math.floor((scrollTop - tickInset) / tickGap) - 2);
  const limit = Math.min(count, Math.ceil((scrollTop + height - tickInset) / tickGap) + 3);
  return Array.from({ length: Math.max(0, limit - first) }, (_, index) => first + index);
}

function Preview({ turn, t }) {
  return <div className="transcript-ruler-card">
    {turn.prompt && <div>
      <strong>{t(turn.kind === "system" ? "system_message" : "transcript_user_message")}</strong>
      <span dir="auto">{turn.prompt}</span>
    </div>}
    {turn.kind === "interjection" ? <div className="transcript-ruler-interjection">
      {t("transcript_interjection")}
    </div> : (turn.answer || turn.card) && <div>
      <strong>{t("transcript_assistant_reply")}</strong>
      <span dir="auto">{turn.answer || (turn.card === true ? t("interactive_reply") : turn.card)}</span>
    </div>}
  </div>;
}

export function TranscriptRuler({ scroller, controls, rowPrefix, turns, before, loadingOlder, historyError, loadOlder, t }) {
  const track = useRef(null);
  const viewport = useRef(null);
  const navigationFrame = useRef(0);
  const selected = useRef(null);
  const requestMeasure = useRef(null);
  const turnsRef = useRef(turns);
  const [position, setPosition] = useState({ visible: false, current: 0, first: 0, last: 0, height: 0, railStart: 0, railTop: 0 });
  const [seek, setSeek] = useState(null);
  const rowFor = (turn) => document.getElementById(rowPrefix + turn.id) ??
    scroller.current?.querySelector(`[data-trace-rows~="${CSS.escape(turn.id)}"]`);

  function pointerIndex(clientY, draggingOutside = false) {
    const rail = viewport.current;
    const count = turnsRef.current.length;
    if (!rail || !count) return null;
    const relativeY = clientY - rail.getBoundingClientRect().top;
    const offset = relativeY + rail.scrollTop;
    if (!draggingOutside && (relativeY < 0 || relativeY >= rail.clientHeight || offset >= tickTrackHeight(count))) return null;
    return clamp(Math.round((offset - tickInset) / tickGap), 0, count - 1);
  }

  const pointer = useRulerPointer(track, pointerIndex, goTo, index => selected.current?.id === turnsRef.current[index]?.id);

  useLayoutEffect(() => {
    turnsRef.current = turns;
    requestMeasure.current?.();
  }, [turns]);

  useLayoutEffect(() => {
    const element = scroller.current;
    const rail = viewport.current;
    const ruler = track.current;
    if (!element || !rail || !ruler) return;
    let frame = 0;
    const measure = () => {
      frame = 0;
      const currentTurns = turnsRef.current;
      const range = scrollRange(element);
      const visible = currentTurns.length > 0 && (range > 2 || currentTurns.length > 1);
      const chosen = selected.current;
      const chosenIndex = chosen
        ? (currentTurns[chosen.index]?.id === chosen.id ? chosen.index : currentTurns.findIndex((turn) => turn.id === chosen.id)) : -1;
      // Layout changes above the viewport can move scrollTop while scroll
      // anchoring keeps the selected turn in the same place on screen.
      if (chosenIndex < 0 || !atTarget(element, rowFor(currentTurns[chosenIndex]), chosen)) selected.current = null;
      const [first, last] = visible ? visibleTurns(element, currentTurns, rowFor) : [0, 0];
      const current = selected.current ? chosenIndex : range > 2 && range - element.scrollTop < 3 ? last : first;
      const height = rail.clientHeight;
      const railStart = rail.offsetTop;
      const railTop = rail.scrollTop;
      setPosition((previous) => previous.visible === visible && previous.current === current &&
        previous.first === first && previous.last === last && previous.height === height &&
        previous.railStart === railStart && previous.railTop === railTop ? previous :
        { visible, current, first, last, height, railStart, railTop });
      pointer.remeasure(visible);
    };
    const schedule = () => { if (!frame) frame = requestAnimationFrame(measure); };
    requestMeasure.current = schedule;
    const wheel = (event) => {
      if (event.ctrlKey || !event.deltaY || rail.scrollHeight > rail.clientHeight + 1) return;
      const unit = event.deltaMode === 1 ? 16 : event.deltaMode === 2 ? element.clientHeight : 1;
      event.preventDefault();
      element.scrollTop += event.deltaY * unit;
    };
    const observer = new ResizeObserver(schedule);
    observer.observe(element);
    observer.observe(rail);
    if (element.firstElementChild) observer.observe(element.firstElementChild);
    element.addEventListener("scroll", schedule, { passive: true });
    rail.addEventListener("scroll", schedule, { passive: true });
    ruler.addEventListener("wheel", wheel, { passive: false });
    measure();
    return () => {
      requestMeasure.current = null;
      cancelAnimationFrame(frame);
      pointer.cancelFrame();
      cancelAnimationFrame(navigationFrame.current);
      observer.disconnect();
      element.removeEventListener("scroll", schedule);
      rail.removeEventListener("scroll", schedule);
      ruler.removeEventListener("wheel", wheel);
    };
  }, [scroller, rowPrefix]);

  function revealTurn(index) {
    const rail = viewport.current;
    if (!rail) return;
    const offset = tickOffset(index);
    if (offset < rail.scrollTop + tickInset || offset > rail.scrollTop + rail.clientHeight - tickInset)
      rail.scrollTop = offset - rail.clientHeight / 2;
  }

  useLayoutEffect(() => {
    if (position.visible && !pointer.hasPreview()) revealTurn(position.current);
  }, [position.visible, position.current, position.height, turns.length]);

  function goTo(index, start = false) {
    const element = scroller.current;
    const turn = turnsRef.current[index];
    const row = turn && rowFor(turn);
    if (!element || !turn) return;
    if (!row) {
      if (before) setSeek((pending) => pending?.id === turn.id ? pending : { id: turn.id, start });
      return;
    }
    setSeek(null);
    cancelAnimationFrame(navigationFrame.current);
    const offset = rowOffset(element, row);
    element.scrollTop = start ? 0 : offset - 14;
    const target = { id: turn.id, index, offset: element.scrollTop, relative: offset - element.scrollTop };
    selected.current = target;
    requestMeasure.current?.();
    // Once the chosen chunk enters the viewport its reserved size is replaced
    // by actual row heights. Refine the landing if the reader hasn't moved.
    navigationFrame.current = requestAnimationFrame(() => {
      if (selected.current !== target || !atTarget(element, row, target)) return;
      const offset = rowOffset(element, row);
      element.scrollTop = start ? 0 : offset - 14;
      target.offset = element.scrollTop;
      target.relative = offset - element.scrollTop;
      requestMeasure.current?.();
    });
  }

  useEffect(() => {
    if (!seek) return;
    const index = turns.findIndex((turn) => turn.id === seek.id);
    if (index >= 0 && rowFor(turns[index])) goTo(index, seek.start);
    else if (index < 0 || !before || historyError) setSeek(null);
    else if (!loadingOlder) void loadOlder();
  }, [seek, turns, before, loadingOlder, historyError, loadOlder]);

  function navigate(event) {
    const element = scroller.current;
    const page = element.clientHeight * .9;
    if (event.key === "Escape") {
      setSeek(null);
      pointer.clearPreview();
      return;
    }
    if (event.key === "ArrowUp" || event.key === "ArrowDown") {
      const offset = event.key === "ArrowUp" ? -1 : 1;
      const seeking = seek ? turns.findIndex((turn) => turn.id === seek.id) : -1;
      const index = clamp((seeking >= 0 ? seeking : selected.current?.index ?? position.current) + offset, 0, turns.length - 1);
      goTo(index);
      revealTurn(index);
    } else {
      selected.current = null;
      if (event.key === "Home") {
        goTo(0, true);
        revealTurn(0);
        if (before && !loadingOlder) void loadOlder();
      } else {
        setSeek(null);
        if (event.key === "End") element.scrollTop = scrollRange(element);
        else if (event.key === "PageUp") element.scrollTop -= page;
        else if (event.key === "PageDown") element.scrollTop += page;
        else return;
      }
      requestMeasure.current?.();
    }
    pointer.clearPreview();
    event.preventDefault();
  }

  const count = turns.length;
  const current = clamp(position.current, 0, Math.max(0, count - 1));
  const hovered = pointer.hover !== null && pointer.hover < count ? pointer.hover : null;
  const hoveredTurn = hovered === null ? null : turns[hovered];
  const trackHeight = tickTrackHeight(count);
  return <div className="transcript-ruler" ref={track} hidden={!position.visible} role="scrollbar" tabIndex={0}
    style={{ "--ruler-track-height": `${trackHeight}px` }}
    aria-label={t("transcript_position")} aria-controls={controls} aria-orientation="vertical"
    aria-busy={seek ? true : undefined}
    aria-valuemin={1} aria-valuemax={Math.max(1, count)} aria-valuenow={current + 1} onKeyDown={navigate}
    data-more-above={position.railTop > 1} data-more-below={trackHeight - position.height - position.railTop > 1}
    onFocus={(event) => { if (event.target === event.currentTarget) revealTurn(current); }}>
    <div className="transcript-ruler-viewport" ref={viewport} tabIndex={-1}>
      <div className="transcript-ruler-ticks" aria-hidden="true" style={{ blockSize: trackHeight }}
        {...pointer.handlers}>
        {visibleTicks(count, position.railTop, position.height).map((index) => <span key={turns[index].id}
          data-turn={turns[index].id} data-current={index === current}
          data-active={index >= position.first && index <= position.last} data-hover={index === hovered}
          style={{ "--tick-position": `${tickOffset(index)}px`,
            "--proximity": Math.max(0, 1 - Math.abs(index - (hovered ?? -8)) / 4) }} />)}
      </div>
    </div>
    {hoveredTurn && <div className="transcript-ruler-preview" aria-hidden="true"
      style={{ "--preview-position": `${position.railStart + tickOffset(hovered) - position.railTop}px` }}>
      <Preview turn={hoveredTurn} t={t} />
    </div>}
  </div>;
}
