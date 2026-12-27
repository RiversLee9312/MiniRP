function questionAnswer(payload, questionId, text, optionId, attachments, locale) {
  const body = { preset: payload.preset, chat: payload.chat, question: questionId, attachments, locale };
  if (optionId !== undefined) body.optionId = optionId;
  else body.text = text;
  return body;
}

export function conversationSubmission({
  send, sending, setSending, connected, draft, clearSentDraft, context, preset, chat, locale, role, roomQuestion,
  upgradeAvailable, question, copilotInput, privateChat, ensembleRoom, roomPaused, generating, setNotice, run, t,
}) {
  function sendCopilot(text, optionId, attachments = []) {
    if (roomPaused || sending || !connected || (!text && optionId === undefined && !attachments.length)) return;
    setSending(true);
    return run(async () => {
      try {
        if (question) {
          await send("answer_room_question",
            questionAnswer({ preset, chat }, question.id, text, optionId, attachments, locale));
        } else {
          await send("copilot_input", { preset, chat, text, attachments, question: "", locale });
        }
        clearSentDraft({ ...draft, text: optionId === undefined ? draft.text : null, files: attachments, action: null });
      } finally { setSending(false); }
    });
  }
  function submit(asSystem = false, reply = null) {
    if (sending || !connected) return;
    if (roomPaused && (roomQuestion || copilotInput || ensembleRoom)) return;
    const text = (reply?.text || draft.text).trim();
    if (roomQuestion) { if (text || draft.files.length) sendRoomAnswer(text); return; }
    if (copilotInput) { if (!asSystem && !reply) sendCopilot(text, undefined, draft.files); return; }
    if (ensembleRoom && roomPaused) return;
    if (privateChat) {
      if ((!text && !draft.files.length) || reply) return;
      asSystem = true;
    }
    if (!text && !draft.files.length) return;
    const steering = !ensembleRoom && Boolean(generating);
    const upgrade = role === "preset" && draft.upgrade && !reply && !asSystem && !draft.action;
    if (upgrade && (steering || !upgradeAvailable)) return;
    const attachments = reply ? [] : draft.files;
    const operation = steering ? "steer" : asSystem && !attachments.length ? "system_message" : "message";
    if (attachments.length > 20) {
      setNotice(t("core_error_attachment_limit"));
      return;
    }
    setSending(true);
    return run(async () => {
      try {
        await send(operation, context({
          text, agent: role, role: asSystem ? "system" : "user",
          editor_turn: role === "preset", ...(upgrade && { preset_upgrade: true }), attachments, open_ui_action: asSystem ? undefined : reply?.action || draft.action, locale,
        }));
        if (!reply) clearSentDraft();
      } finally { setSending(false); }
    });
  }
  function sendRoomAnswer(text, optionId, attachments = draft.files) {
    if (roomPaused || sending || !connected || !roomQuestion) return;
    setSending(true);
    return run(async () => {
      try {
        await send("answer_room_question",
          questionAnswer({ preset, chat }, roomQuestion.id, text, optionId, attachments, locale));
        clearSentDraft({ ...draft, text: optionId === undefined ? draft.text : null, files: attachments, action: null });
      } finally { setSending(false); }
    });
  }
  return { submit, sendRoomAnswer, sendCopilot };
}
