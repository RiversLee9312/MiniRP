import { useLayoutEffect, useState } from "react";
import { assetUrl } from "./api.js";
import { applyAccent, backgroundAccent } from "./theme.js";
import { pluginAvailableIn } from "./WorkspaceTools.jsx";

export function useWorkspaceAppearance(workspacePane, { preset, appearance, plugins, dark }) {
  const [sampledAccent, setSampledAccent] = useState(null);
  const [backgroundFrame, setBackgroundFrame] = useState("");
  const [theme, setTheme] = useState(undefined);
  useLayoutEffect(() => {
    const pane = workspacePane.current;
    if (!pane) return;
    const toolbar = pane.querySelector(":scope > .toolbar");
    let timer;
    let requested = "";
    function measure() {
      if (toolbar) pane.style.setProperty("--workspace-toolbar-height", toolbar.offsetHeight + "px");
      const { width, height } = pane.getBoundingClientRect();
      if (width <= 0 || height <= 0) return;
      const frame = width * 10 >= height * 11 ? "landscape" : height * 10 >= width * 11 ? "portrait" : "square";
      if (frame === requested) return;
      clearTimeout(timer);
      if (!requested) setBackgroundFrame(frame);
      else timer = setTimeout(() => setBackgroundFrame(frame), 140);
      requested = frame;
    }
    const observer = new ResizeObserver(measure);
    observer.observe(pane);
    if (toolbar) observer.observe(toolbar);
    measure();
    return () => { clearTimeout(timer); observer.disconnect(); };
  }, []);
  const backgroundUrl = appearance?.background_url?.type === "asset" ? appearance.background_url.href : "";
  const backgroundPackage = backgroundUrl?.split("/")[3];
  const backgroundOwner = backgroundPackage && plugins.find((plugin) =>
    plugin.presetId === preset && plugin.packageName === backgroundPackage && pluginAvailableIn(plugin, preset));
  const background = backgroundOwner ? backgroundUrl : "";
  const explicitAccent = appearance?.theme_color;
  const seed = explicitAccent || (sampledAccent && sampledAccent.background === background && sampledAccent.preset === preset &&
    sampledAccent.generation === backgroundOwner?.generation
    ? sampledAccent.color : "");
  useLayoutEffect(() => { setTheme(applyAccent(seed, dark)); }, [seed, dark]);
  const wallpaper = background && backgroundFrame ? {
    assetKey: [preset, background, backgroundOwner.generation].join(":"),
    layoutKey: [background, backgroundFrame, backgroundOwner.generation].join(":"),
    src: assetUrl(background, { preset }, { mode: "background", inline: "1", frame: backgroundFrame }),
    onReady(media) {
      if (!explicitAccent) setSampledAccent({
        background, preset, generation: backgroundOwner.generation, color: backgroundAccent(media),
      });
    },
  } : null;
  return { background, wallpaper, theme };
}
