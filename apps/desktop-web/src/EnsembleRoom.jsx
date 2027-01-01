import { LoadingStatus } from "./LoadingStatus.jsx";
import { useEffect, useId, useMemo, useRef, useState } from "react";
import { archivedChatPage, assetUrl, send } from "./api.js";
import { MessageBlock, TraceGroup, Transcript } from "./Conversation.jsx";
import { ChatAvatar, ProfileAvatar } from "./ChatAvatar.jsx";
import { DetailsButton } from "./ConversationDetails.jsx";
import { groupTraceRows } from "./trace-groups.js";
import { SubagentActivity, SubagentButton } from "./SubagentActivity.jsx";
import { subagentSummary, traceHistory, traceRows } from "./subagent-traces.js";
import { graphemes, localizedListFormatter } from "./locale-format.js";
import { DialogFooter, Icon, IconButton, Modal, Surface, useScrollEdgeFade } from "./ui.jsx";
import "./EnsembleRoom.css";

export function ThinkingAvatar({ person, id, preset }) {
  const source = id && preset ? assetUrl("minirp://assets/minirp.attachments/" + id, { preset },
    { mode: "avatar", participant: person.participant, inline: "1" }) : null;
  return <ProfileAvatar className="room-thinking-avatar" name={person.speaker} source={source}>
    {person.participant === "EnvAgent" ? <Icon name="language" /> : null}
  </ProfileAvatar>;
}

function truncateName(name) {
  const glyphs = graphemes(name);
  return glyphs.length > 18 ? glyphs.slice(0, 17).join("") + "…" : name;
}

function AvatarStack({ people, avatars, preset }) {
  return <span className="room-thinking-avatars" aria-hidden="true">
    {people.map(person => <ThinkingAvatar key={person.participant + "/" + (avatars[person.participant]?.id || "")}
      person={person} id={avatars[person.participant]?.id} preset={preset} />)}
  </span>;
}

export function RoomThinking({ people, cast = [], avatars = {}, preset, locale, open, showIdle = false, t }) {
  const formatter = useMemo(() => localizedListFormatter(locale, { type: "unit", style: "short" }), [locale]);
  const order = new Map(cast.map(({ id }, index) => [id, index]));
  const members = Array.from(new Map(people.map(person => [person.participant, person])).values());
  const shown = members.toSorted((a, b) => (order.get(a.participant) ?? cast.length) -
    (order.get(b.participant) ?? cast.length)).slice(0, 3);
  if (!shown.length && !showIdle) return null;
  const visibleNames = shown.map(({ participant, speaker }) =>
    "\u2068" + truncateName(participant === "EnvAgent" ? t("world") : speaker) + "\u2069");
  const names = /^(zh|ja)(-|$)/i.test(locale) ? visibleNames.join("、") : formatter.format(visibleNames);
  const label = t(!shown.length ? "room_character_activity" : members.length === 1 ?
    (shown[0].participant === "EnvAgent" ? "room_story_advancing" : "ensemble_member_thinking") :
    members.length > shown.length ? "ensemble_members_thinking_more" : "ensemble_members_thinking", names);
  const Bubble = open ? "button" : "div";
  return <div className="room-thinking" aria-live="polite">
    <Bubble className="room-thinking-bubble" {...(open ? { type: "button", onClick: open, "aria-haspopup": "dialog" } : {})}>
      <span className="room-thinking-leading">
        {shown.length ? <AvatarStack people={shown} {...{ avatars, preset }} /> : <Icon name="groups" />}
      </span>
      <span className="room-thinking-label" dir="auto" title={label}>{label}</span>
      {open && <span className="room-thinking-arrow"><Icon name="expand_less" /></span>}
    </Bubble>
  </div>;
}

export function RoomNetworkRecovery({ state, retry, leave, roomPaused = Boolean(leave), t }) {
  const fullScreen = Boolean(leave);
  const reconnecting = state === "retrying";
  const panel = <section className="room-network-content" aria-live="polite">
    {reconnecting ? <LoadingStatus title={t("room_network_title")} compact={!fullScreen}
      subtitle={<p>{t(roomPaused ? "room_network_paused" : "chat_network_waiting")}</p>} />
      : <>{fullScreen && <span className="room-network-icon"><Icon name="language" /></span>}
      <h2>{t("room_network_title")}</h2>
      <p>{t(roomPaused ? "room_network_paused" : "chat_network_waiting")}</p></>}
    <button className="filled" type="button" onClick={retry} disabled={reconnecting}>
      {t(reconnecting ? "room_network_reconnecting" : "room_network_retry")}
    </button>
    {fullScreen && <button className="text-button" type="button" onClick={leave}>{t("room_network_leave")}</button>}
  </section>;
  return fullScreen
    ? <Modal close={leave} title={t("room_network_title")} heading={false} className="room-network-page" t={t}>{panel}</Modal>
    : <div className="room-network-card">{panel}</div>;
}

