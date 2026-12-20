import { LoadingStatus, LoadingIndicator } from "./LoadingStatus.jsx";
import { useFloatingButton } from "./useFloatingButton.js";
import { useContext, useEffect, useEffectEvent, useLayoutEffect, useRef, useState } from "react";
import { DisclosureChevron, Icon, IconButton, Modal, Slider, useScrollEdgeFade } from "./ui.jsx";
import { RetryBranches } from "./RetryBranches.jsx";
import { MessageBlock, TraceGroup, useRevealedText } from "./Conversation.jsx";
import { ReadingAnimationSince } from "./MessageBlock.jsx";
import { DetailsButton } from "./ConversationDetails.jsx";
import { groupTraceRows } from "./trace-groups.js";
import { send } from "./api.js";

const waitingForHandoff = info => info.waiting_for_characters || info.response_queued;
const replying = info => info.awaiting_status && info.response_started !== false && !waitingForHandoff(info);
const showingWork = info => info.working && (!info.awaiting_status || replying(info));

export function CopilotPanel({ info, answer, disabled, t }) {
  const question = info.question;
  const pending = replying(info) && !info.response_acknowledged;
  const since = useContext(ReadingAnimationSince);
  const visible = useRevealedText(question || pending ? "" : info.status || "", info.status_reveal_ms, info.statusStarted);
  const animating = since !== null && info.statusStarted >= since && !matchMedia("(prefers-reduced-motion: reduce)").matches &&
    info.statusStarted + info.status_reveal_ms > performance.now();
  const revealed = visible ?? (animating ? "" : info.status);
  const prompt = useRevealedText(question?.question, question?.reveal_ms, question?.reveal_started) ?? question?.question;
  return <section className="copilot-panel" aria-live="polite">
    {question ? <CopilotExpandedPanel key={question.id} title={question.speaker || t("copilot_question_heading")}
      summary={prompt} t={t}>
      <h2 dir="auto" aria-label={question.question}><QuestionLine full={question.question}>{prompt}</QuestionLine></h2>
      <div className="copilot-question">
        {question.options.map((option, index) => <CopilotOption key={index} option={option}
          started={question.reveal_started} disabled={disabled} choose={() => answer(index)} />)}
      </div>
    </CopilotExpandedPanel> : pending ? <LoadingStatus title={t("copilot_replying")} compact className="copilot-response-placeholder" /> :
      info.status ? <CopilotExpandedPanel key={info.status_id || info.status} title={t("copilot_response")}
        summary={revealed} t={t}>
        <p className="copilot-full-reply" dir="auto">{revealed}</p>
      </CopilotExpandedPanel> : null}
  </section>;
}

function CopilotOption({ option, started, disabled, choose }) {
  const label = useRevealedText(option.label, option.label_reveal_ms, started) ?? option.label;
  const description = useRevealedText(option.description, option.description_reveal_ms, started) ?? option.description;
  return <button className="copilot-choice" type="button" disabled={disabled} onClick={choose}
    aria-label={[option.label, option.description].filter(Boolean).join(". ")}>
    <span dir="auto"><QuestionLine full={option.label}>{label}</QuestionLine></span>
    {option.description && <small dir="auto"><QuestionLine full={option.description}>{description}</QuestionLine></small>}
  </button>;
}

function QuestionLine({ full, children }) {
  if (full === children) return children;
  return <span className="copilot-paced-line" aria-hidden="true">
    <span>{full}</span>
    <span>{children}</span>
  </span>;
}

function CopilotExpandedPanel({ title, summary, t, children }) {
  const [collapsed, setCollapsed] = useState(false);
  const viewport = useRef(null);
  useScrollEdgeFade(viewport, "vertical", !collapsed);
  return <>
    <div className="copilot-question-header">
      {collapsed ? <h2 className="copilot-question-summary" dir="auto" title={summary}>{summary}</h2> :
        <span className="copilot-question-label">{title}</span>}
      <IconButton type="button" className="copilot-collapse"
        label={t(collapsed ? "expand" : "collapse")} aria-expanded={!collapsed}
        onClick={() => setCollapsed(value => !value)}><DisclosureChevron direction="up" /></IconButton>
    </div>
    <div className="copilot-question-reveal" data-expanded={!collapsed} inert={collapsed}>
      <div className="copilot-question-scroll" ref={viewport}>{children}</div>
    </div>
  </>;
}

