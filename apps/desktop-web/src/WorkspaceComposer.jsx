import { useState } from "react";
import { Composer } from "./Composer.jsx";
import { CopilotActivity, CopilotPanel } from "./CopilotWindow.jsx";
import { ComposerModelPickers, modelAssignmentKey } from "./ModelSettings.jsx";
import { Select } from "./ui.jsx";
import { filesForChoice } from "./useConversationDraft.js";

export function WorkspaceComposer({
  t, role, scope, draft, changeDraft, chooseFiles, connected, sending, busy, privateChat, ensembleRoom,
  framedComposer, roomPaused, copilotInput, question, questionPanel, roomQuestion, sendRoomAnswer, sendCopilot, submit,
  pluginTypes, attachmentType, setAttachmentType, settings, saveSettings, run, setDialog,
  generating, professionalMode, stop,
}) {
  const [assigningModel, setAssigningModel] = useState(false);
  const locked = role === "chat" && roomPaused;
  return <div className="composer-deck">
    {pluginTypes.length > 0 && <label className="model-picker plugin-attachment-type">
      <span>{t("add_attachment")}</span>
      <Select value={attachmentType} onChange={(event) => setAttachmentType(event.target.value)} disabled={locked}>
        <option value="">{t("choose_files")}</option>
        {pluginTypes.map((item) => <option key={item.plugin + "/" + item.id} value={item.plugin + "/" + item.id}>{item.title || item.id}</option>)}
      </Select>
    </label>}
    <Composer t={t} role={role} scope={scope} draft={draft.text} change={(text) => changeDraft({ ...draft, text })}
      attachments={draft.files} addFiles={chooseFiles} removeFile={(id) => changeDraft({ ...draft, files: draft.files.filter((file) => file.id !== id) })}
      generating={connected && !copilotInput && !ensembleRoom && generating} sending={sending} locked={locked}
      disabled={!connected || sending || (!framedComposer && busy && !generating)}
      delivery={framedComposer ? "user" : privateChat ? "system" : "both"}
      header={framedComposer && <CopilotPanel key={question?.id || "status"} info={questionPanel} paused={locked}
        answer={optionId => (roomQuestion ? sendRoomAnswer : sendCopilot)("", optionId, filesForChoice(draft.files, question?.id))} disabled={!connected || sending} t={t} />}
      activity={framedComposer && <CopilotActivity info={questionPanel} t={t} />}
      prompt={question ? "copilot_answer_hint" : copilotInput ? "copilot_message_hint" : undefined}
      submit={submit} stop={stop}
      inlineModels
      modelPicker={professionalMode && !framedComposer && settings && <ComposerModelPickers key={role} role={role} settings={settings} t={t} disabled={busy || assigningModel}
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
    {locked && !framedComposer && <p className="copilot-paused-hint" role="status">{t("core_error_room_paused")}</p>}
  </div>;
}
