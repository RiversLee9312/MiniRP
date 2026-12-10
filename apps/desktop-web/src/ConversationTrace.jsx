import { useLayoutEffect, useRef, useState } from "react";
import { observeTraceClipping } from "./trace-clipping.js";
import { traceActionCount } from "./i18n.js";
import { ToolTrace } from "./ToolTrace.jsx";
import { traceOnly } from "./trace-groups.js";
import { DisclosureChevron } from "./ui.jsx";

function TraceDisclosure({ title, initialOpen = false, onOpenChange, className = "", children, ...props }) {
  const [open, setOpen] = useState(initialOpen);
  const ref = useRef(null);
  useLayoutEffect(() => observeTraceClipping(ref.current), []);
  return <details ref={ref} className={"trace " + className}
    open={open} onToggle={(event) => {
      if (event.target !== event.currentTarget) return;
      setOpen(event.currentTarget.open);
      onOpenChange?.(event.currentTarget.open);
    }} {...props}>
    <summary><DisclosureChevron />{title}</summary>
    <div className="trace-body">{children(open)}</div>
  </details>;
}

function traceTitle(block, t) {
  const title = block.compaction ? t("compaction_threshold") : block.tool_title?.trim() || block.tool || t("reasoning");
  const skill = !block.compaction && block.skill_title?.trim();
  return <>
      <span className="trace-caption" title={block.tool && block.tool !== title ? block.tool : undefined}>
        <span className="trace-title" dir="auto">{title}</span>
        {skill && skill !== title && <small className="trace-skill" dir="auto">{skill}</small>}
      </span>
      {block.running && <span className="muted">{t("running")}</span>}
  </>;
}

function TraceDetails({ block, open, t, view }) {
  return <>
      {block.reasoning && <p className="trace-reasoning" dir="auto">{block.reasoning}</p>}
      {block.arguments != null && block.arguments !== "" && <ToolTrace source={block.arguments} title={t("tool_arguments")} t={t}
        presentation={block.tool_arguments_ui} active={open} blockId={block.id} phase="arguments" view={view} />}
      {block.result != null && block.result !== "" && (block.compaction
        ? <p className="trace-reasoning" dir="auto">{block.compaction_failed ? t("compaction_failed") : block.result}</p>
        : <ToolTrace source={block.result} title={t("tool_result")} t={t}
          presentation={block.tool_result_ui} active={open} blockId={block.id} phase="result" view={view} />)}
  </>;
}

export function Trace({ block, expanded, ancestorOpen = true, t, view, ...props }) {
  return <TraceDisclosure initialOpen={expanded} title={traceTitle(block, t)} {...props}>
    {(open) => <TraceDetails {...{ block, t, view }} open={open && ancestorOpen} />}
  </TraceDisclosure>;
}

export function TraceGroup({ blocks, t, scope, locale, dark, theme, expanded, expandActivity, expansion, rowPrefix }) {
  const first = blocks[0];
  const anchor = rowPrefix && traceOnly(first) ? first.id : undefined;
  const grouped = blocks.length > 1;
  const tools = blocks.filter(block => block.tool).length;
  const running = blocks.some(block => block.running || block.streaming);
  const label = tools && running ? t("running") : tools ? traceActionCount(tools, locale) : t("reasoning");
  const view = { scope: first.conversation ? { ...scope, conversation: first.conversation } : scope, locale, dark, theme };
  const initialOpen = blocks.map(block => expansion?.get(block.id)).find(value => value !== undefined) ??
    Boolean(grouped && expandActivity || expanded && blocks.some(block => block.reasoning));
  return <article className="message" id={anchor && rowPrefix + anchor}
    data-transcript-row={anchor} data-trace-rows={anchor && blocks.filter(traceOnly).map(block => block.id).join(" ")}>
    <TraceDisclosure className={grouped ? "trace-group" : ""} title={grouped
      ? <span className="trace-caption"><span className="trace-title">{label}</span></span>
      : traceTitle(first, t)}
      data-trace-step={grouped ? undefined : first.id} initialOpen={initialOpen}
      onOpenChange={(open) => { if (expansion) for (const block of blocks) expansion.set(block.id, open); }}>
      {(open) => grouped ? <div className="trace-group-steps">
        {blocks.map((block) => block.tool || block.compaction
          ? <Trace key={block.id} className="trace-step" data-trace-step={block.id} ancestorOpen={open} {...{ block, t, view }} />
          : <p className="trace-reasoning" dir="auto" data-trace-step={block.id} key={block.id}>{block.reasoning}</p>)}
      </div> : <TraceDetails block={first} {...{ open, t, view }} />}
    </TraceDisclosure>
  </article>;
}
