import { useEffect, useLayoutEffect, useMemo, useState } from "react";
import { send } from "./api.js";
import { applyAccent } from "./theme.js";
import { Icon } from "./ui.jsx";
import { LoadingStatus, useReducedMotion } from "./LoadingStatus.jsx";
import { LoadingDialog } from "./LoadingDialog.jsx";

function LoadingCaption({ text, messages, reducedMotion }) {
  const graphemes = useMemo(() => typeof Intl.Segmenter === "function"
    ? Array.from(new Intl.Segmenter(document.documentElement.lang || undefined, { granularity: "grapheme" }).segment(text), (item) => item.segment)
    : Array.from(text), [text]);
  const length = graphemes.length;
  const [count, setCount] = useState(0);
  useEffect(() => {
    if (reducedMotion) return;
    const start = performance.now();
    const duration = Math.min(1280, Math.max(280, length * 31));
    const timer = setInterval(() => {
      const shown = Math.min(length, Math.ceil((performance.now() - start) * length / duration));
      setCount(shown);
      if (shown === length) clearInterval(timer);
    }, 28);
    return () => clearInterval(timer);
  }, [length, reducedMotion]);
  const shown = reducedMotion ? length : count;
  return <p className="loading-copy" dir="auto">
    {messages.map(message => <span key={message} className="loading-copy-spacer" aria-hidden="true">{message}</span>)}
    <span className="sr-only">{text}</span>
    <span className="loading-text" data-typing={shown < length} aria-hidden="true">{graphemes.slice(0, shown).join("")}</span>
  </p>;
}

export function StorageMigration({ migration, connected, t, dark, locale }) {
  const [retrying, setRetrying] = useState(false);
  const [error, setError] = useState("");
  useLayoutEffect(() => { applyAccent("", dark); }, [dark]);
  const failed = migration?.failed > 0;
  const progress = migration?.total > 0 ? migration.completed / migration.total : null;
  const status = failed ? t("storage_migration_failed") : migration ? t("storage_migration_title") : t("running");
  async function retry() {
    setRetrying(true);
    setError("");
    try { await send("retry_storage_migration"); }
    catch (error) { setError(error.message); }
    finally { setRetrying(false); }
  }
  return <main className="storage-startup" data-migration={Boolean(migration)}>
    <section className="room-loading">
      {failed ? <div className="loading-status">
        <span className="loading-failure-icon"><Icon name="info" /></span>
        <h1 className="loading-status-title" aria-live="polite">{status}</h1>
      </div> : <LoadingStatus title={status} progress={progress} locale={locale}
        subtitle={migration && !connected ? <p>{t("reconnect_host")}</p> : undefined} />}
      {failed && <button className="filled" type="button" disabled={!connected || retrying} onClick={retry}>
        <Icon name="refresh" />{t("retry")}
      </button>}
      {failed && !connected ? <p role="status">{t("reconnect_host")}</p> : failed && error && <p role="alert">{error}</p>}
    </section>
  </main>;
}

export function RoomLoading({ loading, stop, t, locale }) {
  const [index, setIndex] = useState(0);
  const reducedMotion = useReducedMotion();
  const { messages, progress } = loading;
  const message = messages.length ? messages[index % messages.length] : undefined;
  const status = t(loading.creating ? "creating_room" : "opening_room");
  useEffect(() => {
    if (messages.length < 2) return;
    const timer = setInterval(() => setIndex((current) => (current + 1) % messages.length), 3000);
    return () => clearInterval(timer);
  }, [messages.length]);

  return <LoadingDialog title={status} progress={progress} className="room-loading-modal" t={t} locale={locale}
    subtitle={message ? <LoadingCaption text={message} messages={messages} reducedMotion={reducedMotion} key={message} /> : undefined}
    actionLabel={t("stop")} onAction={stop} />;
}
