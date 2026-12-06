import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { DisclosureChevron, Icon } from "./ui.jsx";
import { isRightToLeft } from "./i18n.js";

const savedState = new Map();
const frameMessages = new WeakMap();
const viewportListeners = new Map();
const offscreenFrames = new Map();
const offscreenCapacity = 10;
const foldHeight = 360;

window.addEventListener("message", (event) => {
  if (event.origin === location.origin && event.data?.minirp) frameMessages.get(event.source)?.(event.data.minirp);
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

async function previewImage(document, result, request) {
  const host = document?.getElementById("surface");
  if (!result.rendered || !host) return { captured: false, reason: "The card did not render." };
  const source_width = Math.ceil(host.clientWidth);
  const source_height = Math.min(1500, Math.ceil(host.getBoundingClientRect().height));
  const { x = 0, y = 0, width = source_width, height = source_height } = request.viewport || {};
  if (x < 0 || y < 0 || width < 1 || height < 1 || x + width > source_width || y + height > source_height)
    return { captured: false, reason: "The viewport is outside the card." };
  try {
    const { toCanvas } = await import("html-to-image");
    await document.fonts.ready;
    const source = await toCanvas(host, { width: source_width, height: source_height, pixelRatio: 1, preferredFontFormat: "woff2" });
    const frame = document.createElement("canvas");
    frame.width = width;
    frame.height = height;
    frame.getContext("2d").drawImage(source, x, y, width, height, 0, 0, width, height);
    const image = frame.toDataURL("image/png").split(",")[1];
    if (image.length > 2_666_668) return { captured: false, reason: "The screenshot exceeded the image limit." };
    return { captured: true, width, height, source_width, source_height, cropped: Boolean(request.viewport), image };
  } catch {
    return { captured: false, reason: "The browser could not capture the card." };
  }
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
  const callbacks = useRef({ onAction, onPreview, onRenderStatus });
  callbacks.current = { onAction, onPreview, onRenderStatus };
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
        case "preview_result": {
          const data = message.result;
          if (preview?.capture_image) {
            previewImage(frame.contentDocument, data, preview).then(({ image, ...screenshot }) =>
              callbacks.current.onPreview?.({ ...data, screenshot, image_base64: image }));
          } else callbacks.current.onPreview?.(data);
          break;
        }
        case "link":
        case "reply": callbacks.current.onAction?.(message); break;
      }
    }
    frameMessages.set(source, receive);
    return () => frameMessages.delete(source);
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
      program, expanded, streaming: Boolean(block.streaming), locale,
      rtl: isRightToLeft(locale), dark, theme,
      managedState: block.open_ui_state, managedRevision: block.open_ui_revision,
      initialState: savedState.get(identity)?.form,
    };
    if (preview) state.previewSteps = preview.steps || [];
    iframe.current?.contentWindow.postMessage({ minirpRender: {
      scope: { preset, room, conversation, agent, mode: "display", block: block.id }, state,
    } }, location.origin);
  }, [resident, ready, identity, locale, dark, theme, preset, room, conversation, agent,
    block.id, program, expanded, block.streaming, block.open_ui_state, block.open_ui_revision, preview]);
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
        title={title} inert={collapsed || readOnly} aria-hidden={collapsed || undefined}
        data-expanded={expanded || undefined} sandbox="allow-scripts allow-same-origin" />
        : <div className="open-ui" id={frameId} data-expanded={expanded || undefined} aria-hidden="true" />}
    </div>
    {failed && !preview && !toolPresentation && <p className="muted">{t("interactive_reply_unavailable")}</p>}
  </div>;
}
