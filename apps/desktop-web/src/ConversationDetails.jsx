import { LoadingStatus } from "./LoadingStatus.jsx";
import { createContext, useContext, useEffect, useState } from "react";
import { request } from "./api.js";
import { detailsPath, formatDetails } from "./conversation-details.js";
import { dateFormatter } from "./date-format.js";
import { IconButton, Modal, Surface } from "./ui.jsx";
import "./conversation-details.css";

// A single dialog sits above the transcript, including when the transcript is
// itself a modal. Closing it leaves the parent page and its scroll anchor intact.
export const DetailsContext = createContext(null);

export function useConversationDetails(enabled, setProfessionalMode, locale, t) {
  const [target, open] = useState(null);
  useEffect(() => { if (!enabled) open(null); }, [enabled]);
  const detailsDialog = enabled && <Surface>{target && <ConversationDetails key={detailsPath(target)}
    {...{ target, setProfessionalMode, t, locale }} close={() => open(null)} />}</Surface>;
  return { openDetails: enabled ? open : null, detailsDialog };
}

export function DetailsButton({ scope, block, sentAt, t, beforeOpen }) {
  const open = useContext(DetailsContext);
  if (!open) return null;
  return <IconButton icon="info" label={t(block ? "reply_details" : "conversation_details")}
    aria-haspopup="dialog" onClick={() => {
      beforeOpen?.();
      open(block ? { ...scope, block, sentAt } : scope);
    }} />;
}

function ContextUsage({ data, formatted: { used, capacity, ratio, percent }, t }) {
  if (!used && !capacity) return null;
  return <section className="usage-context">
    {ratio !== null && <div className="usage-dial" role="meter" aria-label={t("details_context")}
      aria-valuemin={0} aria-valuemax={data.context_window} aria-valuenow={Math.min(data.context_tokens, data.context_window)}
      aria-valuetext={percent}>
      <svg viewBox="0 0 88 88" aria-hidden="true">
        <circle cx="44" cy="44" r="38" />
        {ratio > 0 && <circle className="usage-arc" cx="44" cy="44" r="38" pathLength="1"
          strokeDasharray="1" strokeDashoffset={1 - Math.min(ratio, 1)} />}
      </svg>
      <bdi>{percent}</bdi>
    </div>}
    <div>
      <h3>{t(capacity ? "details_context" : "details_last_input")}</h3>
      <div className="usage-window" dir="ltr">
        {used && <strong>{used}</strong>}
        {used && capacity && " / "}{capacity}
      </div>
      {used && capacity && <span>{t("details_last_input")}</span>}
      {used && data.estimated && <span className="usage-estimate">{t("details_estimated")}</span>}
    </div>
  </section>;
}

function DetailsContent({ target, data, t, locale }) {
  const formatted = formatDetails(data, locale, Boolean(target.block));
  const { tokens, total, rows } = formatted;
  const stamp = target.sentAt > 0 && new Date(target.sentAt);
  return <div className="usage-report">
    {stamp && Number.isFinite(stamp.valueOf()) && <time dateTime={stamp.toISOString()} dir="auto">
      {dateFormatter(locale, "stamp").format(stamp)}
    </time>}
    {tokens.length > 0 ? <section className="usage-tokens">
      <div className="usage-total"><h3>{t("details_tokens")}</h3>{total && <strong>{total}</strong>}</div>
      <dl>{tokens.map(([label, value, sublabel, subset]) => <div key={label}>
        <dt>{t(label)}</dt>
        <dd>{value || "—"}</dd>
        {subset && <><dt>{t(sublabel)}</dt><dd>{subset}</dd></>}
      </div>)}</dl>
      {data.partial && <p>{t("details_partial")}</p>}
    </section> : <p className="usage-unavailable">{t("details_unavailable")}</p>}
    <ContextUsage {...{ data, formatted, t }} />
    {rows.length > 0 && <dl className="usage-rows">{rows.map(([label, value]) => <div key={label}>
      <dt>{t(label)}</dt><dd><bdi>{value}</bdi></dd>
    </div>)}</dl>}
  </div>;
}

function ConversationDetails({ target, setProfessionalMode, t, locale, close }) {
  const [data, setData] = useState(null);
  const [failed, setFailed] = useState(false);
  const [attempt, retry] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setFailed(false);
    request(detailsPath(target), undefined, controller.signal).then(result => {
      if (!Number.isSafeInteger(result?.messages) || result.error) throw new Error();
      if (!controller.signal.aborted) setData(result);
    }).catch(error => {
      if (controller.signal.aborted) return;
      if (error.status === 403) setProfessionalMode(false);
      else setFailed(true);
    });
    return () => controller.abort();
  }, [target, attempt, setProfessionalMode]);

  const title = t(target.block ? "reply_details" : "conversation_details");
  return <Modal className="usage-dialog" title={title} close={close} dismissOnBackdrop t={t}>
    {failed ? <div className="usage-error" role="alert">
      <p>{t("details_load_failed")}</p>
      <button type="button" className="text-button" onClick={() => retry(attempt + 1)}>{t("retry")}</button>
    </div> : data ? <DetailsContent {...{ target, data, t, locale }} /> : <LoadingStatus title={t("running")} />}
  </Modal>;
}
