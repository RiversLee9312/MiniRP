import { library as intelligentUi } from "@openuidev/intelligent-ui-library";
import { defineComponent, reactive, useStateField } from "@openuidev/react-lang";
import { createContext, createElement, useContext, useEffect, useRef, useState } from "react";
import { z } from "zod";
import { ToolFacts } from "./ToolFacts.mjs";
import { LocalizedDatePicker } from "./DatePicker.mjs";

const place = z.object({
    label: z.string(),
    lat: z.number().min(-85).max(85),
    lng: z.number().min(-180).max(180),
});

const MapView = defineComponent({
    name: "Map",
    description: "A street map of named places in order. Pass true to connect the pins with an overview line. Bind selected to a variable to react to pin taps.",
    props: z.object({
        places: z.array(place).max(24),
        connectPins: z.boolean().optional(),
        selected: reactive(z.string().optional()),
    }),
    component: MapComponent,
});

function MapComponent({ props, statementId }) {
    const container = useRef(null);
    const selection = useStateField(statementId ?? "map", props.selected);
    const select = useRef(selection.setValue);
    select.current = selection.setValue;
    const [failed, setFailed] = useState(false);
    const pins = JSON.stringify(props.places ?? []);

    useEffect(() => {
        const places = JSON.parse(pins);
        const target = container.current;
        if (!target || places.length === 0) return;
        let mounted = true;
        let map;
        setFailed(false);
        import("maplibre-gl").then(({ Map, Marker, LngLatBounds, NavigationControl }) => {
            if (!mounted) return;
            const points = places.map(({ lng, lat }) => [lng, lat]);
            map = new Map({
                container: target,
                style: "https://tiles.openfreemap.org/styles/liberty",
                center: points[0],
                zoom: 13,
                renderWorldCopies: false,
                cooperativeGestures: true,
                dragRotate: false,
                pitchWithRotate: false,
            });
            map.addControl(new NavigationControl({ showCompass: false }));
            if (points.length > 1) {
                const bounds = new LngLatBounds(points[0], points[0]);
                for (const point of points) bounds.extend(point);
                map.fitBounds(bounds, { padding: 38, maxZoom: 15, duration: 0 });
                if (props.connectPins) map.once("load", () => {
                    map.addSource("overview", {
                        type: "geojson",
                        data: { type: "Feature", properties: {}, geometry: { type: "LineString", coordinates: points } },
                    });
                    map.addLayer({
                        id: "overview", type: "line", source: "overview",
                        paint: { "line-color": "#5367bc", "line-width": 3, "line-dasharray": [2, 2] },
                    });
                });
            }
            places.forEach(({ label }, index) => {
                const pin = document.createElement("button");
                pin.type = "button";
                pin.className = "map-pin";
                pin.textContent = String(index + 1);
                pin.setAttribute("aria-label", label);
                pin.addEventListener("click", () => select.current(label));
                new Marker({ element: pin }).setLngLat(points[index]).addTo(map);
            });
        }).catch(() => { if (mounted) setFailed(true); });
        return () => {
            mounted = false;
            map?.remove();
        };
    }, [pins, props.connectPins]);

    return createElement("section", { className: "map-card" },
        failed ? null : createElement("div", { className: "map", ref: container }),
        createElement("ol", { className: "map-places" }, (props.places ?? []).map((item, index) =>
            createElement("li", { key: index },
                createElement("button", {
                    type: "button",
                    "aria-pressed": selection.value === item.label,
                    onClick: () => selection.setValue(item.label),
                }, item.label)))),
    );
}

export const AssetMedia = createContext(false);
const assetUrl = /^minirp:\/\/assets\/[a-z0-9._]+\/[A-Za-z0-9_.-]+$/;
const resourcePath = "/asset-resource/";

export function originalAssetUrl(url) {
    const resource = new URL(url, document.baseURI);
    if (resource.origin !== location.origin) return url;
    if (resource.pathname === "/api/asset") return resource.searchParams.get("url") ?? url;
    return resource.pathname.startsWith(resourcePath) ? decodeURIComponent(resource.pathname.slice(resourcePath.length)) : url;
}

