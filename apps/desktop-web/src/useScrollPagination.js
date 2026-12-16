import { useEffectEvent, useLayoutEffect } from "react";

// A fling can reach the edge while a request is pending. Recheck geometry
// after every cursor change, including pages filtered down to zero rows.
export function useScrollPagination({ viewport, content, cursor, prepend = false, load, resize }) {
  const request = useEffectEvent(load);
  const resized = useEffectEvent(() => resize?.(viewport.current));
  useLayoutEffect(() => {
    const element = viewport.current;
    if (!element || !content.current || (!cursor && !resize)) return;
    let frame;
    function check() {
      frame = null;
      const { clientHeight, scrollTop, scrollHeight } = element;
      if (!clientHeight) return;
      const remaining = prepend ? scrollTop : scrollHeight - clientHeight - scrollTop;
      if (remaining <= Math.min(360, clientHeight / 2)) request();
    }
    function schedule() {
      if (cursor && frame == null) frame = requestAnimationFrame(check);
    }
    const observer = new ResizeObserver(() => {
      resized();
      schedule();
    });
    observer.observe(element);
    observer.observe(content.current);
    if (cursor) element.addEventListener("scroll", schedule, { passive: true });
    schedule();
    return () => {
      observer.disconnect();
      element.removeEventListener("scroll", schedule);
      cancelAnimationFrame(frame);
    };
  }, [viewport, content, cursor, prepend, resize]);
}