export function RoomActivityDialog({ cast, avatars = {}, preset, scenes, activity, debug, close, t }) {
  const active = new Map(Object.values(activity).flatMap(Object.values).map(person => [person.participant, person.conversation]));
  const sceneNames = new Map(scenes.map(scene => [scene.id, scene.name]));
  const direct = new Map(scenes.filter(scene => scene.private_participant).map(scene => [scene.private_participant, scene.id]));
  return <Modal title={t("room_character_activity")} close={close} t={t} className="room-activity-dialog">
    {cast.length === 0 && !active.has("EnvAgent") ? <p>{t("ensemble_no_trace")}</p> : <ul className="ensemble-contact-list">
      {active.has("EnvAgent") && <li className="room-activity-person">
        <ThinkingAvatar person={{ participant: "EnvAgent", speaker: t("world") }} />
        <div><strong>{t("world")}</strong><small>{t("room_story_advancing")}</small></div>
      </li>}
      {cast.map(person => <li key={person.id} className="room-activity-person">
        <ThinkingAvatar person={{ participant: person.id, speaker: person.name }} id={avatars[person.id]?.id} preset={preset} />
        <div>
          <strong dir="auto">{person.name}</strong>
          {active.has(person.id) && <small dir="auto">{sceneNames.get(active.get(person.id)) || t("running")}</small>}
        </div>
        {debug && direct.has(person.id) && <IconButton icon="build" label={t("room_debug_character", person.name)}
          onClick={() => debug(direct.get(person.id))} />}
      </li>)}
    </ul>}
  </Modal>;
}

function RoomConversationItem({ chat, scene, name, members, preset, avatars, disabled, open, present, t }) {
  const shown = members.slice(0, 3);
  return <li>
    <button type="button" className="room-select ensemble-scene" disabled={disabled} onClick={open}>
      <ChatAvatar {...{ preset, chat, name }} conversation={scene.id} avatar={scene.avatar} />
      <span className="ensemble-scene-text">
        <strong><bdi>{name}</bdi></strong>
        {shown.length > 0 && <span className="room-member-line">
          <AvatarStack people={shown} {...{ avatars, preset }} />
          <small dir="auto" title={members.map(person => person.speaker).join(" · ")}>
            {shown.map(person => truncateName(person.speaker)).join(" · ")}{members.length > shown.length && " · +" + (members.length - shown.length)}
          </small>
        </span>}
        {present && <small className="ensemble-present">{t("ensemble_present_here")}</small>}
      </span>
      <span className="directional"><Icon name="chevron_right" /></span>
    </button>
  </li>;
}

export function EnsembleOverview({ chat, scenes, groups = [], cast = [], avatars = {}, preset, open, disabled, t }) {
  const viewport = useRef(null);
  useScrollEdgeFade(viewport, "vertical");
  const publicScenes = scenes.filter(scene => !scene.private_participant);
  const groupIds = new Set(groups.map(group => group.id));
  const castById = new Map(cast.map(person => [person.id, person.name]));
  const buckets = groups.map(group => ({ ...group, scenes: publicScenes.filter(scene => scene.group === group.id) }));
  buckets.push({ id: "", scenes: publicScenes.filter(scene => !groupIds.has(scene.group)) });
  return <section ref={viewport} className="ensemble-overview scroll-fade-y" data-private="false" aria-label={t("conversations")}>
    {buckets.filter(group => group.scenes.length > 0).map(group => <div key={group.id} className="ensemble-group">
      {group.id !== "default" && group.name && <h2 dir="auto">{group.name}</h2>}
      <ul className="ensemble-scene-list">{group.scenes.map(scene => {
        const members = scene.present_member_ids?.length
          ? scene.present_member_ids.flatMap(id => castById.has(id) ? [{ participant: id, speaker: castById.get(id) }] : [])
          : (scene.present_members || scene.members || []).map((name, index) =>
            ({ participant: cast.find(person => person.name === name)?.id || "member-" + index, speaker: name }));
        return <RoomConversationItem key={scene.id} {...{ chat, scene }} name={scene.name || t("chat")} members={members}
          present={scene.singleThreaded && scene.player_joined} {...{ preset, avatars, disabled, t }} open={() => open(scene.id)} />;
      })}</ul>
    </div>)}
  </section>;
}

