import { useEffect, useMemo, useRef, useState } from "react";
import { useScrollPagination } from "./useScrollPagination.js";
import { ChatAvatar } from "./ChatAvatar.jsx";
import { ActionMenu } from "./ActionMenu.jsx";
import { send } from "./api.js";
import { ArchiveImport } from "./ArchiveImport.jsx";
import { DisclosureChevron, Icon, IconButton } from "./ui.jsx";

function PresetLabel({ name, suffix }) {
  return <>
    <span className="choice-label" dir="auto">{name}</span>
    {suffix && <bdi className="preset-suffix" dir="ltr"> · {suffix}</bdi>}
  </>;
}

function PresetChoices({ workspace, t, open, busy, suffixes }) {
  return <div className="room-list preset-list">
    {workspace.presets.map((item) => {
      const name = item.name || t("preset");
      const suffix = suffixes.get(item.id);
      const title = suffix ? name + " · " + suffix : name;
      return <button type="button" className="room-select" key={item.id} title={title}
        aria-current={item.id === workspace.preset ? "true" : undefined} disabled={busy}
        onClick={() => open(item.id)}>
        <Icon name={item.ensemble ? "forum" : "chat_bubble"} />
        <PresetLabel name={name} suffix={suffix} />
        {item.id === workspace.preset && <Icon name="check" />}
      </button>;
    })}
  </div>;
}

function LibraryActions({ presets, chatLabel, createPreset, startConversation, t, busy, chatLocked, run, notify }) {
  const createLabel = t("create_preset");
  return <footer className="preset-actions library-footer" data-presets={presets}>
    <div className="library-import-slot" inert={!presets} data-visible={presets}>
      <div><ArchiveImport notify={notify} t={t} disabled={busy} run={run} visible={presets} /></div>
    </div>
    <button className="filled create-preset-fab" type="button" disabled={busy || !presets && chatLocked}
      aria-label={presets ? createLabel : chatLabel} onClick={presets ? createPreset : startConversation}>
      <Icon name="add" />
      <span className="library-action-labels" aria-hidden="true">
        <span data-current={presets}>{createLabel}</span>
        <span data-current={!presets}>{chatLabel}</span>
      </span>
    </button>
  </footer>;
}

