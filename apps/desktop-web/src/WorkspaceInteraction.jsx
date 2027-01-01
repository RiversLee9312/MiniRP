import { LoadingDialog } from "./LoadingDialog.jsx";
import { useState } from "react";
import { request, upload } from "./api.js";
import { OpenUi } from "./OpenUi.jsx";
import { DialogFooter, FileChoice, Modal } from "./ui.jsx";
import { localizedNumberFormatter } from "./locale-format.js";

export function WorkspaceInteraction({ item, t, run, theme, dark, locale }) {
  const reply = (result) => request("/api/interactions/" + item.id, result);
  const [responding, setResponding] = useState(false);
  if (item.kind === "web_browser_setup") {
    const offer = item.phase === "offer";
    const answer = (accept) => {
      if (responding) return;
      setResponding(true);
      run(async () => {
        try { await reply({ accept }); }
        finally { setResponding(false); }
      });
    };
    const bytes = item.total || 0;
    const progress = item.phase === "downloading" && bytes > 0;
    const size = localizedNumberFormatter(locale, { maximumFractionDigits: 0 }).format(bytes / 1048576);
    const label = offer ? t("browser_runtime_explanation", size) : t("browser_runtime_" + item.phase);
    if (!offer) return <LoadingDialog title={label} t={t} locale={locale} progress={progress ? (item.received || 0) / bytes : null}
      actionLabel={t("cancel")} onAction={() => answer(false)} disabled={responding} />;
    return <Modal title={t("browser_runtime_title")} t={t} close={() => answer(false)}>
      <p>{label}</p>
      <DialogFooter>
        <button className="text-button" type="button" disabled={responding} onClick={() => answer(false)}>
          {t("browser_runtime_later")}
        </button>
        <button className="filled" type="button" disabled={responding} onClick={() => answer(true)}>
          {t("browser_runtime_continue")}
        </button>
      </DialogFooter>
    </Modal>;
  }
  if (item.kind === "web_preview") {
    return <div className="preview-renderer" aria-hidden="true" style={{ width: Math.max(240, Math.min(768, Number(item.width) || 580)) }}>
      <OpenUi block={item} scope={{}} identity={item.id} preview={item} locale={document.documentElement.lang} dark={Boolean(item.dark)}
        theme={Boolean(item.dark) === dark ? theme : undefined}
        t={t} onPreview={(result) => run(() => reply({ ...result, available: true, offline: true, title: item.open_ui_title }))} />
    </div>;
  }
  const close = () => run(() => reply({ files: [] }));
  return <Modal title={item.name || t("plugin_resource_request")} t={t} close={close}>
    <DialogFooter>
      <button className="text-button" type="button" onClick={close}>{t("cancel")}</button>
      <FileChoice label={t("choose_files")} multiple
        accept={item.arguments?.mimeTypes?.join(",") || (item.picker === "media" ? "image/*,video/*" : undefined)}
        choose={(files) => run(() => upload("/api/picker/" + item.id, files))} />
    </DialogFooter>
  </Modal>;
}
