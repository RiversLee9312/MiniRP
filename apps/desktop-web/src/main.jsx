import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import { assetUrl, download, request, send, setInterfaceLocale } from "./api.js";
import { subagentSummary, traceHistory, traceRows } from "./subagent-traces.js";
import { RoomNetworkRecovery } from "./EnsembleRoom.jsx";
import { pluginAttachmentTypes } from "./WorkspaceTools.jsx";
import { Modal, Notice, Surface } from "./ui.jsx";
import { RoomLoading } from "./RoomLoading.jsx";
import { WorkspaceBackdrop } from "./HomeWallpaper.jsx";
import { WorkspaceDialogs } from "./WorkspaceDialogs.jsx";
import { WorkspaceInteraction } from "./WorkspaceInteraction.jsx";
import { Sidebar } from "./WorkspaceSidebar.jsx";
import { useWorkspace } from "./useWorkspace.js";
import { useWorkspaceHistory } from "./useWorkspaceHistory.js";
import { useConversationDraft } from "./useConversationDraft.js";
import { WorkspaceComposer } from "./WorkspaceComposer.jsx";
import { useCopilotNavigation } from "./useCopilotNavigation.js";
import { loadInitialWorkspaceLanguage, useWorkspacePreferences } from "./useWorkspacePreferences.js";
import { WorkspaceToolbar } from "./WorkspaceToolbar.jsx";
import { useWorkspaceAppearance } from "./useWorkspaceAppearance.js";
import { conversationSubmission } from "./conversationSubmission.js";
import { useWorkspaceLibrary } from "./useWorkspaceLibrary.js";
import { WorkspaceSceneStrip } from "./WorkspaceSceneStrip.jsx";
import { useConversationNavigation } from "./useConversationNavigation.js";
import { WorkspaceConversation } from "./WorkspaceConversation.jsx";
import { buildWorkspaceMenus } from "./workspaceMenus.jsx";
import "./styles.css";

