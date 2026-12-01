import { useEffect, useMemo, useState } from "react";
import { archivedChatPage, send } from "./api.js";
import { MessageBlock, Transcript } from "./Conversation.jsx";
import { SubagentActivity, SubagentButton } from "./SubagentActivity.jsx";
import { subagentSummary, traceHistory, traceRows } from "./subagent-traces.js";
import { Icon, Modal, Surface } from "./ui.jsx";
import "./EnsembleRoom.css";

export function PrivateMessagesFab({ disabled, privateList, open, t }) {
  const label = t(privateList ? "ensemble_group_chats" : "ensemble_private_messages");
  return <button className="room-private-fab" type="button" disabled={disabled}
    onClick={open} aria-label={label} data-private={privateList}>
    {[false, true].map((groupAction) => (
      <span key={String(groupAction)} className="room-private-fab-action"
        data-visible={privateList === groupAction} aria-hidden="true">
        <Icon name={groupAction ? "groups" : "chat_bubble"} />
        <span>{t(groupAction ? "ensemble_group_chats" : "ensemble_private_messages")}</span>
      </span>
    ))}
  </button>;
}

export function RoomThinking({ people, t }) {
  return <div className="room-thinking" role="status" aria-live="polite">
    {people.length > 0 && <ul>
      {people.map(({ participant, speaker }) => <li key={participant} dir="auto">
        <span className="room-thinking-dot" aria-hidden="true" />
        {t("ensemble_member_thinking", "\u2068" + speaker + "\u2069")}
      </li>)}
    </ul>}
  </div>;
}

function RoomConversationItem({ name, members, icon, disabled, busy, open, children }) {
  return <li>
    <button type="button" className="room-select ensemble-scene" disabled={disabled} aria-busy={busy || undefined} onClick={open}>
      <span className="ensemble-scene-icon"><Icon name={icon} /></span>
      <span className="ensemble-scene-text">
        <strong><bdi>{name}</bdi></strong>
        {members?.length > 0 && <small>{members.map((member, index) =>
          <bdi key={index}>{index > 0 && <span aria-hidden="true"> · </span>}{member}</bdi>)}</small>}
      </span>
      <span className="directional"><Icon name="chevron_right" /></span>
    </button>
    {children}
  </li>;
}

export function EnsembleOverview({ scenes, activity, people, privateList, inStory, open, openPrivate, disabled, t }) {
  const [opening, setOpening] = useState("");
  async function choose(id) {
    setOpening(id);
    try { await openPrivate(id); } finally { setOpening(""); }
  }
  return <div className="ensemble-list-switch">
    {[false, true].map((privatePanel) => <section key={String(privatePanel)}
      className="ensemble-overview" data-private={privatePanel} inert={privateList !== privatePanel}
      aria-label={t(privatePanel ? "ensemble_private_messages" : "conversations")}>
      {privatePanel && !inStory && <OutOfStoryNotice t={t} />}
      <ul className="ensemble-scene-list">
        {privatePanel ? people.map(person => <RoomConversationItem key={person.id} icon="chat_bubble"
          name={person.name || t("chat")} disabled={disabled || Boolean(opening)} busy={opening === person.id}
          open={() => choose(person.id)} />)
          : scenes.map(scene => <RoomConversationItem key={scene.id} icon="chat_bubble" name={scene.name || t("chat")}
            members={scene.members} disabled={disabled} open={() => open(scene.id)}>
            <RoomThinking people={Object.values(activity[scene.id] || {})} t={t} />
          </RoomConversationItem>)}
      </ul>
    </section>)}
  </div>;
}

function useArchivePage(scope, locale) {
  const [result, setResult] = useState(null);
  const [attempt, retry] = useState(0);
  useEffect(() => {
    const controller = new AbortController();
    setResult(null);
    archivedChatPage(scope, null, locale, controller.signal).then(page => {
      if (!controller.signal.aborted) setResult(page);
    }).catch(() => {
      if (!controller.signal.aborted) setResult({ failed: true });
    });
    return () => controller.abort();
  }, [scope, locale, attempt]);
  return [result, () => retry(attempt + 1)];
}

function ArchiveStatus({ page, retry, empty, t }) {
  return <div className="ensemble-trace-empty" role="status">
    <p>{t(!page ? "running" : page.failed ? "connection_failed" : empty)}</p>
    {page?.failed && <button type="button" className="text-button" onClick={retry}>{t("retry")}</button>}
  </div>;
}

