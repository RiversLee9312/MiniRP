import { LoadingStatus } from "./LoadingStatus.jsx";
import { useEffect, useState } from "react";
import { Transcript } from "./Conversation.jsx";
import { interfaceMessage } from "./interfaceMessages.js";
import { EnsembleOverview, RoomNetworkRecovery, RoomThinking } from "./EnsembleRoom.jsx";
import { CopilotWindow } from "./CopilotWindow.jsx";
import { ChatBubbles } from "./ChatBubbles.jsx";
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

function OpeningStatus({ t }) {
  const [visible, setVisible] = useState(false);
  useEffect(() => {
    const timer = setTimeout(() => setVisible(true), 120);
    return () => clearTimeout(timer);
  }, []);
  return visible && <div className="agent-session-opening">
    <LoadingStatus title={t("agent_session_loading")} />
  </div>;
}

export function WorkspaceConversation({
  upgradePreset, workspace, chatBody: bodyRef, conversation, chat, ensembleRoom, camera, watching, connected, t, home, preset, config,
  requiresStart, roomPreset, wallpaper, dark, navigationBusy, openHomePreset, createPreset, startConversation,
  opening, openScene, thinking, worldNetworkRecovery, loadedEnsemble, retryNetwork, roomQuestion, copilot,
  copilotInput, retryReadiness, joinChat, presenceUpdating, setPresence, composer, roomPaused, showRoomActivity, openCopilot, transcript,
}) {
  const { emptyAgent, inlineNetworkRecovery, canResumeRun, presetWorking, role, transcriptKey, mainBlocks, mainHistory,
    pane, addHistory, onError, canQuote, quoteReply, retryRun, privateChat, openAction, scope, locale, theme, preferences,
    busy, branch, retryAnchor, canExportTranscript, runExport } = transcript;
  function renderConversation() {
    if (home) return <PresetHome key={preset} name={preset ? config.name || t("preset") : ""}
            startLabel={requiresStart && !workspace.presetUpgrade ? t(roomPreset ? "new_room" : "new_chat") : undefined}
            wallpaper={wallpaper?.layoutKey || ""}
            dark={dark} required={workspace.presetUpgrade}
            busy={workspace.presetUpgrade ? !connected : navigationBusy} openPreset={openHomePreset} upgradePreset={upgradePreset} {...{ t, createPreset, startConversation }} />;
    if (camera && !conversation) return <p className="empty copilot-selecting" role="status">{t("copilot_selecting_chat")}</p>;
    if (ensembleRoom && !conversation) return <EnsembleOverview key={`overview:${chat}`} chat={chat} scenes={workspace.ensemble} groups={workspace.ensembleGroups}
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
              : canResumeRun && <div role="status">
                {workspace.runFailures?.[role] && <p dir="auto">{interfaceMessage(locale, workspace.runFailures[role], workspace.runFailures[role].message)}</p>}
                <button type="button" className="text-button" onClick={retryRun}>{t("continue_generation")}</button>
              </div>}
            openAction={watching || copilotInput || privateChat || joinChat || roomPaused ? undefined : openAction} {...{ scope, locale, dark, theme,
            expanded: preferences.thoughts, busy, branchBusy: busy && !ensembleRoom, t, branch, retryAnchor,
            runExport: canExportTranscript ? runExport : undefined }} />;
  }

  return <>
    <div ref={bodyRef} className="chat-body" aria-busy={Boolean(opening)} inert={Boolean(opening)}
      data-scene={ensembleRoom && Boolean(conversation) && !camera || undefined}>
      {worldNetworkRecovery && <RoomNetworkRecovery state={workspace.roomNetwork} retry={retryNetwork}
        roomPaused={loadedEnsemble} t={t} />}
      {!connected && <p className="connection-status" role="status">{t("reconnect_host")}</p>}
      {renderConversation()}
      {roomPaused ? <footer ref={measureComposer} className="composer-region">{composer}</footer>
        : ensembleRoom && !conversation && !camera && !roomQuestion ? <footer ref={measureComposer} className="ensemble-footer">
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
      {ensembleRoom && copilot.enabled && <CopilotWindow key={`copilot-window:${chat}`} info={copilot} open={openCopilot} visible={watching && !roomQuestion} {...{ locale, t }} />}
      {loadedEnsemble && !workspace.presetUpgrade && <ChatBubbles key={preset + "/" + chat}
        visible={ensembleRoom ? conversation : ""} {...{ workspace, connected, openScene, navigationBusy, locale, t, onError }} />}
    </div>
    {opening && !workspace.roomLoading && <OpeningStatus t={t} />}
  </>;
}
