import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { loadingMorphs } from "./loading-morphs.js";
import { localizedNumberFormatter } from "./locale-format.js";
import { advanceRoomProgress, retargetRoomProgress } from "./roomMotion.js";
import "./loading-status.css";

const motionPreference = matchMedia("(prefers-reduced-motion: reduce)");

export function useReducedMotion() {
  const [reduced, setReduced] = useState(motionPreference.matches);
  useEffect(() => {
    const change = event => setReduced(event.matches);
    motionPreference.addEventListener("change", change);
    return () => motionPreference.removeEventListener("change", change);
  }, []);
  return reduced;
}

const morphInterval = 650;
const globalRotationDuration = 4666;
const shapeScale = 100 * .86558414 * 38 / 48;

// The same damped spring and seven-polygon sequence used by Android's LoadingIndicator.
function morphFrame(elapsed) {
  const step = Math.floor(elapsed / morphInterval);
  const t = (elapsed % morphInterval) / 1000;
  const progress = Math.min(1, Math.max(0,
    1 - Math.exp(-Math.sqrt(200) * .6 * t) *
      (Math.cos(Math.sqrt(200) * .8 * t) + .75 * Math.sin(Math.sqrt(200) * .8 * t))));
  const [from, to] = loadingMorphs[step % loadingMorphs.length];
  let left = Infinity, right = -Infinity, top = Infinity, bottom = -Infinity;
  const points = from.map((part, index) => part.map((value, offset) => {
    const point = value + (to[index][offset] - value) * progress;
    if (offset % 2 === 0) { left = Math.min(left, point); right = Math.max(right, point); }
    else { top = Math.min(top, point); bottom = Math.max(bottom, point); }
    return point.toFixed(5);
  }).join(" "));
  const rotation = (90 * (step + 1 + progress) + elapsed * 360 / globalRotationDuration) % 360;
  return {
    path: "M " + points[0] + " C " + points.slice(1).join(" ") + " Z",
    transform: "rotate(" + rotation + ") scale(" + shapeScale + ") translate(" +
      (-(left + right) / 2) + " " + (-(top + bottom) / 2) + ")",
  };
}

const initialMorph = morphFrame(0);

export function LoadingIndicator({ className = "", label }) {
  const shape = useRef(null);
  const reduced = useReducedMotion();
  useEffect(() => {
    const element = shape.current;
    if (!element) return;
    function draw(elapsed) {
      const frame = morphFrame(elapsed);
      element.setAttribute("d", frame.path);
      element.setAttribute("transform", frame.transform);
    }
    if (reduced) { draw(0); return; }
    let first;
    let frameId;
    function animate(now) {
      first ??= now;
      draw(now - first);
      frameId = requestAnimationFrame(animate);
    }
    frameId = requestAnimationFrame(animate);
    return () => cancelAnimationFrame(frameId);
  }, [reduced]);
  return <svg className={"loading-indicator " + className} viewBox="-50 -50 100 100"
    role={label ? "img" : undefined} aria-label={label} aria-hidden={label ? undefined : true}>
    <path ref={shape} d={initialMorph.path} transform={initialMorph.transform} />
  </svg>;
}

function circularArcs(progress, compact) {
  const size = compact ? 64 : 96;
  const stroke = compact ? 6 : 8;
  const radius = (size - stroke) / 2;
  const circumference = 2 * Math.PI * radius;
  const active = progress * circumference;
  const gap = Math.min(stroke + 4, Math.min(active, circumference - active) / 2);
  const track = Math.max(0, circumference - active - 2 * gap);
  return { size, stroke, radius, circumference, active, track, start: active + gap };
}

function DeterminateIndicator({ progress, compact, title }) {
  const reduced = useReducedMotion();
  const wrapper = useRef(null);
  const activeArc = useRef(null);
  const trackArc = useRef(null);
  const target = useRef(null);
  const initial = circularArcs(progress, compact);
  useLayoutEffect(() => {
    const state = retargetRoomProgress(target.current, progress);
    target.current = state;
    function draw(value) {
      const { active, track, start, circumference } = circularArcs(value, compact);
      wrapper.current?.style.setProperty("--progress", value * 100 + "%");
      activeArc.current?.setAttribute("stroke-dasharray", active + " " + (circumference - active));
      activeArc.current?.setAttribute("opacity", active > 0 ? "1" : "0");
      trackArc.current?.setAttribute("stroke-dasharray", track + " " + (circumference - track));
      trackArc.current?.setAttribute("stroke-dashoffset", -start);
      trackArc.current?.setAttribute("opacity", track > 0 ? "1" : "0");
    }
    if (reduced) state.value = state.confirmed;
    draw(state.value);
    if (state.value === state.confirmed) return;
    let previous = performance.now();
    let frame;
    function tick(now) {
      state.value = advanceRoomProgress(state, Math.min(90, now - previous));
      previous = now;
      if (Math.abs(state.confirmed - state.value) < .001) state.value = state.confirmed;
      draw(state.value);
      if (state.value !== state.confirmed) frame = requestAnimationFrame(tick);
    }
    frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
  }, [progress, compact, reduced]);
  return <div ref={wrapper} className="loading-progress">
    <progress className="sr-only" aria-label={title} max={1} value={progress} />
    <svg viewBox={"0 0 " + initial.size + " " + initial.size} aria-hidden="true">
      <g transform={"rotate(-90 " + initial.size / 2 + " " + initial.size / 2 + ")"}>
        <circle ref={trackArc} className="loading-track" cx={initial.size / 2} cy={initial.size / 2} r={initial.radius}
          strokeWidth={initial.stroke} strokeDasharray={initial.track + " " + (initial.circumference - initial.track)}
          strokeDashoffset={-initial.start} opacity={initial.track > 0 ? 1 : 0} />
        <circle ref={activeArc} className="loading-arc" cx={initial.size / 2} cy={initial.size / 2} r={initial.radius}
          strokeWidth={initial.stroke} strokeDasharray={initial.active + " " + (initial.circumference - initial.active)}
          opacity={initial.active > 0 ? 1 : 0} />
      </g>
    </svg>
  </div>;
}

export function LoadingStatus({ title, subtitle, progress, locale, compact = false, className = "", showTitle = true }) {
  const confirmed = Number.isFinite(progress) ? Math.min(1, Math.max(0, progress)) : null;
  const Title = compact ? "p" : "h2";
  const description = subtitle ?? (confirmed === null ? null :
    localizedNumberFormatter(locale || document.documentElement.lang, { style: "percent" }).format(confirmed));
  return <div className={"loading-status " + className} data-compact={compact || undefined} role="status">
    {confirmed === null ? <><LoadingIndicator /><progress className="sr-only" aria-label={title} max={1} /></>
      : <DeterminateIndicator {...{ progress: confirmed, compact, title }} />}
    {(showTitle || description !== null) && <div className="loading-status-copy">
      {showTitle && <Title className="loading-status-title" dir="auto">{title}</Title>}
      {description !== null && <div className="loading-status-subtitle" dir="auto">{description}</div>}
    </div>}
  </div>;
}