function ArchivedTranscript({ chat, close, preset, room, locale, t, dark, theme, onError }) {
  const scope = useMemo(() => ({ preset, room, conversation: chat.id, agent: "chat" }), [preset, room, chat.id]);
  const [page, retry] = useArchivePage(scope, locale);
  const [additional, setAdditional] = useState(null);
  const history = additional?.initial === page ? additional
    : { initial: page, before: page?.before, pages: [], ruler: page?.ruler };
  function addHistory(_pane, _version, before, older) {
    if (before === history.before) setAdditional({ ...history, before: older.before,
      pages: older.blocks.length ? [older.blocks, ...history.pages] : history.pages });
  }
  return <Modal title={chat.name || t("chat")} back={close} close={close} t={t} wide className="ensemble-archive-transcript">
    {page?.blocks?.length
      ? <Transcript key={chat.id + ":" + locale} blocks={traceRows(page.blocks, "")} contextKey={chat.id} history={traceHistory(history, "")}
        pane="archive" addHistory={addHistory} onHistoryError={onError} loadPage={archivedChatPage}
        {...{ scope, locale, t, dark, theme }} />
      : <ArchiveStatus {...{ page, retry, t }} empty="ensemble_archive_empty_history" />}
  </Modal>;
}

export function EnsembleArchive({ close, preset, room, locale, t, ...view }) {
  const scope = useMemo(() => ({ preset, room }), [preset, room]);
  const [page, retry] = useArchivePage(scope, locale);
  const [selected, setSelected] = useState(null);
  return <Modal title={t("ensemble_archived_chats")} close={close} t={t}>
    {page?.items?.length ? <ul className="ensemble-contact-list">
      {page.items.map(chat => <li key={chat.id}>
        <button type="button" className="room-select ensemble-contact" onClick={() => setSelected(chat)}>
          <span className="ensemble-scene-icon"><Icon name="archive" /></span>
          <bdi className="choice-label">{chat.name || t("chat")}</bdi>
          <span className="directional"><Icon name="chevron_right" /></span>
        </button>
      </li>)}
    </ul> : <ArchiveStatus {...{ page, retry, t }} empty="ensemble_no_archived_chats" />}
    <Surface>{selected && <ArchivedTranscript chat={selected} close={() => setSelected(null)}
      {...{ preset, room, locale, t, ...view }} />}</Surface>
  </Modal>;
}

export function OutOfStoryNotice({ t }) {
  return <p className="ensemble-ooc">
    <Icon name="info" /><span>{t("ensemble_out_of_story")}</span>
  </p>;
}

export function EnsembleTraceDialog({ participant, active, scope, locale, dark, theme, expanded, t, close }) {
  const { preset, room } = scope;
  const [blocks, setBlocks] = useState(null);
  const [error, setError] = useState(false);
  const [retry, setRetry] = useState(0);
  const [showSubagents, setShowSubagents] = useState(false);
  useEffect(() => {
    const controller = new AbortController();
    let timer;
    async function load() {
      try {
        const trace = await send("ensemble_member_trace", { preset, chat: room, participant, locale }, controller.signal);
        if (controller.signal.aborted) return;
        if (!Array.isArray(trace.blocks)) throw new Error();
        setError(false);
        setBlocks(trace.blocks);
        if (active) timer = setTimeout(load, 1500);
      } catch {
        if (!controller.signal.aborted) setError(true);
      }
    }
    setError(false);
    load();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [active, locale, participant, preset, retry, room]);
  const parentRows = blocks && traceRows(blocks, "");
  const children = useMemo(() => blocks ? subagentSummary(blocks).count : 0, [blocks]);
  return <Modal title={t("ensemble_member_trace")} close={close} t={t} wide className="ensemble-trace-modal"
    actions={blocks && <SubagentButton count={children} hideWhenEmpty t={t} onClick={() => setShowSubagents(true)} />}>
    {error
      ? <div className="ensemble-trace-empty" role="status">
        <p>{t("ensemble_trace_load_failed")}</p>
        <button className="text-button" type="button" onClick={() => setRetry(retry + 1)}>{t("retry")}</button>
      </div>
      : !blocks ? <p className="ensemble-trace-empty" role="status">{t("running")}</p>
        : blocks.length === 0 ? <p className="ensemble-trace-empty" role="status">{t("ensemble_no_trace")}</p> : null}
    {parentRows?.length > 0 && <div className="ensemble-trace-list">
      {parentRows.map((block, index) => <section key={block.conversation + ":" + block.id}>
        {block.scene_name && (index === 0 || block.conversation !== parentRows[index - 1].conversation) &&
          <h3 dir="auto" className="ensemble-trace-scene">{block.scene_name}</h3>}
        <MessageBlock block={block} scope={{ ...scope, conversation: block.conversation || scope.conversation }}
          {...{ locale, dark, theme, expanded, t }} nested />
      </section>)}
    </div>}
    <Surface>{showSubagents && blocks && <SubagentActivity blocks={blocks} close={() => setShowSubagents(false)}
      {...{ scope, locale, dark, theme, t }} />}</Surface>
  </Modal>;
}
