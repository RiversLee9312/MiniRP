import { Fragment, startTransition, lazy, Suspense, memo, useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from "react";
import { assetUrl, transcriptPage } from "./api.js";
import { AttachmentList } from "./AttachmentPreview.jsx";
import { OpenUi } from "./OpenUi.jsx";
import { ReplySelectionMenu } from "./ReplySelectionMenu.jsx";
import { ToolTrace } from "./ToolTrace.jsx";
import { TranscriptRuler } from "./TranscriptRuler.jsx";
import { observeTraceClipping } from "./trace-clipping.js";
import { transcriptTurns } from "./transcript-turns.js";
import { FileChoice, Icon, IconButton } from "./ui.jsx";

const ReplyMarkdown = lazy(() => import("./ReplyMarkdown.jsx"));

function TraceDisclosure({ title, initialOpen = false, children }) {
  const [open, setOpen] = useState(initialOpen);
  const ref = useRef(null);
  useLayoutEffect(() => observeTraceClipping(ref.current), []);
  return <details ref={ref} className="trace"
    open={open} onToggle={(event) => setOpen(event.currentTarget.open)}>
    <summary><Icon name="expand_more" />{title}</summary>
    <div className="trace-body">{children(open)}</div>
  </details>;
}

function Trace({ block, expanded, t, view }) {
  const title = block.compaction ? t("compaction_threshold") : block.tool_title?.trim() || block.tool || t("reasoning");
  const skill = !block.compaction && block.skill_title?.trim();
  return <TraceDisclosure initialOpen={expanded} title={<>
      <span className="trace-caption" title={block.tool && block.tool !== title ? block.tool : undefined}>
        <span className="trace-title" dir="auto">{title}</span>
        {skill && skill !== title && <small className="trace-skill" dir="auto">{skill}</small>}
      </span>
      {block.running && <span className="muted">{t("running")}</span>}
  </>}>
    {(open) => <>
      {block.reasoning && <p className="trace-reasoning" dir="auto">{block.reasoning}</p>}
      {block.arguments != null && block.arguments !== "" && <ToolTrace source={block.arguments} title={t("tool_arguments")} t={t}
        presentation={block.tool_arguments_ui} active={open} blockId={block.id} phase="arguments" view={view} />}
      {block.result != null && block.result !== "" && (block.compaction
        ? <p className="trace-reasoning" dir="auto">{block.result}</p>
        : <ToolTrace source={block.result} title={t("tool_result")} t={t}
          presentation={block.tool_result_ui} active={open} blockId={block.id} phase="result" view={view} />)}
    </>}
  </TraceDisclosure>;
}

function QuoteAttachment({ file, t, onRemove }) {
  return <div className="attachment quote-attachment">
    <details>
      <summary aria-label={t("quote_reply")}>
        <Icon name="format_quote" />
        <span className="quote-label">{t("quote_reply")}</span>
        <span className="quote-preview" dir="auto" aria-hidden="true">{file.text}</span>
        <Icon name="expand_more" />
      </summary>
      <blockquote dir="auto">{file.text}</blockquote>
    </details>
    {onRemove && <IconButton icon="close" label={t("remove_attachment", t("quote_reply"))} onClick={onRemove} />}
  </div>;
}

function BlockView({ block, scope, locale, dark, theme, expanded, busy, t, branch, openAction, runExport, rowPrefix, nested = false, renderMarkdown = true }) {
  if (block.conversation && block.conversation !== scope.conversation)
    scope = { ...scope, conversation: block.conversation };
  const user = ["user", "system"].includes(block.kind || block.role);
  const plugin = block.plugin_agent_name && block.plugin_status;
  const row = nested ? undefined : block.id;
  const display = (url, inline = false) => assetUrl(url, scope, { mode: "display", block: block.id, inline: inline ? "1" : "0" });
  const canBranch = branch && block.version && !nested;
  const edit = canBranch && (block.kind || block.role) === "user" && !busy;

  if (block.kind === "reply_end") {
    return <div className="message-actions" data-transcript-row={row}>
      {block.reply && <IconButton icon="content_copy" label={t("copy")} onClick={() => navigator.clipboard.writeText(block.reply)} />}
      {canBranch && <IconButton icon="fork_right" label={t("branch_chat")}
        disabled={busy} onClick={() => branch(block.id, "reply")} />}
    </div>;
  }

  const trace = block.reasoning || block.tool || block.compaction;
  if (!trace && !block.content && !block.open_ui && !plugin && !block.attachments?.length) return null;

  return <article id={row && rowPrefix ? rowPrefix + row : undefined} data-transcript-row={row}
    data-branch-message={edit ? block.id : undefined} tabIndex={edit ? 0 : undefined} aria-haspopup={edit ? "menu" : undefined}
    className={user ? "message user-message" : "message"}>
    {(block.speaker || plugin || (block.kind || block.role) === "system") &&
      <header className="message-label">
        {block.speaker || block.plugin_agent_name || t("system_message")}
        {plugin && <span className="muted">{t(block.plugin_status === "running" ? "running" : "plugin_run_" + block.plugin_status)}</span>}
        {plugin && block.plugin_status !== "running" && block.plugin_run && runExport &&
          <IconButton icon="share" label={t("export_transcript")} disabled={busy} onClick={() => runExport(block.plugin_run)} />}
      </header>}
    {trace && <Trace block={block} expanded={expanded && Boolean(block.reasoning)} t={t} view={{ scope, locale, dark, theme }} />}
    {block.content && (user
      ? <p className="plain">{block.content}</p>
      : <div className="markdown assistant-reply">
        {renderMarkdown ? <Suspense fallback={<p className="plain">{block.content}</p>}>
          <ReplyMarkdown {...{ block, openAction, display }} />
        </Suspense> : <p className="plain">{block.content}</p>}
      </div>)}
    {block.open_ui && <OpenUi block={block} scope={scope} identity={JSON.stringify([scope.preset, scope.room, scope.conversation, block.id])}
      locale={locale} dark={dark} theme={theme} t={t} readOnly={!openAction}
      onAction={openAction && ((action) => openAction(block, action))} />}
    {block.attachments?.length > 0 && <AttachmentList files={block.attachments} scope={scope} t={t}
      quote={(file) => <QuoteAttachment key={file.id} file={file} t={t} />} />}
    {canBranch && scope.conversation && block.role === "assistant" &&
      <IconButton icon="fork_right" label={t("branch_chat")} disabled={busy} onClick={() => branch(block.id, "reply")} />}
  </article>;
}

export const MessageBlock = memo(BlockView);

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
    {chunk.map((block, index) => <Fragment key={block.id}>
      {separators.has(block.id) && <time className="transcript-time" dateTime={separators.get(block.id).iso}>{separators.get(block.id).text}</time>}
      <MessageBlock block={block} renderMarkdown={near || latest && index >= chunk.length - 4} {...view} />
    </Fragment>)}
  </div>;
}

