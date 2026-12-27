import { useRef } from "react";
import { useWallpaperContrast } from "./HomeWallpaper.jsx";
import { Icon, useScrollEdgeFade } from "./ui.jsx";

export function PresetHome({ required, name, startLabel, createPreset, openPreset, upgradePreset, startConversation, busy, wallpaper, dark, t }) {
  const heading = useRef(null);
  const viewport = useRef(null);
  useScrollEdgeFade(viewport, "vertical");
  const hasHeading = Boolean(name);
  const caption = t("welcome_to_preset");
  const detail = required ? t("preset_upgrade_detail") : "";
  useWallpaperContrast(heading, wallpaper, dark, caption, name, detail);
  return <section ref={viewport} className="preset-home scroll-fade-y" aria-labelledby="preset-home-title">
    <div className="preset-home-content">
      {hasHeading ? <>
        <div ref={heading} className="preset-home-heading" data-wallpaper={Boolean(wallpaper)}>
          <p className="preset-home-caption">{caption}</p>
          <h1 id="preset-home-title"><button type="button" className="text-button home-preset-name" title={t("edit_preset")}
            dir="auto" disabled={busy} onClick={openPreset}>{name}</button></h1>
          {required && <p className="preset-home-detail">{detail}</p>}
        </div>
        {required && <button type="button" className="filled" onClick={upgradePreset} disabled={busy}>{t("preset_upgrade")}</button>}
        {startLabel && <button type="button" className="filled" disabled={busy} onClick={startConversation}>{startLabel}</button>}
      </> : <>
        <h1 id="preset-home-title" className="preset-home-caption">{t("no_presets_yet")}</h1>
        <button type="button" className="filled" disabled={busy} onClick={createPreset}>
          <Icon name="add" />{t("create_preset")}
        </button>
      </>}
    </div>
  </section>;
}
