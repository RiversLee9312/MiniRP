const scrollers = new WeakMap();

export function observeTraceClipping(trace) {
  const scroll = trace.closest(".transcript, .dialog-content");
  if (!scroll) return;
  let clipper = scrollers.get(scroll);
  if (!clipper) {
    const edge = scroll.closest(".transcript-shell") ?? scroll;
    const workspace = edge.matches(".main > .chat-body > .transcript-shell") ? edge.parentElement.parentElement : null;
    const visible = new Set();
    const observed = new Set();
    let frame = 0;
    function update() {
      frame = 0;
      const measurements = [];
      const viewportTop = scroll.getBoundingClientRect().top;
      const workspaceTop = workspace?.getBoundingClientRect().top ?? 0;
      let stack = 0;
      for (const card of visible) {
        const header = card.firstElementChild;
        const body = header.nextElementSibling;
        const headerBounds = header.getBoundingClientRect();
        const cardBounds = card.getBoundingClientRect();
        const expanded = card.open || cardBounds.bottom > headerBounds.bottom + .5;
        const pinned = expanded && headerBounds.top > cardBounds.top + .5 && headerBounds.bottom > viewportTop;
        if (pinned) stack = Math.max(stack, headerBounds.bottom - viewportTop);
        const bodyTop = expanded ? body.getBoundingClientRect().top : 0;
        const overlap = expanded ? Math.max(0, headerBounds.bottom - bodyTop) : 0;
        measurements.push({ card, pinned, body, bodyTop, overlap });
      }
      const depth = Math.ceil(stack * devicePixelRatio) / devicePixelRatio;
      for (const { card, pinned, body, bodyTop, overlap } of measurements) {
        card.toggleAttribute("data-trace-pinned", pinned);
        const inset = Math.ceil(overlap * devicePixelRatio) / devicePixelRatio + "px";
        if (body.style.getPropertyValue("--trace-overlap") !== inset)
          body.style.setProperty("--trace-overlap", inset);
        const surface = pinned ? Math.max(overlap, viewportTop + depth - bodyTop) + "px" : "";
        if (body.style.getPropertyValue("--trace-surface-start") !== surface)
          body.style.setProperty("--trace-surface-start", surface);
      }
      const edgeDepth = depth ? depth + "px" : "";
      if (edge.style.getPropertyValue("--trace-heading-stack") !== edgeDepth)
        edge.style.setProperty("--trace-heading-stack", edgeDepth);
      if (workspace) {
        const boundary = depth ? viewportTop + depth - workspaceTop + "px" : "";
        if (workspace.style.getPropertyValue("--trace-heading-end") !== boundary)
          workspace.style.setProperty("--trace-heading-end", boundary);
      }
    }
    function schedule() {
      if (!frame) frame = requestAnimationFrame(update);
    }
    const intersection = new IntersectionObserver((entries) => {
      for (const entry of entries) {
        if (entry.isIntersecting && observed.has(entry.target)) visible.add(entry.target);
        else {
          visible.delete(entry.target);
          entry.target.removeAttribute("data-trace-pinned");
        }
      }
      schedule();
    }, { root: scroll, rootMargin: "64px 0px" });
    const size = new ResizeObserver(schedule);
    size.observe(scroll);
    scroll.addEventListener("scroll", schedule, { passive: true });
    clipper = (card) => {
      const body = card.lastElementChild;
      observed.add(card);
      intersection.observe(card);
      size.observe(card);
      return () => {
        visible.delete(card);
        observed.delete(card);
        intersection.unobserve(card);
        size.unobserve(card);
        card.removeAttribute("data-trace-pinned");
        body.style.removeProperty("--trace-overlap");
        body.style.removeProperty("--trace-surface-start");
        if (observed.size) return;
        intersection.disconnect();
        size.disconnect();
        scroll.removeEventListener("scroll", schedule);
        edge.style.removeProperty("--trace-heading-stack");
        workspace?.style.removeProperty("--trace-heading-end");
        cancelAnimationFrame(frame);
        scrollers.delete(scroll);
      };
    };
    scrollers.set(scroll, clipper);
  }
  return clipper(trace);
}
