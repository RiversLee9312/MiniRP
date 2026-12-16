import { ChatAvatar } from "./ChatAvatar.jsx";
import { useLayoutEffect, useRef } from "react";

export function WorkspaceSceneStrip({ preset, chat, scenes, conversation, privateChat = false, privateParticipant, navigationBusy, openScene, t,
  className = "ensemble-bar", unread }) {
  const sceneStrip = useRef(null);
  useLayoutEffect(() => {
    const strip = sceneStrip.current;
    if (!strip) return;
    const reveal = () => {
      const selected = strip.querySelector('[aria-pressed="true"]');
      if (!selected) return;
      const bounds = strip.getBoundingClientRect();
      const chip = selected.getBoundingClientRect();
      const inset = parseFloat(getComputedStyle(strip).paddingInlineStart);
      if (chip.left < bounds.left + inset) strip.scrollBy(chip.left - bounds.left - inset, 0);
      else if (chip.right > bounds.right - inset) strip.scrollBy(chip.right - bounds.right + inset, 0);
    };
    reveal();
    const observer = new ResizeObserver(reveal);
    observer.observe(strip);
    return () => observer.disconnect();
  }, [conversation, privateChat, privateParticipant]);
  return <nav ref={sceneStrip} className={className}
    aria-label={t(privateChat ? "ensemble_private_messages" : "conversations")}>
    {scenes.filter(item => Boolean(item.private_participant) === privateChat).map((item) => {
      const selected = item.id === conversation;
      return <button type="button" className="chip" key={item.id} disabled={navigationBusy} title={item.name || t("chat")}
        aria-pressed={selected} onClick={() => {
          if (!selected) openScene(item.id);
        }}>
        {unread?.(item) && <span className="bubble-dot" role="img" aria-label={t("bubble_unread")} />}
        <ChatAvatar {...{ preset, chat }} conversation={item.id} avatar={item.avatar} name={item.name || t("chat")} />
        <bdi className="choice-label">{item.name || t("chat")}</bdi>
      </button>;
    })}
  </nav>;
}
