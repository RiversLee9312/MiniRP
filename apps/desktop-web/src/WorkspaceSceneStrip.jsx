import { useLayoutEffect, useRef } from "react";

export function WorkspaceSceneStrip({ scenes, conversation, privateChat, privateParticipant, navigationBusy, openScene, t }) {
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
  return <nav ref={sceneStrip} className="ensemble-bar"
    aria-label={t(privateChat ? "ensemble_private_messages" : "conversations")}>
    {scenes.filter(item => Boolean(item.private_participant) === privateChat).map((item) => {
      const selected = item.id === conversation;
      return <button type="button" className="chip" key={item.id} disabled={navigationBusy}
        aria-pressed={selected} onClick={() => {
          if (!selected) openScene(item.id);
        }}><bdi className="choice-label">{item.name || t("chat")}</bdi></button>;
    })}
  </nav>;
}
