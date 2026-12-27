import { LoadingStatus } from "./LoadingStatus.jsx";
import { useCallback, useEffect, useEffectEvent, useId, useLayoutEffect, useRef, useState } from "react";
import { OpenUi } from "./OpenUi.jsx";
import Markdown from "react-markdown";
import { assetUrl, download, request, send, upload } from "./api.js";
import { interfaceMessage } from "./interfaceMessages.js";
import { parseURL } from "../../../sdk/javascript/index.js";
import { pluginPermissions } from "./workspace.js";
import { Confirm, DisclosureChevron, FileChoice, Icon, IconButton, Modal, SaveBar, Select, SettingToggle, Surface } from "./ui.jsx";
import "./workspace-tools.css";

function ToolPane({ title, children }) {
  const pane = useRef(null);
  useLayoutEffect(() => {
    pane.current.parentElement.scrollTop = 0;
    pane.current.focus({ preventScroll: true });
  }, []);
  return <section ref={pane} className="workspace-tool-pane page-motion" tabIndex={-1} aria-label={title}>{children}</section>;
}

function SettingAssetIcon({ source }) {
  const [failed, setFailed] = useState(false);
  return failed
    ? <Icon name="extension" />
    : <img className="workspace-setting-icon" src={source} width="20" height="20" alt="" onError={() => setFailed(true)} />;
}

function SettingLeadingIcon({ icon, iconAsset }) {
  return iconAsset ? <SettingAssetIcon key={iconAsset} source={iconAsset} /> : icon ? <Icon name={icon} /> : null;
}

function ToolEntry({ icon, iconAsset, title, detail, navigate, onClick, disabled, route }) {
  return <button type="button" className="settings-row settings-link" data-route={route} disabled={disabled} onClick={onClick}>
    <SettingLeadingIcon {...{ icon, iconAsset }} />
    <span className="setting-label">
      <span dir="auto">{title}</span>
      {detail && <small dir="auto">{detail}</small>}
    </span>
    {navigate && <span className="directional"><Icon name="chevron_right" /></span>}
  </button>;
}

function CopyValue({ value, t, run }) {
  const [copied, setCopied] = useState(false);
  return <span className="workspace-copy-value">
    <IconButton icon="content_copy" label={t(copied ? "copied" : "copy")} onClick={() => run(async () => {
      await navigator.clipboard.writeText(value);
      setCopied(true);
    })} />
    <span className="sr-only" role="status">{copied ? t("copied") : ""}</span>
  </span>;
}

export function settingTitle(item, locale, t) {
  if (item.localizedTitle) return item.localizedTitle;
  const language = locale.split("-")[0];
  const localized = item.label && t(item.label);
  if (localized && localized !== item.label) return localized;
  return item.titles?.[locale] || item.titles?.[language] || item.title || item.key || item.value;
}

