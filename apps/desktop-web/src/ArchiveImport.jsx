import { useEffect, useId, useRef, useState } from "react";
import { upload } from "./api.js";
import { FileChoice, Icon, Modal, Surface } from "./ui.jsx";

export function ArchiveImport({ t, disabled, run, notify, visible = true }) {
  const [expanded, setExpanded] = useState(false);
  const [help, setHelp] = useState(false);
  const menuId = useId();
  const frame = useRef(null);
  const trigger = useRef(null);
  const closeMenu = () => {
    setExpanded(false);
    trigger.current?.focus();
  };
  useEffect(() => {
    if (visible) return;
    setExpanded(false);
    setHelp(false);
  }, [visible]);
  useEffect(() => {
    if (!expanded) return;
    function dismissOutside(event) {
      if (!frame.current?.contains(event.target)) setExpanded(false);
    }
    document.addEventListener("pointerdown", dismissOutside);
    return () => document.removeEventListener("pointerdown", dismissOutside);
  }, [expanded]);
  const importFiles = (type, files) => {
    closeMenu();
    return run(async () => {
      try {
        const { changed } = await upload("/api/import/" + type, files);
        notify(t(changed ? "workspace_imported" : "workspace_already_imported"));
      } catch (error) {
        if (error.code !== "workspace_import_failed") throw error;
        throw new Error(t("workspace_import_failed"));
      }
    });
  };

  return <div className="archive-import" ref={frame} onKeyDown={(event) => {
    if (event.key !== "Escape" || !expanded) return;
    event.preventDefault();
    event.stopPropagation();
    closeMenu();
  }}>
    <button type="button" className="import-fab" disabled={disabled} ref={trigger}
      aria-expanded={expanded} aria-controls={menuId} onClick={() => setExpanded(!expanded)}>
      <Icon name={expanded ? "close" : "download"} />{t("import_menu")}
    </button>
    <div id={menuId} className="import-options" inert={!expanded} data-open={expanded} role="group" aria-label={t("import_menu")}>
      <FileChoice className="import-action" label={t("import_preset")} icon="extension" disabled={disabled}
        accept=".minirp-preset,.preset,.zip" choose={(files) => importFiles("preset", files)} />
      <FileChoice className="import-action" label={t("import_room")} icon="chat_bubble" disabled={disabled}
        accept=".minirp-room,.zip" choose={(files) => importFiles("room", files)} />
      <FileChoice className="import-action" label={t("import_save")} icon="download" disabled={disabled}
        accept=".minirp-save,.save,.zip" choose={(files) => importFiles("save", files)} />
      <button type="button" className="import-action" disabled={disabled} onClick={() => {
        closeMenu();
        setHelp(true);
      }}><Icon name="more_horiz" />{t("import_help")}</button>
    </div>
    <Surface>{help && <Modal title={t("import_help")} close={() => setHelp(false)} t={t}>
      <p>{t("import_preset_detail")}</p>
      <p>{t("import_room_detail")}</p>
      <p>{t("import_save_detail")}</p>
    </Modal>}</Surface>
  </div>;
}
