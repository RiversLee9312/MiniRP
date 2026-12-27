import { useLayoutEffect, useRef } from "react";
import { ActionMenu } from "./ActionMenu.jsx";
import { AttachmentList } from "./AttachmentPreview.jsx";
import { QuoteAttachment } from "./MessageBlock.jsx";
import { FileChoice, Icon, IconButton } from "./ui.jsx";

export function Composer({ draft, change, attachments, addFiles, removeFile, submit, stop, t, role, scope,
  generating, sending, disabled, locked = false, modelPicker, inlineModels, delivery = "both", prompt,
  header, activity }) {
  const input = useRef(null);
  const systemOnly = delivery === "system";
  const canSend = !disabled && !locked && (draft.trim() || attachments.length > 0);
  const inputLabel = t(prompt || (systemOnly ? "system_message" : "input_hint"));
  useLayoutEffect(() => {
    const area = input.current;
    area.style.height = "auto";
    area.style.height = Math.min(area.scrollHeight, 160) + "px";
  }, [draft]);
  return <form className="composer" data-copilot={Boolean(activity)} data-locked={locked || undefined}
    onSubmit={(event) => { event.preventDefault(); if (canSend) submit(systemOnly); }}
    onDragOver={(event) => { if (addFiles && !locked && (!disabled || systemOnly)) event.preventDefault(); }}
    onDrop={(event) => { if (addFiles) { event.preventDefault(); if (!disabled && !locked) addFiles(Array.from(event.dataTransfer.files)); } }}>
    {header}
    <AttachmentList files={attachments} remove={locked ? null : removeFile} scope={scope} t={t}
      quote={(file) => <QuoteAttachment key={file.id} file={file} t={t} onRemove={locked ? undefined : () => removeFile(file.id)} />} />
    <textarea ref={input} value={draft} onChange={(event) => change(event.target.value)} rows="1"
      disabled={locked} aria-label={inputLabel} placeholder={role === "preset" ? t("describe_changes") : inputLabel}
      onKeyDown={(event) => {
        if (event.key !== "Enter" || event.shiftKey || event.nativeEvent.isComposing || event.keyCode === 229) return;
        event.preventDefault();
        if (canSend) submit(systemOnly);
      }} />
    <div className="composer-actions" data-inline-models={inlineModels}>
      {(addFiles || inlineModels && modelPicker) && <div className="composer-tools">
        {addFiles && <FileChoice label={t("add_attachment")} icon="add" disabled={disabled || locked} choose={addFiles} multiple
          iconOnly className="icon-button tonal attach-button" />}
        {inlineModels && modelPicker}
      </div>}
      {activity}
      <div className="composer-submit">
        {delivery === "both" && (draft.trim() || attachments.length > 0) && <ActionMenu
          label={t("more_options")} disabled={disabled || locked}
          groups={[[{ label: t("send_as_system"), icon: "settings", select: () => submit(true) }]]} />}
        {generating && <IconButton className="stop-action" icon="stop" label={t("stop")} onClick={stop} />}
        <button className="filled send-action" disabled={!canSend} type="submit"><Icon name="arrow_upward" />
          {t(sending ? "sending" : systemOnly ? "send_as_system" : generating ? "steer" : "send")}</button>
      </div>
    </div>
    {!inlineModels && modelPicker}
  </form>;
}
