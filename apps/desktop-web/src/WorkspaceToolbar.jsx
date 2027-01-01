import { useSyncExternalStore } from "react";
import { ToolbarActions } from "./ActionMenu.jsx";
import { IconButton } from "./ui.jsx";

const compactActions = matchMedia("(width < 420px)");
const actionLimit = () => compactActions.matches ? 3 : 4;

function subscribeActions(update) {
  compactActions.addEventListener("change", update);
  return () => compactActions.removeEventListener("change", update);
}

export function WorkspaceToolbar({
  t, role, home, menuButton, sidebar, presetWorking, presetExitLocked, closeAgentPage, conversation,
  camera, busy, closeCopilot, openScene, privateChat, title, canRename, editChat, toolbarActions, preset, conversationActions, moreButton,
  openMenu,
}) {
  const limit = useSyncExternalStore(subscribeActions, actionLimit);
  return <header className="toolbar" data-home={home}>
    <IconButton icon="menu" className="mobile-only" ref={menuButton} label={t("open_menu")}
      aria-expanded={sidebar} aria-controls="library" onClick={openMenu} />
    <div className="toolbar-title">
      {role !== "chat" && <IconButton icon="arrow_back" className="directional" label={t("back")}
        disabled={role === "preset" && presetExitLocked} onClick={closeAgentPage} />}
      {role === "chat" && (conversation || camera) && <IconButton icon={camera ? "expand_more" : "arrow_back"}
        className={camera ? undefined : "directional"} label={t(camera ? "copilot_minimize" : "back")} disabled={busy}
        onClick={camera ? closeCopilot : () => openScene("")} />}
      {!home && <h1>{privateChat ? <span className="ensemble-private-title">
        <small>{t("ensemble_private_messages")}</small><bdi className="choice-label">{title}</bdi>
      </span> : <bdi>{title}</bdi>}</h1>}
      {!home && canRename && <IconButton icon="edit" className="toolbar-rename" label={t("rename")}
        aria-haspopup="dialog" disabled={!editChat} onClick={() => editChat(true)} />}
    </div>
    <div className="toolbar-actions">
      <ToolbarActions label={t("more_options")} actions={toolbarActions} groups={preset ? conversationActions : []} limit={limit} buttonRef={moreButton} />
    </div>
  </header>;
}