export function CopilotActivity({ info, t }) {
  const activity = info.question ? "copilot_waiting" : waitingForHandoff(info) ? "copilot_waiting_for_characters" :
    replying(info) ? "copilot_replying" : showingWork(info) ? "running" : "copilot_idle";
  return <div className={activity === "copilot_replying" ? "copilot-activity copilot-status-pending" : "copilot-activity"} role="status">
    <span key={activity} data-busy={["running", "copilot_replying"].includes(activity)}>
      {["running", "copilot_replying"].includes(activity) && <LoadingIndicator className="copilot-window-working" />}
      <span className="copilot-activity-label">{t(activity)}</span>
    </span>
  </div>;
}

export function ReadingSpeedSetting({ speed, change, t }) {
  const [value, setValue] = useState(speed);
  const [dragging, setDragging] = useState(false);
  const pointer = useRef(null);
  const sample = t("room_reading_sample");
  useLayoutEffect(() => setValue(speed), [speed]);

  function commit(event) {
    const next = event.currentTarget.valueAsNumber;
    if (speed !== next) change(next);
  }

  function finishDrag(event) {
    if (pointer.current !== event.pointerId) return;
    pointer.current = null;
    setDragging(false);
    commit(event);
  }

  return <div className="room-reading">
    <label>{t("room_reading_speed")}
      <Slider min={4} max={80} value={value} onChange={event => setValue(Number(event.target.value))}
        onPointerDown={event => {
          if (event.button !== 0 || pointer.current !== null) return;
          pointer.current = event.pointerId;
          setDragging(true);
          event.currentTarget.setPointerCapture(event.pointerId);
        }}
        onPointerUp={finishDrag} onPointerCancel={finishDrag} onLostPointerCapture={finishDrag}
        onKeyUp={event => { if (pointer.current === null) commit(event); }} />
    </label>
    <ReadingSpeedPreview text={sample} rate={value} dragging={dragging} />
  </div>;
}

function ReadingSpeedPreview({ text, rate, dragging }) {
  const [visible, setVisible] = useState(text);
  const current = useEffectEvent(() => ({ rate, dragging }));

  useLayoutEffect(() => {
    const motion = matchMedia("(prefers-reduced-motion: reduce)");
    const graphemes = typeof Intl.Segmenter === "function"
      ? Array.from(new Intl.Segmenter().segment(text), item => item.segment)
      : Array.from(text);
    let timer;

    function start() {
      clearInterval(timer);
      if (motion.matches || !graphemes.length) {
        setVisible(text);
        return;
      }
      let progress = 0;
      let shown = 0;
      let previous = performance.now();
      let restartAt = null;
      setVisible("");
      timer = setInterval(() => {
        const now = performance.now();
        const { rate, dragging } = current();
        if (progress < graphemes.length) {
          progress = Math.min(graphemes.length, progress + (now - previous) * rate / 1000);
        } else if (!dragging) {
          restartAt ??= now + 1000;
          if (now >= restartAt) {
            progress = 0;
            restartAt = null;
          }
        }
        previous = now;
        const count = Math.floor(progress);
        if (count !== shown) {
          shown = count;
          setVisible(graphemes.slice(0, count).join(""));
        }
      }, 32);
    }

    start();
    motion.addEventListener("change", start);
    return () => {
      clearInterval(timer);
      motion.removeEventListener("change", start);
    };
  }, [text]);

  return <p className="copilot-paced-line" aria-label={text} dir="auto">
    <span aria-hidden="true">{text}</span>
    <span aria-hidden="true">{visible}</span>
  </p>;
}

