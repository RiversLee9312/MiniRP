import { startTransition, useCallback, useEffect, useId, useLayoutEffect, useMemo, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import appIcon from "../../../assets/branding/launcher.png";
import { assetUrl, download, request, send, upload } from "./api.js";
import { loadLanguage, resolveLocale, setDocumentLocale, translator } from "./i18n.js";
import { applyEvents, clearSubmittedDraft, initial, prependHistory } from "./workspace.js";
import { Composer, Transcript } from "./Conversation.jsx";
import { SubagentActivity, SubagentButton } from "./SubagentActivity.jsx";
import { subagentSummary, traceHistory, traceRows } from "./subagent-traces.js";
import { EnsembleArchive, EnsembleOverview, PresenceNoteDialog, EnsembleTraceDialog, RoomActivityDialog, RoomNetworkRecovery, RoomThinking } from "./EnsembleRoom.jsx";
import { CopilotActivity, CopilotHistoryDialog, CopilotPanel, CopilotWindow, surfaceFrameMotion } from "./CopilotWindow.jsx";
import { OpenUi } from "./OpenUi.jsx";
import { ComposerModelPickers, modelAssignmentKey } from "./ModelSettings.jsx";
import { Settings } from "./Settings.jsx";
import { Plugins, pluginAttachmentTypes, pluginAvailableIn } from "./WorkspaceTools.jsx";
import { Confirm, DisclosureChevron, FileChoice, Icon, IconButton, LinearProgress, Modal, Notice, Select, SettingToggle, Surface, TextDialog } from "./ui.jsx";
import { ActionMenu, ToolbarActions } from "./ActionMenu.jsx";
import { RoomLoading } from "./RoomLoading.jsx";
import { WorkspaceBackdrop, useWallpaperContrast } from "./HomeWallpaper.jsx";
import { applyAccent, backgroundAccent } from "./theme.js";
import "./styles.css";

const systemTheme = matchMedia("(prefers-color-scheme: dark)");
const compactLayout = matchMedia("(width < 840px)");
const defaultPreferences = { locale: "", theme: "system_default", thoughts: false, professionalMode: false, readingSpeed: 16 };
const traceUpdates = new Set(["delta", "open_ui_delta", "tool_start", "tool_end", "tool_trace_update", "context_trace"]);
const agentDraftKey = (agent, preset, room, conversation = "") => JSON.stringify([
  agent, preset, agent === "preset" ? "" : room, agent === "chat" ? conversation : "",
]);

function loadPreferences() {
  try { return { ...defaultPreferences, ...JSON.parse(localStorage.getItem("minirp.ui")) }; }
  catch { return defaultPreferences; }
}

function closeSurface(motion, element, anchor) {
  if (motion.current?.closing) return null;
  const opening = motion.current?.animation;
  const reversing = opening?.playState === "running";
  const animation = reversing ? opening : surfaceFrameMotion(element, anchor, false);
  const closing = { animation, closing: true };
  motion.current = closing;
  if (reversing) animation.reverse();
  return closing;
}

function useWorkspace(onError, onLink, modelHelpEvent) {
  const [workspace, setWorkspace] = useState(initial);
  const [connected, setConnected] = useState(false);
  const [surface, setSurface] = useState("");
  const revision = useRef(0);
  useEffect(() => {
    if (!surface) return;
    const report = () => send("agent_foreground", { surface, revision: ++revision.current, visible: !document.hidden }).catch(onError);
    report();
    document.addEventListener("visibilitychange", report);
    return () => document.removeEventListener("visibilitychange", report);
  }, [surface, onError]);
  useEffect(() => {
    const source = new Worker(new URL("./workspace-events.js", import.meta.url), { type: "module" });
    source.onerror = () => setConnected(false);
    source.onmessage = (message) => {
      if (message.data.surface) { setSurface(message.data.surface); return; }
      const { events, restart, connected } = message.data;
      if (!events) { setConnected(connected); return; }
      const apply = () => setWorkspace((current) => applyEvents(
        restart ? { ...initial, historyVersion: current.historyVersion } : current, events));
      if (!restart && events.every((event) => traceUpdates.has(event.kind))) startTransition(apply);
      else apply();
      if (restart) setConnected(connected);
      for (const event of events) {
        if (event.kind === "model_help_delta" || event.kind === "model_help_done") modelHelpEvent(event);
        if (event.kind === "error" || event.kind === "plugin_error") onError(event.message);
        if (event.kind === "copilot_state" && event.notice) onError(event.notice);
        if (event.kind === "player_agent_message") onError(event.sender + "\n" + event.text);
        if (event.kind === "plugin_action") onLink(event.url);
      }
    };
    return () => source.terminate();
  }, [onError, onLink, modelHelpEvent]);
  const addHistory = useCallback((pane, version, before, page) =>
    setWorkspace((current) => prependHistory(current, pane, version, before, page)), []);
  return { workspace, connected, addHistory };
}

function ArchiveImport({ t, disabled, run, visible = true }) {
  const [expanded, setExpanded] = useState(false);
  const [help, setHelp] = useState(false);
  const menuId = useId();
  const frame = useRef(null);
  const trigger = useRef(null);
  const closeMenu = () => {
    setExpanded(false);
    trigger.current?.focus();
  };
  useEffect(() => {
    if (visible) return;
    setExpanded(false);
    setHelp(false);
  }, [visible]);
  useEffect(() => {
    if (!expanded) return;
    function dismissOutside(event) {
      if (!frame.current?.contains(event.target)) setExpanded(false);
    }
    document.addEventListener("pointerdown", dismissOutside);
    return () => document.removeEventListener("pointerdown", dismissOutside);
  }, [expanded]);
  const importFiles = (type, files) => {
    closeMenu();
    return run(() => upload("/api/import/" + type, files));
  };

  return <div className="archive-import" ref={frame} onKeyDown={(event) => {
    if (event.key !== "Escape" || !expanded) return;
    event.preventDefault();
    event.stopPropagation();
    closeMenu();
  }}>
    <button type="button" className="import-fab" disabled={disabled} ref={trigger}
      aria-expanded={expanded} aria-controls={menuId} onClick={() => setExpanded(!expanded)}>
      <Icon name={expanded ? "close" : "download"} />{t("import_menu")}
    </button>
    <div id={menuId} className="import-options" inert={!expanded} data-open={expanded} role="group" aria-label={t("import_menu")}>
      <FileChoice className="import-action" label={t("import_preset")} icon="extension" disabled={disabled}
        accept=".minirp-preset,.preset,.zip" choose={(files) => importFiles("preset", files)} />
      <FileChoice className="import-action" label={t("import_save")} icon="download" disabled={disabled}
        accept=".minirp-save,.save,.zip" choose={(files) => importFiles("save", files)} />
      <button type="button" className="import-action" disabled={disabled} onClick={() => {
        closeMenu();
        setHelp(true);
      }}><Icon name="more_horiz" />{t("import_help")}</button>
    </div>
    <Surface>{help && <Modal title={t("import_help")} close={() => setHelp(false)} t={t}>
      <p>{t("import_preset_detail")}</p>
      <p>{t("import_save_detail")}</p>
    </Modal>}</Surface>
  </div>;
}

function PresetChoices({ workspace, t, open, busy }) {
  return <div className="room-list preset-list">
    {workspace.presets.map((item) => {
      const title = item.name || t("preset");
      return <button type="button" className="room-select" key={item.id} title={title}
        aria-current={item.id === workspace.preset ? "true" : undefined} disabled={busy}
        onClick={() => open(item.id)}>
        <Icon name={item.ensemble ? "auto_awesome" : "chat_bubble"} />
        <span className="choice-label" dir="auto">{title}</span>
        {item.id === workspace.preset && <Icon name="check" />}
      </button>;
    })}
  </div>;
}

function LibraryActions({ presets, chatLabel, createPreset, startConversation, t, busy, setupPending, run }) {
  const createLabel = t("create_preset");
  return <footer className="preset-actions library-footer" data-presets={presets}>
    <div className="library-import-slot" inert={!presets} data-visible={presets}>
      <div><ArchiveImport t={t} disabled={busy} run={run} visible={presets} /></div>
    </div>
    <button className="filled create-preset-fab" type="button" disabled={busy || !presets && setupPending}
      aria-label={presets ? createLabel : chatLabel} onClick={presets ? createPreset : startConversation}>
      <Icon name="add" />
      <span className="library-action-labels" aria-hidden="true">
        <span data-current={presets}>{createLabel}</span>
        <span data-current={!presets}>{chatLabel}</span>
      </span>
    </button>
  </footer>;
}

function Sidebar({ workspace, t, visible, compact, close, select, createPreset, startConversation, roomActions, busy, setupPending, presetsOnly, run }) {
  const [filter, setFilter] = useState("");
  const [limit, setLimit] = useState(40);
  const [choosingPreset, setChoosing] = useState(false);
  const choosing = presetsOnly || choosingPreset;
  const presetTitle = (workspace.preset && workspace.config.name) || t("choose_preset");
  const rooms = useMemo(() => {
    const query = filter.toLocaleLowerCase();
    return query ? workspace.chats.filter((item) => (item.name || t("chat")).toLocaleLowerCase().includes(query)) : workspace.chats;
  }, [workspace.chats, filter, t]);
  useEffect(() => { setLimit(40); }, [workspace.preset, filter]);
  function switchPreset(id) {
    setChoosing(false);
    select("home", { preset: id });
    if (compact) close();
  }
  function roomOp(item) {
    if (presetsOnly) return;
    select("select_chat", { preset: workspace.preset, id: item.id });
    if (compact) close();
  }
  return <aside className={visible ? "sidebar visible" : "sidebar"} id="library" inert={compact && !visible} aria-label={t("conversations")}>
    <header className="sidebar-header">
      <span className="wordmark"><img className="app-mark" src={appIcon} alt="" />MiniRP</span>
      <IconButton icon="close" className="mobile-only drawer-close" label={t("close")} onClick={close} />
    </header>
    <div className="sidebar-body">
      <div className="row sidebar-heading">
        {presetsOnly ? <h2>{t("choose_preset")}</h2> : <button id="preset-select" type="button" className="preset-select text-button" title={choosing ? undefined : presetTitle}
          aria-expanded={choosing} aria-controls="sidebar-preset-choices" disabled={busy}
          onClick={() => setChoosing(!choosing)}>
          <span className="choice-label" dir="auto">{choosing ? t("choose_preset") : presetTitle}</span>
          <DisclosureChevron />
        </button>}
      </div>
      <div id="sidebar-preset-choices" className="sidebar-preset-choices" data-open={choosing} inert={!choosing}>
        <div><PresetChoices workspace={workspace} t={t} open={switchPreset} busy={busy} /></div>
      </div>
      {workspace.preset && !choosing && <>
        <div className="row sidebar-heading">
          <h2>{t("conversations")}</h2>
        </div>
        <div className="library-search">
          <Icon name="search" />
          <input placeholder={t("search_chats")} aria-label={t("search_chats")} type="search" value={filter} onChange={(event) => setFilter(event.target.value)} />
        </div>
        <nav className="room-list" aria-label={t("conversations")}>
          {rooms.slice(0, limit).map((item) => {
            const title = item.name || t(item.ensemble ? "new_room" : "chat");
            return <div key={item.id} className="room-row" data-current={item.id === workspace.chat}>
              <button className="room-select" type="button" title={title}
                aria-current={item.id === workspace.chat ? "page" : undefined} disabled={busy} onClick={() => roomOp(item)}>
                <Icon name={item.ensemble ? "auto_awesome" : "chat_bubble"} />
                <span className="choice-label" dir="auto">{title}</span>
              </button>
              <ActionMenu label={t("more_options") + " · " + title} disabled={busy} groups={roomActions(item)} />
            </div>;
          })}
        </nav>
        {rooms.length > limit && <button type="button" className="text-button" onClick={() => setLimit(limit + 40)}>{t("load_more")}</button>}
      </>}
    </div>
    <LibraryActions presets={choosing || !workspace.preset} chatLabel={t(workspace.config.chat_mode === "ensemble" ? "new_room" : "new_chat")}
      {...{ t, run, createPreset, startConversation, busy, setupPending }} />
  </aside>;
}

function PresetHome({ name, startLabel, createPreset, openPreset, startConversation, busy, wallpaper, dark, t }) {
  const heading = useRef(null);
  const hasHeading = Boolean(name);
  const caption = t("welcome_to_preset");
  useWallpaperContrast(heading, wallpaper, dark, caption, name);
  return <section className="preset-home" aria-labelledby="preset-home-title">
    <div className="preset-home-content">
      {hasHeading ? <>
        <div ref={heading} className="preset-home-heading" data-wallpaper={Boolean(wallpaper)}>
          <p className="preset-home-caption">{caption}</p>
          <h1 id="preset-home-title"><button type="button" className="text-button home-preset-name" title={t("edit_preset")}
            dir="auto" disabled={busy} onClick={openPreset}>{name}</button></h1>
        </div>
        {startLabel && <button type="button" className="filled" disabled={busy} onClick={startConversation}>{startLabel}</button>}
      </> : <>
        <h1 id="preset-home-title" className="preset-home-caption">{t("no_presets_yet")}</h1>
        <button type="button" className="filled" disabled={busy} onClick={createPreset}>
          <Icon name="add" />{t("create_preset")}
        </button>
      </>}
    </div>
  </section>;
}

function WorkspaceInteraction({ item, t, run, theme, dark }) {
  const reply = (result) => request("/api/interactions/" + item.id, result);
  const [responding, setResponding] = useState(false);
  if (item.kind === "web_browser_setup") {
    const offer = item.phase === "offer";
    const answer = (accept) => {
      if (responding) return;
      setResponding(true);
      run(async () => {
        try { await reply({ accept }); }
        finally { setResponding(false); }
      });
    };
    const bytes = item.total || 0;
    const progress = item.phase === "downloading" && bytes > 0;
    const size = new Intl.NumberFormat(document.documentElement.lang, { maximumFractionDigits: 0 }).format(bytes / 1048576);
    const label = offer ? t("browser_runtime_explanation", size) : t("browser_runtime_" + item.phase);
    return <Modal title={t("browser_runtime_title")} t={t} close={() => answer(false)}>
      <p>{label}</p>
      {!offer && <LinearProgress label={label} max={bytes || 1} value={progress ? item.received || 0 : undefined} />}
      <div className="actions">
        <button className="text-button" type="button" disabled={responding} onClick={() => answer(false)}>
          {t(offer ? "browser_runtime_later" : "cancel")}
        </button>
        {offer && <button className="filled" type="button" disabled={responding} onClick={() => answer(true)}>
          {t("browser_runtime_continue")}
        </button>}
      </div>
    </Modal>;
  }
  if (item.kind === "web_preview") {
    return <div className="preview-renderer" aria-hidden="true" style={{ width: Math.max(240, Math.min(768, Number(item.width) || 580)) }}>
      <OpenUi block={item} scope={{}} identity={item.id} preview={item} locale={document.documentElement.lang} dark={Boolean(item.dark)}
        theme={Boolean(item.dark) === dark ? theme : undefined}
        t={t} onPreview={(result) => run(() => reply({ ...result, available: true, offline: true, title: item.open_ui_title }))} />
    </div>;
  }
  const close = () => run(() => reply({ files: [] }));
  return <Modal title={item.name || t("plugin_resource_request")} t={t} close={close}>
    <div className="actions">
      <button className="text-button" type="button" onClick={close}>{t("cancel")}</button>
      <FileChoice label={t("choose_files")} multiple
        accept={item.arguments?.mimeTypes?.join(",") || (item.picker === "media" ? "image/*,video/*" : undefined)}
        choose={(files) => run(() => upload("/api/picker/" + item.id, files))} />
    </div>
  </Modal>;
}

function measureComposer(region) {
  if (!region) return;
  const body = region.parentElement;
  const measure = () => body.style.setProperty("--composer-height", region.offsetHeight + "px");
  const observer = new ResizeObserver(measure);
  measure();
  observer.observe(region);
  return () => {
    observer.disconnect();
    body.style.removeProperty("--composer-height");
  };
}

function App() {
  const [preferences, setPreferences] = useState(loadPreferences);
  const [systemDark, setSystemDark] = useState(systemTheme.matches);
  const [selectedRole, setRole] = useState("chat");
  const [settings, setSettings] = useState(null);
  const [dialog, setDialog] = useState(null);
  const [sidebar, setSidebar] = useState(false);
  const [compact, setCompact] = useState(compactLayout.matches);
  const [drafts, setDrafts] = useState({});
  const [sending, setSending] = useState(false);
  const [assigningModel, setAssigningModel] = useState(false);
  const [creatingPreset, setCreatingPreset] = useState(false);
  const [notice, setNotice] = useState("");
  const [link, setLink] = useState("");
  const [attachmentType, setAttachmentType] = useState("");
  const [sampledAccent, setSampledAccent] = useState(null);
  const [backgroundFrame, setBackgroundFrame] = useState("");
  const [theme, setTheme] = useState(undefined);
  const seenOpened = useRef(0);
  const currentAction = useRef(null);
  const menuButton = useRef(null);
  const [openingScene, setOpeningScene] = useState(null);
  const moreButton = useRef(null);
  const workspacePane = useRef(null);
  const sceneStrip = useRef(null);
  useLayoutEffect(() => {
    const pane = workspacePane.current;
    if (!pane) return;
    let timer;
    let requested = "";
    function measure() {
      const { width, height } = pane.getBoundingClientRect();
      if (width <= 0 || height <= 0) return;
      const frame = width * 10 >= height * 11 ? "landscape" : height * 10 >= width * 11 ? "portrait" : "square";
      if (frame === requested) return;
      clearTimeout(timer);
      if (!requested) setBackgroundFrame(frame);
      else timer = setTimeout(() => setBackgroundFrame(frame), 140);
      requested = frame;
    }
    const observer = new ResizeObserver(measure);
    observer.observe(pane);
    measure();
    return () => { clearTimeout(timer); observer.disconnect(); };
  }, []);
  const wantedLocale = resolveLocale(preferences.locale ? [preferences.locale] : navigator.languages);
  const [locale, setLocale] = useState(wantedLocale);
  useEffect(() => {
    let active = true;
    loadLanguage(wantedLocale).then(() => { if (active) setLocale(wantedLocale); },
      () => { if (active) setLocale("en"); });
    return () => { active = false; };
  }, [wantedLocale]);
  const t = useMemo(() => translator(locale), [locale]);
  const onError = useCallback((message) => setNotice(message), []);
  const onLink = useCallback((url) => { if (/^https?:\/\//i.test(url || "")) setLink(url); }, []);
  const modelHelpListener = useRef(null);
  const modelHelpEvent = useCallback((event) => modelHelpListener.current?.(event), []);
  const subscribeModelHelp = useCallback((listener) => {
    modelHelpListener.current = listener;
    return () => { if (modelHelpListener.current === listener) modelHelpListener.current = null; };
  }, []);
  const { workspace, connected, addHistory } = useWorkspace(onError, onLink, modelHelpEvent);
  const dark = preferences.theme === "dark" || preferences.theme === "system_default" && systemDark;
  const { preset, chat, conversation, config, busy, generating, privateParticipant } = workspace;
  const setupPending = config.setup_status === "draft";
  const role = setupPending ? "preset" : selectedRole;
  const presetRunning = generating.preset ||
    workspace.panes.preset.some((block) => block.plugin_status === "running");
  const presetWorking = presetRunning || role === "preset" && sending;
  const navigationBusy = !connected || !workspace.ready || busy || presetWorking || creatingPreset;
  const presetExitLocked = setupPending || navigationBusy;
  const backgroundUrl = config.appearance?.background_url;
  const backgroundPackage = backgroundUrl?.split("/")[3];
  const backgroundOwner = backgroundPackage && workspace.plugins.find((plugin) =>
    plugin.presetId === preset && plugin.packageName === backgroundPackage && pluginAvailableIn(plugin, preset));
  const background = backgroundOwner ? backgroundUrl : "";
  const explicitAccent = config.appearance?.theme_color;
  const seed = explicitAccent || (sampledAccent && sampledAccent.background === background && sampledAccent.preset === preset &&
    sampledAccent.generation === backgroundOwner?.generation
    ? sampledAccent.color : "");
  const loadedEnsemble = Boolean(chat) && workspace.ensemble !== null;
  const pane = role === "chat" && loadedEnsemble ? "ensemble" : role;
  const ensembleRoom = pane === "ensemble";
  const inlineNetworkRecovery = role === "chat" && !loadedEnsemble && Boolean(chat && workspace.roomNetwork);
  const worldNetworkRecovery = role === "env" && chat && workspace.roomNetwork;
  const canResumeRun = !ensembleRoom && !busy && !generating[role] && workspace.recoverableRuns[role];
  const copilot = workspace.copilot;
  const camera = ensembleRoom && workspace.ensembleCamera;
  const copilotInput = role === "chat" && copilot.enabled && (!ensembleRoom || camera);
  const roomQuestion = role === "chat" && workspace.roomQuestion?.room === chat ? workspace.roomQuestion : null;
  const question = roomQuestion || (copilotInput ? copilot.question : null);
  const questionPanel = roomQuestion ? { question: roomQuestion } : copilot;
  const framedComposer = copilotInput || Boolean(roomQuestion);
  const watching = ensembleRoom && copilot.enabled && !camera;
  const thinking = { cast: workspace.participants, avatars: config.appearance?.character_avatars, preset, locale };
  const copilotReturn = useRef(null);
  const copilotFrame = useRef(null);
  const copilotMotion = useRef(null);
  const copilotMinimizeHintSeen = useRef(false);
  const roomVisit = useRef({ key: "", opened: false });
  const roomVisitKey = loadedEnsemble ? JSON.stringify([preset, chat]) : "";
  useLayoutEffect(() => {
    if (camera) {
      const animation = surfaceFrameMotion(workspacePane.current, copilotFrame.current, true);
      const opening = { animation };
      copilotMotion.current = opening;
      animation?.finished.then(() => {
        if (copilotMotion.current === opening) {
          animation.cancel();
          copilotMotion.current = null;
        }
      }, () => {});
      return () => { copilotMotion.current?.animation?.cancel(); copilotMotion.current = null; };
    }
  }, [camera]);
  const homePresetAnchor = useRef(null);
  const homePresetMotion = useRef(null);
  useLayoutEffect(() => {
    if (role !== "preset" || !homePresetAnchor.current) return;
    const animation = surfaceFrameMotion(workspacePane.current, homePresetAnchor.current, true);
    const opening = { animation };
    homePresetMotion.current = opening;
    animation?.finished.then(() => {
      if (homePresetMotion.current === opening) {
        animation.cancel();
        homePresetMotion.current = null;
      }
    }, () => {});
    return () => {
      homePresetMotion.current?.animation?.cancel();
      homePresetMotion.current = null;
    };
  }, [role]);
  const [presenceUpdating, setPresenceUpdating] = useState(false);
  const privateChat = ensembleRoom && Boolean(privateParticipant);
  useLayoutEffect(() => {
    const strip = sceneStrip.current;
    if (!strip) return;
    const pane = strip.closest(".main");
    const reveal = () => {
      pane.style.setProperty("--scene-strip-height", strip.offsetHeight + "px");
      const selected = strip.querySelector('[aria-pressed="true"]');
      if (!selected) return;
      const bounds = strip.getBoundingClientRect();
      const chip = selected.getBoundingClientRect();
      const inset = parseFloat(getComputedStyle(strip).paddingInlineStart);
      if (chip.left < bounds.left + inset) strip.scrollBy(chip.left - bounds.left - inset, 0);
      else if (chip.right > bounds.right - inset) strip.scrollBy(chip.right - bounds.right + inset, 0);
    };
    reveal();
    const observer = new ResizeObserver(reveal);
    observer.observe(strip);
    return () => { observer.disconnect(); pane.style.removeProperty("--scene-strip-height"); };
  }, [ensembleRoom, conversation, privateChat, privateParticipant, camera]);
  const privatePerson = privateChat && workspace.participants.find((person) => person.id === privateParticipant);
  const history = workspace.history[pane];
  const mainBlocks = useMemo(() => traceRows(workspace.panes[pane], ""), [workspace.panes[pane]]);
  const mainHistory = useMemo(() => traceHistory(history, ""), [history]);
  const subagents = useMemo(() => subagentSummary(workspace.panes[pane], history), [workspace.panes[pane], history]);
  const scope = useMemo(() => ({ preset, room: role === "preset" ? "" : chat,
    conversation: role === "chat" ? conversation : "", agent: role }), [preset, chat, conversation, role]);
  const context = (extra) => ({ preset, chat, conversation: role === "chat" ? conversation : "", ...extra });
  const roomDraftAgent = workspace.draft?.agent || "chat";
  const roomDraft = workspace.ensemble && roomDraftAgent === "chat" && !workspace.draft?.conversation
    ? null : workspace.draft;
  const editingSceneBranch = watching && conversation && roomDraftAgent === "chat" && roomDraft?.conversation === conversation &&
    workspace.ensemble.some(scene => scene.id === conversation && (!scene.single_threaded || scene.player_joined));
  const routeKey = JSON.stringify([role, preset, role === "preset" ? "" : chat, role === "chat" ? conversation : "", camera]);
  const draftKey = roomQuestion ? JSON.stringify([preset, chat, "room-question", roomQuestion.id])
    : copilotInput ? JSON.stringify([preset, chat, "copilot", question?.id || "message"])
    : agentDraftKey(role, preset, chat, conversation);
  const chatBody = useRef(null);
  const previousRoute = useRef(null);
  useLayoutEffect(() => {
    const previous = previousRoute.current;
    previousRoute.current = routeKey;
    if (!previous || previous === routeKey || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    const content = chatBody.current?.querySelector(".transcript, .preset-home, .ensemble-overview, .agent-empty, .copilot-selecting");
    if (!content) return;
    const animation = content.animate([
      { opacity: .58, transform: "translateY(8px)" }, { opacity: 1, transform: "translateY(0)" },
    ], { duration: 190, easing: role === "chat" ? "cubic-bezier(.32,0,.28,1)" : "cubic-bezier(.12,.72,.22,1)" });
    return () => animation.cancel();
  }, [routeKey]);
  const transcriptKey = routeKey + ":" + (history?.version ?? "");
  const draft = drafts[draftKey] || { text: "", files: [], action: null };
  const changeDraft = (data) => setDrafts((current) => ({ ...current, [draftKey]: data }));
  const clearSentDraft = (submitted = draft) => setDrafts((current) => clearSubmittedDraft(current, draftKey, submitted));
  function quoteReply(text) {
    const excerpt = text.trim();
    if (!excerpt) return;
    if (excerpt.length > 32768 || draft.files.length >= 20) {
      setNotice(t("attachment_too_large"));
      return;
    }
    const quote = { id: crypto.randomUUID(), kind: "quote", text: excerpt };
    setDrafts((current) => {
      const previous = current[draftKey] || draft;
      return { ...current, [draftKey]: { ...previous, files: [...previous.files, quote] } };
    });
    requestAnimationFrame(() => {
      const input = document.querySelector(".composer textarea");
      input?.focus({ preventScroll: true });
      if (input) input.setSelectionRange(input.value.length, input.value.length);
    });
  }
  const title = role === "preset" ? t("edit_preset")
    : role === "env" ? t("world")
      : privateChat ? privatePerson?.name || t("ensemble_private_messages")
      : workspace.ensemble?.find((room) => room.id === conversation)?.name || workspace.title || config.name || "MiniRP";

  const run = useCallback(async (action) => {
    setNotice("");
    try { return await action(); }
    catch (error) { setNotice(error.message); }
  }, []);
  useEffect(() => {
    run(async () => {
      const current = await request("/api/settings");
      setSettings(current);
      if (current.preferences) setPreferences({ ...defaultPreferences, ...current.preferences });
    });
    const change = (event) => setSystemDark(event.matches);
    systemTheme.addEventListener("change", change);
    return () => systemTheme.removeEventListener("change", change);
  }, [run]);
  useEffect(() => {
    function layout(event) {
      setCompact(event.matches);
      if (!event.matches) setSidebar(false);
    }
    compactLayout.addEventListener("change", layout);
    return () => compactLayout.removeEventListener("change", layout);
  }, []);
  useEffect(() => {
    if (!sidebar || !compact) return;
    document.querySelector(".drawer-close")?.focus({ preventScroll: true });
    function back(event) {
      if (event.key === "Escape" && !document.querySelector("dialog[open]") && !event.defaultPrevented) closeLibrary();
    }
    document.addEventListener("keydown", back);
    return () => document.removeEventListener("keydown", back);
  }, [sidebar, compact]);
  useEffect(() => {
    setDocumentLocale(locale);
    localStorage.setItem("minirp.ui", JSON.stringify(preferences));
  }, [locale, preferences]);
  useLayoutEffect(() => { setTheme(applyAccent(seed, dark)); }, [seed, dark]);
  useLayoutEffect(() => {
    const opened = workspace.opened !== seenOpened.current && workspace.opened > 0;
    if (opened) setRole("preset");
    if (opened || presetWorking) setSidebar(false);
    seenOpened.current = workspace.opened;
  }, [workspace.opened, presetWorking]);
  useEffect(() => {
    function apply(values, source, agent, room) {
      if (!source) return values;
      const key = agentDraftKey(agent, preset, room, source.conversation);
      return values[key] ? values : { ...values, [key]: {
        text: source.text || "", files: source.attachments || [], action: source.open_ui_action,
      } };
    }
    setDrafts((values) => apply(apply(values, roomDraft, roomDraftAgent, chat),
      workspace.presetDraft, "preset", ""));
  }, [roomDraft, roomDraftAgent, workspace.presetDraft, preset, chat]);
  useEffect(() => {
    if (notice.length === 0) return;
    const timer = setTimeout(() => setNotice(""), 10000);
    return () => clearTimeout(timer);
  }, [notice]);

  useEffect(() => {
    if (connected) send("plugin_locale", { locale }).catch((error) => onError(error.message));
  }, [connected, locale, onError]);
  useEffect(() => {
    if (connected) send("room_reading_speed", { characters_per_second: preferences.readingSpeed }).catch((error) => onError(error.message));
  }, [connected, preferences.readingSpeed, onError]);

  async function saveSettings(value) {
    const { environment, default_research, preferences: _, ...editable } = value;
    const saved = await request("/api/settings", editable);
    setSettings(saved.settings || value);
    if (setupPending && (value.agents !== settings.agents || value.providers !== settings.providers) &&
      !workspace.panes.preset.some((block) => block.content?.trim())) {
      await send("resume_preset_interview", { preset, locale });
    }
  }
  function savePreferences(value) {
    setPreferences(value);
    run(() => request("/api/preferences", value));
  }
  const select = (op, args = {}) => run(async () => {
    setRole("chat");
    await send(op, { locale, ...args });
  });
  const openScene = (id) => run(async () => {
    const opening = id ? { chat, id } : null;
    setOpeningScene(opening);
    try {
      setRole("chat");
      return await send("select_ensemble_chat", { preset, chat, conversation: id, locale });
    } finally { setOpeningScene(current => current === opening ? null : current); }
  });
  const showRoomActivity = () => setDialog({ type: "roomActivity", chat });
  const retryNetwork = () => run(() => send("retry_room_network", { preset, chat }));
  const retryRun = () => run(() => send("resume_run", { preset, chat: role === "preset" ? "" : chat, agent: role }));
  const retryReadiness = () => run(() => send("retry_copilot_readiness", { preset, chat }));
  const openCopilot = useCallback(() => run(async () => {
    roomVisit.current = { key: roomVisitKey, opened: true };
    copilotReturn.current = { chat, conversation };
    copilotFrame.current = workspacePane.current?.querySelector(".copilot-window")?.getBoundingClientRect();
    await send("show_copilot", { preset, chat });
  }), [roomVisitKey, chat, conversation, preset, run]);
  const autoOpenCopilot = watching && !conversation && !roomQuestion && !navigationBusy &&
    !workspace.branchDraft?.conversation && !openingScene;
  useEffect(() => {
    if (roomVisit.current.key !== roomVisitKey) roomVisit.current = { key: roomVisitKey, opened: false };
    if (camera) roomVisit.current.opened = true;
    else if (autoOpenCopilot && !roomVisit.current.opened) openCopilot();
  }, [roomVisitKey, camera, autoOpenCopilot, openCopilot]);
  async function closeCopilot() {
    const popup = workspacePane.current?.querySelector(".copilot-window");
    const anchor = popup?.getBoundingClientRect();
    const closing = closeSurface(copilotMotion, workspacePane.current, anchor?.width ? anchor : copilotFrame.current);
    if (!closing) return;
    const previous = copilotReturn.current?.chat === chat ? copilotReturn.current : null;
    try {
      await closing.animation?.finished;
      if (copilotMotion.current !== closing) return;
      const selected = await openScene(workspace.ensemble.some(scene => scene.id === previous?.conversation) ? previous.conversation : "");
      if (selected && roomVisit.current.key === roomVisitKey && !copilotMinimizeHintSeen.current) {
        const { show } = await request("/api/preferences/copilot-minimize-hint", {});
        copilotMinimizeHintSeen.current = true;
        if (show && roomVisit.current.key === roomVisitKey) setNotice(t("copilot_minimize_hint"));
      }
    } catch (error) {
      if (error?.name !== "AbortError") onError(error.message);
    } finally {
      if (copilotMotion.current === closing) {
        closing.animation?.cancel();
        copilotMotion.current = null;
      }
    }
  }
  function setPresence(join, note = "") {
    if (presenceUpdating) return;
    setPresenceUpdating(true);
    return run(async () => {
      try {
        await send("set_ensemble_presence", { preset, chat, conversation, join, note, locale });
        return true;
      } finally { setPresenceUpdating(false); }
    });
  }
  function sendCopilot(text, option, attachments = []) {
    if (sending || !connected || (!text && option === undefined && !attachments.length)) return;
    setSending(true);
    return run(async () => {
      try {
        await send("copilot_input", { preset, chat, text, option, attachments, question: question?.id || "", locale });
        clearSentDraft({ ...draft, text: option === undefined ? draft.text : null, files: attachments, action: null });
      } finally { setSending(false); }
    });
  }
  const roomPreset = config.chat_mode === "ensemble";
  const startConversation = () => select(roomPreset ? "select_chat" : "start_chat", { preset });
  function createPreset() {
    if (navigationBusy) return;
    setCreatingPreset(true);
    setSidebar(false);
    run(async () => {
      try { await send("create_preset", { name: t("create_preset"), locale, open: true }); }
      finally { setCreatingPreset(false); }
    });
  }
  const openPreset = () => run(() => send("open_preset", context({ locale })));
  function openHomePreset(event) {
    homePresetAnchor.current = event.currentTarget.getBoundingClientRect();
    openPreset();
  }
  async function closeAgentPage() {
    if (role === "preset" && homePresetAnchor.current) {
      const closing = closeSurface(homePresetMotion, workspacePane.current, homePresetAnchor.current);
      if (!closing) return;
      try { await closing.animation?.finished; } catch { return; }
      if (homePresetMotion.current !== closing) return;
      homePresetAnchor.current = null;
    }
    setRole("chat");
  }
  const branch = useCallback((block, mode, scene = conversation) => run(() => send("branch", { preset, chat, conversation: role === "chat" ? scene : "", block, mode, agent: role, locale })),
    [chat, preset, conversation, role, locale, run]);
  const exportType = (type, extra = {}) => run(() => download({
    type, preset, room: chat, chat, conversation: role === "chat" ? conversation : "",
    agent: role, name: workspace.title || config.name || "MiniRP", ...extra,
  }));
  const runExport = useCallback((runId, name = "MiniRP") => run(() => download({
    type: "transcript", preset, agent: "plugin", run: runId, name,
  })), [preset, run]);
  function chooseFiles(files) {
    return run(async () => {
      if (files.length + draft.files.length > 20 || files.reduce((total, file) => total + file.size, 0) +
        draft.files.reduce((total, file) => total + (file.size || 0), 0) > 16_000_000)
        throw new Error(t("attachment_too_large"));
      const result = await upload("/api/attachments", files);
      const type = pluginTypes.find((item) => [item.plugin, item.id].join("/") === attachmentType);
      const items = result.files.map((file) => type ? { ...file, plugin: type.plugin, type: type.id } : file);
      setDrafts((current) => ({
        ...current, [draftKey]: { ...draft, ...current[draftKey], files: [...(current[draftKey]?.files || draft.files), ...items] },
      }));
    });
  }
  function submit(asSystem = false, reply = null) {
    if (sending || !connected) return;
    const text = (reply?.text || draft.text).trim();
    if (roomQuestion) { if (text || draft.files.length) sendRoomAnswer(text); return; }
    if (copilotInput) { if (!asSystem && !reply) sendCopilot(text, undefined, draft.files); return; }
    if (privateChat) {
      if ((!text && !draft.files.length) || reply) return;
      asSystem = true;
    }
    if (!text && !draft.files.length) return;
    const steering = !ensembleRoom && Boolean(generating[role]);
    const attachments = reply ? [] : draft.files;
    const operation = steering ? "steer" : asSystem && !attachments.length ? "system_message" : "message";
    if (attachments.length > 20) {
      setNotice(t("attachment_too_large"));
      return;
    }
    setSending(true);
    run(async () => {
      try {
        await send(operation, context({
          text, agent: role, role: asSystem ? "system" : "user",
          editor_turn: role === "preset", attachments, open_ui_action: asSystem ? undefined : reply?.action || draft.action, locale,
        }));
        if (!reply) clearSentDraft();
      } finally { setSending(false); }
    });
  }
  function sendRoomAnswer(text, option) {
    if (sending || !connected) return;
    setSending(true);
    run(async () => {
      try {
        await send("answer_room_question", { chat, preset, question: roomQuestion.id, text, option, attachments: draft.files });
        clearSentDraft({ ...draft, text: option === undefined ? draft.text : null, action: null });
      } finally { setSending(false); }
    });
  }
  currentAction.current = (block, action) => {
    if (action.type === "link") {
      if (/^https?:\/\//i.test(action.url || "")) window.open(action.url, "_blank", "noopener,noreferrer");
      else if (action.url?.startsWith("minirp://assets/") && block.asset_links?.[action.url]) {
        const link = document.createElement("a");
        link.href = assetUrl(action.url, scope, { mode: "display", block: block.id });
        link.download = "";
        link.click();
      } else if ((action.url?.startsWith("minirp://hooks/") || action.url?.startsWith("minirp://actions/"))) run(() => send("interaction_open", { url: action.url }));
      return;
    }
    if (block.open_ui_host_action === "preset-home") {
      if (presetExitLocked) {
        setNotice(t(setupPending ? "preset_return_home_setup_pending" : "preset_return_home_working"));
        return;
      }
      if (chat) select("home", { preset });
      else closeAgentPage();
      return;
    }
    if (busy || sending || watching || copilotInput) return;
    if (action.text?.trim()) submit(false, { text: action.text,
      action: { block: block.id, data: { form: action.form, context: action.context } } });
  };
  const openAction = useCallback((block, action) => currentAction.current(block, action), []);
  const confirmDelete = (item, type) => setDialog({
    type: "confirm", title: t("delete_named", item.name),
    message: type === "preset" ? t("delete_preset_detail") : undefined,
    submit: () => send("delete_" + type, { preset, id: item.id }),
  });
  const action = (key, icon, select, options) => ({ label: t(key), icon, select, ...options });
  const roomActions = (item) => [
    item.ensemble || config.chat_mode === "ensemble" ? [] :
      [action("export_chat", "share", () => exportType("room", { room: item.id, conversation: "", agent: "chat", name: item.name }))],
    [action("delete_chat", "delete", () => confirmDelete({ ...item, name: item.name || t("chat") }, "chat"), { danger: true })],
  ];
  const canRename = role === "chat" && Boolean(chat) && !privateChat && !camera;
  const userMessage = (block) => (block.kind || block.role) === "user";
  const canGenerateTitle = canRename && !conversation &&
    (workspace.panes.chat.some(userMessage) || workspace.history.chat?.ruler?.some(userMessage) || Boolean(workspace.ensemble));
  const rename = () => setDialog({
    type: "text", title: t("rename"), value: title,
    submit: (name) => send(conversation ? "rename_ensemble_chat" : "rename", context({ name })),
    secondary: canGenerateTitle ? { label: t("generate_title"), submit: () => send("generate_title", context()) } : undefined,
  });
  const closeDialog = () => setDialog(null);
  const show = (type) => setDialog({ type });
  const editPrompt = () => setDialog({
    type: "text", title: t("system_prompt"), label: "system_prompt", multiline: true,
    value: config.agentTemplateAssets?.[config.agentTemplates?.[role]]?.instructions ?? config[role + "_agent"]?.system_prompt,
    submit: (text) => send("save_prompt", context({ text, agent: role })),
    returnTo: "contextSettings",
  });
  const pluginTypes = pluginAttachmentTypes(workspace.plugins, preset);
  const home = connected && workspace.ready && role === "chat" && !chat && !workspace.panes[pane].length;
  const requiresStart = home && (roomPreset || config.copilot?.enabled || Boolean(config.chat_agent?.greeting_system_message?.trim()));
  const presenceScene = ensembleRoom && !copilot.enabled && !privateChat && workspace.ensemble.find(scene => scene.id === conversation && scene.singleThreaded);
  const canCompose = framedComposer || privateChat || editingSceneBranch || Boolean(!watching && preset && (role !== "chat" || conversation ||
    !requiresStart && !roomPreset && workspace.ensemble == null) && (!presenceScene || presenceScene.player_joined));
  const joinChat = !roomQuestion && presenceScene && !presenceScene.player_joined;
  const canExportTranscript = role === "preset" || Boolean(chat && !loadedEnsemble);
  const canShareRoom = ensembleRoom && (!conversation || camera);
  const roomPaused = workspace.roomPause?.room === chat && workspace.roomPause.paused;
  const contextSettingsTitle = role === "chat" ? t("conversation_settings") : t("settings") + " · " + t(role === "env" ? "world" : "preset");
  const conversationActions = [
    canShareRoom ? [action("share_room", "share", () => setDialog({ type: "roomShare", chat }), { next: true })] : [],
    [
      role === "chat" && chat && action("world", "language", () => setRole("env"), { next: true }),
      role !== "preset" && !home && action("edit_preset", "edit", openPreset, { next: true, disabled: navigationBusy }),
      ensembleRoom && !conversation && action("ensemble_archived_chats", "archive",
        () => setDialog({ type: "ensembleArchive", preset, chat }), { next: true }),
    ].filter(Boolean),
    [
      canExportTranscript && action("export_transcript", "share", () => exportType("transcript"), { disabled: navigationBusy }),
      presenceScene && action("ensemble_presence_note", "edit", () => setDialog({ type: "presenceNote", conversation }),
        { disabled: navigationBusy || presenceUpdating }),
    ].filter(Boolean),
    [
      (chat || role === "preset") && action(role === "chat" ? "conversation_settings" : "settings",
        "tune", () => show("contextSettings"), { next: true }),
      action("preset_management", "more_horiz", () => show("presetManagement"), { next: true, disabled: navigationBusy }),
    ].filter(Boolean),
  ];
  const toolbarActions = [
    ensembleRoom && action(roomPaused ? "room_resume" : "room_pause", roomPaused ? "play_arrow" : "pause",
      () => run(() => send("set_room_paused", context({ paused: !roomPaused }))), { primary: true }),
    copilotInput && action("copilot_history", "schedule", () => setDialog({ type: "copilotHistory", chat, trace: false }), { primary: true }),
    copilotInput && preferences.professionalMode && action("copilot_trace", "visibility",
      () => setDialog({ type: "copilotHistory", chat, trace: true })),
    preset && (role === "preset" || chat && (!ensembleRoom || privateChat)) && action("subagents", "smart_toy",
      () => setDialog({ type: "subagents", key: transcriptKey }), { primary: role === "preset", count: subagents.count,
        button: () => <SubagentButton count={subagents.count} t={t} onClick={() => setDialog({ type: "subagents", key: transcriptKey })} /> }),
    privateChat && action("ensemble_member_trace", "visibility",
      () => setDialog({ type: "ensembleTrace", chat, participant: privateParticipant }), { primary: true }),
    presenceScene?.player_joined && action("ensemble_leave_chat", "logout", () => setPresence(false),
      { primary: true, className: "ensemble-leave", disabled: navigationBusy || presenceUpdating }),
    action("settings", "settings", () => show("settings"), { primary: !ensembleRoom && !copilotInput, disabled: !settings }),
  ].filter(Boolean);
  function closeLibrary() {
    setSidebar(false);
    requestAnimationFrame(() => menuButton.current?.focus({ preventScroll: true }));
  }
  const emptyAgent = role !== "chat" && !mainBlocks.length && !history?.before;
  const loadingPreset = workspace.presets.find((item) => item.id === workspace.roomLoading?.preset);
  const canQuote = canCompose && connected && !sending && (!busy || Boolean(generating[role]) || framedComposer);
  const composer = canCompose && <div className="composer-deck">
    {pluginTypes.length > 0 && <label className="model-picker plugin-attachment-type">
      <span>{t("add_attachment")}</span>
      <Select value={attachmentType} onChange={(event) => setAttachmentType(event.target.value)}>
        <option value="">{t("choose_files")}</option>
        {pluginTypes.map((item) => <option key={item.plugin + "/" + item.id} value={item.plugin + "/" + item.id}>{item.title || item.id}</option>)}
      </Select>
    </label>}
    <Composer t={t} role={role} scope={scope} draft={draft.text} change={(text) => changeDraft({ ...draft, text })}
      attachments={draft.files} addFiles={chooseFiles} removeFile={(id) => changeDraft({ ...draft, files: draft.files.filter((file) => file.id !== id) })}
      generating={!copilotInput && !ensembleRoom && Boolean(generating[role])} sending={sending}
      disabled={!connected || sending || (!framedComposer && busy && !generating[role])}
      delivery={framedComposer ? "user" : privateChat ? "system" : "both"}
      header={framedComposer && <CopilotPanel key={question?.id || "status"} info={questionPanel}
        answer={(option) => roomQuestion ? sendRoomAnswer("", option) : sendCopilot("", option, draft.files)} disabled={!connected || sending} t={t} />}
      activity={framedComposer && <CopilotActivity info={questionPanel} t={t} />}
      prompt={question ? "copilot_answer_hint" : copilotInput ? "copilot_message_hint" : undefined}
      submit={submit} stop={() => run(() => send("cancel", { agent: role }))}
      inlineModels
      modelPicker={preferences.professionalMode && !framedComposer && settings && <ComposerModelPickers key={role} role={role} settings={settings} t={t} disabled={busy || assigningModel}
        inline
        manage={() => setDialog({ type: "settings", page: settings.providers?.length ? "models" : "providers" })}
        select={(agent, model) => run(async () => {
          const agents = { ...(settings.agents || {}) };
          const key = modelAssignmentKey(settings, agent);
          if (model) agents[key] = model;
          else delete agents[key];
          setAssigningModel(true);
          try { await saveSettings({ ...settings, agents }); }
          finally { setAssigningModel(false); }
        })} />} />
  </div>;

  return <div className="app-layout">
    <button aria-label={t("close")} className="scrim" type="button" data-open={sidebar && compact}
      inert={!sidebar || !compact} onClick={closeLibrary} />
    <Sidebar workspace={workspace} visible={sidebar} compact={compact} close={closeLibrary} select={select} createPreset={createPreset}
      busy={navigationBusy} setupPending={setupPending} presetsOnly={role === "preset" && setupPending}
      startConversation={startConversation}
      roomActions={roomActions} run={run} t={t} />
    <main ref={workspacePane} className="main" data-copilot-camera={camera} data-background={role === "chat" && Boolean(background)}
      data-home={home} data-background-blur={Boolean(background && config.appearance.background_blur !== false)}
      inert={sidebar && compact}>
      <header className="toolbar" data-home={home} data-accent={Boolean(background)}>
        <IconButton icon="menu" className="mobile-only" ref={menuButton} label={t("open_menu")}
          aria-expanded={sidebar} aria-controls="library" disabled={role === "preset" && presetWorking} onClick={() => setSidebar(true)} />
        <div className="toolbar-title">
          {role !== "chat" && <IconButton icon="arrow_back" className="directional" label={t("back")}
            disabled={role === "preset" && presetExitLocked} onClick={closeAgentPage} />}
          {role === "chat" && (conversation || camera) && <IconButton icon={camera ? "expand_more" : "arrow_back"}
            className={camera ? undefined : "directional"} label={t(camera ? "copilot_minimize" : "back")} disabled={busy}
            onClick={camera ? closeCopilot : () => openScene("")} />}
          {!home && <h1>{privateChat ? <span className="ensemble-private-title">
            <small>{t("ensemble_private_messages")}</small><bdi className="choice-label">{title}</bdi>
          </span> : <bdi>{title}</bdi>}</h1>}
          {!home && canRename && <IconButton icon="edit" className="toolbar-rename" label={t("rename")}
            aria-haspopup="dialog" disabled={busy} onClick={rename} />}
        </div>
        <div className="toolbar-actions">
          <ToolbarActions label={t("more_options")} actions={toolbarActions} groups={preset ? conversationActions : []} buttonRef={moreButton} />
        </div>
      </header>
      {ensembleRoom && conversation && !camera && <nav ref={sceneStrip} className="ensemble-bar"
        aria-label={t(privateChat ? "ensemble_private_messages" : "conversations")}>
        {workspace.ensemble.filter(item => Boolean(item.private_participant) === privateChat).map((item) => {
          const selected = item.id === conversation;
          return <button type="button" className="chip" key={item.id} disabled={navigationBusy}
            aria-pressed={selected} onClick={() => {
              if (!selected) openScene(item.id);
            }}><bdi className="choice-label">{item.name || t("chat")}</bdi></button>;
        })}
      </nav>}
      {background && backgroundFrame && <>
        <WorkspaceBackdrop key={[preset, background, backgroundOwner.generation].join(":")}
          src={assetUrl(background, { preset }, { mode: "background", inline: "1", frame: backgroundFrame })}
          onReady={(media) => {
            if (!explicitAccent) setSampledAccent({ background, preset,
              generation: backgroundOwner.generation, color: backgroundAccent(media) });
          }} />
        {role === "chat" && !home && config.appearance.background_blur !== false &&
          <div className="frosted-glass workspace-glass" aria-hidden="true" />}
      </>}
      <div ref={chatBody} className="chat-body">
        {worldNetworkRecovery && <RoomNetworkRecovery state={workspace.roomNetwork} retry={retryNetwork}
          roomPaused={loadedEnsemble} t={t} />}
        {!connected || !workspace.ready ? <p className="empty" role="status">{t(connected ? "running" : "connection_failed")}</p>
          : home ? <PresetHome key={preset} name={preset ? config.name || t("preset") : ""}
            startLabel={requiresStart ? t(roomPreset ? "new_room" : "new_chat") : undefined}
            wallpaper={background && backgroundFrame ? [background, backgroundFrame, backgroundOwner.generation].join(":") : ""}
            dark={dark}
            busy={navigationBusy} openPreset={openHomePreset} {...{ t, createPreset, startConversation }} />
          : openingScene?.chat === chat && openingScene.id !== conversation ? <div className="agent-session-opening" role="status">
            <span aria-hidden="true" /><span aria-hidden="true" /><p>{t("agent_session_loading")}</p>
          </div> : camera && !conversation ? <p className="empty copilot-selecting" role="status">{t("copilot_selecting_chat")}</p>
          : ensembleRoom && !conversation ? <EnsembleOverview key={`overview:${chat}`} scenes={workspace.ensemble} groups={workspace.ensembleGroups}
            {...thinking} open={openScene} disabled={navigationBusy} t={t} />
          : preset && (emptyAgent && !inlineNetworkRecovery && !canResumeRun ? <section className="agent-empty">
            {!presetWorking && <><span className="welcome-emblem"><Icon name={role === "env" ? "language" : "edit"} /></span>
              <h2>{t("describe_changes")}</h2></>}
          </section> : <Transcript key={transcriptKey} blocks={mainBlocks} contextKey={transcriptKey} history={mainHistory} pane={pane}
            addHistory={addHistory} onHistoryError={onError} quoteReply={canQuote ? quoteReply : undefined}
            latestAccessory={inlineNetworkRecovery
              ? <RoomNetworkRecovery state={workspace.roomNetwork} retry={retryNetwork} t={t} />
              : canResumeRun && <button type="button" className="text-button" onClick={retryRun}>{t("retry")}</button>}
            openAction={watching || copilotInput || privateChat || joinChat ? undefined : openAction} {...{ scope, locale, dark, theme,
            expanded: preferences.thoughts, busy, branchBusy: busy && !ensembleRoom, t, branch,
            runExport: canExportTranscript ? runExport : undefined }} />)}
        {ensembleRoom && !conversation && !camera && !roomQuestion ? <footer ref={measureComposer} className="ensemble-footer">
          {connected && <RoomThinking people={Object.values(workspace.ensembleActivity).flatMap(Object.values)}
            {...thinking} open={showRoomActivity} showIdle t={t} />}
        </footer> : (composer || joinChat || watching && ensembleRoom && !roomQuestion) && <div ref={measureComposer} className="composer-region">
          <div className="ensemble-footer-state" key={joinChat ? "join" : "compose"}>
            {ensembleRoom && connected && !roomQuestion && (!camera || !copilot.question) &&
              <RoomThinking people={camera ? Object.values(workspace.ensembleActivity).flatMap(Object.values) :
                Object.values({ ...workspace.ensembleActivity[""], ...workspace.ensembleActivity[conversation] })}
              {...thinking} showIdle={camera || watching} open={showRoomActivity} t={t} />}
            {copilotInput && copilot.readiness_stalled &&
              <button className="text-button copilot-retry-readiness" type="button" onClick={retryReadiness}>
                {t("copilot_retry_readiness")}
              </button>}
            {joinChat ? <div className="composer-deck">
              <button className="filled ensemble-join" type="button" disabled={navigationBusy || presenceUpdating}
                onClick={() => setPresence(true)}>{t("ensemble_join_chat")}</button>
            </div> : composer}
          </div>
        </div>}
        {ensembleRoom && copilot.enabled && <CopilotWindow key={`copilot-window:${chat}`} info={copilot} open={openCopilot} visible={watching && !roomQuestion} t={t} />}
      </div>
    </main>

    <Surface>{notice && <Notice key={notice} message={notice} close={() => setNotice("")} t={t} />}</Surface>
    <Surface>{workspace.roomLoading && <RoomLoading key={workspace.roomLoading.room}
      loading={workspace.roomLoading} title={loadingPreset?.name} stop={() => run(() => send("cancel"))} t={t} />}</Surface>
    <Surface>{link && <Modal title={t("open_menu")} close={() => setLink("")} t={t}>
      <a href={link} target="_blank" rel="noreferrer" onClick={() => setLink("")}>{link}</a>
    </Modal>}</Surface>
    <Surface>{dialog && <>
      {dialog.type === "presenceNote" && dialog.conversation === conversation && presenceScene &&
        <PresenceNoteDialog scene={presenceScene} submit={setPresence} close={closeDialog} t={t} />}
      {dialog.type === "subagents" && dialog.key === transcriptKey &&
        <SubagentActivity key={transcriptKey + ":" + locale} blocks={workspace.panes[pane]} close={closeDialog}
          onExport={canExportTranscript ? runExport : undefined}
          {...{ history, scope, pane, addHistory, locale, dark, theme, t, busy, onError }} />}
      {dialog.type === "ensembleArchive" && dialog.preset === preset && dialog.chat === chat &&
        <EnsembleArchive key={chat} room={chat} {...{ preset, locale, dark, theme, t, onError }}
          close={() => {
            closeDialog();
            requestAnimationFrame(() => moreButton.current?.focus({ preventScroll: true }));
          }} />}
      {dialog?.type === "ensembleTrace" && dialog.chat === chat && dialog.participant === privateParticipant &&
        <EnsembleTraceDialog participant={privateParticipant} active={workspace.ensemble.some((scene) =>
          Object.hasOwn(workspace.ensembleActivity[scene.id] || {}, privateParticipant))}
          expanded={preferences.thoughts} close={closeDialog} {...{ scope, locale, dark, theme, t }} />}
      {dialog.type === "roomActivity" && dialog.chat === chat && workspace.ensemble &&
        <RoomActivityDialog {...thinking} scenes={workspace.ensemble} activity={workspace.ensembleActivity}
          close={closeDialog} debug={preferences.professionalMode ? id => { closeDialog(); openScene(id); } : undefined} t={t} />}
      {dialog.type === "roomShare" && dialog.chat === chat && canShareRoom &&
        <Modal title={t("share_room")} close={closeDialog} t={t}>
          <div className="setting-group">
            {[["room", "export_save", "archive"], ["transcript", "export_chat", "chat_bubble"]].map(([type, label, icon]) =>
              <button type="button" key={type} className="settings-row settings-link"
                onClick={() => { closeDialog(); exportType(type, { conversation: "", agent: "chat" }); }}>
                <Icon name={icon} /><span className="setting-label">{t(label)}</span>
              </button>)}
          </div>
        </Modal>}
      {dialog.type === "copilotHistory" && dialog.chat === chat && copilotInput && (!dialog.trace || preferences.professionalMode) &&
        <CopilotHistoryDialog key={JSON.stringify([chat, dialog.trace, locale])} trace={dialog.trace} close={closeDialog}
          branch={loadedEnsemble ? (block, mode, scene) => { closeDialog(); branch(block, mode, scene); } : undefined}
          {...{ scope, locale, dark, theme, t }} />}
      {dialog?.type === "settings" && settings && <Settings key={dialog.page || "home"} {...{ settings, workspace, preferences, locale, t, subscribeModelHelp }}
        initialPage={dialog.page} setPreferences={savePreferences} close={closeDialog} update={saveSettings}
        renderPlugins={(close) => <Plugins {...{ workspace, locale, t, close }} />} />}
      {dialog?.type === "text" && <TextDialog key={dialog.title} {...{ dialog, t, run }}
        close={dialog.returnTo ? () => show(dialog.returnTo) : closeDialog} />}
      {dialog?.type === "confirm" && <Confirm {...{ dialog, t, run }} close={closeDialog} />}
      {dialog?.type === "contextSettings" && <Modal title={contextSettingsTitle} t={t} close={closeDialog}>
        <div className="setting-group">
          <button type="button" className="settings-row settings-link" disabled={busy} onClick={editPrompt}>
            <Icon name="edit" /><span className="setting-label">{t("system_prompt")}</span>
            <span className="directional"><Icon name="chevron_right" /></span>
          </button>
          <SettingToggle label={t("agentic_search")} detail={t("agentic_search_hint")}
            leading={<Icon name="search" />}
            disabled={busy} checked={config.agentic_search !== false}
            onChange={(enabled) => run(() => send("save_search_mode", context({ enabled })))} />
        </div>
        {chat && role === "env" && <button type="button" className="settings-row settings-link destructive" disabled={busy} onClick={() => setDialog({
          type: "confirm", title: t("reset_world"), message: t("reset_world_question"), label: t("reset"), danger: true,
          submit: () => send("reset_world", context()),
        })}><Icon name="delete" />{t("reset_world")}</button>}
      </Modal>}
      {dialog?.type === "presetManagement" && <Modal title={t("preset_management")} t={t} close={closeDialog}>
        <div className="setting-group">
          {["preset", "save"].map((type) => <button type="button" key={type} className="settings-row settings-link" disabled={busy}
            onClick={() => { exportType(type, { name: config.name || "MiniRP" }); closeDialog(); }}>
            <Icon name={type === "preset" ? "auto_stories" : "archive"} /><span className="setting-label">{t("export_" + type)}</span>
          </button>)}
        </div>
        <button type="button" className="settings-row settings-link destructive" disabled={busy}
          onClick={() => confirmDelete({ id: preset, name: config.name || t("preset") }, "preset")}>
          <Icon name="delete" />{t("delete_preset")}
        </button>
      </Modal>}
    </>}</Surface>
    {Object.values(workspace.interactions).map((item) => <WorkspaceInteraction key={item.id} {...{ item, t, run, theme, dark }} />)}
    <Surface>{ensembleRoom && workspace.roomNetwork && <RoomNetworkRecovery state={workspace.roomNetwork}
      retry={retryNetwork} leave={() => select("home", { preset })} t={t} />}</Surface>
  </div>;
}

const preferred = loadPreferences().locale;
loadLanguage(resolveLocale(preferred ? [preferred] : navigator.languages)).finally(() =>
  createRoot(document.getElementById("app")).render(<App />)).catch(() => {});
