<a id="topic-1"></a>

# Interactive replies on Android

<!-- doc-languages -->
[简体中文](../../../android/generated-ui.md) · [繁體中文](../../zh-TW/android/generated-ui.md) · **English** · [日本語](../../ja/android/generated-ui.md) · [한국어](../../ko/android/generated-ui.md) · [Español](../../es/android/generated-ui.md) · [Français](../../fr/android/generated-ui.md) · [Deutsch](../../de/android/generated-ui.md)
<!-- /doc-languages -->

ChatAgent can activate the `OpenUI` skill on Android. Its specification is generated from the OpenUI component library actually running on the device. The agent can arrange a reply with OpenUI, inserting several independent interfaces between any paragraphs. By default, readers can see and operate them inline. Only a component whose opening fence specifies `openui-lang collapsed` appears as a preview. Opening it fills the available panel height and its contents scroll inside the panel. The app updates the corresponding chat item as model output streams in, using the configured model and streaming protocol.

After PresetAgent saves a new preset, a “Back to home” card takes you to that preset’s home screen to start a conversation. If PresetAgent is still working, tapping the button keeps the current session open and asks you to wait.

OpenUI includes layouts, charts, tables, rich text, forms, sliders, selectors, drawing tools and local calculations. Maps use MapLibre and can be bound to a place selector. Optional lines on a map show the order of the places. The model uses coordinates and image URLs supplied by the user or verified through search.

Tables in chat Markdown and OpenUI cards wrap long headers and cell contents. Swipe horizontally within a wide table to see additional columns.

`$变量` stores UI state. `@Set` and `@Reset` update the interface. Formulas and data filters are evaluated locally. When a user triggers `@ToAssistant`, the host sends its readable text as a user message, together with the current form fields and explicit context. A form bound with `$变量` explicitly includes the values to submit in that context, for example `@ToAssistant("比较我的方案", {plan: $plan})`. The UI program is stored with the conversation, so branches retain earlier interfaces. Unsubmitted input and local state are cached for the current app run.

The implementation lives in `apps/android/genui`. Gradle uses its npm lockfile to build the static assets for the APK. Compose manages chat, loading state and the expanded panel. A dedicated WebView renders OpenUI from a fixed local page and receives UI events over an origin-restricted message channel. The page only executes code packaged in the APK. Users can open HTTPS links. Maps require a network connection for street tiles.

Before publishing, PresetAgent can render draft cards from the active plugin project offline in the same WebView, inspect diagnostics, text and controls, and replay interactions. Form and link actions appear in the preview results. Models that accept images can inspect the rendered PNG directly. For the test entry point, see the [plugin integration guide](../plugins/automation.md#topic-4).

Try the following requests:

- “Build a travel budget calculator. Let me change the number of people and days and update the total immediately.”
- “Compare three options in a chart and a table that I can switch between, then let me choose one.”
- “Find three attractions within walking distance. Show them on a map and let me tap each one for details.”

[Open Intelligent UI](https://github.com/thesysdev/open-intelligent-ui) · [OpenUI Lang](https://github.com/thesysdev/openui) · [MapLibre GL JS](https://maplibre.org/maplibre-gl-js/docs/)