export function CopilotHistoryDialog({ trace, scope, scenes, locale, dark, theme, close, branch, t }) {
  const { preset, room } = scope;
  const [page, setPage] = useState(null);
  const [failed, setFailed] = useState(false);
  const [loading, setLoading] = useState(true);
  const [request, setRequest] = useState({ before: null });
  const list = useRef(null);
  const edge = useRef(null);
  const previousHeight = useRef(null);
  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setFailed(false);
    send("copilot_history", { preset, chat: room, trace, locale, before: request.before }, controller.signal)
      .then(response => {
        if (controller.signal.aborted) return;
        if (!Array.isArray(response.items)) throw new Error();
        const scroll = list.current?.closest(".dialog-content");
        previousHeight.current = scroll ? { top: scroll.scrollTop, height: scroll.scrollHeight } : null;
        setPage(previous => ({ before: response.before > 0 && (request.before == null || response.before < request.before)
          ? response.before : null, items: [...response.items, ...(previous?.items || [])] }));
      }).catch(() => {
        if (!controller.signal.aborted) setFailed(true);
      }).finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
  }, [preset, room, trace, locale, request]);

  useLayoutEffect(() => {
    const scroll = list.current?.closest(".dialog-content");
    if (!scroll || !page) return;
    const previous = previousHeight.current;
    scroll.scrollTop = previous ? previous.top + scroll.scrollHeight - previous.height : scroll.scrollHeight;
    previousHeight.current = null;
  }, [page]);

  useEffect(() => {
    if (!page?.before || loading || failed || !edge.current) return;
    const observer = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) return;
      observer.disconnect();
      setRequest({ before: page.before });
    }, { root: list.current.closest(".dialog-content"), rootMargin: "160px 0px 0px 0px" });
    observer.observe(edge.current);
    return () => observer.disconnect();
  }, [page?.before, loading, failed]);

  const locations = new Intl.ListFormat(locale || undefined);
  return <Modal title={t(trace ? "copilot_trace" : "copilot_history")} t={t} close={close} wide className="ensemble-trace-modal copilot-history-modal"
    actions={<DetailsButton scope={{ preset, room, agent: "copilot" }} t={t} />}>
    {loading && !page && <LoadingStatus title={t("running")} className="ensemble-trace-loading" />}
    {failed && <div className="ensemble-trace-empty" role="status">
      <p>{t("ensemble_trace_load_failed")}</p>
      <button type="button" className="text-button" onClick={() => setRequest({ before: request.before })}>{t("retry")}</button>
    </div>}
    {page?.items.length === 0 && <p className="ensemble-trace-empty">{t("ensemble_archive_empty_history")}</p>}
    {page?.items.length > 0 && <div className="ensemble-trace-list" ref={list} aria-busy={loading}>
      <div className="copilot-history-edge" ref={edge} aria-hidden="true" />
      {groupTraceRows(page.items, (item) => item.block).map(({ id, row: item, trace: group, conversation, suppressTrace }) => {
        if (group) return <div key={id}><TraceGroup blocks={group} scope={{ ...scope, conversation }} expandActivity={trace}
          {...{ locale, dark, theme, t }} /></div>;
        if (item.kind === "copilot_status") return <section key={item.id} className="copilot-history-status">
          <h3>{t("copilot_response")}</h3>
          <p dir="auto">{item.text || t("copilot_status_cleared")}</p>
        </section>;
        if (item.block) {
          const scene = item.branch_conversation;
          const after = ["assistant", "reply_end"].includes(item.block.kind || item.block.role);
          return <div key={item.id}>
            <MessageBlock block={item.block} suppressTrace={suppressTrace} nested scope={{ ...scope, conversation: scene || "" }} {...{ locale, dark, theme, t }} />
            {branch && scene && item.block.version && <div className="message-actions">
              {(!after || item.block.retry_block) && <IconButton icon="refresh" label={t("retry")}
                onClick={() => branch(after ? item.block.retry_block : item.block.id, "replay", scene)} />}
              <IconButton icon="fork_right" label={t(after ? "branch_chat" : "branch_edit_message")}
                onClick={() => branch(item.block.id, after ? "reply" : "edit", scene)} />
              {after && <DetailsButton scope={{ preset, room, conversation: scene,
                agent: scenes?.some(chat => chat.id === scene) ? "ensemble" : "archive" }}
                block={item.block.id} sentAt={item.block.sent_at_ms} t={t} />}
              <RetryBranches block={item.block} scope={{ preset, room, conversation: scene }} input={!after} {...{ branch, locale, t }} />
            </div>}
          </div>;
        }
        const position = item.locations?.length
          ? t("copilot_location", locations.format(item.locations)) : t("copilot_no_location");
        const label = item.name ? t("copilot_showing", item.name) : t("copilot_no_scene");
        const locationOnly = item.kind === "copilot_location";
        const differentPlace = item.locations.length > 0 && !(item.locations.length === 1 && item.locations[0] === item.name);
        return <div key={item.id}>
          <p className="copilot-history-marker"><span dir="auto" title={locationOnly ? position : label}>{locationOnly ? position : label}</span></p>
          {!locationOnly && differentPlace &&
            <p className="copilot-history-marker"><span dir="auto" title={position}>{position}</span></p>}
        </div>;
      })}
    </div>}
  </Modal>;
}