function App() {
  const [dialog, setDialog] = useState(null);
  const { sidebar, setSidebar, compact, menuButton, closeLibrary } = useWorkspaceLibrary();
  const [sending, setSending] = useState(false);
  const [notice, setNotice] = useState("");
  const run = useCallback(async (action) => {
    setNotice("");
    try { return await action(); }
    catch (error) { setNotice(error.message); }
  }, []);
  const { preferences, settings, setSettings, dark, locale, t, savePreferences } = useWorkspacePreferences(run);
  useLayoutEffect(() => setInterfaceLocale(locale), [locale]);
  const [link, setLink] = useState("");
  const [attachmentType, setAttachmentType] = useState("");
  const currentAction = useRef(null);
  const moreButton = useRef(null);
  const workspacePane = useRef(null);
  const onError = useCallback((message) => setNotice(message), []);
  const onLink = useCallback((url) => { if (/^https?:\/\//i.test(url || "")) setLink(url); }, []);
  const modelHelpListener = useRef(null);
  const modelHelpEvent = useCallback((event) => modelHelpListener.current?.(event), []);
  const subscribeModelHelp = useCallback((listener) => {
    modelHelpListener.current = listener;
    return () => { if (modelHelpListener.current === listener) modelHelpListener.current = null; };
  }, []);
  const { workspace, connected, addHistory } = useWorkspace(onError, onLink, modelHelpEvent, locale);
  const { preset, chat, conversation, config, busy, generating, privateParticipant } = workspace;
  const { role, setRole, setupPending, presetWorking, navigationBusy, presetExitLocked, roomPreset, context, openingScene,
    openScene, select, presenceUpdating, setPresence, startConversation, createPreset, openPreset, openHomePreset, closeAgentPage } =
    useConversationNavigation({ workspace, sending, connected, locale, t, run, workspacePane, setSidebar });
  const { background, wallpaper, theme } = useWorkspaceAppearance(workspacePane, {
    preset, appearance: config.appearance, plugins: workspace.plugins, dark,
  });
  const loadedEnsemble = Boolean(chat) && workspace.ensemble !== null;
  const pane = role === "chat" && loadedEnsemble ? "ensemble" : role;
  const ensembleRoom = pane === "ensemble";
  const inlineNetworkRecovery = role === "chat" && !loadedEnsemble && Boolean(chat && workspace.roomNetwork);
  const worldNetworkRecovery = role === "env" && chat && workspace.roomNetwork;
  const canResumeRun = connected && !ensembleRoom && !busy && !generating[role] && workspace.recoverableRuns[role];
  const copilot = workspace.copilot;
  const camera = ensembleRoom && workspace.ensembleCamera;
  const copilotInput = role === "chat" && copilot.enabled && (!ensembleRoom || camera);
  const roomQuestion = role === "chat" && workspace.roomQuestion?.room === chat ? workspace.roomQuestion : null;
  const question = roomQuestion || (copilotInput ? copilot.question : null);
  const questionPanel = roomQuestion ? { question: roomQuestion } : copilot;
  const framedComposer = copilotInput || Boolean(roomQuestion);
  const watching = ensembleRoom && copilot.enabled && !camera;
  const thinking = { cast: workspace.participants, avatars: config.appearance?.character_avatars, preset, locale };
  const privateChat = ensembleRoom && Boolean(privateParticipant);
  const privatePerson = privateChat && workspace.participants.find((person) => person.id === privateParticipant);
  const history = workspace.history[pane];
  const mainBlocks = useMemo(() => traceRows(workspace.panes[pane], ""), [workspace.panes[pane]]);
  const mainHistory = useMemo(() => traceHistory(history, ""), [history]);
  const subagents = useMemo(() => subagentSummary(workspace.panes[pane], history), [workspace.panes[pane], history]);
  const scope = useMemo(() => ({ preset, room: role === "preset" ? "" : chat,
    conversation: role === "chat" ? conversation : "", agent: role }), [preset, chat, conversation, role]);
  const roomDraftAgent = workspace.draft?.agent || "chat";
  const roomDraft = workspace.ensemble && roomDraftAgent === "chat" && !workspace.draft?.conversation
    ? null : workspace.draft;
  const editingSceneBranch = watching && conversation && roomDraftAgent === "chat" && roomDraft?.conversation === conversation &&
    workspace.ensemble.some(scene => scene.id === conversation && (!scene.single_threaded || scene.player_joined));
  const routeKey = JSON.stringify([role, preset, role === "preset" ? "" : chat, role === "chat" ? conversation : "", camera]);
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
  const { draft, changeDraft, clearSentDraft, quoteReply, addFiles } = useConversationDraft({
    preset, chat, conversation, role, roomQuestion, question, copilotInput, roomDraft,
    roomDraftAgent, presetDraft: workspace.presetDraft, setNotice, t,
  });

  const sceneTitle = workspace.ensemble?.find((room) => room.id === conversation)?.name;
  const chatPreview = workspace.chats.find((item) => item.id === chat)?.name || workspace.chatPreview;
  const chatTitle = sceneTitle || workspace.title || chatPreview ||
    (chat ? t(loadedEnsemble ? "new_room" : "new_chat") : "");
  const title = role === "preset" ? t("edit_preset")
    : role === "env" ? t("world")
      : privateChat ? privatePerson?.name || t("ensemble_private_messages")
      : chat ? (workspace.untitledBranch && !sceneTitle ? t("branch_title", chatTitle) : chatTitle) : config.name || "MiniRP";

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
  const showRoomActivity = () => setDialog({ type: "roomActivity", chat });
  useWorkspaceHistory({ preset, chat, conversation, connected, ready: workspace.ready, locale, setRole, onError });

  const retryNetwork = () => run(() => send("retry_room_network", { preset, chat }));
  const retryRun = () => run(() => send("resume_run", context({ chat: role === "preset" ? "" : chat, agent: role, locale })));
  const retryReadiness = () => run(() => send("retry_copilot_readiness", { preset, chat }));
  const { openCopilot, closeCopilot } = useCopilotNavigation({
    preset, chat, conversation, loadedEnsemble, camera, scenes: workspace.ensemble, workspacePane,
    autoOpen: watching && !conversation && !roomQuestion && !navigationBusy && !workspace.branchDraft?.conversation && !openingScene,
    openScene, run, onError, setNotice, t,
  });
  const branch = useCallback((block, mode, scene = conversation) => run(() => send("branch", { preset, chat, conversation: role === "chat" ? scene : "", block, mode, agent: role, locale })),
    [chat, preset, conversation, role, locale, run]);
  const exportType = (type, extra = {}) => run(() => download({
    type, preset, room: chat, chat, conversation: role === "chat" ? conversation : "",
    agent: role, name: workspace.title || config.name || "MiniRP", ...extra,
  }));
  const runExport = useCallback((runId, name = "MiniRP") => run(() => download({
    type: "transcript", preset, agent: "plugin", run: runId, name,
  })), [preset, run]);
  const chooseFiles = (files) => run(() => addFiles(files, pluginTypes, attachmentType));
  const { submit, sendRoomAnswer, sendCopilot } = conversationSubmission({
    sending, setSending, connected, draft, clearSentDraft, context, preset, chat, locale, role, roomQuestion,
    question, copilotInput, privateChat, ensembleRoom, generating: generating[role], setNotice, run, t,
  });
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
  const canRename = role === "chat" && Boolean(chat) && !privateChat && !camera;
  const userMessage = (block) => (block.kind || block.role) === "user";
  const canGenerateTitle = canRename && !conversation &&
    (workspace.panes.chat.some(userMessage) || workspace.history.chat?.ruler?.some(userMessage) || Boolean(workspace.ensemble));
  const rename = () => setDialog({
    type: "text", title: t("rename"), value: sceneTitle || workspace.title || chatPreview || "",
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
  const home = workspace.ready && role === "chat" && !chat && !workspace.panes[pane].length;
  const requiresStart = home && (roomPreset || config.copilot?.enabled || Boolean(config.chat_agent?.greeting_system_message?.trim()));
  const presenceScene = ensembleRoom && !copilot.enabled && !privateChat && workspace.ensemble.find(scene => scene.id === conversation && scene.singleThreaded);
  const canCompose = framedComposer || privateChat || editingSceneBranch || Boolean(!watching && preset && (role !== "chat" || conversation ||
    !requiresStart && !roomPreset && workspace.ensemble == null) && (!presenceScene || presenceScene.player_joined));
  const joinChat = !roomQuestion && presenceScene && !presenceScene.player_joined;
  const canExportTranscript = role === "preset" || Boolean(chat && !loadedEnsemble);
  const canShareRoom = ensembleRoom && (!conversation || camera);
  const roomPaused = workspace.roomPause?.room === chat && workspace.roomPause.paused;
  const contextSettingsTitle = role === "chat" ? t("conversation_settings") : t("settings") + " · " + t(role === "env" ? "world" : "preset");
  const { roomActions, conversationActions, toolbarActions } = buildWorkspaceMenus({
    t, config, exportType, confirmDelete, canShareRoom, setDialog, chat, role, setRole, home, openPreset, navigationBusy,
    ensembleRoom, conversation, preset, canExportTranscript, presenceScene, presenceUpdating, show, roomPaused, run, context,
    copilotInput, professionalMode: preferences.professionalMode, privateChat, subagents, transcriptKey, privateParticipant,
    setPresence, settings,
  });
  const emptyAgent = role !== "chat" && !mainBlocks.length && !history?.before;
  const loadingPreset = workspace.presets.find((item) => item.id === workspace.roomLoading?.preset);
  const canQuote = canCompose && connected && !sending && (!busy || Boolean(generating[role]) || framedComposer);
  const composer = canCompose && <WorkspaceComposer
    {...{ t, role, scope, draft, changeDraft, chooseFiles, connected, sending, busy, privateChat, ensembleRoom,
      framedComposer, copilotInput, question, questionPanel, roomQuestion, sendRoomAnswer, sendCopilot, submit,
      pluginTypes, attachmentType, setAttachmentType, settings, saveSettings, run, setDialog }}
    generating={Boolean(generating[role])} professionalMode={preferences.professionalMode}
    stop={() => run(() => send("cancel", context({ agent: role })))} />;

  return <div className="app-layout">
    <button aria-label={t("close")} className="scrim" type="button" data-open={sidebar && compact}
      inert={!sidebar || !compact} onClick={closeLibrary} />
    <Sidebar notify={setNotice} workspace={workspace} visible={sidebar} compact={compact} close={closeLibrary} select={select} createPreset={createPreset}
      busy={navigationBusy} setupPending={setupPending} presetsOnly={role === "preset" && setupPending}
      startConversation={startConversation}
      roomActions={roomActions} run={run} t={t} />
    <main ref={workspacePane} className="main" data-copilot-camera={camera} data-background={role === "chat" && Boolean(background)}
      data-home={home} data-background-blur={Boolean(background && config.appearance.background_blur !== false)}
      inert={sidebar && compact}>
      <WorkspaceToolbar
        {...{ t, role, home, background, menuButton, sidebar, presetWorking, presetExitLocked, closeAgentPage, conversation,
          camera, busy, closeCopilot, openScene, privateChat, title, canRename, rename, toolbarActions, preset, conversationActions, moreButton }}
        openMenu={() => setSidebar(true)} />
      {ensembleRoom && conversation && !camera && <WorkspaceSceneStrip
        scenes={workspace.ensemble} {...{ conversation, privateChat, privateParticipant, navigationBusy, openScene, t }} />}
      {wallpaper && <>
        <WorkspaceBackdrop key={wallpaper.assetKey} src={wallpaper.src} onReady={wallpaper.onReady} />
        {role === "chat" && !home && config.appearance.background_blur !== false &&
          <div className="frosted-glass workspace-glass" aria-hidden="true" />}
      </>}
      <WorkspaceConversation {...{ workspace, chatBody, conversation, chat, ensembleRoom, camera, watching, connected, t,
        home, preset, config, requiresStart, roomPreset, wallpaper, dark, navigationBusy, openHomePreset, createPreset,
        startConversation, openingScene, openScene, thinking, worldNetworkRecovery, loadedEnsemble, retryNetwork,
        roomQuestion, copilot, copilotInput, retryReadiness, joinChat, presenceUpdating, setPresence, composer, showRoomActivity,
        openCopilot }} transcript={{ emptyAgent, inlineNetworkRecovery, canResumeRun, presetWorking, role,
          transcriptKey, mainBlocks, mainHistory, pane, addHistory, onError, canQuote, quoteReply, retryRun, privateChat,
          openAction, scope, locale, theme, preferences, busy, branch, canExportTranscript, runExport }} />
    </main>

    <Surface>{notice && <Notice key={notice} message={notice === "provider_authorization_failed" ? t(notice) : notice} close={() => setNotice("")} t={t} />}</Surface>
    <Surface>{workspace.roomLoading && <RoomLoading key={workspace.roomLoading.room}
      loading={workspace.roomLoading} title={loadingPreset?.name} stop={() => run(() => send("cancel"))} t={t} />}</Surface>
    <Surface>{link && <Modal title={t("open_menu")} close={() => setLink("")} t={t}>
      <a href={link} target="_blank" rel="noreferrer" onClick={() => setLink("")}>{link}</a>
    </Modal>}</Surface>
    <WorkspaceDialogs {...{ dialog, workspace, settings, preferences, locale, t, theme, dark, run, closeDialog, setDialog, show,
      conversation, presenceScene, setPresence, transcriptKey, pane, canExportTranscript, runExport, history, scope,
      addHistory, busy, onError, preset, chat, moreButton, privateParticipant, thinking, openScene, canShareRoom,
      exportType, copilotInput, loadedEnsemble, branch, subscribeModelHelp, savePreferences, saveSettings, contextSettingsTitle,
      editPrompt, config, context, role, confirmDelete }} />
    {Object.values(workspace.interactions).map((item) => <WorkspaceInteraction key={item.id} {...{ item, t, run, theme, dark }} />)}
    <Surface>{ensembleRoom && workspace.roomNetwork && <RoomNetworkRecovery state={workspace.roomNetwork}
      retry={retryNetwork} leave={() => select("home", { preset })} t={t} />}</Surface>
  </div>;
}

loadInitialWorkspaceLanguage().finally(() =>
  createRoot(document.getElementById("app")).render(<App />)).catch(() => {});
