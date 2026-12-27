import { LoadingStatus } from "./LoadingStatus.jsx";
import { useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { send } from "./api.js";
import { changedCompaction, mergeModelMetadata, modelMetadata, ModelOptionFields, ModelOptionsDialog, reportedEfforts, validCompaction } from "./ModelOptionFields.jsx";
import { DisclosureChevron, Icon, IconButton, Modal, SaveBar, Select, SettingToggle, Surface, useScrollEdgeFade } from "./ui.jsx";

const empty = Object.freeze({});
const primaryRoles = { default: "system_default", chat: "chat",
  image_description: "image_description_model", audio_description: "audio_description_model" };
const descriptionKinds = { image_description: "image", audio_description: "audio" };
const agentRoles = { env: "world", preset: "preset", plugin: "plugin_agent" };
const tierRoles = { "tier:primary": "primary_agents", "tier:auxiliary": "auxiliary_agents", "tier:utility": "utility_agents",
  "tier:image_description": "image_description_model", "tier:audio_description": "audio_description_model" };
const roleIcons = { embedding: "schema", default: "tune", chat: "chat_bubble", env: "public", preset: "auto_stories",
  search: "search", fetch: "browse", plugin: "extension", image_description: "image", audio_description: "graphic_eq",
  "tier:primary": "groups", "tier:auxiliary": "hub", "tier:utility": "tune" };
const mediaKind = (role) => descriptionKinds[role?.replace(/^tier:/, "")];
const choiceKey = (item) => item ? JSON.stringify([item.provider, item.model]) : "";
const inheritedModel = (role) => role === "embedding" || mediaKind(role) ? "media_description_off" : role === "plugin" ? "use_preset_model"
  : ["chat", "default", "tier:primary", "tier:utility"].includes(role) ? "system_default" : "use_chat_model";
const providerName = (provider) => provider.name || provider.url?.href;
const modelLabel = (item, choices) => item?.source &&
  choices.some((other) => other.model === item.model && other.provider !== item.provider)
  ? item.name + " · " + item.source : item?.name;

export function modelAssignmentKey(settings, role) {
  if (role === "embedding" || settings.model_assignment_mode !== "tiers") return role;
  return ["chat", "env", "preset"].includes(role) ? "tier:primary" : "tier:auxiliary";
}

export function routedModel(settings, role) {
  const agents = settings.agents || empty;
  if (role === "embedding") return agents.embedding;
  const primary = agents["tier:primary"] || agents.chat || agents.default;
  const key = modelAssignmentKey(settings, role);
  return settings.model_assignment_mode === "tiers" ? agents[key] || primary : agents[key] || agents.default;
}

function modelChoices(settings) {
  const legacy = settings.environment;
  const choices = legacy?.model ? [{ provider: "environment", model: legacy.model, name: legacy.model,
    source: legacy.name, protocol: legacy.protocol, modalities: legacy.input_modalities }] : [];
  for (const provider of settings.providers || [])
    for (const model of new Set(provider.models || []))
      choices.push({ provider: provider.id, model, name: provider.model_options?.[model]?.display_name || model,
        source: providerName(provider), protocol: provider.protocol,
        modalities: provider.model_options?.[model]?.input_modalities });
  return choices;
}

function withCurrent(choices, current, providers) {
  if (!current || choices.some((item) => choiceKey(item) === choiceKey(current))) return choices;
  const provider = providers.find((item) => item.id === current.provider);
  return [{ ...current, name: current.model, source: provider ? providerName(provider) : current.provider }, ...choices];
}

function includesQuery(query, ...values) {
  const terms = query.trim().toLocaleLowerCase().split(/\s+/);
  const haystack = values.filter(Boolean).join(" ").toLocaleLowerCase();
  return terms.every((term) => haystack.includes(term));
}

export function ComposerModelPickers({ role, settings, select, manage, t, disabled, inline }) {
  const [active, setActive] = useState("");
  const strip = useRef(null);
  useScrollEdgeFade(strip, "horizontal");
  const preset = role === "preset";
  const roles = preset ? [role, "plugin"] : [role];
  const choices = modelChoices(settings);
  const label = (agent) => t(primaryRoles[agent] || agentRoles[agent]);
  const current = active && routedModel(settings, active);
  return <>
    <div ref={strip} className="composer-models" data-inline={inline}>
      {roles.map((agent) => {
        const assigned = routedModel(settings, agent);
        const name = modelLabel(choices.find((item) => choiceKey(item) === choiceKey(assigned)), choices) || assigned?.model || t("select_model");
        const title = label(agent);
        return <button key={agent} type="button" className="outlined composer-model-chip" disabled={disabled}
          aria-label={`${title} · ${name}`} title={name} aria-haspopup="dialog" aria-expanded={active === agent}
          onClick={() => setActive(agent)}>
          <span className="composer-model-label">
            <span>{title}</span><small dir="auto">{name}</small>
          </span>
          <DisclosureChevron direction="up" />
        </button>;
      })}
    </div>
    {createPortal(<Surface>{active && <ModelAssignment key={active} role={active} label={label(active)} t={t} sheet
      current={current} choices={withCurrent(choices, current, settings.providers || [])}
      close={() => setActive("")} manage={() => { setActive(""); manage(); }} choose={(choice) => {
        setActive("");
        if (choiceKey(choice) !== choiceKey(current))
          select(active, choice ? { provider: choice.provider, model: choice.model } : null);
      }} />}</Surface>, document.getElementById("app"))}
  </>;
}

function ModelAssignment({ role, label, choices, current, t, choose, close, manage, sheet = false }) {
  const [query, setQuery] = useState("");
  const search = useRef(null);
  const list = useRef(null);
  useScrollEdgeFade(list, "vertical");
  const heading = useRef(null);
  const drag = useRef(0);
  const selected = choiceKey(current);
  const filtered = choices.filter((item) => includesQuery(query, item.name, item.model, sheet ? undefined : item.source));
  useLayoutEffect(() => { (sheet ? heading : search).current?.focus({ preventScroll: true }); }, [sheet]);

  function navigate(event) {
    if (event.key !== "ArrowDown" && event.key !== "ArrowUp") return;
    event.preventDefault();
    const entries = Array.from(list.current.querySelectorAll("button"));
    const index = entries.indexOf(event.target);
    const next = event.key === "ArrowDown" ? index + 1 : index - 1;
    if (next < 0) (search.current || heading.current)?.focus();
    else entries[Math.min(next, entries.length - 1)]?.focus();
  }

  function finishDrag(event) {
    const handle = event.currentTarget;
    if (!handle.hasPointerCapture(event.pointerId)) return;
    const modal = handle.closest("dialog");
    delete modal.dataset.dragging;
    modal.style.removeProperty("--model-sheet-offset");
    if (event.type === "pointerup" && event.clientY - drag.current > 56) close();
  }

  function row(item, follows = false) {
    const key = follows ? "follow-utility" : choiceKey(item);
    const checked = follows ? current === undefined : item ? key === selected : current === null || (!tierRoles[role] || !mediaKind(role)) && !current;
    return <button key={key} type="button" className="settings-row model-choice"
      {...(sheet ? { role: "radio", "aria-checked": checked } : { "aria-pressed": checked })}
      onClick={() => choose(follows ? undefined : item)}>
      <span className="setting-label">
        <span dir="auto">{follows ? t("use_utility_model") : item?.name || t(inheritedModel(role))}</span>
        {item && <small dir="auto">{[item.source || t("system_default"), !sheet && item.name !== item.model ? item.model : ""].filter(Boolean).join(" · ")}</small>}
      </span>
      {sheet ? <span className="model-radio" aria-hidden="true" /> : checked && <Icon name="check" />}
    </button>;
  }
  return <Modal title={label} close={close} className={sheet ? "model-sheet" : "model-assignment-dialog"}
    heading={!sheet} dismissOnBackdrop={sheet} t={t}>
    {sheet && <>
      <div className="model-sheet-handle" aria-hidden="true" onPointerDown={(event) => {
        if (event.button !== 0) return;
        const handle = event.currentTarget;
        drag.current = event.clientY;
        handle.setPointerCapture(event.pointerId);
        handle.closest("dialog").dataset.dragging = "true";
      }} onPointerMove={(event) => {
        const handle = event.currentTarget;
        if (handle.hasPointerCapture(event.pointerId))
          handle.closest("dialog").style.setProperty("--model-sheet-offset", Math.max(0, event.clientY - drag.current) + "px");
      }} onPointerUp={finishDrag} onPointerCancel={finishDrag} />
      <h2 ref={heading} tabIndex={-1}>{label}</h2>
    </>}
    {descriptionKinds[role] && <p className="settings-caption">{t(descriptionKinds[role] + "_description_help")}</p>}
    {(!sheet || choices.length > 0) && <label className={sheet ? "model-sheet-search" : undefined}>
      <span>{t("search_models")}</span><input ref={search} type="search" placeholder={sheet ? " " : undefined} value={query}
        onChange={(event) => setQuery(event.target.value)} onKeyDown={navigate} /></label>}
    <div className={sheet ? "model-results model-sheet-results scroll-fade-y" : "model-results setting-group scroll-fade-y"}
      role={sheet ? "radiogroup" : "group"} aria-label={t("available_models")} ref={list} onKeyDown={navigate}>
      {tierRoles[role] && mediaKind(role) && row(null, true)}
      {row(null)}
      {filtered.map((item) => row(item))}
      {!filtered.length && <p className="settings-caption" role="status">{t("no_models")}</p>}
    </div>
    {!choices.length && <button type="button" className="text-button" onClick={manage}>{t("manage_models")}</button>}
  </Modal>;
}

function ProviderCatalog({ provider, t, saving, setEnabled, edit, searchInput, reportCatalog }) {
  const [query, setQuery] = useState("");
  const [id, setId] = useState("");
  const [reload, setReload] = useState(0);
  const [catalog, setCatalog] = useState({ items: [], loading: true, error: "" });
  const { id: providerId, protocol, url, key } = provider;
  useEffect(() => {
    const controller = new AbortController();
    setCatalog((current) => ({ ...current, loading: true, error: "" }));
    send("models", { provider: { id: providerId, protocol, url, key } }, controller.signal).then(({ items = [] }) => {
      if (controller.signal.aborted) return;
      setCatalog({ items, loading: false, error: "" });
      reportCatalog(providerId, items);
    }).catch((error) => {
      if (!controller.signal.aborted) setCatalog((current) => ({ ...current, loading: false, error: error.message || t("model_fetch_failed") }));
    });
    return () => controller.abort();
  }, [providerId, protocol, url, key, reload, reportCatalog, t]);

  const saved = new Set(provider.models || []);
  const models = new Map(catalog.items.map((item) => [item.id, item]));
  for (const entry of saved) if (!models.has(entry)) models.set(entry, { id: entry, name: entry });
  const filtered = [...models.values()].filter((entry) => includesQuery(query, entry.id, entry.name));
  const results = useRef(null);
  useScrollEdgeFade(results, "vertical", !catalog.loading && filtered.length > 0);
  function addModel() {
    const model = id.trim();
    if (!model || saved.has(model) || saving) return;
    setEnabled(model, true);
    setQuery("");
    setId("");
  }
  return <>
    <div className="model-catalog-actions">
      <label>{t("search_models")}<input ref={searchInput} type="search" value={query} onChange={(event) => setQuery(event.target.value)}
        onKeyDown={(event) => { if (event.key === "Enter" && !event.nativeEvent.isComposing) event.preventDefault(); }} /></label>
      <button type="button" className="tonal" disabled={catalog.loading || saving} onClick={() => setReload((current) => current + 1)}>
        <Icon name="download" />{t("refresh_models")}
      </button>
    </div>
    {!catalog.loading && catalog.error && <p className="setting-error" role="alert">{catalog.error}</p>}
    <div className="inline-input model-add">
      <label>{t("model_id")}<input dir="ltr" value={id} onChange={(event) => setId(event.target.value)}
        onKeyDown={(event) => {
          if (event.key !== "Enter" || event.nativeEvent.isComposing) return;
          event.preventDefault();
          addModel();
        }} /></label>
      <button type="button" className="text-button" disabled={!id.trim() || saved.has(id.trim()) || saving} onClick={addModel}>
        <Icon name="add" />{t("add_saved_model")}
      </button>
    </div>
    {catalog.loading ? <LoadingStatus title={t("running")} compact className="model-catalog-loading" /> : filtered.length ? <div
      ref={results} className="model-results setting-group scroll-fade-y" role="group" aria-label={t("available_models")}>
      {filtered.map((item) => <div className="model-catalog-row" key={item.id}>
        <SettingToggle label={item.name || item.id} detail={item.name !== item.id ? item.id : undefined} disabled={saving}
          checked={saved.has(item.id)} onChange={(enabled) => setEnabled(item.id, enabled, item.input_modalities)} />
        {saved.has(item.id) && <IconButton icon="settings" label={t("model_settings") + " · " + (item.name || item.id)}
          onClick={() => edit(item.id)} disabled={saving} />}
      </div>)}
    </div> : !catalog.loading && !catalog.error && <p className="settings-caption" role="status">{t("no_models")}</p>}
  </>;
}

export function Models({ page, settings, t, saving, submit, cancel, addProvider, openModels, dirtyRef }) {
  const form = useId();
  const assignment = page === "agents";
  const savedMode = settings.model_assignment_mode || "roles";
  const [draft, setDraft] = useState({ agents: settings.agents || empty, providers: settings.providers || [],
    model_assignment_mode: savedMode });
  const [providerId, setProviderId] = useState("");
  const [role, setRole] = useState("");
  const [editing, setEditing] = useState(null);
  const editSequence = useRef(0);
  const [catalogs, setCatalogs] = useState(() => new Map());
  const assignmentId = useId();
  const reportCatalog = useCallback((id, items) => {
    const catalog = new Map(items.map((item) => [item.id, item]));
    setCatalogs((current) => new Map(current).set(id, catalog));
    setDraft((current) => {
      let changed = false;
      const providers = current.providers.map((provider) => {
        if (provider.id !== id) return provider;
        const modelOptions = { ...provider.model_options };
        let updated = false;
        for (const model of provider.models || []) {
          if (!catalog.has(model)) continue;
          const previous = modelOptions[model] || empty;
          const metadata = modelMetadata(catalog.get(model));
          const next = mergeModelMetadata(previous, metadata, provider.context_window);
          if (metadata.effort_levels && !metadata.effort_levels.includes(next.reasoning_effort)) delete next.reasoning_effort;
          if (JSON.stringify(next) === JSON.stringify(previous)) continue;
          modelOptions[model] = next;
          updated = true;
        }
        changed ||= updated;
        return updated ? { ...provider, model_options: modelOptions } : provider;
      });
      return changed ? { ...current, providers } : current;
    });
  }, []);
  const catalogInput = useRef(null);
  const catalogSection = useRef(null);
  const provider = draft.providers.find((item) => item.id === providerId) || draft.providers[0];
  const choices = modelChoices({ ...settings, ...draft }).map((item) => ({
    ...item, name: catalogs.get(item.provider)?.get(item.model)?.name || item.name,
    modalities: catalogs.get(item.provider)?.get(item.model)?.input_modalities ?? item.modalities,
  }));
  const changed = draft.agents !== (settings.agents || empty) || draft.providers !== (settings.providers || draft.providers) ||
    draft.model_assignment_mode !== savedMode;
  useLayoutEffect(() => {
    dirtyRef.current = changed;
    return () => { dirtyRef.current = false; };
  }, [changed, dirtyRef]);
  const modelSource = (assignment) => assignment?.provider === "environment" ? settings.environment
    : draft.providers.find((item) => item.id === assignment?.provider);
  const validAgentOptions = Object.entries(draft.agents).every(([role, assignment]) => {
    if (!assignment) return true;
    const source = modelSource(assignment);
    const inherited = { ...source, ...source?.model_options?.[assignment.model] };
    const effective = { ...inherited, ...assignment.options };
    const original = settings.agents?.[role];
    const saved = { ...inherited, ...(choiceKey(assignment) === choiceKey(original) && original.options) };
    return !changedCompaction(effective, saved) || validCompaction(effective);
  });

  function assign(role, model, modalities) {
    setDraft((previous) => {
      const agents = { ...previous.agents };
      if (model || model === null && tierRoles[role] && mediaKind(role)) agents[role] = model;
      else delete agents[role];
      const providers = !model || !Array.isArray(modalities) ? previous.providers : previous.providers.map((item) => {
        if (item.id !== model.provider) return item;
        const options = item.model_options || empty;
        return { ...item, model_options: { ...options, [model.model]: { ...options[model.model], input_modalities: modalities } } };
      });
      return { ...previous, agents, providers };
    });
  }

  function updateProvider(transform, removeModel) {
    setDraft((previous) => ({
      ...previous,
      providers: previous.providers.map((item) => item.id === provider.id ? transform(item) : item),
      agents: removeModel ? Object.fromEntries(Object.entries(previous.agents).filter(([, item]) =>
        item?.provider !== provider.id || item.model !== removeModel)) : previous.agents,
    }));
  }

  function modelRow([id, label]) {
    const current = draft.agents[id];
    const choice = choices.find((item) => choiceKey(item) === choiceKey(current));
    const value = modelLabel(choice, choices) || current?.model || t(tierRoles[id] && mediaKind(id) && current === undefined
      ? "use_utility_model" : inheritedModel(id));
    const valueId = assignmentId + "-" + id;
    const source = modelSource(current);
    const metadata = source?.model_options?.[current?.model];
    return <section className="model-setting" key={id}>
      <button type="button" className="settings-row settings-link model-assignment" aria-haspopup="dialog" disabled={saving}
        aria-label={t(label)} aria-describedby={valueId}
        onClick={() => setRole(id)}>
        <Icon name={roleIcons[id] || roleIcons[id.replace("tier:", "")]} />
        <span className="setting-label"><span>{t(label)}</span><small className="model-assignment-value" dir="auto"
          id={valueId} title={value}>{value}</small></span>
        <span className="directional"><Icon name="chevron_right" /></span>
      </button>
      {current && id !== "embedding" && !mediaKind(id) && (current.options || current.provider === "environment") && <details className="settings-disclosure">
        <summary className="settings-row"><span>{t("model_settings")}</span><DisclosureChevron /></summary>
        <div className="settings-disclosure-content">
          <ModelOptionFields t={t} options={{ ...source, ...metadata, ...current.options }}
            change={(key, value) => assign(id, { ...current, options: { ...current.options, [key]: value } })}
            efforts={reportedEfforts(metadata)}
            context={metadata?.context_window} fallbackContext={source?.context_window} />
        </div>
      </details>}
    </section>;
  }

  const closeAssignment = () => setRole("");
  const openOptions = (model) => setEditing({ model, sequence: ++editSequence.current });
  const closeOptions = () => setEditing(null);
  const storedOptions = provider?.model_options || empty;
  const editingOptions = editing && Object.hasOwn(storedOptions, editing.model) ? storedOptions[editing.model] || empty : empty;
  const kind = mediaKind(role);
  const assignmentChoices = role === "embedding" ? choices.filter(({ protocol }) => !protocol || protocol === "openai")
    : kind ? choices.filter(({ protocol, modalities }) =>
    (kind !== "audio" || !protocol || ["openai", "gemini"].includes(protocol)) &&
    (!Array.isArray(modalities) || modalities.some((value) => typeof value === "string" &&
      (value.toLowerCase() === kind || value.toLowerCase().startsWith(kind + "/"))))) : choices;
  return <form id={form} className="settings-form" noValidate onSubmit={(event) => {
    event.preventDefault();
    if (changed && !saving && validAgentOptions) submit(draft);
  }}>
    {assignment && <div className="model-mode" role="group" aria-label={t("agent_models")}>
      {["roles", "tiers"].map((mode) => <button type="button" key={mode} disabled={saving}
        aria-pressed={draft.model_assignment_mode === mode}
        onClick={() => setDraft((previous) => ({ ...previous, model_assignment_mode: mode }))}>
        {t(mode === "roles" ? "models_by_role" : "models_by_tier")}
      </button>)}
    </div>}
    {assignment && (draft.model_assignment_mode === "tiers" ? <div className="setting-group">{Object.entries(tierRoles).map(modelRow)}</div> : <>
      <div className="setting-group">{Object.entries(primaryRoles).map(modelRow)}</div>
      <details className="settings-disclosure">
        <summary className="settings-row"><span>{t("agent_models")}</span><DisclosureChevron /></summary>
        <div className="settings-disclosure-content"><div className="setting-group">{Object.entries(agentRoles).map(modelRow)}</div></div>
      </details>
    </>)}
    {assignment && <div className="setting-group">{modelRow(["embedding", "embedding_model"])}</div>}
    {!assignment && <section className="stack model-catalog" ref={catalogSection} tabIndex={-1} aria-label={t("available_models")}>
      <h3>{t("available_models")}</h3>
      {provider ? <>
        <label>{t("provider_type")}<Select value={provider.id} onChange={(event) => setProviderId(event.target.value)} disabled={saving}>
          {draft.providers.map((item) => <option key={item.id} value={item.id}>{providerName(item)}</option>)}
        </Select></label>
        <ProviderCatalog key={provider.id} {...{ provider, t, saving, reportCatalog }} searchInput={catalogInput}
          setEnabled={(model, enabled) => updateProvider((item) => ({
            ...item, models: enabled ? [...new Set([...(item.models || []), model])] : (item.models || []).filter((id) => id !== model),
            ...(enabled && catalogs.get(item.id)?.has(model) && { model_options: { ...item.model_options,
              [model]: mergeModelMetadata(item.model_options?.[model], modelMetadata(catalogs.get(item.id).get(model)), item.context_window) } }),
          }), enabled ? undefined : model)}
          edit={openOptions} />
      </> : <button type="button" className="tonal" onClick={addProvider} disabled={saving}>
        <Icon name="add" />{t("add_provider")}
      </button>}
    </section>}
    {!validAgentOptions && <p role="alert" className="setting-error">{t("compaction_invalid")}</p>}
    <SaveBar {...{ t, saving, form, cancel }} changed={changed && validAgentOptions} />
    {createPortal(<>
      <Surface>{role && <ModelAssignment key={role} role={role} label={t(role === "embedding" ? "embedding_model" : primaryRoles[role] || agentRoles[role] || tierRoles[role])} t={t}
        current={draft.agents[role]} choices={withCurrent(assignmentChoices, draft.agents[role], draft.providers)}
        close={closeAssignment} manage={() => {
          closeAssignment();
          openModels();
        }} choose={(item) => {
          const selected = draft.agents[role];
          if (item ? choiceKey(item) !== choiceKey(selected) : item !== selected)
            assign(role, item ? { provider: item.provider, model: item.model } : item, item?.modalities);
          closeAssignment();
        }} />}</Surface>
      <Surface>{editing && <ModelOptionsDialog key={JSON.stringify([provider.id, editing.sequence])} model={editing.model}
        initial={editingOptions} t={t} provider={provider} metadata={catalogs.get(provider.id)?.get(editing.model)}
        close={closeOptions} save={(options) => {
          updateProvider((item) => ({ ...item, model_options: { ...item.model_options, [editing.model]: options } }));
          closeOptions();
        }} />}</Surface>
    </>, document.getElementById("app"))}
  </form>;
}