export function surfaceFrameMotion(workspace, anchor, opening) {
  if (!workspace || !anchor || matchMedia("(prefers-reduced-motion: reduce)").matches) return null;
  const frame = workspace.getBoundingClientRect();
  if (!frame.width || !frame.height) return null;
  const px = (value) => Math.max(0, value) + "px";
  const small = {
    clipPath: `inset(${px(anchor.top - frame.top)} ${px(frame.right - anchor.right)} ${px(frame.bottom - anchor.bottom)} ${px(anchor.left - frame.left)} round 24px)`,
    opacity: 0.36,
  };
  const large = { clipPath: "inset(0px 0px 0px 0px round 0px)", opacity: 1 };
  const animation = workspace.animate(opening ? [small, large] : [large, small], {
    duration: opening ? 320 : 250,
    easing: opening ? "cubic-bezier(.12,.72,.22,1)" : "cubic-bezier(.32,0,.28,1)",
    fill: "both",
  });
  animation.id = "surface-frame";
  workspace.dataset.surfaceMoving = "true";
  const clear = () => {
    if (!workspace.getAnimations().some(item => item.id === animation.id && item !== animation))
      delete workspace.dataset.surfaceMoving;
  };
  animation.finished.then(clear, clear);
  return animation;
}

export function CopilotWindow({ info, open, visible, t }) {
  const floating = useFloatingButton(open);
  const windowRef = useRef(null);
  useLayoutEffect(() => {
    if (!visible) return;
    const button = windowRef.current;
    const parent = button.parentElement;
    const measure = () => parent.style.setProperty("--copilot-window-height", button.offsetHeight + "px");
    const observer = new ResizeObserver(measure);
    measure();
    observer.observe(button);
    return () => { observer.disconnect(); parent.style.removeProperty("--copilot-window-height"); };
  }, [visible]);
  const waiting = waitingForHandoff(info);
  const text = info.question?.question ||
    (replying(info) && t("copilot_replying")) ||
    info.preview || info.status || (waiting && t("copilot_waiting_for_characters")) ||
    t(showingWork(info) ? info.scene_name ? "running" : "copilot_selecting_chat" : "copilot_idle");
  const [revealMs, started] = info.question ? [info.question.reveal_ms, info.question.reveal_started]
    : text === info.preview ? [info.preview_reveal_ms, info.previewStarted]
    : text === info.status ? [info.status_reveal_ms, info.statusStarted] : [];
  const preview = useRevealedText(text, revealMs, started) ?? text;
  return <button ref={windowRef} type="button" className="copilot-window" hidden={!visible} {...floating}>
    <span className="copilot-window-label"><Icon name="explore" />{t("copilot")}
      {(showingWork(info) || replying(info)) && !info.question && !waiting &&
        <LoadingIndicator className="copilot-window-working" label={t(replying(info) ? "copilot_replying" : "running")} />}
    </span>
    {info.scene_name && <strong key={info.scene_name} className="copilot-changing-text" dir="auto">{info.scene_name}</strong>}
    <span key={text} className="copilot-window-preview copilot-changing-text" dir="auto" aria-label={text}>{preview}</span>
  </button>;
}
