import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { send } from "./api.js";
import { bubbleReply, bubbleScenes, hasUpdates, readCursors } from "./chatBubbles.js";
import { ThinkingAvatar } from "./EnsembleRoom.jsx";
import { ChatAvatar } from "./ChatAvatar.jsx";
import { WorkspaceSceneStrip } from "./WorkspaceSceneStrip.jsx";
import { Icon, IconButton, useScrollEdgeFade } from "./ui.jsx";
import { DetailsButton } from "./ConversationDetails.jsx";
import { CopilotActivity } from "./CopilotWindow.jsx";
import { useFloatingButton } from "./useFloatingButton.js";
import "./chat-bubbles.css";

// Native popovers handle Escape, outside clicks and top-layer stacking. Dock
// within the visual viewport as the keyboard, zoom or workspace width changes.
function useBubblePosition(open, trigger, panel) {
  useLayoutEffect(() => {
    if (!open) return;
    const button = trigger.current;
    const popup = panel.current;
    const viewport = window.visualViewport;
    function place() {
      const anchor = button.getBoundingClientRect();
      const left = viewport?.offsetLeft || 0;
      const top = viewport?.offsetTop || 0;
      const width = viewport?.width || innerWidth;
      const height = viewport?.height || innerHeight;
      const right = button.dataset.right === "true";
      const bottom = button.dataset.bottom === "true";
      const clamp = (value, min, max) => Math.max(min, Math.min(value, max));
      popup.style.setProperty("--view-height", height + "px");
      popup.style.setProperty("--view-width", width + "px");
      Object.assign(popup.style, {
        left: clamp(right ? anchor.right - popup.offsetWidth : anchor.left, left + 12, left + width - popup.offsetWidth - 12) + "px",
        top: clamp(bottom ? anchor.bottom - popup.offsetHeight : anchor.top, top + 12, top + height - popup.offsetHeight - 12) + "px",
        transformOrigin: (right ? "right" : "left") + (bottom ? " bottom" : " top"),
        visibility: "visible",
      });
    }
    place();
    popup.focus({ preventScroll: true });
    const observer = new ResizeObserver(place);
    observer.observe(popup);
    observer.observe(button.parentElement);
    viewport?.addEventListener("resize", place);
    viewport?.addEventListener("scroll", place);
    return () => {
      observer.disconnect();
      viewport?.removeEventListener("resize", place);
      viewport?.removeEventListener("scroll", place);
    };
  }, [open, trigger, panel]);
}

function RecentMessages({ scene, preset, avatars, t, following, setFollowing, log }) {
  const messages = scene.recent_messages || [];
  useScrollEdgeFade(log, "vertical");
  useLayoutEffect(() => {
    if (following) log.current.scrollTop = log.current.scrollHeight;
  }, [messages, following, log]);
  useLayoutEffect(() => {
    if (!following) return;
    const box = log.current;
    // IME and zoom resize the log independently of message updates.
    const observer = new ResizeObserver(() => { box.scrollTop = box.scrollHeight; });
    observer.observe(box);
    return () => observer.disconnect();
  }, [following, log]);
  return <div ref={log} className="bubble-messages scroll-fade-y" role="log" aria-label={scene.name || t("chat")} tabIndex={0}
    onScroll={event => {
      const box = event.currentTarget;
      const atEnd = box.scrollHeight - box.scrollTop - box.clientHeight < 12;
      if (atEnd !== following) setFollowing(atEnd);
    }}>
    {!messages.length && <p className="muted">{t("bubble_no_messages")}</p>}
    {messages.map(item => <div key={item.id} className="bubble-message" data-own={item.role === "user"}>
      {item.speaker && item.role !== "user" &&
        <ThinkingAvatar person={item} id={avatars?.[item.participant]?.id} preset={preset} />}
      <div>
        {item.speaker && <strong dir="auto">{item.speaker}</strong>}
        {item.content ? <p dir="auto">{item.content}</p> :
          <span role="img" aria-label={t("preview_attachment_label")}><Icon name="attach_file" /></span>}
      </div>
    </div>)}
  </div>;
}

