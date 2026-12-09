import { useEffect, useState } from "react";
import { upload } from "./api.js";
import { clearSubmittedDraft } from "./workspace.js";

const agentDraftKey = (agent, preset, room, conversation = "") => JSON.stringify([
  agent, preset, agent === "preset" ? "" : room, agent === "chat" ? conversation : "",
]);

export function useConversationDraft({
  preset, chat, conversation, role, roomQuestion, copilotInput, question, roomDraft,
  roomDraftAgent, presetDraft, setNotice, t,
}) {
  const [drafts, setDrafts] = useState({});
  const draftKey = roomQuestion ? JSON.stringify([preset, chat, "room-question", roomQuestion.id])
    : copilotInput ? JSON.stringify([preset, chat, "copilot", question?.id || "message"])
    : agentDraftKey(role, preset, chat, conversation);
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
  useEffect(() => {
    function apply(values, source, agent, room) {
      if (!source) return values;
      const key = agentDraftKey(agent, preset, room, source.conversation);
      return values[key] ? values : { ...values, [key]: {
        text: source.text || "", files: source.attachments || [], action: source.open_ui_action,
      } };
    }
    setDrafts((values) => apply(apply(values, roomDraft, roomDraftAgent, chat),
      presetDraft, "preset", ""));
  }, [roomDraft, roomDraftAgent, presetDraft, preset, chat]);
  async function addFiles(files, pluginTypes, attachmentType) {
    if (files.length + draft.files.length > 20 || files.reduce((total, file) => total + file.size, 0) +
      draft.files.reduce((total, file) => total + (file.size || 0), 0) > 16_000_000)
      throw new Error(t("attachment_too_large"));
    const result = await upload("/api/attachments", files);
    const type = pluginTypes.find((item) => [item.plugin, item.id].join("/") === attachmentType);
    const items = result.files.map((file) => type ? { ...file, plugin: type.plugin, type: type.id } : file);
    setDrafts((current) => ({
      ...current, [draftKey]: { ...draft, ...current[draftKey], files: [...(current[draftKey]?.files || draft.files), ...items] },
    }));
  }
  return { draft, changeDraft, clearSentDraft, quoteReply, addFiles };
}
