import { Children, cloneElement, createContext, isValidElement, useContext, useId, useLayoutEffect, useRef, useState } from "react";

const SurfaceExit = createContext(null);

export function Surface({ children }) {
  // Keep the last content mounted until the native dialog or popover finishes closing.
  const [last, setLast] = useState(children);
  if (children && children !== last) setLast(children);
  const finish = children || !last ? null : () => setLast((current) => current === last ? null : current);
  return <SurfaceExit.Provider value={finish}>{children || last}</SurfaceExit.Provider>;
}

function useSurface(ref, modal) {
  const finish = useContext(SurfaceExit);
  const closing = Boolean(finish);
  useLayoutEffect(() => {
    const element = ref.current;
    const hide = () => { if (modal) element.close(); else element.hidePopover(); };
    if (!closing) {
      if (modal && !element.open) element.showModal();
      if (!modal && !element.matches(":popover-open")) element.showPopover();
      return hide;
    }
    hide();
    const animations = element.getAnimations().filter((animation) =>
      animation.transitionProperty === "opacity");
    if (!animations.length) {
      finish();
      return;
    }
    let active = true;
    const finishExit = () => { if (active) finish(); };
    const timeout = setTimeout(finishExit, 500);
    Promise.allSettled(animations.map((animation) => animation.finished)).then(finishExit);
    return () => { active = false; clearTimeout(timeout); };
  }, [ref, modal, closing]);
  return closing;
}

export function Icon({ name }) {
  return <span className="symbol" aria-hidden="true">{name}</span>;
}

export function DisclosureChevron({ direction = "down" }) {
  return <span className="symbol disclosure-chevron" data-direction={direction} aria-hidden="true">expand_more</span>;
}

export function IconButton({ icon, label, className = "", children, ...props }) {
  return <button type="button" className={"icon-button " + className} aria-label={label} title={label} {...props}>
    {children ?? <Icon name={icon} />}
  </button>;
}

export function useScrollEdgeFade(ref, orientation, enabled = true) {
  useLayoutEffect(() => {
    const scroll = ref.current;
    if (!scroll || !enabled) return;
    function measure() {
      let start = Math.max(0, scroll.scrollTop);
      let end = Math.max(0, scroll.scrollHeight - scroll.clientHeight - start);
      let length = scroll.clientHeight;
      if (orientation === "horizontal") {
        length = scroll.clientWidth;
        const overflow = Math.max(0, scroll.scrollWidth - length);
        const offset = Math.min(overflow, Math.abs(scroll.scrollLeft));
        const rtl = getComputedStyle(scroll).direction === "rtl";
        start = rtl ? overflow - offset : offset;
        end = overflow - start;
      }
      const reach = Math.min(16, length / 2);
      // Scroll offsets and extents can round differently at the last pixel.
      scroll.style.setProperty("--fade-start", (start <= 1 ? 0 : Math.min(reach, start)) + "px");
      scroll.style.setProperty("--fade-end", (end <= 1 ? 0 : Math.min(reach, end)) + "px");
    }
    const observer = new ResizeObserver(measure);
    observer.observe(scroll);
    for (const child of scroll.children) observer.observe(child);
    scroll.addEventListener("scroll", measure, { passive: true });
    measure();
    return () => { observer.disconnect(); scroll.removeEventListener("scroll", measure); };
  }, [ref, orientation, enabled]);
}

export function Select({ children, ...props }) {
  const customizable = typeof CSS !== "undefined" && CSS.supports("appearance", "base-select");
  if (!customizable) return <SelectPopover {...props}>{children}</SelectPopover>;
  const options = Children.map(children, (option) => isValidElement(option) && option.type === "option"
    ? cloneElement(option, {}, <span className="select-label" dir="auto">{option.props.children}</span>)
    : option);
  return <select {...props}>
    <button type="button"><selectedcontent /></button>
    <div className="select-scroll">{options}</div>
  </select>;
}

