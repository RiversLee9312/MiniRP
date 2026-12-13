import { Fragment, startTransition, memo, useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from "react";
import { transcriptPage } from "./api.js";
import { ReplySelectionMenu } from "./ReplySelectionMenu.jsx";
import { TranscriptRuler } from "./TranscriptRuler.jsx";
import { groupTraceRows } from "./trace-groups.js";
import { transcriptTurns } from "./transcript-turns.js";
import { Icon, IconButton } from "./ui.jsx";

import { TraceGroup } from "./ConversationTrace.jsx";
import { MessageBlock } from "./MessageBlock.jsx";

// Keep row anchors and searchable text in the DOM. Only parse rich Markdown
// once its chunk approaches the viewport; retain it when the reader scrolls back.
function TranscriptChunk({ chunk, latest, separators, view }) {
  const ref = useRef(null);
  const [near, setNear] = useState(false);
  useEffect(() => {
    const element = ref.current;
    const root = element.closest(".transcript");
    const observer = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) return;
      observer.disconnect();
      startTransition(() => setNear(true));
    }, { root, rootMargin: "360px 0px" });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  return <div ref={ref} className="transcript-chunk" style={{ "--transcript-estimate": chunk.length * 84 + "px" }}>
    {chunk.map(({ id, stamp, row, trace, suppressTrace }, index) => <Fragment key={id}>
      {separators.has(stamp) && <time className="transcript-time" dateTime={separators.get(stamp).iso}>{separators.get(stamp).text}</time>}
      {trace ? <TraceGroup blocks={trace} {...view} />
        : <MessageBlock block={row} suppressTrace={suppressTrace} renderMarkdown={near || latest && index >= chunk.length - 4} {...view} />}
    </Fragment>)}
  </div>;
}

const TranscriptRows = memo(function TranscriptRows({ pages, latest = false, t, ...view }) {
  const { blocks, locations } = useMemo(() => {
    const blocks = pages.length === 1 ? pages[0] : pages.flat();
    const locations = new Map();
    for (const page of pages) {
      for (const [index, block] of page.entries()) {
        const position = block.kind === "reply_end" && index > 0 ? index - 1 : index;
        locations.set(block.id, { page, chunk: page[0].id + ":" + Math.floor(position / 12) });
      }
    }
    return { blocks, locations };
  }, [pages]);
  const separators = useMemo(() => {
    const labels = new Map();
    const replies = new Map(blocks.filter(block => block.kind === "reply_end" && block.sent_at_ms)
      .map(block => [locations.has(block.first_block) ? block.first_block : block.id, block]));
    const now = new Date();
    const today = new Date(now.getFullYear(), now.getMonth(), now.getDate());
    const week = new Date(today);
    const language = new Intl.Locale(view.locale || navigator.language);
    const firstDay = language.getWeekInfo?.().firstDay ?? language.weekInfo?.firstDay ?? 1;
    week.setDate(week.getDate() - (week.getDay() - firstDay + 7) % 7);
    const time = new Intl.DateTimeFormat(view.locale, { hour: "numeric", minute: "2-digit" });
    const day = new Intl.DateTimeFormat(view.locale, { weekday: "long" });
    const month = new Intl.DateTimeFormat(view.locale, { month: "short", day: "numeric" });
    const year = new Intl.DateTimeFormat(view.locale, { year: "numeric", month: "short", day: "numeric" });
    let previous;
    for (const block of blocks) {
      const stamp = block.kind !== "reply_end" && block.sent_at_ms ? block : replies.get(block.id);
      if (!stamp || !Number.isFinite(stamp.sent_at_ms)) continue;
      const date = new Date(stamp.sent_at_ms);
      if (!Number.isFinite(date.valueOf())) continue;
      if (!previous || stamp.sent_at_ms < previous.sent_at_ms || stamp.sent_at_ms - previous.sent_at_ms >= 300_000 ||
          new Date(previous.sent_at_ms).toDateString() !== date.toDateString()) {
        const format = date.getFullYear() !== today.getFullYear() ? year :
          date.toDateString() === today.toDateString() ? null : date < week || date > now ? month : day;
        labels.set(block.id, { iso: date.toISOString(), text: (format ? format.format(date) + " " : "") + time.format(date) });
      }
      previous = stamp;
    }
    return labels;
  }, [blocks, locations, view.locale]);
  const chunks = useMemo(() => {
    const chunks = [];
    for (const row of groupTraceRows(blocks, (block) => block, (block) => separators.has(block.id))) {
      // Keep chunks tied to the same blocks when older pages are prepended. For a
      // trace spanning pages, keep its identity in the newest page it touches.
      const page = row.trace && locations.get(row.trace.at(-1).id).page;
      const id = page ? row.trace.find(block => locations.get(block.id).page === page).id : row.id;
      const key = locations.get(id).chunk;
      const last = chunks.at(-1);
      const entry = row.trace ? { ...row, id: "activity:" + id } : row;
      if (last?.key === key) last.rows.push(entry);
      else chunks.push({ key, rows: [entry] });
    }
    return chunks;
  }, [blocks, locations, separators]);
  return chunks.map(({ key, rows }, i) => <TranscriptChunk key={key} chunk={rows}
    latest={latest && i === chunks.length - 1} separators={separators} view={{ t, ...view }} />);
});

