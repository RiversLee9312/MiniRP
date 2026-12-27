import { ThemeProvider } from "@openuidev/intelligent-ui-library";
import { defaultDarkTheme, defaultLightTheme } from "@openuidev/react-components";
import { createRoot } from "react-dom/client";
import { Renderer } from "@openuidev/react-lang";
import { Component } from "react";
import "maplibre-gl/dist/maplibre-gl.css";
import "./surface.css";
import { AssetMedia, library, originalAssetUrl, toolLibrary } from "./catalog.mjs";
import { createPreview } from "./preview.mjs";
import { frameMessage, WEBVIEW_MESSAGE_LIMIT } from "./transport.mjs";
import { SurfaceLocale } from "./DatePicker.mjs";

const host = window.MiniRPSurface;
const container = document.getElementById("surface");
const root = createRoot(container);
const desktop = document.documentElement.dataset.host === "desktop";
const nativeDocument = new URLSearchParams(location.search).get("document");
const toolPresentation = document.documentElement.dataset.surface === "tool-presentation";
let initialState;
let preview;
let readOnly = false;
let nativeInvocation = null;
let previewStream = 0;

function desktopTypography(theme) {
    const families = {
        '"Inter", sans-serif': "var(--typeface)",
        '"SFMono-Regular", Menlo, monospace': "var(--typeface-mono)",
    };
    const typography = { intelligentFont: "var(--typeface)", intelligentMono: "var(--typeface-mono)" };
    // OpenUI's type tokens include complete font shorthands. Keep its weights, sizes and line heights.
    for (const [name, value] of Object.entries(theme)) {
        if (typeof value !== "string") continue;
        for (const [family, replacement] of Object.entries(families)) {
            if (value.endsWith(family)) typography[name] = value.slice(0, -family.length) + replacement;
        }
    }
    return typography;
}

const desktopLight = desktop && desktopTypography(defaultLightTheme);
const desktopDark = desktop && desktopTypography(defaultDarkTheme);

function previewFailure(code, message) {
    if (!nativeInvocation) return;
    try {
        host?.postMessage(JSON.stringify({
            type: "preview_error", document: nativeDocument, previewInvocation: nativeInvocation, code, message,
        }));
    } catch { /* Leave the normal timeout diagnostic if even the failure cannot be serialized. */ }
}

function post(type, data = {}) {
    let message;
    try {
        message = JSON.stringify({
            type, document: nativeDocument, ...data,
            ...(nativeInvocation ? { previewInvocation: nativeInvocation } : {}),
        });
    } catch (error) {
        if (!nativeInvocation) throw error;
        previewFailure("preview-serialization", "The preview result could not be serialized: " + (error?.message || String(error)));
        return;
    }
    if (!desktop && nativeInvocation && message.length > WEBVIEW_MESSAGE_LIMIT) {
        let frames;
        try {
            const stream = `${nativeInvocation}:${++previewStream}`;
            frames = frameMessage(message, {
                document: nativeDocument, previewInvocation: nativeInvocation, stream,
            });
        } catch (error) {
            previewFailure("preview-frame-limit", error?.message || String(error));
            return;
        }
        for (const frame of frames) host?.postMessage(frame);
        return;
    }
    host?.postMessage(message);
}

class RenderBoundary extends Component {
    state = { crashed: false };
    static getDerivedStateFromError() { return { crashed: true }; }
    componentDidCatch(error) {
        post("error");
        preview?.crashed(error);
    }
    render() { return this.state.crashed ? null : this.props.children; }
}

function action(event) {
    if (event.type === "open_url") sendAction("link", { url: event.params?.url });
    if (event.type === "continue_conversation") {
        sendAction("reply", {
            text: event.humanFriendlyMessage,
            form: event.formName ? event.formState?.[event.formName] : undefined,
            context: event.params?.context,
        });
    }
}

function sendAction(type, data) {
    if (toolPresentation || readOnly) return;
    if (preview) preview.action({ type, ...data });
    else post(type, data);
}