function SelectPopover({ children, value, onChange, disabled, className = "", ...props }) {
  const id = useId();
  const trigger = useRef(null);
  const list = useRef(null);
  const [open, setOpen] = useState(false);
  const options = Children.toArray(children).filter((child) => isValidElement(child) && child.type === "option")
    .map(({ props: option }) => ({ ...option, value: String(option.value ?? option.children) }));
  const selected = options.find((option) => option.value === String(value));
  const available = () => Array.from(list.current.querySelectorAll('[role="option"]:enabled'));

  function position() {
    const bounds = trigger.current?.getBoundingClientRect();
    const popup = list.current;
    if (!bounds || !popup?.matches(":popover-open")) return;
    const gap = 6;
    const inset = 8;
    const roomAbove = bounds.top - gap - inset;
    const roomBelow = innerHeight - bounds.bottom - gap - inset;
    const above = popup.scrollHeight > roomBelow && roomAbove > roomBelow;
    const width = Math.min(innerWidth - inset * 2, Math.max(bounds.width, 224));
    const height = Math.min(popup.scrollHeight, 320, above ? roomAbove : roomBelow);
    const start = getComputedStyle(trigger.current).direction === "rtl" ? bounds.right - width : bounds.left;
    Object.assign(popup.style, {
      width: width + "px", maxHeight: Math.max(0, height) + "px",
      left: Math.max(inset, Math.min(start, innerWidth - width - inset)) + "px",
      top: (above ? bounds.top - gap - height : bounds.bottom + gap) + "px",
    });
  }

  function show(last = false) {
    if (list.current.matches(":popover-open")) return;
    list.current.showPopover();
    position();
    const items = available();
    (items.find((item) => item.getAttribute("aria-selected") === "true") || (last ? items.at(-1) : items[0]))?.focus();
  }

  function close() {
    list.current.hidePopover();
    trigger.current.focus({ preventScroll: true });
  }

  useLayoutEffect(() => {
    if (!open) return;
    const reposition = (event) => { if (!(event.target instanceof Node) || !list.current.contains(event.target)) position(); };
    window.addEventListener("scroll", reposition, true);
    window.addEventListener("resize", reposition);
    return () => {
      window.removeEventListener("scroll", reposition, true);
      window.removeEventListener("resize", reposition);
    };
  }, [open]);

  function navigate(event) {
    if (event.key === "Escape" || event.key === "Tab") {
      if (event.key === "Escape") { event.preventDefault(); event.stopPropagation(); }
      close();
      return;
    }
    const items = available();
    if (!items.length) return;
    const current = items.indexOf(document.activeElement);
    const following = items.slice(current + 1).concat(items.slice(0, current + 1));
    const next = event.key === "ArrowDown" ? items[(current + 1) % items.length]
      : event.key === "ArrowUp" ? items[(current + items.length - 1) % items.length]
        : event.key === "Home" ? items[0] : event.key === "End" ? items.at(-1)
          : event.key.length === 1 && event.key !== " " && !event.ctrlKey && !event.metaKey && !event.altKey
            ? following.find((item) => item.textContent.trim().toLocaleLowerCase().startsWith(event.key.toLocaleLowerCase())) : null;
    if (next) { event.preventDefault(); next.focus(); }
  }

  return <>
    <button type="button" {...props} ref={trigger} className={"select-trigger " + className} disabled={disabled}
      aria-haspopup="listbox" aria-expanded={open} aria-controls={id}
      onClick={() => list.current.matches(":popover-open") ? close() : show()}
      onKeyDown={(event) => {
        if (event.key === "ArrowDown" || event.key === "ArrowUp") { event.preventDefault(); show(event.key === "ArrowUp"); }
      }}>
      <span className="select-label" dir="auto">{selected?.children}</span><Icon name="expand_more" />
    </button>
    <div ref={list} id={id} className="select-popover" popover="auto" role="listbox" tabIndex={-1}
      aria-label={props["aria-label"]} aria-labelledby={props["aria-labelledby"]}
      onToggle={(event) => setOpen(event.currentTarget.matches(":popover-open"))} onKeyDown={navigate}>
      {options.map((option) => <button type="button" role="option" key={option.value} dir="auto" tabIndex={-1}
        disabled={option.disabled} aria-selected={option.value === selected?.value}
        onClick={() => { close(); if (option.value !== selected?.value) onChange?.({ target: { value: option.value } }); }}>
        <Icon name="check" /><span>{option.children}</span>
      </button>)}
    </div>
  </>;
}

export function SaveBar({ t, changed = true, saving }) {
  return <footer className="settings-save">
    <button className="filled" type="submit" disabled={!changed || saving}>{t(saving ? "running" : "save")}</button>
  </footer>;
}

export function Slider({ min = 0, max = 100, value, ...props }) {
  const fraction = max > min ? Math.min(1, Math.max(0, (value - min) / (max - min))) : 0;
  return <input type="range" className="expressive-slider" min={min} max={max} value={value}
    style={{ "--slider-position": (fraction * 100) + "%" }} {...props} />;
}

export function LinearProgress({ label, value, max = 1 }) {
  const progress = value === undefined ? undefined : Math.min(max, Math.max(0, value));
  return <div className="linear-progress" role="progressbar" aria-label={label} aria-valuemin={0}
    aria-valuemax={max} aria-valuenow={progress} data-indeterminate={progress === undefined || undefined}>
    <span style={progress === undefined ? undefined : { inlineSize: (progress / max * 100) + "%" }} />
  </div>;
}

export function SettingToggle({ label, detail, checked, onChange, disabled, leading }) {
  return <label className="settings-row settings-toggle">
    {leading}
    <span className="setting-label">
      <span>{label}</span>
      {detail && <small>{detail}</small>}
    </span>
    <span className="setting-switch">
      <input type="checkbox" role="switch" aria-label={label} checked={checked} disabled={disabled}
        onChange={(event) => onChange(event.target.checked)} />
      <span aria-hidden="true" />
    </span>
  </label>;
}

export function Notice({ message, close, t }) {
  const popup = useRef(null);
  const closing = useSurface(popup, false);
  return <div className="notice" role="alert" ref={popup} popover="manual" inert={closing} aria-hidden={closing || undefined}>
    <span>{message}</span><IconButton icon="close" label={t("close")} onClick={close} />
  </div>;
}