export function ChatBubbles({ workspace, visible, connected, openScene, navigationBusy, locale, t, onError }) {
  const { preset, chat, ensemble, config, copilot, roomPause } = workspace;
  const floating = useFloatingButton(null, true, locale);
  const trigger = useRef(null);
  const panel = useRef(null);
  const log = useRef(null);
  const id = useId();
  const [selected, setSelected] = useState("");
  const [following, setFollowing] = useState(true);
  function select(scene) {
    if (scene && scene !== selected) setFollowing(true);
    setSelected(scene);
  }
  const [leaving, setLeaving] = useState("");
  const [foreground, setForeground] = useState(() => !document.hidden);
  const [read, setRead] = useState(() => readCursors(new Map(), ensemble));
  const [drafts, setDrafts] = useState({});
  const [sending, setSending] = useState(false);
  const scenes = bubbleScenes(ensemble, visible, copilot.enabled);
  const unread = scenes.filter(scene => hasUpdates(read, scene));
  const active = scenes.find(scene => scene.id === selected);
  const current = active || unread[0] || scenes[0];
  const paused = roomPause?.room === chat && roomPause.paused;
  // Keep the departing chat visible during the native popover exit without marking it read.
  const preview = active || (leaving && scenes.find(scene => scene.id === leaving));
  const draft = drafts[preview?.id || current?.id] || "";

  // The visible scene and Copilot can hide a panel without revoking membership.
  useLayoutEffect(() => {
    setDrafts(previous => {
      const ids = Object.keys(previous);
      if (!ids.length) return previous;
      const allowed = new Set(bubbleScenes(ensemble, "", false).map(scene => scene.id));
      if (ids.every(id => allowed.has(id))) return previous;
      return Object.fromEntries(Object.entries(previous).filter(([id]) => allowed.has(id)));
    });
  }, [ensemble]);

  useEffect(() => {
    const changed = () => setForeground(!document.hidden);
    document.addEventListener("visibilitychange", changed);
    return () => document.removeEventListener("visibilitychange", changed);
  }, []);
  useEffect(() => {
    setRead(previous => readCursors(previous, ensemble, foreground && visible, foreground && following && active?.id));
  }, [ensemble, foreground, visible, following, active?.id]);
  useLayoutEffect(() => {
    if (!selected || active) return;
    panel.current?.hidePopover();
    setFollowing(true);
    setSelected("");
  }, [selected, active]);
  useBubblePosition(Boolean(active), trigger, panel);

  if (!current) return null;
  const name = current.name || t("chat");
  const displayed = preview || current;
  const displayedName = displayed.name || t("chat");
  const incoming = unread[0]?.recent_messages?.findLast(item => item.role !== "user");
  const notice = incoming ? [t("bubble_unread"), unread[0].name, incoming.speaker, incoming.content].filter(Boolean).join(" · ") : "";
  function jump() {
    const box = log.current;
    box.focus({ preventScroll: true });
    box.scrollTo({ top: box.scrollHeight, behavior: matchMedia("(prefers-reduced-motion: reduce)").matches ? "instant" : "smooth" });
  }
  async function reply(event) {
    event.preventDefault();
    if (sending || !active) return;
    const command = bubbleReply(workspace, visible, active.id, draft, locale, connected);
    if (!command) return;
    setSending(true);
    try {
      await send("message", command);
      setDrafts(previous => previous[active.id] === draft ? { ...previous, [active.id]: "" } : previous);
    } catch (error) { onError(error.message); }
    finally { setSending(false); }
  }

  return <>
    <button ref={trigger} type="button" className="bubble-trigger" popoverTarget={id} {...floating}
      aria-label={[t("chat_bubbles"), name, incoming && t("bubble_unread")].filter(Boolean).join(" · ")}
      aria-expanded={Boolean(active)} aria-haspopup="dialog" title={notice || name}>
      <ChatAvatar {...{ preset, chat }} conversation={current.id} avatar={current.avatar} name={name} />
      {incoming && <span className="bubble-dot" />}
    </button>
    <span className="sr-only" role="status" dir="auto">{notice}</span>
    <section ref={panel} id={id} popover="auto" role="dialog" className="bubble-panel" tabIndex={-1}
      aria-label={t("chat_bubbles")} onToggle={event => {
        const opened = event.currentTarget.matches(":popover-open");
        const popup = event.currentTarget;
        const exit = !opened && popup.getAnimations().find(item => item.transitionProperty === "opacity");
        setLeaving(exit ? selected : "");
        if (exit) {
          const finish = () => { if (!popup.matches(":popover-open")) setLeaving(""); };
          exit.finished.then(finish, finish);
        }
        if (!opened) popup.style.visibility = "";
        select(opened ? current.id : "");
      }}>
      <header>
        <ChatAvatar {...{ preset, chat }} conversation={displayed.id} avatar={displayed.avatar} name={displayedName} />
        <h2 dir="auto" title={displayedName}>{displayedName}</h2>
        <IconButton className="bubble-jump" label={t("latest_message")} onClick={jump} inert={following || !active}>
          <Icon name="arrow_downward" />
          {!following && preview && hasUpdates(read, preview) && <span className="bubble-dot" />}
        </IconButton>
        <DetailsButton scope={{ preset, room: chat, agent: "ensemble", conversation: current.id }} t={t}
          beforeOpen={() => {
            // The modal closes auto popovers. Give it a visible focus return target.
            panel.current.hidePopover();
            trigger.current.focus({ preventScroll: true });
          }} />
        <IconButton icon="open_in_full" label={t("bubble_open_chat")} disabled={navigationBusy}
          onClick={() => { panel.current.hidePopover(); openScene(current.id); }} />
        <IconButton icon="close" label={t("close")} onClick={() => panel.current.hidePopover()} />
      </header>
      {preview && scenes.length > 1 && <WorkspaceSceneStrip {...{ preset, chat }} className="bubble-scenes" scenes={scenes}
        conversation={preview.id} openScene={select} unread={scene => hasUpdates(read, scene)} t={t} />}
      {preview && <RecentMessages key={preview.id} scene={preview} preset={preset} t={t}
        following={following} setFollowing={setFollowing} log={log} avatars={config.appearance?.character_avatars} />}
      {!paused && !copilot.enabled && workspace.roomQuestion?.room !== chat && <form onSubmit={reply}>
        <input type="text" dir={draft.trim() ? "auto" : undefined} enterKeyHint="send" aria-label={t("bubble_quick_reply")} autoComplete="off"
          placeholder={t("bubble_quick_reply")} value={draft}
          onChange={event => {
            const text = event.target.value;
            setDrafts(previous => ({ ...previous, [current.id]: text }));
          }} />
        <IconButton type="submit" className="filled directional" icon="send" label={t(sending ? "sending" : "send")}
          disabled={sending || !connected || !draft.trim()} />
      </form>}
      {!connected && <p className="bubble-status" role="status">{t("connection_failed")}</p>}
      {paused && <div className="bubble-status"><CopilotActivity t={t} paused /></div>}
    </section>
  </>;
}