window.renderOpenUi = (state) => {
    const preparing = state.prepare === true;
    const nextInvocation = !preparing && typeof state.previewInvocation === "string" && state.previewInvocation
        ? state.previewInvocation : null;
    if (nextInvocation !== nativeInvocation) previewStream = 0;
    nativeInvocation = nextInvocation;
    if (!preparing) initialState ??= state.initialState ?? {};
    if (state.previewSteps) {
        preview = createPreview(container, state.previewSteps, (result) => post("preview_result", { result }));
    }
    const managedState = state.managedState && Object.fromEntries(
        Object.entries(state.managedState).map(([name, value]) => [name.startsWith("$") ? name : "$" + name, value]),
    );
    document.documentElement.lang = state.locale || "en";
    document.documentElement.dir = state.rtl ? "rtl" : "ltr";
    document.documentElement.classList.toggle("expanded", state.expanded);
    readOnly = state.readOnly === true;
    document.documentElement.classList.toggle("read-only", readOnly);
    document.documentElement.style.colorScheme = state.dark ? "dark" : "light";
    if (desktop) {
        document.documentElement.style.setProperty("--selection-background", state.theme?.selectionBackground || "");
        document.documentElement.style.setProperty("--selection-foreground", state.theme?.selectionForeground || "");
    }
    const theme = desktop ? { ...(state.dark ? desktopDark : desktopLight), ...state.theme } : state.theme;
    root.render(
        <RenderBoundary>
            <ThemeProvider mode={state.dark ? "dark" : "light"} lightTheme={theme}>
                <AssetMedia.Provider value={!state.streaming}>
                <SurfaceLocale.Provider value={{ locale: state.locale || "en", rtl: state.rtl === true }}>
                <Renderer
                    library={toolPresentation ? toolLibrary : library}
                    response={state.program}
                    isStreaming={state.streaming}
                    key={preparing ? "prepare" : state.managedState ? `managed-${state.managedRevision}` : "reply"}
                    initialState={managedState ?? initialState}
                    onParseResult={(result) => {
                        if (preparing) return;
                        if (result?.root) post("rendered");
                        else if (!state.streaming) post("error");
                        preview?.parsed(result);
                    }}
                    onError={toolPresentation ? (errors) => {
                        if (errors.some((error) => error.severity !== "warning")) post("error");
                    } : preview?.errors}
                    onAction={toolPresentation ? undefined : action}
                    onStateUpdate={preparing || toolPresentation ? undefined : preview?.state ?? ((value) => post("state", { value }))}
                    publishObservability={false}
                />
                </SurfaceLocale.Provider>
                </AssetMedia.Provider>
            </ThemeProvider>
        </RenderBoundary>,
    );
};

document.addEventListener("click", (event) => {
    const link = event.target.closest?.("a[href]");
    if (!event.isTrusted || !link) return;
    event.preventDefault();
    sendAction("link", { url: originalAssetUrl(link.href) });
}, true);

let previousHeight = -1;
let previousScrollRegions = "[]";
let layoutFrame = 0;

function scheduleLayout() {
    if (layoutFrame) return;
    layoutFrame = requestAnimationFrame(() => {
        layoutFrame = 0;
        reportLayout();
    });
}

function discoverScrollRegions() {
    const regions = [];
    const canScroll = (overflow) => overflow === "auto" || overflow === "scroll";
    for (const element of container.querySelectorAll("*")) {
        if (!element.clientWidth || !element.clientHeight) continue;
        const overflowsX = element.scrollWidth - element.clientWidth > 1;
        const overflowsY = element.scrollHeight - element.clientHeight > 1;
        if (!overflowsX && !overflowsY) continue;
        const style = getComputedStyle(element);
        const x = overflowsX && canScroll(style.overflowX);
        const y = overflowsY && canScroll(style.overflowY);
        if (!x && !y) continue;
        const { left, top, right, bottom } = element.getBoundingClientRect();
        if (right <= 0 || bottom <= 0 || left >= innerWidth || top >= innerHeight) continue;
        const bounds = [left, top, right, bottom].map((value) => Math.round(value * devicePixelRatio));
        regions.push([...bounds, x, y]);
        if (regions.length === 64) break;
    }
    return regions;
}

function reportLayout() {
    const height = Math.ceil(container.getBoundingClientRect().height);
    const scrollRegions = desktop ? [] : discoverScrollRegions();
    const layout = JSON.stringify(scrollRegions);
    if (height !== previousHeight || layout !== previousScrollRegions) {
        previousHeight = height;
        previousScrollRegions = layout;
        post("height", desktop ? { height } : { height, scrollRegions });
    }
}
new ResizeObserver(scheduleLayout).observe(container);
if (!desktop) {
    new MutationObserver(scheduleLayout).observe(container, {
        subtree: true, childList: true, characterData: true, attributes: true,
        attributeFilter: ["class", "style", "hidden", "open", "dir"],
    });
    document.addEventListener("toggle", scheduleLayout, true);
    document.addEventListener("scroll", scheduleLayout, { capture: true, passive: true });
    window.addEventListener("resize", scheduleLayout);
    document.fonts.ready.then(scheduleLayout);
}
post("ready");