const TranscriptRows = memo(function TranscriptRows({ blocks, precedingStamp, latest = false, t, ...view }) {
  const separators = useMemo(() => {
    const labels = new Map();
    const ids = new Set(blocks.map(block => block.id));
    const replies = new Map(blocks.filter(block => block.kind === "reply_end" && block.sent_at_ms)
      .map(block => [ids.has(block.first_block) ? block.first_block : block.id, block]));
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
    let previous = precedingStamp;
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
  }, [blocks, precedingStamp, t, view.locale]);
  const chunks = useMemo(() => {
    const pages = [];
    for (const row of blocks) {
      const last = pages.at(-1);
      if (!last || (last.length >= 12 && row.kind !== "reply_end")) pages.push([row]);
      else last.push(row);
    }
    return pages;
  }, [blocks]);
  return chunks.map((chunk, i) => <TranscriptChunk key={chunk[0].id} chunk={chunk}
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
  return row && { row, offset: row.getBoundingClientRect().top - top };
}

function MessageContextMenu({ transcript, branch, t }) {
  const popup = useRef(null);
  const message = useRef(null);
  useEffect(() => {
    const list = transcript.current;
    const menu = popup.current;
    function dismiss() {
      if (menu.matches(":popover-open")) menu.hidePopover();
    }
    function show(event) {
      const keyboard = event.type === "keydown";
      if (keyboard && event.key !== "ContextMenu" && !(event.key === "F10" && event.shiftKey)) return;
      if (event.defaultPrevented || event.target.closest("a, button, input, textarea")) return;
      const row = event.target.closest("[data-branch-message]");
      if (!row) return;
      event.preventDefault();
      message.current = row;
      row.focus({ preventScroll: true });
      if (!menu.matches(":popover-open")) menu.showPopover();
      const bounds = row.getBoundingClientRect();
      const x = keyboard || (!event.clientX && !event.clientY) ? bounds.left : event.clientX;
      const y = keyboard || (!event.clientX && !event.clientY) ? bounds.bottom : event.clientY;
      const margin = 8;
      menu.style.left = Math.max(margin, Math.min(x, innerWidth - menu.offsetWidth - margin)) + "px";
      menu.style.top = Math.max(margin, Math.min(y, innerHeight - menu.offsetHeight - margin)) + "px";
      menu.querySelector("button").focus({ preventScroll: true });
    }
    list.addEventListener("contextmenu", show);
    list.addEventListener("keydown", show);
    list.addEventListener("scroll", dismiss);
    window.addEventListener("resize", dismiss);
    return () => {
      list.removeEventListener("contextmenu", show);
      list.removeEventListener("keydown", show);
      list.removeEventListener("scroll", dismiss);
      window.removeEventListener("resize", dismiss);
    };
  }, [transcript]);

  return <div ref={popup} className="action-menu" role="menu" aria-label={t("branch_edit_message")} popover="auto"
    onKeyDown={(event) => {
      if (event.key !== "Escape" && event.key !== "Tab") return;
      popup.current.hidePopover();
      message.current?.focus({ preventScroll: true });
      if (event.key === "Escape") {
        event.preventDefault();
        event.stopPropagation();
      }
    }}>
    <button type="button" role="menuitem" className="action-menu-item" onClick={() => {
      popup.current.hidePopover();
      const id = message.current?.dataset.branchMessage;
      if (id) branch(id, "edit");
    }}><Icon name="fork_right" />{t("branch_edit_message")}</button>
  </div>;
}

export function Transcript({ blocks, contextKey, history, pane, addHistory, onHistoryError, t, quoteReply,
  loadPage = transcriptPage, ...view }) {
  const controls = useId();
  const rowPrefix = controls + "-row-";
  const turnPages = history?.ruler ? [history.ruler] : history?.pages;
  const turns = useMemo(() => transcriptTurns(turnPages, blocks), [history?.ruler, history?.pages, blocks]);
  const list = useRef(null);
  const loadButton = useRef(null);
  const pending = useRef(null);
  const load = useRef(null);
  const follow = useRef(true);
  const layout = useRef({ viewport: 0, content: 0 });
  const [atEnd, setAtEnd] = useState(true);
  const [loadingOlder, setLoadingOlder] = useState(false);
  const [historyError, setHistoryError] = useState(false);
  const before = history?.before;
  const jump = useCallback(() => {
    const element = list.current;
    if (!element) return;
    layout.current = { viewport: element.clientHeight, content: element.scrollHeight };
    element.scrollTop = layout.current.content;
    follow.current = true;
    setAtEnd(true);
  }, []);
  const loadOlder = useCallback(async () => {
    if (!before || load.current || pending.current) return;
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
      if (!follow.current && restore.anchor && element.contains(restore.anchor.row)) {
        const actual = restore.anchor.row.getBoundingClientRect().top - element.getBoundingClientRect().top;
        element.scrollTop += actual - restore.anchor.offset;
      }
      if (restore.focused && !before) element.focus({ preventScroll: true });
    }
    if (follow.current) jump();
  }, [blocks, before, history, jump]);
  useLayoutEffect(() => {
    const element = list.current;
    const observer = new ResizeObserver(() => { if (follow.current) jump(); });
    observer.observe(element);
    observer.observe(element.firstElementChild);
    return () => observer.disconnect();
  }, [jump]);
  return <div className="transcript-shell">
    <div id={controls} className="transcript" ref={list} role="region" aria-label={t("conversations")} tabIndex={0} data-following={atEnd}
      onScroll={(event) => {
        const element = event.currentTarget;
        const { clientHeight: viewport, scrollHeight: content, scrollTop } = element;
        const previous = layout.current;
        layout.current = { viewport, content };
        if (follow.current && (viewport !== previous.viewport || content !== previous.content)) {
          jump();
          return;
        }
        const pinned = content - viewport - scrollTop < 48;
        if (follow.current !== pinned) {
          follow.current = pinned;
          setAtEnd(pinned);
        }
        if (pending.current) pending.current.anchor = pinned ? null : readingAnchor(element);
        if (!pinned && element.scrollTop < 140 && !historyError) loadOlder();
      }}>
      <div className="message-column">
        {before && <button className="text-button transcript-load-older" type="button" ref={loadButton}
          aria-disabled={loadingOlder} onClick={loadOlder}>{t(loadingOlder ? "running" : "load_more")}</button>}
        {history?.pages.map((page, i) => page.length > 0 && <TranscriptRows key={page[0].id} blocks={page}
          precedingStamp={history.pages[i - 1]?.findLast(block => block.sent_at_ms)} rowPrefix={rowPrefix} t={t} {...view} />)}
        <TranscriptRows key="latest" latest blocks={blocks} precedingStamp={history?.pages.at(-1)?.findLast(block => block.sent_at_ms)}
          rowPrefix={rowPrefix} t={t} {...view} />
      </div>
    </div>
    <TranscriptRuler key={contextKey} scroller={list} controls={controls} rowPrefix={rowPrefix} turns={turns}
      before={before} loadingOlder={loadingOlder} historyError={historyError} loadOlder={loadOlder} t={t} />
    <ReplySelectionMenu key={"selection:" + contextKey} transcript={list} onQuote={quoteReply} t={t} />
    {view.branch && <MessageContextMenu transcript={list} branch={view.branch} t={t} />}
    {!atEnd && <IconButton className="jump" icon="arrow_downward" label={t("latest_message")} onClick={jump} />}
  </div>;
}

export function Composer({ draft, change, attachments, addFiles, removeFile, submit, stop, t, role, scope,
  generating, sending, disabled, modelPicker, inlineModels, delivery = "both" }) {
  const input = useRef(null);
  const systemOnly = delivery === "system";
  const canSend = !disabled && (draft.trim() || !systemOnly && attachments.length > 0)
    && (!generating || systemOnly || attachments.length === 0);
  const inputLabel = t(systemOnly ? "system_message" : "input_hint");
  useLayoutEffect(() => {
    const area = input.current;
    area.style.height = "auto";
    area.style.height = Math.min(area.scrollHeight, 160) + "px";
  }, [draft]);
  return <form className="composer" onSubmit={(event) => { event.preventDefault(); if (canSend) submit(systemOnly); }}
    onDragOver={(event) => { if (!disabled || systemOnly) event.preventDefault(); }}
    onDrop={(event) => { event.preventDefault(); if (!systemOnly && !disabled && !generating) addFiles(Array.from(event.dataTransfer.files)); }}>
    {!systemOnly && <AttachmentList files={attachments} remove={removeFile} scope={scope} t={t}
      quote={(file) => <QuoteAttachment key={file.id} file={file} t={t} onRemove={() => removeFile(file.id)} />} />}
    <textarea ref={input} value={draft} onChange={(event) => change(event.target.value)} rows="1"
      aria-label={inputLabel} placeholder={role === "preset" ? t("describe_changes") : inputLabel}
      onKeyDown={(event) => {
        if (event.key !== "Enter" || event.shiftKey || event.nativeEvent.isComposing || event.keyCode === 229) return;
        event.preventDefault();
        if (canSend) submit(systemOnly);
      }} />
    <div className="composer-actions" data-inline-models={inlineModels}>
      <div className="composer-tools">
        {!systemOnly && <FileChoice label={t("add_attachment")} icon="add" disabled={disabled || generating} choose={addFiles} multiple
          iconOnly className="icon-button tonal attach-button" />}
        {inlineModels && modelPicker}
      </div>
      <div className="composer-submit">
        {delivery === "both" && draft.trim() && !attachments.length && <button className="text-button" type="button" disabled={disabled} onClick={() => submit(true)}>
          {t("send_as_system")}
        </button>}
        {generating && <IconButton className="stop-action" icon="stop" label={t("stop")} onClick={stop} />}
        <button className="filled send-action" disabled={!canSend} type="submit"><Icon name="arrow_upward" />
          {t(sending ? "sending" : systemOnly ? "send_as_system" : generating ? "steer" : "send")}</button>
      </div>
    </div>
    {!inlineModels && modelPicker}
  </form>;
}
