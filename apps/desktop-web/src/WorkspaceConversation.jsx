import { Transcript } from "./Conversation.jsx";
import { EnsembleOverview, RoomNetworkRecovery, RoomThinking } from "./EnsembleRoom.jsx";
import { CopilotWindow } from "./CopilotWindow.jsx";
import { Icon } from "./ui.jsx";
import { PresetHome } from "./PresetHome.jsx";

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

export function WorkspaceConversation({
  workspace, chatBody: bodyRef, conversation, chat, ensembleRoom, camera, watching, connected, t, home, preset, config,
  requiresStart, roomPreset, wallpaper, dark, navigationBusy, openHomePreset, createPreset, startConversation,
  openingScene, openScene, thinking, worldNetworkRecovery, loadedEnsemble, retryNetwork, roomQuestion, copilot,
  copilotInput, retryReadiness, joinChat, presenceUpdating, setPresence, composer, showRoomActivity, openCopilot, transcript,
}) {
  const { emptyAgent, inlineNetworkRecovery, canResumeRun, presetWorking, role, transcriptKey, mainBlocks, mainHistory,
    pane, addHistory, onError, canQuote, quoteReply, retryRun, privateChat, openAction, scope, locale, theme, preferences,
    busy, branch, canExportTranscript, runExport } = transcript;
  function renderConversation() {
    if (!workspace.ready) return <p className="empty" role="status">{t(connected ? "running" : "connection_failed")}</p>;
    if (home) return <PresetHome key={preset} name={preset ? config.name || t("preset") : ""}
            startLabel={requiresStart ? t(roomPreset ? "new_room" : "new_chat") : undefined}
            wallpaper={wallpaper?.layoutKey || ""}
            dark={dark}
            busy={navigationBusy} openPreset={openHomePreset} {...{ t, createPreset, startConversation }} />;
    if (openingScene?.chat === chat && openingScene.id !== conversation) return <div className="agent-session-opening" role="status">
            <span aria-hidden="true" /><span aria-hidden="true" /><p>{t("agent_session_loading")}</p>
          </div>;
    if (camera && !conversation) return <p className="empty copilot-selecting" role="status">{t("copilot_selecting_chat")}</p>;
    if (ensembleRoom && !conversation) return <EnsembleOverview key={`overview:${chat}`} scenes={workspace.ensemble} groups={workspace.ensembleGroups}
            {...thinking} open={openScene} disabled={navigationBusy} t={t} />;
    if (!preset) return null;
    if (emptyAgent && !inlineNetworkRecovery && !canResumeRun) return <section className="agent-empty">
            {!presetWorking && <><span className="welcome-emblem"><Icon name={role === "env" ? "language" : "edit"} /></span>
              <h2>{t("describe_changes")}</h2></>}
          </section>;
    return <Transcript key={transcriptKey} blocks={mainBlocks} contextKey={transcriptKey} history={mainHistory} pane={pane}
            addHistory={addHistory} onHistoryError={onError} quoteReply={canQuote ? quoteReply : undefined}
            latestAccessory={inlineNetworkRecovery
              ? <RoomNetworkRecovery state={workspace.roomNetwork} retry={retryNetwork} t={t} />
              : canResumeRun && <button type="button" className="text-button" onClick={retryRun}>{t("retry")}</button>}
            openAction={watching || copilotInput || privateChat || joinChat ? undefined : openAction} {...{ scope, locale, dark, theme,
            expanded: preferences.thoughts, busy, branchBusy: busy && !ensembleRoom, t, branch,
            runExport: canExportTranscript ? runExport : undefined }} />;
  }

  return (
    <div ref={bodyRef} className="chat-body" data-scene={ensembleRoom && Boolean(conversation) && !camera || undefined}>
      {worldNetworkRecovery && <RoomNetworkRecovery state={workspace.roomNetwork} retry={retryNetwork}
        roomPaused={loadedEnsemble} t={t} />}
      {!connected && workspace.ready && <p className="connection-status" role="status">{t("reconnect_host")}</p>}
      {renderConversation()}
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
  );
}