function hostAssetUrl(url, ready) {
    if (!assetUrl.test(url)) return url;
    if (!ready) return "";
    const nativeDocument = new URLSearchParams(location.search).get("document");
    return window.MiniRPSurface?.assetUrl?.(url) ??
        location.origin + resourcePath + encodeURIComponent(url) + "?document=" + encodeURIComponent(nativeDocument);
}

function assetComponent(name, property, convert, description) {
    const original = intelligentUi.components[name];
    return defineComponent({
        ...original,
        description: description ?? original.description,
        component: (input) => {
            const ready = useContext(AssetMedia);
            return createElement(original.component, {
                ...input,
                props: { ...input.props, [property]: convert(input.props[property], ready) },
            });
        },
    });
}

export const library = intelligentUi.extend({
    components: {
        add: [MapView],
        remove: ["HtmlView", "YouTube"],
        override: [
            defineComponent({ ...intelligentUi.components.DatePicker, component: LocalizedDatePicker }),
            assetComponent("Image", "src", hostAssetUrl, "Photo from an HTTPS URL or an Asset URL supplied to the session. aspectRatio is 0.2 to 5 (default 1.5)."),
            assetComponent("Link", "url", (url, ready) => document.documentElement.dataset.host === "desktop" ? url : hostAssetUrl(url, ready), "Opens an HTTPS link or downloads a shared Asset URL."),
            assetComponent("Markdown", "text", (text, ready) => (text ?? "").replace(
                /\]\((minirp:\/\/assets\/[a-z0-9._]+\/[A-Za-z0-9_.-]+)\)/g,
                (_, url) => "](" + (document.documentElement.dataset.host === "desktop" ? url : hostAssetUrl(url, ready)) + ")",
            )),
        ],
    },
});

const toolComponents = new Set(["Col", "Row", "Text", "Title", "Card", "Divider", "Table", "Chart", "Badge"]);
export const toolLibrary = library.extend({
    components: { add: [ToolFacts], remove: Object.keys(library.components).filter((name) => !toolComponents.has(name)) },
});

const promptOptions = {
    inlineMode: true,
    bindings: true,
    builtinFunctions: true,
    toolCalls: false,
};

const replySpec = library.prompt({
    ...promptOptions,
    inlineMode: false,
    preamble: "Actively use OpenUI Lang as part of the answer, including for visual layout alone. Choose the structure freely. Use multiple independent surfaces wherever they help the reader, with or without surrounding prose.",
    additionalRules: [
        "Put each self-contained program in an unindented fenced block labeled openui-lang. Start the program on the next line and close with three backticks on their own line. Markdown outside the fences appears in order alongside the surfaces.",
        "Surfaces appear in full by default. Add the optional collapsed flag after openui-lang on the opening fence only when the reader should explicitly open supplementary detail.",
        "Use the user's language. Bind local state with $variables. Give each button an explicit action. Label message-sending buttons clearly and use @ToAssistant only when another agent response is needed.",
        "Pass only the submitted fields and intended context in @ToAssistant. Supply verified or user-provided map coordinates and image URLs. Map lines indicate order only.",
    ],
});

// lang-core also emits fenced action examples independently of its examples option.
// The reply agent needs the action signatures and rules without the sample programs.
export const prompt = replySpec.replace(/^Example — [^\n]+:\n```[^\n]*\n[\s\S]*?^```\n\n/gm, "");

export const cardPrompt = library.prompt({
    ...promptOptions,
    preamble: "Use OpenUI Lang in the program field of a plugin manifest card.",
    additionalRules: [
        "Write the program as plain OpenUI Lang, without Markdown fences. Start with a root component.",
        "If the card binds a state entry, each field in that entry is available as a $variable. Use @Set and @Reset for local state. Durable changes go through plugin Actions.",
        "Use @ToAssistant to send the user's choice and explicit context to the conversation agent. Give each interactive control a unique readable label.",
        "Preview the declared card, compare the rendered output with the fixture, inspect diagnostics and replay important interactions before publishing.",
    ],
    examples: [
        'root = Col([Title("Trip budget", "lg"), Text("Estimated cost: " + ($days * 125)), Button("Add a day", @Set($days, $days + 1)), Button("Use this budget", @ToAssistant("Plan my trip", {days: $days}))])\n$days = 3',
    ],
});
