import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { DisclosureChevron, Icon } from "./ui.jsx";
import { isRightToLeft } from "./i18n.js";
import { assetUrl } from "./api.js";

const savedState = new Map();
const frameMessages = new WeakMap();
const viewportListeners = new Map();
const offscreenFrames = new Map();
const offscreenCapacity = 10;
const foldHeight = 360;

window.addEventListener("message", (event) => {
  if (event.origin === "null" && event.data?.minirp) frameMessages.get(event.source)?.(event.data.minirp);
});

const viewportObserver = new IntersectionObserver((entries) => {
  for (const { target, isIntersecting } of entries) {
    const item = viewportListeners.get(target);
    if (!item) continue;
    if (isIntersecting) {
      offscreenFrames.delete(target);
      item.resident = true;
      item.show(true);
    } else if (item.resident) offscreenFrames.set(target, item);
  }
  while (offscreenFrames.size > offscreenCapacity) {
    const [target, item] = offscreenFrames.entries().next().value;
    offscreenFrames.delete(target);
    item.resident = false;
    item.show(false);
  }
}, { rootMargin: "360px 0px" });

function rememberCard(identity, values) {
  const previous = savedState.get(identity);
  savedState.delete(identity);
  savedState.set(identity, { ...previous, ...values });
  if (savedState.size > 96) savedState.delete(savedState.keys().next().value);
}

