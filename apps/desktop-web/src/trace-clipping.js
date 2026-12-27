const scrollers = new WeakMap();

export function observeTraceClipping(trace) {
  const scroll = trace.closest(".transcript, .dialog-content");
  if (!scroll) return;
  let clipper = scrollers.get(scroll);
  if (!clipper) {
    const edge = scroll.closest(".transcript-shell") ?? scroll;
    const visible = new Set();
    const observed = new Set();
    let frame = 0;
    function update() {
      frame = 0;
      const measurements = [];
      const viewportTop = scroll.getBoundingClientRect().top;
      let stack = 0;
      for (const card of visible) {
        const header = card.firstElementChild;
        const body = header.nextElementSibling;
        const headerBounds = header.getBoundingClientRect();
        const cardBounds = card.getBoundingClientRect();
        const expanded = card.open || cardBounds.bottom > headerBounds.bottom + .5;
        const pinned = expanded && headerBounds.top > cardBounds.top + .5 && headerBounds.bottom > viewportTop;
        if (pinned) stack = Math.max(stack, headerBounds.bottom - viewportTop);
        const overlap = expanded
          ? Math.max(0, headerBounds.bottom - body.getBoundingClientRect().top) : 0;
        measurements.push([card, pinned, body, Math.ceil(overlap * devicePixelRatio) / devicePixelRatio + "px"]);
      }
      for (const [card, pinned, body, inset] of measurements) {
        card.toggleAttribute("data-trace-pinned", pinned);
        if (body.style.getPropertyValue("--trace-overlap") !== inset)
          body.style.setProperty("--trace-overlap", inset);
      }
      const depth = stack ? Math.ceil(stack * devicePixelRatio) / devicePixelRatio + "px" : "";
      if (edge.style.getPropertyValue("--trace-heading-stack") !== depth)
        edge.style.setProperty("--trace-heading-stack", depth);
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
        if (observed.size) return;
        intersection.disconnect();
        size.disconnect();
        scroll.removeEventListener("scroll", schedule);
        edge.style.removeProperty("--trace-heading-stack");
        cancelAnimationFrame(frame);
        scrollers.delete(scroll);
      };
    };
    scrollers.set(scroll, clipper);
  }
  return clipper(trace);
}