export function PresenceNoteDialog({ scene, submit, close, t }) {
  const form = useId();
  const [note, setNote] = useState("");
  const [saving, setSaving] = useState(false);
  const label = t(scene.player_joined ? "ensemble_leave_chat" : "ensemble_join_chat");
  async function commit(event) {
    event.preventDefault();
    setSaving(true);
    try { if (await submit(!scene.player_joined, note)) close(); }
    finally { setSaving(false); }
  }
  return <Modal title={label} close={close} closeDisabled={saving} className="ensemble-presence-dialog" t={t}>
      <form id={form} className="ensemble-presence-form" onSubmit={commit}>
        <label>{t("ensemble_presence_note")}<textarea value={note} onChange={event => setNote(event.target.value)}
          dir="auto" rows={4} maxLength={16000} disabled={saving} /></label>
        <DialogFooter>
          <button type="button" className="text-button" onClick={close} disabled={saving}>{t("cancel")}</button>
          <button type="submit" className="filled" form={form} disabled={saving}>{label}</button>
        </DialogFooter>
      </form>
    </Modal>;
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
  if (!page) return <LoadingStatus title={t("running")} className="ensemble-trace-loading" />;
  return <div className="ensemble-trace-empty" role="status">
    <p>{t(page.failed ? "connection_failed" : empty)}</p>
    {page?.failed && <button type="button" className="text-button" onClick={retry}>{t("retry")}</button>}
  </div>;
}

function ArchivedTranscript({ chat, close, preset, room, locale, t, dark, theme, onError }) {
  const scope = useMemo(() => ({ preset, room, conversation: chat.id, agent: "chat" }), [preset, room, chat.id]);
  const detailsScope = useMemo(() => ({ ...scope, agent: "archive" }), [scope]);
  const [page, retry] = useArchivePage(scope, locale);
  const [additional, setAdditional] = useState(null);
  const history = additional?.initial === page ? additional
    : { initial: page, before: page?.before, pages: [], ruler: page?.ruler };
  function addHistory(_pane, _version, before, older) {
    if (before === history.before) setAdditional({ ...history, before: older.before,
      pages: older.blocks.length ? [older.blocks, ...history.pages] : history.pages });
  }
  return <Modal title={chat.name || t("chat")} back={close} close={close} t={t} wide className="ensemble-archive-transcript"
    actions={<DetailsButton scope={detailsScope} t={t} />}>
    {page?.blocks?.length || page?.before
      ? <Transcript key={chat.id + ":" + locale} blocks={traceRows(page.blocks, "")} contextKey={chat.id} history={traceHistory(history, "")}
        pane="archive" addHistory={addHistory} onHistoryError={onError} loadPage={archivedChatPage}
        {...{ scope, detailsScope, locale, t, dark, theme }} />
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
          <ChatAvatar preset={preset} chat={room} conversation={chat.id} avatar={chat.avatar} name={chat.name || t("chat")} />
          <bdi className="choice-label">{chat.name || t("chat")}</bdi>
          <span className="directional"><Icon name="chevron_right" /></span>
        </button>
      </li>)}
    </ul> : <ArchiveStatus {...{ page, retry, t }} empty="ensemble_no_archived_chats" />}
    <Surface>{selected && <ArchivedTranscript chat={selected} close={() => setSelected(null)}
      {...{ preset, room, locale, t, ...view }} />}</Surface>
  </Modal>;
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
  const traceScope = { ...scope, conversation: "" };
  const detailsScope = { preset, room, agent: "member", participant };
  const children = useMemo(() => blocks ? subagentSummary(blocks).count : 0, [blocks]);
  return <Modal title={t("ensemble_member_trace")} close={close} t={t} wide className="ensemble-trace-modal"
    actions={<>
      <DetailsButton scope={detailsScope} t={t} />
      {blocks && <SubagentButton count={children} hideWhenEmpty t={t} onClick={() => setShowSubagents(true)} />}
    </>}>
    {error
      ? <div className="ensemble-trace-empty" role="status">
        <p>{t("ensemble_trace_load_failed")}</p>
        <button className="text-button" type="button" onClick={() => setRetry(retry + 1)}>{t("retry")}</button>
      </div>
      : !blocks ? <LoadingStatus title={t("running")} className="ensemble-trace-loading" />
        : blocks.length === 0 ? <p className="ensemble-trace-empty" role="status">{t("ensemble_no_trace")}</p> : null}
    {parentRows?.length > 0 && <div className="ensemble-trace-list">
      {groupTraceRows(parentRows).map(({ id, trace, row, suppressTrace }) => <section key={id}>
        {trace ? <TraceGroup blocks={trace} scope={traceScope} expandActivity {...{ locale, dark, theme, expanded, t }} />
          : <MessageBlock block={row} suppressTrace={suppressTrace} scope={traceScope}
          {...{ locale, dark, theme, expanded, t }} nested />}
      </section>)}
    </div>}
    <Surface>{showSubagents && blocks && <SubagentActivity blocks={blocks} close={() => setShowSubagents(false)}
      scope={traceScope} {...{ detailsScope, locale, dark, theme, t }} />}</Surface>
  </Modal>;
}
