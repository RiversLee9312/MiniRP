import { useEffect, useRef, useState } from "react";
import { assetUrl, send } from "./api.js";
import { FileChoice, Icon, Modal } from "./ui.jsx";
import "./chat-avatar.css";

export function ProfileAvatar({ className, name, source, children }) {
  const [failed, setFailed] = useState("");
  return <span className={className} aria-hidden="true">
    {children ?? (source && failed !== source
      ? <img key={source} alt="" src={source} loading="lazy" decoding="async" draggable={false} onError={() => setFailed(source)} />
      : Array.from((name || "").trim())[0])}
  </span>;
}

export function ChatAvatar({ preset, chat, conversation = "", avatar, name, preview }) {
  const source = preview ?? (avatar?.id && preset && chat ? assetUrl("minirp://assets/minirp.attachments/" + avatar.id,
    { preset, chat, conversation }, { mode: "chat_avatar", inline: "1" }) : "");
  return <ProfileAvatar className="chat-avatar" name={name} source={source} />;
}

// Render the same square crop for the preview and upload. Re-encoding also
// discards camera metadata and bounds the image sent to the desktop host.
async function crop(file) {
  const image = await createImageBitmap(file);
  try {
    const size = Math.min(image.width, image.height);
    if (!size) throw new Error();
    const canvas = document.createElement("canvas");
    canvas.width = canvas.height = Math.min(512, size);
    const context = canvas.getContext("2d");
    context.imageSmoothingQuality = "high";
    context.drawImage(image, (image.width - size) / 2, (image.height - size) / 2, size, size, 0, 0, canvas.width, canvas.height);
    return canvas.toDataURL("image/png");
  } finally { image.close(); }
}

export function ChatSettingsDialog({ target, close, t }) {
  const { preset, chat, conversation, canRename, canGenerateTitle } = target;
  const nameInput = useRef(null);
  const [name, setName] = useState(target.name);
  const [preview, setPreview] = useState();
  const [savedPicture, setSavedPicture] = useState();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const changedName = canRename && name.trim() !== target.name.trim();
  const changedPicture = preview !== savedPicture;
  const dirty = changedName || changedPicture;
  const limit = conversation ? 120 : 180;
  const valid = dirty && (!changedName || (name.trim().length > 0 && name.length <= limit && !/\p{Cc}/u.test(name.trim())));
  const hasPicture = savedPicture === undefined ? Boolean(target.avatar?.id) : Boolean(savedPicture);
  useEffect(() => {
    if (!target.focusName) return;
    const frame = requestAnimationFrame(() => {
      nameInput.current?.focus();
      nameInput.current?.select();
    });
    return () => cancelAnimationFrame(frame);
  }, [target.focusName]);
  async function choose([file]) {
    setBusy(true);
    setError("");
    try { setPreview(await crop(file)); }
    catch { setError(t("attachment_read_failed")); }
    finally { setBusy(false); }
  }
  async function save(generate = false) {
    if (busy || (generate ? !canGenerateTitle || dirty : !valid)) return;
    setBusy(true);
    setError("");
    try {
      const scope = { preset, chat, conversation };
      if (changedPicture) {
        const avatar = preview ? { mime: "image/png", base64: preview.split(",")[1] } : null;
        await send("set_chat_avatar", { ...scope, avatar });
        // The host commits pictures separately. Retrying a failed rename
        // must not upload the same picture a second time.
        setSavedPicture(preview);
      }
      if (generate) await send("generate_title", scope);
      else if (changedName)
        await send(conversation ? "rename_ensemble_chat" : "rename", { ...scope, name: name.trim() });
      close();
    } catch (failure) { setError(failure.message); }
    finally { setBusy(false); }
  }
  return <Modal title={t("chat_settings")} close={close} closeDisabled={busy} t={t} className="chat-settings-dialog">
    <form className="chat-profile" aria-busy={busy} onSubmit={event => { event.preventDefault(); save(); }}>
      <section className="chat-profile-picture" aria-label={t("chat_avatar")}>
        <ChatAvatar {...target} name={name.trim() || target.placeholder} preview={preview} />
        {!canRename && <strong dir="auto">{target.name || target.placeholder}</strong>}
        <div className="chat-avatar-controls">
          <FileChoice label={t("chat_avatar_choose")} icon="image" className="tonal" disabled={busy}
            accept="image/png,image/jpeg,image/webp" choose={choose} />
          {(hasPicture || preview) && <button type="button" className="text-button" disabled={busy || preview === ""}
            onClick={() => { setError(""); setPreview(hasPicture ? "" : savedPicture); }}>
            <Icon name="refresh" />{t("chat_avatar_reset")}
          </button>}
        </div>
      </section>
      {canRename && <div className="chat-profile-name">
        <label>{t("chat_name")}
          <input ref={nameInput} type="text" dir="auto" maxLength={limit} readOnly={busy} value={name}
            placeholder={target.placeholder} onChange={event => setName(event.target.value)} />
        </label>
        {canGenerateTitle && <button type="button" className="text-button" disabled={busy || dirty}
          onClick={() => save(true)}><Icon name="auto_awesome" />{t("generate_title")}</button>}
      </div>}
      {error && <p className="destructive" role="alert">{error}</p>}
      <div className="actions">
        <button type="button" className="text-button" disabled={busy} onClick={close}>{t("cancel")}</button>
        <button type="submit" className="filled" disabled={busy || !valid}>{t("save")}</button>
      </div>
    </form>
  </Modal>;
}
