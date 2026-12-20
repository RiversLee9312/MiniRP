import { LoadingStatus } from "./LoadingStatus.jsx";
import { useEffect, useId, useState } from "react";
import { send } from "./api.js";
import { IconButton, Modal, SaveBar, Select, SettingToggle } from "./ui.jsx";

const defaultCompaction = 80;
const defaultBackgroundCompaction = 70;
const defaultContextWindow = 128000;
const minimumContextWindow = 2048;
const maximumContextWindow = 10000000;
const effortRanks = ["none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra"];
function highestEffort(levels) {
  return levels.every((level) => effortRanks.includes(level.toLowerCase()))
    ? [...levels].sort((a, b) => effortRanks.indexOf(a.toLowerCase()) - effortRanks.indexOf(b.toLowerCase())).at(-1)
    : levels.at(-1);
}

export function validCompaction(options) {
  const limit = options.compact_at_percent ?? defaultCompaction;
  const start = options.background_compact_at_percent ?? defaultBackgroundCompaction;
  return Number.isInteger(limit) && limit >= 1 && limit <= 100 &&
    (options.background_compaction === false || Number.isInteger(start) && start >= 1 && start < limit);
}

export function changedCompaction(options, saved) {
  return (options.compact_at_percent ?? defaultCompaction) !== (saved.compact_at_percent ?? defaultCompaction) ||
    (options.background_compact_at_percent ?? defaultBackgroundCompaction) !==
      (saved.background_compact_at_percent ?? defaultBackgroundCompaction) ||
    (options.background_compaction !== false) !== (saved.background_compaction !== false);
}

export function ModelOptionFields({ options, change: patch, t, efforts, effortFailed, context, fallbackContext, windowControl }) {
  const limit = options.compact_at_percent ?? defaultCompaction;
  const start = options.background_compact_at_percent ?? defaultBackgroundCompaction;
  const background = options.background_compaction !== false;
  const chosen = efforts?.includes(options.reasoning_effort);
  const needsDescription = (kind) =>
    (kind === "audio" && options.protocol && !["openai", "gemini"].includes(options.protocol)) ||
    (!Array.isArray(options.input_modalities) || !options.input_modalities.some((item) =>
      item.toLowerCase() === kind || item.toLowerCase().startsWith(kind + "/")));
  const contextHelp = useId();
  const backgroundHelp = useId();
  return <>
    {windowControl}
    {!efforts && !effortFailed ? <LoadingStatus title={t("thinking_effort_loading")} compact /> : <label>{t("thinking_effort")}
      {efforts?.length ? <Select value={chosen ? options.reasoning_effort : highestEffort(efforts)}
        onChange={(event) => patch("reasoning_effort", event.target.value)}>
        {efforts.map((level) => <option key={level} value={level}>{level}</option>)}
      </Select> : <small className="muted" role="status">{t(effortFailed ? "thinking_effort_load_failed"
        : efforts ? "thinking_effort_unavailable" : "thinking_effort_loading")}</small>}
      {efforts?.length > 0 && !chosen && <small className="muted">{t("thinking_effort_default")}</small>}
    </label>}
    <div className="setting-group">
      <SettingToggle label={t("describe_images_for_model")} checked={options.describe_images ?? needsDescription("image")}
        onChange={(value) => patch("describe_images", value)} />
      <SettingToggle label={t("describe_audio_for_model")} checked={options.describe_audio ?? needsDescription("audio")}
        onChange={(value) => patch("describe_audio", value)} />
    </div>
    <section className="stack">
      <h3>{t("compaction_threshold")}</h3>
      {!windowControl && <p className="settings-caption">{t(context > 0 ? "compaction_model_context"
        : "compaction_fallback_context", contextLimit(context, fallbackContext))}</p>}
      <label><span id={contextHelp + "-label"}>{t("compaction_context_percentage")}</span>
        <input type="number" required min="1" max="100" value={limit} aria-labelledby={contextHelp + "-label"} aria-describedby={contextHelp}
          aria-invalid={!Number.isInteger(limit) || limit < 1 || limit > 100}
          onChange={(event) => patch("compact_at_percent", event.target.value === "" ? "" : event.target.valueAsNumber)} />
        <small id={contextHelp} className="muted">{t("compaction_percentage_range")}</small>
      </label>
      <div className="setting-group"><SettingToggle label={t("background_compaction")} checked={background}
        onChange={(value) => patch("background_compaction", value)} /></div>
      {background && <label><span id={backgroundHelp + "-label"}>{t("background_compaction_threshold")}</span>
        <input type="number" required min="1" max={limit > 1 ? limit - 1 : 1} value={start}
          aria-labelledby={backgroundHelp + "-label"} aria-describedby={backgroundHelp}
          aria-invalid={!Number.isInteger(start) || start < 1 || start >= limit}
          onChange={(event) => patch("background_compact_at_percent", event.target.value === "" ? "" : event.target.valueAsNumber)} />
        <small id={backgroundHelp} className="muted">{t("background_compaction_range")}</small>
      </label>}
    </section>
  </>;
}

function advertisedEfforts(model) {
  return Array.isArray(model?.effort_levels) ? model.effort_levels : undefined;
}

export const reportedEfforts = (model) => advertisedEfforts(model) ?? [];

export function modelMetadata(model) {
  const context = [model?.context_length, model?.context_window, model?.inputTokenLimit, model?.max_input_tokens]
    .find((value) => Number.isInteger(value) && value > 0);
  const output = [model?.outputTokenLimit, model?.max_output_tokens, model?.max_tokens, model?.top_provider?.max_completion_tokens]
    .find((value) => Number.isInteger(value) && value > 0);
  const efforts = advertisedEfforts(model);
  return { ...(context && { context_window: context }), ...(output && { max_output: output }),
    ...(model?.name && model.name !== model.id && { display_name: model.name }),
    ...(Array.isArray(model?.input_modalities) && { input_modalities: model.input_modalities }),
    ...(efforts && { effort_levels: efforts, effort_levels_reported: true }) };
}

