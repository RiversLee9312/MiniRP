import { useEffect, useState } from "react";
import { upload } from "./api.js";
import { clearSubmittedDraft } from "./workspace.js";

// The question at file selection owns the attachment, even if upload finishes later.
const questionOwners = new WeakMap();
export const filesForChoice = (files, id) => files.filter(file => id && questionOwners.get(file) === id);

const agentDraftKey = (agent, preset, room, conversation = "") => JSON.stringify([
  agent, preset, agent === "preset" ? "" : room, agent === "chat" ? conversation : "",
]);

export function useConversationDraft({
  preset, chat, conversation, role, roomQuestion, question, copilotInput, roomDraft,
  roomDraftAgent, presetDraft, setNotice, t,
}) {
  const [drafts, setDrafts] = useState({});
  // Questions change the submission target, not the room's Copilot editor.
  const draftKey = copilotInput ? agentDraftKey("copilot", preset, chat)
    : roomQuestion ? JSON.stringify([preset, chat, "room-question", roomQuestion.id])
    : agentDraftKey(role, preset, chat, conversation);
  const draft = drafts[draftKey] || { text: "", files: [], action: null };
  const changeDraft = (data) => setDrafts((current) => ({ ...current, [draftKey]: data }));
  const clearSentDraft = (submitted = draft) => setDrafts((current) => clearSubmittedDraft(current, draftKey, submitted));
  function quoteReply(text) {
    const excerpt = text.trim();
    if (!excerpt) return;
    if (excerpt.length > 32768 || draft.files.length >= 20) {
      setNotice(t(excerpt.length > 32768 ? "attachment_quote_too_long" : "core_error_attachment_limit"));
      return;
    }
    const quote = { id: crypto.randomUUID(), kind: "quote", text: excerpt };
    questionOwners.set(quote, question?.id);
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
    if (files.length + draft.files.length > 20) throw new Error(t("core_error_attachment_limit"));
    const result = await upload("/api/attachments", files);
    const type = pluginTypes.find((item) => [item.plugin, item.id].join("/") === attachmentType);
    const items = result.files.map((file) => type ? { ...file, plugin: type.plugin, type: type.id } : file);
    for (const item of items) questionOwners.set(item, question?.id);
    setDrafts((current) => ({
      ...current, [draftKey]: { ...draft, ...current[draftKey], files: [...(current[draftKey]?.files || []), ...items] },
    }));
  }
  return { draft, changeDraft, clearSentDraft, quoteReply, addFiles };
}