export function Modal({ title, close, back, children, t, wide = false, heading = true, className = "", closeDisabled = false,
  pageKey, pageDirection, dismissOnBackdrop = false, actions }) {
  const ref = useRef(null);
  const pickerEscape = useRef(false);
  const backdropPress = useRef(false);
  const closing = useSurface(ref, true);
  function onBackdrop(event) {
    if (event.target !== event.currentTarget) return false;
    const { left, right, top, bottom } = event.currentTarget.getBoundingClientRect();
    return event.clientX < left || event.clientX > right || event.clientY < top || event.clientY > bottom;
  }
  return <dialog ref={ref} className={["modal", wide ? "wide" : "", className].filter(Boolean).join(" ")} aria-label={title}
    inert={closing} aria-hidden={closing || undefined} data-page-direction={pageDirection}
    onClose={(event) => {
      if (closing || event.target !== event.currentTarget || event.currentTarget.open) return;
      if (closeDisabled) event.currentTarget.showModal();
      else close();
    }}
    onPointerDown={dismissOnBackdrop ? (event) => { backdropPress.current = onBackdrop(event); } : undefined}
    onClick={dismissOnBackdrop ? (event) => {
      if (!closeDisabled && backdropPress.current && onBackdrop(event)) close();
      backdropPress.current = false;
    } : undefined}
    onKeyDownCapture={(event) => {
      if (event.key !== "Escape" || !event.currentTarget.querySelector(":is(select:open)")) return;
      pickerEscape.current = true;
      setTimeout(() => { pickerEscape.current = false; }, 0);
    }}
    onCancel={(event) => {
      event.preventDefault();
      event.stopPropagation();
      if (pickerEscape.current || event.currentTarget.querySelector(":is(select:open)")) return;
      if (back || !closeDisabled) (back || close)();
    }}>
    {heading && <header className="dialog-header">
      {back && <IconButton className="directional dialog-back" icon="arrow_back" label={t("back")} onClick={back} />}
      <h2>{pageKey ? <span key={pageKey} className="page-motion">{title}</span> : title}</h2>
      {actions && <div className="dialog-actions">{actions}</div>}
      <IconButton icon="close" label={t("close")} disabled={closeDisabled} onClick={close} />
    </header>}
    <div className="dialog-content">{children}</div>
  </dialog>;
}

export function TextDialog({ dialog, close, t, run }) {
  const [value, setValue] = useState(dialog.value || "");
  const [pending, setPending] = useState(false);
  const label = t(dialog.label || "chat_name");
  const submit = (action) => {
    if (pending) return;
    setPending(true);
    run(async () => {
      try { await action(); close(); }
      finally { setPending(false); }
    });
  };
  return <Modal title={dialog.title} close={close} closeDisabled={pending} t={t}>
    <form className="stack" onSubmit={(event) => {
      event.preventDefault();
      submit(() => dialog.submit(value.trim()));
    }}>
      <label>{label}
        {dialog.multiline
          ? <textarea rows="8" value={value} readOnly={pending} onChange={(event) => setValue(event.target.value)} />
          : <input required value={value} readOnly={pending} maxLength="180" onChange={(event) => setValue(event.target.value)} />}
      </label>
      <div className="actions">
        {dialog.secondary && <button type="button" className="text-button dialog-secondary" disabled={pending}
          onClick={() => submit(dialog.secondary.submit)}>
          {dialog.secondary.label}
        </button>}
        <button type="button" className="text-button" disabled={pending} onClick={close}>{t("cancel")}</button>
        <button className="filled" type="submit" disabled={pending || !dialog.multiline && !value.trim()}>
          {t(pending ? "running" : dialog.submitLabel || "save")}
        </button>
      </div>
    </form>
  </Modal>;
}

export function Confirm({ dialog, close, t, run }) {
  return <Modal title={dialog.title} close={close} t={t}>
    {dialog.message && (typeof dialog.message === "string" ? <p>{dialog.message}</p> : dialog.message)}
    <div className="actions">
      <button type="button" className="text-button" onClick={close}>{t("cancel")}</button>
      <button type="button" className={"filled" + (dialog.danger || !dialog.label || dialog.label === t("delete") ? " danger-button" : "")}
        onClick={() => run(async () => { await dialog.submit(); close(); })}>
        {dialog.label || t("delete")}
      </button>
    </div>
  </Modal>;
}

export function FileChoice({ label, choose, accept, multiple = false, disabled, icon, iconOnly = false, className = "outlined" }) {
  const file = useRef(null);
  return <>
    <button type="button" className={className} disabled={disabled}
      aria-label={iconOnly ? label : undefined} title={iconOnly ? label : undefined} onClick={() => file.current.click()}>
      {icon && <Icon name={icon} />}{!iconOnly && label}
    </button>
    <input type="file" ref={file} hidden accept={accept} multiple={multiple} onChange={(event) => {
      if (event.target.files.length) choose(Array.from(event.target.files));
      event.target.value = "";
    }} />
  </>;
}