function firstBelow(elements, edge) {
  let start = 0;
  let end = elements.length;
  while (start < end) {
    const middle = (start + end) >>> 1;
    if (elements[middle].getBoundingClientRect().bottom <= edge) start = middle + 1;
    else end = middle;
  }
  return elements[start];
}

function readingAnchor(element) {
  const top = element.getBoundingClientRect().top;
  const chunk = firstBelow(element.querySelectorAll(".transcript-chunk"), top);
  const row = chunk && firstBelow(chunk.querySelectorAll("[data-transcript-row]"), top);
  if (!row) return null;
  const group = row.querySelector(".trace-group[open]");
  const step = group && firstBelow(group.querySelectorAll("[data-trace-step]"), top);
  const anchor = step || row;
  return { row: anchor, id: row.id, trace: row.dataset.transcriptRow, step: step?.dataset.traceStep,
    offset: anchor.getBoundingClientRect().top - top };
}

function MessageContextMenu({ transcript, branch, t }) {
  const popup = useRef(null);
  const message = useRef(null);
  useEffect(() => {
    const list = transcript.current;
    const menu = popup.current;
    let anchor = null;
    function dismiss() {
      if (menu.matches(":popover-open")) menu.hidePopover();
    }
    function position() {
      if (!menu.matches(":popover-open") || !anchor) return;
      const row = message.current;
      if (!row?.isConnected) return dismiss();
      const bounds = row.getBoundingClientRect();
      const viewport = list.getBoundingClientRect();
      if (bounds.bottom <= viewport.top || bounds.top >= viewport.bottom) return dismiss();
      const margin = 8;
      const x = bounds.left + anchor.x;
      const y = Math.max(viewport.top, Math.min(viewport.bottom, bounds.top + (anchor.y ?? bounds.height)));
      menu.style.left = Math.max(margin, Math.min(x, innerWidth - menu.offsetWidth - margin)) + "px";
      menu.style.top = Math.max(margin, Math.min(y, innerHeight - menu.offsetHeight - margin)) + "px";
    }
    function show(event) {
      const keyboard = event.type === "keydown";
      if (keyboard && event.key !== "ContextMenu" && !(event.key === "F10" && event.shiftKey)) return;
      if (event.defaultPrevented || event.target.closest("a, button, input, textarea")) return;
      const row = event.target.closest("[data-copy-message], [data-branch-message]");
      if (!row) return;
      event.preventDefault();
      message.current = row;
      menu.querySelector("[data-copy]").hidden = !row.hasAttribute("data-copy-message");
      menu.querySelector("[data-branch]").hidden = !row.hasAttribute("data-branch-message");
      row.focus({ preventScroll: true });
      const bounds = row.getBoundingClientRect();
      anchor = keyboard || (!event.clientX && !event.clientY)
        ? { x: 0, y: null }
        : { x: event.clientX - bounds.left, y: event.clientY - bounds.top };
      if (!menu.matches(":popover-open")) menu.showPopover();
      position();
      menu.querySelector("button:not([hidden])")?.focus({ preventScroll: true });
    }
    list.addEventListener("contextmenu", show);
    list.addEventListener("keydown", show);
    list.addEventListener("scroll", position, { passive: true });
    window.addEventListener("resize", dismiss);
    return () => {
      list.removeEventListener("contextmenu", show);
      list.removeEventListener("keydown", show);
      list.removeEventListener("scroll", position);
      window.removeEventListener("resize", dismiss);
    };
  }, [transcript]);

  function close() {
    popup.current.hidePopover();
    message.current?.focus({ preventScroll: true });
  }

  return <div ref={popup} className="action-menu" role="menu" aria-label={t("more_options")} popover="auto"
    onKeyDown={(event) => {
      if (event.key === "ArrowDown" || event.key === "ArrowUp") {
        const items = Array.from(popup.current.querySelectorAll("button:not([hidden])"));
        const offset = event.key === "ArrowDown" ? 1 : -1;
        items[(items.indexOf(document.activeElement) + offset + items.length) % items.length]?.focus();
        event.preventDefault();
        return;
      }
      if (event.key !== "Escape" && event.key !== "Tab") return;
      close();
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
      }
    }}>
    <button type="button" role="menuitem" className="action-menu-item" data-copy onClick={() => {
      const body = message.current?.querySelector(":scope > p.plain");
      const text = body?.getAttribute("aria-label") ?? body?.textContent;
      if (text) navigator.clipboard.writeText(text);
      close();
    }}><Icon name="content_copy" />{t("copy")}</button>
    <button type="button" role="menuitem" className="action-menu-item" data-branch onClick={() => {
      const id = message.current?.dataset.branchMessage;
      close();
      if (id) branch?.(id, "edit");
    }}><Icon name="fork_right" />{t("branch_edit_message")}</button>
  </div>;
}