export function PluginMarkdown({ item, preset, settings }) {
  const [loaded, setLoaded] = useState(null);
  const locale = settings?.locale || "en";
  const t = settings?.t || ((key) => key);
  const inline = item.type === "openui" ? "" : item.localizedMarkdown;
  const source = inline || item.assetUrl?.type !== "asset" ? null : assetUrl(item.assetUrl.href, { preset });
  useEffect(() => {
    setLoaded(null);
    if (!source) return;
    const abort = new AbortController();
    void (async () => {
      try {
        const response = await fetch(source, { signal: abort.signal });
        if (!response.ok) {
          const failure = await response.json().catch(() => null);
          const detail = failure?.error || failure?.message || response.statusText;
          if (!abort.signal.aborted) setLoaded({ source, failed: true, failure, detail });
          return;
        }
        const text = await response.text();
        if (!abort.signal.aborted) setLoaded({ source, text });
      } catch {
        if (!abort.signal.aborted) setLoaded({ source, failed: true, failure: null, detail: "" });
      }
    })();
    return () => abort.abort();
  }, [source]);
  const current = loaded?.source === source ? loaded : null;
  const error = current?.failed
    ? interfaceMessage(locale, current.failure, current.detail || t("core_error_operation"))
    : "";
  const text = inline || current?.text || (item.type === "openui" ? "" : item.markdown);
  if (error) return <p className="setting-error" role="alert">{error}</p>;
  if (item.type === "openui") {
    const id = JSON.stringify([preset, item.plugin, item.key]);
    return text && <OpenUi key={id} identity={id} scope={{ preset }} locale={settings.locale} t={settings.t}
      dark={document.documentElement.dataset.theme === "dark"} eager
      onAction={action => {
        if (action.type === "link" && /^https:\/\//i.test(action.url)) window.open(action.url, "_blank", "noopener,noreferrer");
      }}
      block={{ id, open_ui: text, open_ui_title: settingTitle(item, settings.locale, settings.t),
        open_ui_state: { appPlatform: "WebUI", appVersion: __MINIRP_VERSION__, ffmpegSource: settings.t("ffmpeg_source") } }} />;
  }
  return text && <div className="markdown workspace-plugin-markdown">
    <Markdown skipHtml components={{
      a: ({ node: _, ...link }) => <a {...link} target="_blank" rel="noreferrer" />,
    }}>{text}</Markdown>
  </div>;
}

function PluginTextSetting({ title, item, current, disabled, save, t, leading }) {
  const original = String(current ?? "");
  const [text, setText] = useState(original);
  const Input = item.multiline ? "textarea" : "input";
  return <form className="workspace-plugin-text" onSubmit={(event) => {
    event.preventDefault();
    save(text);
  }}>
    <label><span className="setting-field-label">{leading}{title}</span><Input value={text} disabled={disabled} maxLength={16000} rows={item.multiline ? 4 : undefined}
      onChange={(event) => setText(event.target.value)} /></label>
    <button type="submit" className="tonal" disabled={disabled || text === original}>{t("save")}</button>
  </form>;
}

const hostActionPrefix = "minirp://hooks/minirp.app/";

// Start the page transition as soon as its declared row is tapped. A late
// response belongs only to that page instance, including during a quick back.
export function useSettingPageRequest(page, locale, preset, accept, fail) {
  const onResult = useEffectEvent(accept);
  const onError = useEffectEvent(fail);
  useEffect(() => {
    if (!page?.loadingPage) return;
    const abort = new AbortController();
    send("plugin_page", { id: page.plugin, key: page.key, locale }, abort.signal)
      .then(({ item }) => { if (!abort.signal.aborted) onResult(item); })
      .catch((error) => { if (!abort.signal.aborted) onError(error.message); });
    return () => abort.abort();
  }, [page, locale, preset]);
}

export function PluginSetting({ item, settings }) {
  const { t, locale, preset, openPage, work, disabled, bindings, hostActions, update } = settings;
  const title = settingTitle(item, locale, t);
  const binding = item.binding && bindings?.[item.binding];
  if (item.binding && !binding) return null;
  const current = binding?.value ?? item.value ?? item.default;
  const keys = { id: item.plugin, key: item.key };
  const save = binding ? binding.set : (value) => update(keys, value);
  const leading = <SettingLeadingIcon {...settingIcon(item, preset)} />;
  if (item.plugin === "base" && binding?.render) return binding.render();
  switch (item.type) {
    case "group":
      return <fieldset className="workspace-plugin-group"><legend><span className="setting-field-label">{leading}{title}</span></legend>
        <div className="setting-group">
          {item.items?.map((child) => <PluginSetting key={child.key} item={child} settings={settings} />)}
        </div>
      </fieldset>;
    case "page":
      return <ToolEntry title={title} {...settingIcon(item, preset)} route={item.key} navigate disabled={disabled}
        onClick={() => openPage(item)} />;
    case "link": {
      if (item.plugin === "base" && item.url?.type === "hook" && item.url.href.startsWith(hostActionPrefix)) {
        const action = item.url.href.slice(hostActionPrefix.length);
        const open = Object.hasOwn(hostActions || {}, action) ? hostActions[action] : null;
        return open && <ToolEntry title={title} icon={item.icon} route={item.key} navigate disabled={disabled} onClick={() => open(item)} />;
      }
      return <ToolEntry title={title} {...settingIcon(item, preset, "arrow_forward")} disabled={disabled}
        onClick={() => work(() => send("plugin_action", keys))} />;
    }
    case "license-text":
      return <div className="license-text" dir="auto">{item.markdown}</div>;
    case "openui":
    case "markdown":
      return <PluginMarkdown item={item} preset={preset} settings={settings} />;
    case "boolean":
      return <SettingToggle label={title} checked={Boolean(current)} onChange={save} disabled={disabled} leading={leading} />;
    case "choice":
      return <label className="settings-row settings-control">{leading}<span className="setting-label">{title}</span>
        <Select aria-label={title} value={current ?? ""} disabled={disabled} onChange={(event) => save(event.target.value)}>
          {item.options?.map((option) => <option key={option.value} value={option.value}>{settingTitle(option, locale, t)}</option>)}
        </Select>
      </label>;
    case "text":
      return <PluginTextSetting key={String(current ?? "")} {...{ title, item, current, disabled, save, t, leading }} />;
    default:
      return null;
  }
}

function settingIcon(item, preset, fallback) {
  if (item.icon?.type === "asset") {
    return { iconAsset: assetUrl(item.icon.href, { preset }, { inline: "1" }) };
  }
  return { icon: item.plugin === "base" && typeof item.icon === "string" ? item.icon : fallback };
}

const pluginScopeModes = ["global", "include", "exclude"];
const globalScope = { mode: "global", presets: [] };
const pluginListRoute = { id: "", pages: [], scope: false };
const pluginStatus = (plugin) => {
  if (plugin.builtIn) return "built_in";
  if (plugin.compatibilityDisabled) return "plugin_compatibility_disabled";
  return plugin.enabled ? "plugin_enabled" : "plugin_disabled";
};
const pluginTitle = (plugin) => plugin.builtIn && plugin.id === "base" ? "MiniRP" : plugin.name;
const permissionIds = new Set(["db", "harness.read", "harness.write", "http", "model", "picker", "secrets", "settings", "workspace.execute"]);
const permissionLabel = (permission, t) => permissionIds.has(permission)
  ? t("permission_" + permission.replace(".", "_")) : permission;

function PluginScopeEditor({ initial, presets, t, disabled, save, cancel }) {
  const form = useId();
  const [mode, setMode] = useState(initial.mode);
  const [chosen, setChosen] = useState(initial.presets);
  const toggle = (id, checked) => setChosen((previous) => checked ? [...previous, id] : previous.filter((value) => value !== id));
  return <form id={form} className="workspace-tool-pane" onSubmit={(event) => {
    event.preventDefault();
    save({ mode, presets: mode === "global" ? [] : chosen });
  }}>
    <fieldset className="workspace-radio-group setting-group" disabled={disabled} aria-label={t("plugin_scope")}>
      {pluginScopeModes.map((choice) => <label className="settings-row" key={choice}>
        <input className="selection-control" type="radio" name="plugin-scope" checked={mode === choice} onChange={() => setMode(choice)} />
        <span>{t("plugin_scope_" + choice)}</span>
      </label>)}
    </fieldset>
    {mode !== "global" && presets.length > 0 && <fieldset className="workspace-plugin-group" disabled={disabled}>
      <legend>{t("presets")}</legend>
      <div className="workspace-radio-group setting-group">
        {presets.map((preset) => <label className="settings-row" key={preset.id}>
          <input className="selection-control" type="checkbox" checked={chosen.includes(preset.id)} onChange={(event) => toggle(preset.id, event.target.checked)} />
          <span dir="auto">{preset.name || t("preset")}</span>
        </label>)}
      </div>
    </fieldset>}
    <SaveBar t={t} form={form} cancel={cancel} saving={disabled} changed={mode !== "include" || chosen.length > 0} />
  </form>;
}

function PluginIdentity({ plugin, t, disabled, work }) {
  const title = t(pluginStatus(plugin));
  return <div className="workspace-plugin-identity">
    <span className="workspace-tool-icon"><Icon name="extension" /></span>
    {plugin.builtIn || plugin.compatibilityDisabled
      ? <span className="setting-label"><span>{title}</span>
        <small>{t(plugin.builtIn ? "plugin_base_detail" : "plugin_compatibility_detail")}</small></span>
      : <SettingToggle label={title} checked={plugin.enabled} disabled={disabled}
        onChange={(enabled) => work(() => send("plugin_enabled", { id: plugin.id, enabled }))} />}
  </div>;
}

function PluginAbout({ plugin, t, work }) {
  const about = [
    ["plugin_package", plugin.packageName || plugin.id],
    ["plugin_version", plugin.builtIn ? __MINIRP_VERSION__ : plugin.version],
    ["plugin_fingerprint", plugin.signer],
  ].filter(([, value]) => value);
  return <section className="workspace-plugin-group" aria-label={t("about")}>
    <h3 className="settings-caption">{t("about")}</h3>
    {plugin.description && <p dir="auto">{plugin.description}</p>}
    <dl className="setting-group plugin-about">
      {about.map(([label, value]) => <div className="settings-row" key={label}>
        <div className="setting-label"><dt>{t(label)}</dt><dd dir="ltr">{value}</dd></div>
        {label === "plugin_fingerprint" && <CopyValue key={value} value={value} t={t} run={work} />}
      </div>)}
    </dl>
  </section>;
}

function PluginCredential({ plugin, settings: { t, disabled, work } }) {
  const [oauth, setOAuth] = useState(false);
  function save(event) {
    event.preventDefault();
    const form = event.currentTarget;
    const { id, resource, method, ...fields } = Object.fromEntries(new FormData(form));
    work(async () => {
      if (oauth) for (const key of ["device", "token", "revoke"]) fields[key] = parseURL(fields[key], "web");
      const config = { id, resource: parseURL(resource, "web"), method, ...(oauth ? { oauth: fields } : fields) };
      await send("plugin_secret_configure", {
        plugin: plugin.id, packageName: plugin.packageName, signer: plugin.signer, config,
      });
      form.reset();
      setOAuth(false);
      form.closest("details").open = false;
    });
  }
  return <details className="settings-disclosure">
    <summary className="settings-row"><span>{t("api_key")} / OAuth</span><DisclosureChevron /></summary>
    <form className="settings-form" onSubmit={save} autoComplete="off">
      <fieldset className="settings-fields stack" disabled={disabled}>
        <label>{t("plugin_credential_id")}<input required dir="ltr" name="id" pattern="[a-z0-9\-]{1,128}" /></label>
        <label>{t("base_url")}<input required dir="ltr" name="resource" type="url" pattern="https://.+" /></label>
        <label>HTTP<select name="method"><option>GET</option><option>POST</option></select></label>
        <label><input type="checkbox" checked={oauth} onChange={event => setOAuth(event.target.checked)} /> OAuth 2.0</label>
        {oauth ? [
          ["clientId", "plugin_oauth_client_id", "text"],
          ["scope", "plugin_oauth_scope", "text"],
          ["device", "plugin_oauth_device_url", "url"],
          ["token", "plugin_oauth_token_url", "url"],
          ["revoke", "plugin_oauth_revoke_url", "url"],
        ].map(([field, label, type]) => <label key={field}>{t(label)}
          <input name={field} dir="ltr" required={field !== "scope"} type={type} />
        </label>) : <>
          <label>HTTP<select name="header"><option value="authorization">Authorization (Bearer)</option>
            <option value="x-api-key">X-API-Key</option></select></label>
          <label>{t("api_key")}<input required type="password" name="value" dir="ltr" autoComplete="new-password" /></label>
        </>}
        <button type="submit" className="tonal">{t("save")}</button>
      </fieldset>
    </form>
  </details>;
}

function PluginDetail({ plugin, workspace, settings, openScope, onRemove }) {
  const { t, disabled, work } = settings;
  const scope = plugin.scope || globalScope;
  const configurable = !plugin.builtIn && !plugin.compatibilityDisabled;
  const available = pluginAvailableIn(plugin, workspace.preset);
  const denied = new Set(plugin.deniedPermissions);
  const allows = (permission) => plugin.permissions?.includes(permission) && !denied.has(permission);
  const children = plugin.id === "base" ? [] : workspace.pluginSettings.filter((item) => item.plugin === plugin.id);
  return <>
    <PluginIdentity {...{ plugin, t, disabled, work }} />
    {(available && plugin.command || configurable) && <div className="setting-group">
      {available && plugin.command && <ToolEntry title={t("run_plugin")} icon="play_arrow" disabled={disabled}
        onClick={() => work(() => send("plugin_command", { id: plugin.id }))} />}
      {configurable && <>
        <ToolEntry title={t("plugin_scope")} icon="tune" detail={t("plugin_scope_" + scope.mode)} navigate
          disabled={disabled} onClick={openScope} />
        <ToolEntry title={t("export_archive")} icon="download" disabled={disabled}
          onClick={() => work(() => download({ type: "plugin", id: plugin.id, name: plugin.name }))} />
      </>}
    </div>}
    {available && plugin.signer && allows("secrets") && allows("http") &&
      <PluginCredential key={plugin.generation} {...{ plugin, settings }} />}
    {available && children.length > 0 && <div className="setting-group">
      {children.map((item) => <PluginSetting key={item.key} item={item} settings={settings} />)}
    </div>}
    {configurable && plugin.permissions?.length > 0 && <section className="workspace-plugin-group" aria-label={t("plugin_permissions")}>
      <h3 className="settings-caption">{t("plugin_permissions")}</h3>
      <div className="setting-group">
        {plugin.permissions.map((permission) => <SettingToggle key={permission}
          label={permissionLabel(permission, t)} checked={!denied.has(permission)} disabled={disabled}
          detail={permission === "http" && plugin.network?.length > 0 &&
            <bdi dir="ltr">{plugin.network.map(url => url.href).join(", ")}</bdi>}
          onChange={(allowed) => work(() => send("plugin_permission", { id: plugin.id, permission, allowed }))} />)}
      </div>
    </section>}
    <PluginAbout {...{ plugin, t, work }} />
    {!plugin.builtIn && <div className="workspace-tool-actions">
      <button type="button" className="outlined destructive" disabled={disabled} onClick={onRemove}>
        <Icon name="delete" />{t("remove_plugin")}
      </button>
    </div>}
  </>;
}

export function Plugins({ workspace, locale, t, close }) {
  const [route, setRoute] = useState(pluginListRoute);
  const [direction, setDirection] = useState();
  const [confirm, setConfirm] = useState(null);
  const [problem, setProblem] = useState("");
  const [pending, setPending] = useState(false);
  useEffect(() => {
    send("plugin_settings", { locale }).catch((error) => setProblem(error.message));
  }, [locale]);
  const plugin = workspace.plugins.find((item) => item.id === route.id);
  const page = plugin && route.pages.at(-1);
  useSettingPageRequest(page, locale, workspace.preset, (loaded) => {
    setRoute((current) => current.pages.at(-1) === page
      ? { ...current, pages: [...current.pages.slice(0, -1), loaded] } : current);
  }, setProblem);
  const editingScope = plugin && route.scope;
  const title = editingScope ? t("plugin_scope") : page ? settingTitle(page, locale, t) : plugin ? pluginTitle(plugin) : t("plugins");
  const pane = editingScope ? route.id + "/scope" : page ? route.id + "/" + page.key : plugin?.id || "plugins";
  const disabled = workspace.busy || pending;
  const navigate = (next, direction = "forward") => {
    setDirection(direction);
    setProblem("");
    setRoute(next);
  };
  function back() {
    if (editingScope) navigate({ ...route, scope: false }, "back");
    else if (page) navigate({ ...route, pages: route.pages.slice(0, -1) }, "back");
    else if (plugin) navigate(pluginListRoute, "back");
    else close();
  }
  async function work(operation) {
    if (pending) return;
    setProblem("");
    setPending(true);
    try { await operation(); }
    catch (error) { setProblem(error.message); }
    finally { setPending(false); }
  }
  function ask(next) {
    setProblem("");
    setConfirm(next);
  }
  function install(files) {
    work(async () => {
      const response = await upload("/api/import/plugin", files);
      const item = response.item;
      const installed = workspace.plugins.find((plugin) => plugin.id === item.id && plugin.signer === item.signer);
      const permissions = pluginPermissions(item);
      const existing = new Set(pluginPermissions(installed));
      const added = installed ? permissions.filter((permission) => !existing.has(permission)) : [];
      const permissionList = (entries) => <ul>{entries.map((permission) =>
        <li key={permission}><bdi>{permissionLabel(permission, t)}</bdi></li>)}</ul>;
      ask({
        title: item.name,
        label: t(installed ? "update_plugin" : "install_plugin"),
        message: <dl className="workspace-plugin-confirmation">
          {installed?.version && item.version && <><dt>{t("update_plugin")}</dt>
            <dd>{t("plugin_update_versions", installed.version, item.version)}</dd></>}
          <dt>{t("plugin_package")}</dt><dd dir="auto">{item.packageName}</dd>
          <dt>{t("plugin_fingerprint")}</dt><dd dir="ltr">{item.signer}</dd>
          {permissions.length > 0 && <><dt>{t("plugin_permissions")}</dt><dd>{permissionList(permissions)}</dd></>}
          {added.length > 0 && <><dt><strong>{t("plugin_new_permissions")}</strong></dt><dd>{permissionList(added)}</dd></>}
        </dl>,
        submit: () => request("/api/plugin-install/" + response.install, {}),
      });
    });
  }
  const settings = {
    t, locale, preset: workspace.preset, work, disabled,
    openPage: (item) => navigate({ ...route, pages: [...route.pages, { ...item, loadingPage: true }] }),
    update: (keys, value) => work(async () => {
      await send("plugin_setting", { ...keys, value });
      if (!page) return;
      const result = (await send("plugin_page", { id: page.plugin, key: page.key, locale })).item;
      setRoute((current) => current === route ? { ...route, pages: [...route.pages.slice(0, -1), result] } : current);
    }),
  };
  return <Modal title={title} close={close} back={back} t={t} className="settings-modal workspace-tools"
    pageKey={pane} pageDirection={direction}>
    <ToolPane key={pane} title={title}>
      {!plugin && workspace.pluginUpgrade && <p role="status">{t("plugin_upgrade_detail")}</p>}
      {problem && !confirm && <p className="setting-error" role="alert">{problem}</p>}
      {editingScope ? <PluginScopeEditor cancel={back} initial={plugin.scope || globalScope} presets={workspace.presets} {...{ t, disabled }}
        save={(scope) => work(async () => {
          await send("plugin_scope", { id: plugin.id, scope });
          setDirection("back");
          setRoute((current) => current === route ? { ...route, scope: false } : current);
        })} /> : page ? page.loadingPage ? (!problem && <LoadingStatus title={t("running")} />) : <>
        <PluginMarkdown item={page} preset={workspace.preset} settings={settings} />
        <div className="setting-group" data-license-index={page.plugin === "base" && page.key === "notices" || undefined}>
          {page.items?.map((item) => <PluginSetting key={item.key} item={item} settings={settings} />)}
        </div>
      </> : plugin ? <PluginDetail {...{ plugin, workspace, settings }} openScope={() => navigate({ ...route, scope: true })}
        onRemove={() => ask({
          title: t("uninstall_plugin_title", plugin.name), label: t("remove_plugin"), danger: true,
          submit: async () => {
            await send("plugin_uninstall", { id: plugin.id });
            navigate(pluginListRoute, "back");
          },
        })} /> : <>
        <div className="setting-group">
          {workspace.plugins.map((item) => <ToolEntry key={item.id} title={pluginTitle(item)} detail={t(pluginStatus(item))}
            icon="extension" navigate disabled={pending} onClick={() => navigate({ ...pluginListRoute, id: item.id })} />)}
        </div>
        <div className="workspace-tool-actions">
          <FileChoice label={t("install_plugin")} icon="add" accept=".plugin" choose={install} disabled={disabled} className="tonal" />
        </div>
      </>}
    </ToolPane>
    <Surface>{confirm && <Confirm dialog={{ ...confirm, message: (confirm.message || problem) ? <>
      {confirm.message}
      {problem && <span className="setting-error" role="alert">{problem}</span>}
    </> : undefined }} close={() => {
      setConfirm(null);
      setProblem("");
    }} run={work} t={t} />}</Surface>
  </Modal>;
}

export function pluginAvailableIn(plugin, preset) {
  const allowed = plugin.scope?.presets?.includes(preset);
  return plugin.enabled && !plugin.compatibilityDisabled && !(plugin.scope?.mode === "include" && !allowed) &&
    !(plugin.scope?.mode === "exclude" && (allowed || !preset));
}

export function pluginAttachmentTypes(plugins, preset) {
  return plugins.filter((plugin) => pluginAvailableIn(plugin, preset)).flatMap((plugin) =>
    (plugin.attachments || []).map((item) => ({ ...item, plugin: plugin.id })));
}