export function OpenUi({ block, scope, identity, locale, dark, theme, t, onAction, preview, onPreview, toolPresentation, onRenderStatus,
  readOnly = false }) {
  const iframe = useRef(null);
  const viewport = useRef(null);
  const frameId = useId();
  const [resident, setResident] = useState(Boolean(preview));
  const [measured, setMeasured] = useState(null);
  const height = (measured?.identity === identity ? measured.height : savedState.get(identity)?.height) ?? 48;
  const [ready, setReady] = useState(0);
  const [failed, setFailed] = useState(false);
  const [expandedCard, setExpandedCard] = useState(null);
  const [painted, setPainted] = useState(null);
  const presetHome = !preview && block.open_ui_host_action === "preset-home";
  const title = presetHome ? t("preset_return_home") : block.open_ui_title || t("interactive_reply");
  const program = presetHome
    ? `root = Col([Text(${JSON.stringify(t("preset_return_home_detail"))}), Button(${JSON.stringify(title)}, @ToAssistant("preset-home"))])`
    : block.open_ui;
  const long = !preview && !failed && (toolPresentation ? height > foldHeight : block.open_ui_collapsed);
  const expanded = long && expandedCard === identity;
  const collapsed = long && !expanded;
  const actionsDisabled = readOnly || collapsed;
  const callbacks = useRef(null);
  callbacks.current = { onAction, onPreview, onRenderStatus, scope, block, actionsDisabled };
  useLayoutEffect(() => {
    if (preview) return;
    const element = viewport.current;
    viewportListeners.set(element, { resident: false, show: setResident });
    viewportObserver.observe(element);
    return () => {
      viewportObserver.unobserve(element);
      viewportListeners.delete(element);
      offscreenFrames.delete(element);
    };
  }, [preview]);
  useLayoutEffect(() => {
    const frame = iframe.current;
    const source = frame?.contentWindow;
    if (!source) return;
    const assets = new AbortController();
    function receive(message) {
      switch (message.type) {
        case "ready": setReady((seen) => seen + 1); break;
        case "height": {
          const measured = Math.max(40, Math.min(toolPresentation || preview ? 1800 : 1000000, Number(message.height) || 48));
          if (toolPresentation && measured > foldHeight && document.activeElement === frame)
            setExpandedCard(identity);
          rememberCard(identity, { height: measured });
          setMeasured((previous) => previous?.identity === identity && previous.height === measured
            ? previous : { identity, height: measured });
          break;
        }
        case "state":
          rememberCard(identity, { form: message.value });
          break;
        case "rendered": setPainted(identity); setFailed(false); callbacks.current.onRenderStatus?.(true); break;
        case "error": setFailed(true); callbacks.current.onRenderStatus?.(false); break;
        case "preview_result": callbacks.current.onPreview?.(message.result); break;
        case "asset": {
          const { url } = message;
          if (preview || toolPresentation || typeof url !== "string" ||
            !/^minirp:\/\/assets\/[a-z0-9._]+\/[A-Za-z0-9_.-]+$/.test(url)) break;
          const { scope, block } = callbacks.current;
          fetch(assetUrl(url, scope, { mode: "display", block: block.id, inline: "1" }), { signal: assets.signal })
            .then((response) => response.ok && /^image\//.test(response.headers.get("content-type") || "") ? response.blob() : null)
            .catch(() => null)
            .then((blob) => {
              if (!assets.signal.aborted) source.postMessage({ minirpAsset: { url, blob } }, "*");
            });
          break;
        }
        case "link":
        case "reply":
          if (!callbacks.current.actionsDisabled) callbacks.current.onAction?.(message);
          break;
      }
    }
    frameMessages.set(source, receive);
    return () => { assets.abort(); frameMessages.delete(source); };
  }, [identity, resident, preview, toolPresentation]);
  useEffect(() => {
    if (!resident) {
      setReady(0);
      setPainted(null);
      return;
    }
    if (!toolPresentation || painted === identity || failed) return;
    const timeout = setTimeout(() => callbacks.current.onRenderStatus?.(false), 5000);
    return () => clearTimeout(timeout);
  }, [identity, resident, toolPresentation, painted, failed]);
  const { preset, room, conversation, agent } = scope;
  useEffect(() => {
    if (!resident || !ready) return;
    const state = {
      program, expanded, streaming: Boolean(block.streaming), locale, readOnly: actionsDisabled,
      rtl: isRightToLeft(locale), dark, theme,
      managedState: block.open_ui_state, managedRevision: block.open_ui_revision,
      initialState: savedState.get(identity)?.form,
    };
    if (preview) {
      state.previewSteps = preview.steps || [];
      if (preview.capture_image) state.captureImage = { viewport: preview.viewport };
    }
    iframe.current?.contentWindow.postMessage({ minirpRender: {
      scope: { preset, room, conversation, agent, mode: "display", block: block.id }, state,
    } }, "*");
  }, [resident, ready, identity, locale, dark, theme, preset, room, conversation, agent,
    block.id, program, expanded, block.streaming, block.open_ui_state, block.open_ui_revision, preview, actionsDisabled]);
  return <div className="open-ui-card" data-card-expanded={expanded || undefined}
    role={long ? "group" : undefined} aria-label={long ? title : undefined}>
    {long && <div className="open-ui-controls">
      <button type="button" className="text-button open-ui-toggle" aria-expanded={expanded} aria-controls={frameId}
        onClick={() => setExpandedCard(expanded ? null : identity)}>
        <DisclosureChevron />
        {t(expanded ? "collapse" : "expand")}
      </button>
    </div>}
    <div className="open-ui-viewport" ref={viewport} aria-busy={resident && !failed && painted !== identity}
      data-loading={resident && !failed && painted !== identity || undefined}
      style={{ "--open-ui-height": `${height}px` }}
      data-inline-reply={!toolPresentation && !preview || undefined} data-collapse-preview={collapsed || undefined}>
      {resident ? <iframe ref={iframe} id={frameId} className="open-ui" src={toolPresentation ? "/openui/tool.html" : preview ? "/openui/preview.html" : "/openui/index.html"}
        title={title} tabIndex={collapsed ? -1 : undefined} aria-hidden={collapsed || undefined}
        data-expanded={expanded || undefined} sandbox="allow-scripts" />
        : <div className="open-ui" id={frameId} data-expanded={expanded || undefined} aria-hidden="true" />}
    </div>
    {failed && !preview && !toolPresentation && <p className="muted">{t("interactive_reply_unavailable")}</p>}
  </div>;
}