export function Sidebar({ workspace, t, visible, compact, close, select, createPreset, startConversation, roomActions, busy, switchBusy = busy, setupPending, presetsOnly, run, notify }) {
  const [filter, setFilter] = useState("");
  const [limit, setLimit] = useState(40);
  const [choosingPreset, setChoosing] = useState(false);
  const choosing = presetsOnly || choosingPreset;
  const suffixes = useMemo(() => {
    const groups = Map.groupBy(workspace.presets, item => item.name || t("preset"));
    const result = new Map();
    for (const items of groups.values()) {
      if (items.length < 2) continue;
      let length = 8;
      while (length < 36 && new Set(items.map(item => item.id.slice(0, length))).size < items.length)
        length += 4;
      for (const item of items) result.set(item.id, item.id.slice(0, length));
    }
    return result;
  }, [workspace.presets, t]);
  const presetName = (workspace.preset && workspace.config.name) || t("choose_preset");
  const suffix = suffixes.get(workspace.preset);
  const presetTitle = suffix ? presetName + " · " + suffix : presetName;
  const [matches, setMatches] = useState(null);
  const query = filter.trim();
  useEffect(() => {
    if (!query || !workspace.preset) return;
    const controller = new AbortController();
    const preset = workspace.preset;
    const timer = setTimeout(() => {
      send("search_chats", { preset, query }, controller.signal).then(
        ({ items }) => setMatches({ preset, query, items }),
        () => { if (!controller.signal.aborted) setMatches({ preset, query, failed: true, items: [] }); },
      );
    }, 220);
    return () => { clearTimeout(timer); controller.abort(); };
  }, [workspace.preset, workspace.chats, query]);
  const currentMatches = matches?.preset === workspace.preset && matches.query === query ? matches : null;
  const rooms = query ? currentMatches?.items || [] : workspace.chats;
  const viewport = useRef(null);
  const content = useRef(null);
  useScrollPagination({ viewport, content, cursor: !choosing && (!compact || visible) && rooms.length > limit && limit,
    load: () => setLimit(limit + 40) });
  useEffect(() => { setLimit(40); }, [workspace.preset, filter]);
  function switchPreset(id) {
    setChoosing(false);
    select("home", { preset: id, switch_from: workspace.preset });
    if (compact) close();
  }
  function roomOp(item) {
    if (presetsOnly) return;
    select("select_chat", { preset: workspace.preset, id: item.id });
    if (compact) close();
  }
  return <aside className={visible ? "sidebar visible" : "sidebar"} id="library" inert={compact && !visible} aria-label={t("conversations")}>
    <header className="sidebar-header">
      <span className="wordmark">
        <svg className="app-mark" viewBox="36 53 168 168" aria-hidden="true" focusable="false">
          <path fill="none" stroke="currentColor" strokeWidth="18.6640" strokeLinecap="round"
            d="M 151.5055 151.7502 A 49.2035 49.2035 0 1 1 104.2498 104.4945" />
          <path fill="currentColor"
            d="M 116.3807 61.4155 C 127.0956 84.6190 126.4507 116.3988 115.2093 139.4840 C 138.9936 128.1135 171.0850 128.9733 195.2666 139.7207 C 184.4226 114.9375 182.9722 86.1128 195.6216 61.5230 C 171.2033 74.4307 141.1747 72.2053 116.3807 61.4155 Z" />
        </svg>
        <span>MiniRP</span>
      </span>
      <IconButton icon="close" className="mobile-only drawer-close" label={t("close")} onClick={close} />
    </header>
    <div className="sidebar-body" ref={viewport}>
      <div className="row sidebar-heading">
        {presetsOnly ? <h2 id="preset-list-title" tabIndex={-1}>{t("choose_preset")}</h2> : <button id="preset-select" type="button" className="preset-select text-button" title={choosing ? undefined : presetTitle}
          aria-expanded={choosing} aria-controls="sidebar-preset-choices" disabled={switchBusy}
          onClick={() => setChoosing(!choosing)}>
          <PresetLabel name={choosing ? t("choose_preset") : presetName} suffix={choosing ? null : suffix} />
          <DisclosureChevron />
        </button>}
      </div>
      <div id="sidebar-preset-choices" className="sidebar-preset-choices" data-open={choosing} inert={!choosing}>
        <div><PresetChoices suffixes={suffixes} workspace={workspace} t={t} open={switchPreset} busy={switchBusy} /></div>
      </div>
      {workspace.preset && !choosing && <>
        <div className="row sidebar-heading">
          <h2>{t("conversations")}</h2>
        </div>
        <div className="library-search">
          <Icon name="search" />
          <input placeholder={t("search_chats")} aria-label={t("search_chats")} type="search" maxLength={256} value={filter} onChange={(event) => setFilter(event.target.value)} />
        </div>
        {query && !currentMatches && <p role="status">{t("running")}</p>}
        {currentMatches?.failed && <p role="alert">{t("chat_search_failed")}</p>}
        <nav className="room-list" aria-label={t("conversations")} ref={content}>
          {rooms.slice(0, limit).map((item) => {
            const name = item.name || t(item.ensemble ? "new_room" : "new_chat");
            const title = item.untitled_branch ? t("branch_title", name) : name;
            return <div key={item.id} className="room-row" data-current={item.id === workspace.chat}>
              <button className="room-select" type="button" title={title}
                aria-current={item.id === workspace.chat ? "page" : undefined} disabled={busy} onClick={() => roomOp(item)}>
                <ChatAvatar preset={workspace.preset} chat={item.id} name={name}
                  avatar={item.id === workspace.chat ? workspace.avatar : item.avatar} />
                <span className="choice-label" dir="auto">{title}</span>
              </button>
              <ActionMenu label={t("more_options") + " · " + title} disabled={busy} groups={roomActions(item)} />
            </div>;
          })}
        </nav>
      </>}
    </div>
    <LibraryActions notify={notify} presets={choosing || !workspace.preset} chatLabel={t(workspace.config.chat_mode === "ensemble" ? "new_room" : "new_chat")}
      chatLocked={setupPending || workspace.presetUpgrade} {...{ t, run, createPreset, startConversation, busy }} />
  </aside>;
}