function contextLimit(declared, fallback) {
  const limit = declared ?? fallback ?? defaultContextWindow;
  return limit > 0 ? Math.min(limit, maximumContextWindow) : minimumContextWindow;
}

function boundedWindow(value, limit) {
  return Number.isInteger(value) && value >= minimumContextWindow && limit >= minimumContextWindow
    ? Math.min(value, limit) : undefined;
}

export function mergeModelMetadata(previous, metadata, fallbackContext) {
  const next = { ...previous, ...metadata };
  const window = boundedWindow(next.context_window_override, contextLimit(next.context_window, fallbackContext));
  if (window === undefined) delete next.context_window_override;
  else next.context_window_override = window;
  return next;
}

export function ModelOptionsDialog({ model, initial, t, close, save, provider, metadata }) {
  const [options, setOptions] = useState(initial);
  const context = modelMetadata(metadata).context_window ?? initial.context_window;
  const limit = contextLimit(context, provider.context_window);
  const [windowInput, setWindowInput] = useState(() => String(boundedWindow(initial.context_window_override, limit) ?? ""));
  const [badWindowInput, setBadWindowInput] = useState(false);
  const windowId = useId();
  const customWindow = windowInput === "" ? undefined : Number(windowInput);
  const validWindow = !badWindowInput && (customWindow === undefined ||
    Number.isInteger(customWindow) && customWindow >= minimumContextWindow && customWindow <= limit);
  const windowChanged = customWindow !== initial.context_window_override;
  const [fetched, setFetched] = useState(null);
  const [effortFailed, setEffortFailed] = useState(false);
  const listed = advertisedEfforts(metadata);
  const savedEfforts = advertisedEfforts(initial);
  const advertised = listed ?? (initial.effort_levels_reported || savedEfforts?.length ? savedEfforts : undefined);
  const fetchDetails = advertised === undefined;
  const efforts = advertised ?? fetched?.levels;
  const reported = advertised !== undefined || fetched?.reported;
  const defaultsChanged = reported && (!initial.effort_levels_reported ||
    JSON.stringify(efforts) !== JSON.stringify(initial.effort_levels));
  const effectiveOptions = { ...provider, ...modelMetadata(metadata), ...options };
  const validThresholds = validCompaction(effectiveOptions);
  const compactionChanged = changedCompaction(effectiveOptions, { ...provider, ...initial });
  const canSave = validWindow && (validThresholds || !compactionChanged);
  const windowControl = limit >= minimumContextWindow ? <div className="model-context-field">
    <label htmlFor={windowId}>{t("context_size")}</label>
    <div className="model-context-input">
      <input id={windowId} type="number" inputMode="numeric" min={minimumContextWindow} max={limit} step="1"
        value={windowInput} placeholder={String(limit)} aria-invalid={!validWindow} aria-describedby={windowId + "-help"}
        onChange={(event) => {
          setWindowInput(event.target.value);
          setBadWindowInput(event.target.validity.badInput);
        }} />
      {(windowInput !== "" || badWindowInput) && <IconButton icon="close" label={t("reset")}
        onClick={() => { setWindowInput(""); setBadWindowInput(false); }} />}
    </div>
    <small className={validWindow ? "muted" : "setting-error"} id={windowId + "-help"} aria-live="polite">
      {validWindow ? t(context > 0 ? "compaction_model_context" : "compaction_fallback_context", limit)
        : t("context_size_range", minimumContextWindow, limit)}
    </small>
  </div> : null;
  useEffect(() => {
    if (!fetchDetails) return;
    const abort = new AbortController();
    send("model_effort_levels", { provider: { ...provider, model } }, abort.signal)
      .then(({ effort_levels }) => {
        if (!abort.signal.aborted) setFetched({ levels: effort_levels ?? [], reported: Array.isArray(effort_levels) });
      }).catch(() => { if (!abort.signal.aborted) setEffortFailed(true); });
    return () => abort.abort();
  }, [provider, model, fetchDetails]);
  const form = useId();
  return <Modal title={t("model_settings")} close={close} className="model-dialog" t={t}>
    <form id={form} className="settings-form" noValidate onSubmit={(event) => {
      event.preventDefault();
      event.stopPropagation();
      if (!canSave) return;
      const next = { ...options };
      if (context !== undefined) next.context_window = context;
      if (customWindow === undefined) delete next.context_window_override;
      else next.context_window_override = customWindow;
      if (validThresholds) {
        next.compact_at_percent = effectiveOptions.compact_at_percent ?? defaultCompaction;
        next.background_compact_at_percent = effectiveOptions.background_compact_at_percent || defaultBackgroundCompaction;
      }
      if (reported) {
        next.effort_levels = efforts;
        next.effort_levels_reported = true;
        if (!efforts.includes(next.reasoning_effort)) delete next.reasoning_effort;
      }
      save(next);
    }}>
      <div className="model-option-scroll">
        <h3 className="model-identifier" dir="auto">{model}</h3>
        <ModelOptionFields {...{ t, efforts, effortFailed, windowControl }} options={effectiveOptions}
          change={(key, value) => setOptions((previous) => ({ ...previous, [key]: value }))}
          context={context} fallbackContext={provider.context_window} />
        {!validThresholds && compactionChanged &&
          <p role="alert" className="setting-error">{t("compaction_invalid")}</p>}
      </div>
      <SaveBar t={t} form={form} cancel={close} changed={(options !== initial || defaultsChanged || windowChanged) && canSave} />
    </form>
  </Modal>;
}
