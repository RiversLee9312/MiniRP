import { Fragment } from "react";
import { send } from "./api.js";
import { ChatSettingsDialog } from "./ChatAvatar.jsx";
import { CopilotHistoryDialog } from "./CopilotWindow.jsx";
import { EnsembleArchive, EnsembleTraceDialog, PresenceNoteDialog, RoomActivityDialog } from "./EnsembleRoom.jsx";
import { Settings } from "./Settings.jsx";
import { SubagentActivity } from "./SubagentActivity.jsx";
import { Confirm, Icon, Modal, SettingToggle, Surface, TextDialog } from "./ui.jsx";
import { Plugins } from "./WorkspaceTools.jsx";

export function WorkspaceDialogs({ dialog, workspace, settings, preferences, locale, t, theme, dark, run, closeDialog, setDialog, show,
  conversation, presenceScene, setPresence, transcriptKey, pane, canExportTranscript, runExport, history, scope,
  addHistory, busy, onError, preset, chat, moreButton, privateParticipant, thinking, openScene, canShareRoom,
  exportType, copilotInput, loadedEnsemble, branch, subscribeModelHelp, savePreferences, saveSettings, contextSettingsTitle,
  editPrompt, config, context, role, confirmDelete }) {
  return <Surface>{dialog && <Fragment key={dialog.type}>
      {dialog.type === "chatSettings" && dialog.preset === preset && dialog.chat === chat && dialog.conversation === conversation &&
        <ChatSettingsDialog key={dialog.editorId} target={dialog} close={() => setDialog(current => current === dialog ? null : current)} t={t} />}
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
        <CopilotHistoryDialog key={JSON.stringify([chat, dialog.trace, locale])} trace={dialog.trace} close={closeDialog} scenes={workspace.ensemble}
          branch={loadedEnsemble ? (...args) => { closeDialog(); return branch(...args); } : undefined}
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
    </Fragment>}</Surface>;
}
