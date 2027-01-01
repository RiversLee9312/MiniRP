import { LoadingStatus } from "./LoadingStatus.jsx";
import { useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { parseURL } from "../../../sdk/javascript/index.js";
import { isRightToLeft, languageName, locales } from "./i18n.js";
import { send } from "./api.js";
import { Confirm, DisclosureChevron, Icon, IconButton, Modal, SaveBar, Select, Surface } from "./ui.jsx";
import { Models, routedModel } from "./ModelSettings.jsx";
import { mergeModelMetadata, modelMetadata } from "./ModelOptionFields.jsx";
import { ModelHelp } from "./ModelHelp.jsx";
import { PluginMarkdown, PluginSetting, settingTitle, useSettingPageRequest } from "./WorkspaceTools.jsx";
import { ReadingSpeedSetting } from "./CopilotWindow.jsx";

const protocols = {
  openai: "OpenAI Chat Completions", responses: "OpenAI Responses", anthropic: "Anthropic Messages",
  gemini: "Gemini", ollama: "Ollama",
};
const empty = Object.freeze({});
const settingsTitles = { providers: "providers", models: "models", agents: "agents_settings", language: "language", research: "research_apis" };

function SettingsLink({ icon, label, detail, route, onClick }) {
  return <button type="button" className="settings-row settings-link" data-route={route} onClick={onClick}>
    {icon && <Icon name={icon} />}
    <span className="setting-label">
      <span>{label}</span>
      {detail && <small dir="auto">{detail}</small>}
    </span>
    <span className="directional"><Icon name="chevron_right" /></span>
  </button>;
}

function SettingChoice({ label, value, onChange, children }) {
  return <label className="settings-row settings-control">
    <span className="setting-label">{label}</span>
    <Select aria-label={label} value={value} onChange={(event) => onChange(event.target.value)}>{children}</Select>
  </label>;
}

function Disclosure({ label, children }) {
  return <details className="settings-disclosure">
    <summary className="settings-row"><span>{label}</span><DisclosureChevron /></summary>
    <div className="settings-disclosure-content">{children}</div>
  </details>;
}

function Language({ preferences, change, t }) {
  return <div className="setting-group">
    <SettingChoice label={t("language")} value={preferences.locale} onChange={(locale) => change({ ...preferences, locale })}>
      <option value="">{t("system_default")}</option>
      {locales.map((locale) => <option key={locale} value={locale} lang={locale}>{languageName(locale)}</option>)}
    </SettingChoice>
  </div>;
}

function parseProviderUrl(text) {
  try {
    const url = parseURL(text.trim(), "web");
    return url.href.includes("#") ? null : url;
  } catch { return null; }
}

function ProviderEditor({ value, change, templates, t, submit, remove, saving, cancel }) {
  const form = useId();
  const [showKey, setShowKey] = useState(false);
  const [fetching, setFetching] = useState(false);
  const [model, setModel] = useState("");
  const [failure, setFailure] = useState("");
  const [urlError, setUrlError] = useState("");
  const urlField = useRef(null);
  const urlErrorId = useId();
  const endpoint = parseProviderUrl(value.urlText);
  const urlMessage = endpoint ? "" : value.urlText.trim() ? "invalid_url" : "required_field";
  const catalogRequest = useRef(null);
  useEffect(() => () => catalogRequest.current?.abort(), []);
  const patch = (key, field) => change((current) => ({ ...current, [key]: field }));
  function verifyUrl() {
    setUrlError(urlMessage);
    if (urlMessage) urlField.current.focus();
    return !urlMessage;
  }
  function submittedProvider() {
    const { urlText, ...provider } = value;
    return { ...provider, url: endpoint };
  }
  async function fetchModels() {
    if (!verifyUrl()) return;
    catalogRequest.current?.abort();
    const controller = new AbortController();
    catalogRequest.current = controller;
    setFailure("");
    setFetching(true);
    try {
      const { items = [] } = await send("models", { provider: submittedProvider() }, controller.signal);
      if (controller.signal.aborted) return;
      change((current) => {
        if (current?.id !== value.id || current.urlText !== value.urlText || current.protocol !== value.protocol || current.key !== value.key)
          return current;
        const options = current.model_options || empty;
        const modelOptions = Object.fromEntries(items.filter((item) => item.id).map((item) => {
          const metadata = modelMetadata(item);
          if (current.protocol === "ollama" && !metadata.effort_levels?.length) delete metadata.effort_levels;
          return [item.id, mergeModelMetadata(options[item.id], metadata, current.context_window)];
        }));
        return { ...current, models: [...new Set([...current.models, ...items.map((item) => item.id).filter(Boolean)])],
          model_options: { ...options, ...modelOptions } };
      });
    } catch (error) {
      if (!controller.signal.aborted) setFailure(error.message || t("model_fetch_failed"));
    } finally {
      if (!controller.signal.aborted) setFetching(false);
    }
  }
  return <form id={form} className="settings-form" noValidate onSubmit={(event) => { event.preventDefault(); if (verifyUrl()) submit(submittedProvider()); }}>
    <fieldset className="settings-fields stack" disabled={saving || fetching}>
      {templates.length > 0 && <label>{t("provider_type")}
        <Select value="" onChange={(event) => {
          const template = templates[event.target.value];
          if (template) change((current) => ({
            ...current, name: template.name, protocol: template.protocol, urlText: template.url?.href ?? "",
            key: parseProviderUrl(current.urlText)?.href === template.url?.href ? current.key : "",
          }));
        }}>
          <option value="">{t("custom_provider")}</option>
          {templates.map((item, index) => item.url && <option key={index} value={index}>{item.name || t("custom_provider")}</option>)}
        </Select>
      </label>}
      <div className="field-grid">
        <label>{t("provider_name")}<input value={value.name} onChange={(event) => patch("name", event.target.value)} /></label>
        <label>{t("protocol")}
          <Select value={value.protocol} onChange={(event) => patch("protocol", event.target.value)}>
            {Object.entries(protocols).map(([id, name]) => <option key={id} value={id}>{name}</option>)}
          </Select>
        </label>
      </div>
      <label>{t("base_url")}<input ref={urlField} dir="ltr" type="url" required value={value.urlText}
        aria-invalid={Boolean(urlError && urlMessage)} aria-describedby={urlError && urlMessage ? urlErrorId : undefined}
        onChange={(event) => patch("urlText", event.target.value)} />
        {urlError && urlMessage && <span className="setting-error" id={urlErrorId} role="alert">{t(urlMessage)}</span>}</label>
      <label>{t("api_key")}<span className="inline-input credential-input">
        <input dir="ltr" type={showKey ? "text" : "password"} value={value.key ?? ""} placeholder={value.key === undefined && value.key_configured ? t("api_key_saved") : undefined}
          autoComplete="new-password" onChange={(event) => patch("key", event.target.value)} />
        <IconButton icon={showKey ? "visibility_off" : "visibility"} label={t(showKey ? "hide_key" : "show_key")}
          aria-pressed={showKey} onClick={() => setShowKey(!showKey)} />
        {value.key === undefined && value.key_configured &&
          <IconButton icon="delete" label={t("remove_saved_key")} onClick={() => patch("key", "")} />}
      </span></label>
    </fieldset>
    <Disclosure label={t("manage_models")}>
      <div className="stack">
        <button type="button" className="tonal" disabled={fetching || saving || !value.urlText} onClick={fetchModels}>
          <Icon name="download" />{t(fetching ? "running" : "fetch_models")}
        </button>
        {failure && <p className="setting-error" role="alert">{failure}</p>}
        <div className="inline-input">
          <label>{t("model_id")}<input dir="ltr" value={model} onChange={(event) => setModel(event.target.value)} /></label>
          <IconButton icon="add" label={t("add_saved_model")} disabled={!model.trim() || saving} onClick={() => {
            change((current) => ({ ...current, models: [...new Set([...current.models, model.trim()])] }));
            setModel("");
          }} />
        </div>
        {fetching ? <LoadingStatus title={t("running")} compact /> : value.models.length > 0 && <ul className="settings-list provider-models">
          {value.models.map((entry) => <li key={entry}><span dir="auto">{entry}</span>
            <IconButton icon="close" label={t("delete") + " " + entry} disabled={saving}
              onClick={() => change((current) => ({ ...current, models: current.models.filter((item) => item !== entry) }))} />
          </li>)}
        </ul>}
      </div>
    </Disclosure>
    {remove && <button type="button" className="text-button destructive" disabled={saving} onClick={remove}>{t("delete_provider")}</button>}
    <SaveBar t={t} form={form} cancel={cancel} saving={saving || fetching} />
  </form>;
}

const services = { deepseek: "DeepSeek", tavily: "Tavily", exa: "Exa", brave: "Brave Search" };
function Research({ value, defaults, change, submit, t, locale, saving, changed, backend, cancel }) {
  const form = useId();
  const search = value.search_provider || defaults.search_provider || "deepseek";
  const fetch = value.fetch_provider || defaults.fetch_provider || "deepseek";
  const activeServices = [...new Set(backend === "local" ? [search] : [search, fetch])];
  const keys = value.research_keys || empty;
  const configured = defaults.configured_keys || [];
  const patch = (key, field) => change({ ...value, [key]: field });
  const setKey = (service, key) => patch("research_keys", { ...keys, [service]: key });
  const keyLabelDirection = isRightToLeft(locale) ? "rtl" : "ltr";
  const options = (names) => names.map((name) => <option value={name} key={name}>{services[name]}</option>);
  return <form id={form} className="settings-form" onSubmit={(event) => { event.preventDefault(); submit(); }}>
    <div className="setting-group">
      <SettingChoice label={t("research_search_provider")} value={search} onChange={(field) => patch("search_provider", field)}>
        {options(Object.keys(services))}
      </SettingChoice>
      {backend !== "local" && <SettingChoice label={t("research_fetch_provider")} value={fetch} onChange={(field) => patch("fetch_provider", field)}>
        {options(["deepseek", "tavily", "exa"])}
      </SettingChoice>}
    </div>
    <div className="settings-fields stack">
      {activeServices.map((service) => <div className="stack" key={service}>
        <label><span><bdi dir="ltr">{services[service]}</bdi>{" · "}<bdi dir={keyLabelDirection}>{t("api_key")}</bdi></span>
          <input dir="ltr" type="password" autoComplete="off" value={keys[service] ?? ""}
            placeholder={keys[service] === undefined && configured.includes(service) ? "••••••••" : ""}
            onChange={(event) => setKey(service, event.target.value)} />
        </label>
        {keys[service] === undefined && configured.includes(service) &&
          <button type="button" className="text-button" onClick={() => setKey(service, "")}>{t("delete")}</button>}
      </div>)}
    </div>
    <SaveBar {...{ t, form, cancel, saving, changed }} />
  </form>;
}

const withoutProvider = (agents, id) =>
  Object.fromEntries(Object.entries(agents).filter(([, model]) => model?.provider !== id));

export function Settings({ settings, workspace, preferences, setPreferences, update, locale, t, close, renderPlugins, initialPage, subscribeModelHelp }) {
  const [route, setRoute] = useState(() => [{ kind: "home", key: "home" },
    ...(initialPage ? [{ kind: initialPage, key: initialPage }] : [])]);
  const [direction, setDirection] = useState();
  const [plugins, setPlugins] = useState(false);
  const [help, setHelp] = useState("");
  const [draftProvider, setDraftProvider] = useState(null);
  const [draftResearch, setDraftResearch] = useState({});
  const [saving, setSaving] = useState(false);
  const [problem, setProblem] = useState("");
  const [confirm, setConfirm] = useState(null);
  const pane = useRef(null);
  const modelsDirty = useRef(false);
  const returnFocus = useRef(null);
  const scrollPositions = useRef(new Map());
  const { kind, key, item } = route.at(-1);
  const { templates, preset } = workspace;
  useSettingPageRequest(item, locale, preset, (loaded) => {
    setRoute((current) => current.at(-1).item === item
      ? [...current.slice(0, -1), { kind, key, item: loaded }] : current);
  }, setProblem);
  const providers = settings.providers || [];
  const agents = settings.agents || empty;
  const research = settings.research || empty;
  const backend = research.fetch_backend || settings.default_research?.fetch_backend || "api_then_local";
  const existing = providers.some((item) => item.id === draftProvider?.id);
  const title = item ? settingTitle(item, locale, t) : t(kind === "provider" ? existing ? "edit_provider" : "add_provider"
    : settingsTitles[kind] || "settings");
  const nodes = kind === "home" ? workspace.pluginSettings.filter((node) => node.plugin === "base") : item?.items;

  useLayoutEffect(() => {
    if (key === "home" && returnFocus.current === null) return;
    const root = pane.current;
    const origin = returnFocus.current && root.querySelector(`[data-route="${CSS.escape(returnFocus.current)}"]`);
    (origin || root).focus({ preventScroll: true });
    root.closest(".dialog-content").scrollTop = returnFocus.current === null
      ? 0 : scrollPositions.current.get(key) || 0;
    returnFocus.current = null;
  }, [key]);

  function forward(next) {
    scrollPositions.current.set(key, pane.current.closest(".dialog-content").scrollTop);
    setDirection("forward");
    setProblem("");
    setRoute((current) => [...current, next]);
  }

  function enter(kind, item) {
    forward({ kind, key: item.key, item });
  }

  function back() {
    returnFocus.current = key;
    setDirection("back");
    setProblem("");
    setConfirm(null);
    setRoute((current) => current.slice(0, -1));
  }

  function leave(action) {
    if (saving) return;
    if (!modelsDirty.current) { action(); return; }
    setConfirm({
      title: t("discard_model_changes"),
      label: t("discard"),
      danger: true,
      submit: async () => { modelsDirty.current = false; action(); },
    });
  }

  async function work(operation) {
    if (saving) return;
    setSaving(true);
    setProblem("");
    try { await operation(); }
    catch (error) { setProblem(error.message); }
    finally { setSaving(false); }
  }

  function persist(next, returnToParent = true) {
    return work(async () => {
      await update(next);
      if (returnToParent) back();
    });
  }

  function beginProvider(provider) {
    setDraftProvider(provider
      ? { ...provider, urlText: provider.url?.href ?? "", models: provider.models || [] }
      : { id: crypto.randomUUID(), name: "", urlText: "", key: "", protocol: "openai", models: [] });
    forward({ kind: "provider", key: provider?.id || "new-provider" });
  }

  function updateProvider(transform) {
    setDraftProvider((current) => current?.id === draftProvider.id ? transform(current) : current);
  }

  const declaredSettings = {
    t, locale, preset, work, disabled: saving,
    openPage: (node) => enter("declared", { ...node, loadingPage: true }),
    update: (keys, value) => work(async () => {
      await send("plugin_setting", { ...keys, value });
      if (kind !== "declared") return;
      const refreshed = (await send("plugin_page", { id: item.plugin, key, locale })).item;
      setRoute((current) => [...current.slice(0, -1), { kind, key, item: refreshed }]);
    }),
    bindings: {
      theme: { value: preferences.theme, set: (theme) => setPreferences({ ...preferences, theme }) },
      thoughts: { value: preferences.thoughts, set: (thoughts) => setPreferences({ ...preferences, thoughts }) },
      professional_mode: { value: preferences.professionalMode, set: (professionalMode) => setPreferences({ ...preferences, professionalMode }) },
      ensemble_reading_animation: { value: preferences.ensembleReadingAnimation !== false,
        set: ensembleReadingAnimation => setPreferences({ ...preferences, ensembleReadingAnimation }) },
      reading_speed: { render: () => preferences.ensembleReadingAnimation !== false && <ReadingSpeedSetting speed={preferences.readingSpeed} t={t}
        change={readingSpeed => setPreferences({ ...preferences, readingSpeed })} /> },
      fetch: { value: backend, set: (fetch_backend) => persist({ ...settings, research: { ...research, fetch_backend } }, false) },
    },
    hostActions: {
      providers: (node) => enter("providers", node),
      models: (node) => enter("models", node),
      agents: (node) => enter("agents", node),
      "research-services": (node) => { setDraftResearch(research); enter("research", node); },
      language: (node) => enter("language", node),
      plugins: () => setPlugins(true),
    },
  };

  return <Modal title={title} t={t} close={() => leave(close)}
    back={route.length > 1 ? () => leave(back) : undefined} closeDisabled={saving}
    actions={(kind === "models" || kind === "agents") && <IconButton icon="help" label={t("model_help_title")} aria-haspopup="dialog"
      onClick={() => setHelp(crypto.randomUUID())} />}
    className="settings-modal" pageKey={key} pageDirection={direction}>
    <section ref={pane} tabIndex={-1} aria-label={title} className="settings-page page-motion" key={key}>
      {problem && <p className="setting-error" role="alert">{problem}</p>}
      {kind === "declared" && item?.loadingPage && !problem && <LoadingStatus title={t("running")} />}
      {kind === "declared" && !item?.loadingPage && <PluginMarkdown item={item} preset={preset} settings={declaredSettings} />}
      {!item?.loadingPage && nodes?.length > 0 && <div className="setting-group" data-license-index={item?.plugin === "base" && key === "notices" || undefined}>
        {item?.plugin === "base" && key === "notices" ? nodes.map((node) =>
          <button type="button" key={node.key} data-route={node.key} className="settings-row settings-link"
            onClick={() => declaredSettings.openPage(node)} disabled={saving}>
            <span dir="auto">{settingTitle(node, locale, t)}</span>
          </button>) : nodes.map((node) => <PluginSetting key={node.key} item={node} settings={declaredSettings} />)}
      </div>}
      {kind === "home" && !nodes.length && <LoadingStatus title={t("running")} compact />}
      {kind === "language" && <Language {...{ t, preferences }} change={setPreferences} />}
      {(kind === "models" || kind === "agents") && <Models {...{ settings, t, saving }} page={kind}
        dirtyRef={modelsDirty} cancel={() => leave(back)} addProvider={() => leave(() => beginProvider(null))}
        openModels={() => leave(() => forward({ kind: "models", key: "models" }))}
        submit={(draft) => persist({ ...settings, ...draft })} />}
      {kind === "providers" && <>
        {providers.length > 0 ? <div className="setting-group">
          {providers.map((provider) => <SettingsLink key={provider.id} icon="cloud" label={provider.name || t("custom_provider")}
            detail={provider.url?.href} route={provider.id}
            onClick={() => beginProvider(provider)} />)}
        </div> : <p className="settings-caption">{t("no_provider_configured")}</p>}
        <div className="settings-save"><button type="button" className="tonal" data-route="new-provider" onClick={() => beginProvider(null)}>
          <Icon name="add" />{t("add_provider")}
        </button></div>
      </>}
      {kind === "provider" && <ProviderEditor key={draftProvider.id} value={draftProvider} change={updateProvider}
        {...{ t, templates, saving }} cancel={back}
        submit={(provider) => persist({
          ...settings, providers: existing ? providers.map((item) => item.id === provider.id ? provider : item) : [...providers, provider],
        })}
        remove={existing ? () => setConfirm({
          title: t("delete_named", draftProvider.name || draftProvider.urlText), danger: true,
          submit: async () => {
            await update({ ...settings, providers: providers.filter((item) => item.id !== draftProvider.id),
              agents: withoutProvider(agents, draftProvider.id) });
            back();
          },
        }) : undefined} />}
      {kind === "research" && <Research value={draftResearch} defaults={settings.default_research || {}}
        change={setDraftResearch} {...{ t, locale, saving }} changed={draftResearch !== research}
        backend={backend} cancel={back} submit={() => persist({ ...settings, research: draftResearch })} />}
    </section>
    <Surface>{confirm && <Confirm dialog={confirm} close={() => setConfirm(null)} t={t} run={(action) => work(async () => {
      setConfirm(null);
      await action();
    })} />}</Surface>
    <Surface>{plugins && renderPlugins(() => setPlugins(false))}</Surface>
    <Surface>{help && <ModelHelp key={help} session={help} close={() => setHelp("")} subscribe={subscribeModelHelp} {...{ t, locale }}
      available={Boolean(routedModel(settings, "chat")?.model || settings.environment?.available)}
      configure={() => { setHelp(""); if (!providers.length) beginProvider(null); }} />}</Surface>
  </Modal>;
}