export function Transcript({ blocks, contextKey, history, pane, addHistory, onHistoryError, t, quoteReply,
  introduction, latestAccessory, loadPage = transcriptPage, ...view }) {
  const controls = useId();
  const rowPrefix = controls + "-row-";
  const turnPages = history?.ruler ? [history.ruler] : history?.pages;
  const turns = useMemo(() => transcriptTurns(turnPages, blocks), [history?.ruler, history?.pages, blocks]);
  const pages = useMemo(() => [...history?.pages ?? [], blocks], [history?.pages, blocks]);
  const expansion = useMemo(() => new Map(), [contextKey]);
  const list = useRef(null);
  const loadButton = useRef(null);
  const pending = useRef(null);
  const load = useRef(null);
  const follow = useRef(true);
  const layout = useRef({ viewport: 0, content: 0, top: 0 });
  const [following, setFollowing] = useState(true);
  const [showJump, setShowJump] = useState(false);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [historyError, setHistoryError] = useState(false);
  const before = history?.before;
  const jump = useCallback(() => {
    const element = list.current;
    if (!element) return;
    const { clientHeight: viewport, scrollHeight: content } = element;
    element.scrollTop = content;
    layout.current = { viewport, content, top: element.scrollTop };
    follow.current = true;
    setFollowing(true);
    setShowJump(false);
  }, []);
  const updateScroll = useCallback((element, scrolling = false) => {
    const { clientHeight: viewport, scrollHeight: content, scrollTop: top } = element;
    const previous = layout.current;
    const resized = viewport !== previous.viewport || content !== previous.content;
    const limit = Math.max(0, content - viewport);
    const distance = limit - top;
    const deliberateScroll = scrolling && (!resized ? Math.abs(top - previous.top) > 0.5 :
      follow.current && top < Math.min(previous.top, limit) - 1);
    layout.current = { viewport, content, top };
    if (resized && follow.current && !deliberateScroll) {
      jump();
      return false;
    }
    if (deliberateScroll && follow.current !== (distance <= 12)) {
      follow.current = distance <= 12;
      setFollowing(follow.current);
    }
    if (pending.current && deliberateScroll)
      pending.current.anchor = follow.current ? null : readingAnchor(element);
    setShowJump(visible => !follow.current && distance > (visible ? 12 : 40));
    return deliberateScroll && !follow.current && top < 140;
  }, [jump]);
  const loadOlder = useCallback(async () => {
    if (!before || load.current || pending.current ||
      !view.scope.preset && !view.scope.run ||
      view.scope.agent !== "preset" && !view.scope.room && !view.scope.run) return;
    const controller = new AbortController();
    const operation = { controller, locale: view.locale };
    load.current = operation;
    setLoadingOlder(true);
    setHistoryError(false);
    try {
      const page = await loadPage(view.scope, before, view.locale, controller.signal);
      if (controller.signal.aborted) return;
      if (!Array.isArray(page.blocks) || (page.before !== null && typeof page.before !== "string") || page.before === before)
        throw new Error(t("connection_failed"));
      const element = list.current;
      pending.current = {
        before,
        anchor: follow.current ? null : readingAnchor(element),
        focused: document.activeElement === loadButton.current,
      };
      addHistory(pane, history.version, before, page);
    } catch (error) {
      if (!controller.signal.aborted) {
        setHistoryError(true);
        onHistoryError(error.message);
      }
    } finally {
      if (load.current === operation) load.current = null;
      if (!controller.signal.aborted) setLoadingOlder(false);
    }
  }, [addHistory, before, history?.version, loadPage, onHistoryError, pane, t, view.locale, view.scope]);

  useLayoutEffect(() => () => load.current?.controller.abort(), []);
  useLayoutEffect(() => {
    const previous = load.current;
    if (previous && previous.locale !== view.locale) {
      previous.controller.abort();
      load.current = null;
      loadOlder();
    }
  }, [loadOlder, view.locale]);
  useLayoutEffect(() => {
    const element = list.current;
    const restore = pending.current;
    if (restore && restore.before !== before) {
      pending.current = null;
      if (!follow.current && restore.anchor) {
        const { row, id, trace, step, offset } = restore.anchor;
        const target = element.contains(row) ? row : (step && element.querySelector(`[data-trace-step="${CSS.escape(step)}"]`)) ||
          document.getElementById(id) || element.querySelector(`[data-trace-rows~="${CSS.escape(trace)}"]`);
        if (target) element.scrollTop += target.getBoundingClientRect().top - element.getBoundingClientRect().top - offset;
      }
      if (restore.focused && !before) element.focus({ preventScroll: true });
    }
    if (follow.current) jump();
  }, [blocks, before, history, jump]);
  useLayoutEffect(() => {
    const element = list.current;
    const observer = new ResizeObserver(() => updateScroll(element));
    observer.observe(element);
    observer.observe(element.firstElementChild);
    return () => observer.disconnect();
  }, [updateScroll]);
  return <div className="transcript-shell">
    <div id={controls} className="transcript" ref={list} role="region" aria-label={t("conversations")} tabIndex={0} data-following={following}
      onClick={(event) => {
        if (event.defaultPrevented || !follow.current) return;
        const summary = event.target.closest("summary");
        const detail = summary?.parentElement;
        if (!detail?.matches("details:not([open])") || event.target.closest("a, button, input, select")) return;
        const { scrollHeight, clientHeight, scrollTop } = event.currentTarget;
        if (detail.matches(".trace-group, .trace-step") && scrollHeight - clientHeight - scrollTop <= 12) return;
        follow.current = false;
        setFollowing(false);
      }}
      onScroll={(event) => {
        if (updateScroll(event.currentTarget, true) && !historyError) loadOlder();
      }}>
      <div className="message-column">
        {introduction}
        {before && <button className="text-button transcript-load-older" type="button" ref={loadButton}
          aria-disabled={loadingOlder} onClick={loadOlder}>{t(loadingOlder ? "running" : "load_more")}</button>}
        <TranscriptRows latest pages={pages} rowPrefix={rowPrefix} expansion={expansion} t={t} {...view} />
        {latestAccessory}
      </div>
    </div>
    <TranscriptRuler key={contextKey} scroller={list} controls={controls} rowPrefix={rowPrefix} turns={turns}
      before={before} loadingOlder={loadingOlder} historyError={historyError} loadOlder={loadOlder} t={t} />
    <ReplySelectionMenu key={"selection:" + contextKey} transcript={list} onQuote={quoteReply} t={t} />
    <MessageContextMenu key={"message-menu:" + contextKey} transcript={list} branch={view.branch} t={t} />
    {showJump && <IconButton className="jump" icon="arrow_downward" label={t("latest_message")} onClick={jump} />}
  </div>;
}


export { Composer } from "./Composer.jsx";
export { MessageBlock, useRevealedText } from "./MessageBlock.jsx";
export { TraceGroup } from "./ConversationTrace.jsx";
