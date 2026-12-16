import { formatMessage } from "./locale-format.js";
import { useState } from "react";
import { IconButton } from "./ui.jsx";
import { retryBranches, retryStep } from "./retry-branches.js";

export function RetryBranches({ block, scope, branch, disabled, t, locale, input = false }) {
  const [pending, setPending] = useState(0);
  const siblings = branch && retryBranches(block, scope);
  if (!siblings) return null;
  const { previous, next, index, count, current } = siblings;
  const locked = !!disabled || !!pending;
  const label = t("branch_position", index + 1, count);
  async function move(step) {
    const target = step < 0 ? previous : next;
    if (locked || !target) return;
    setPending(step);
    try {
      await branch(block.id, "switch", scope.conversation, { target, current, step, input });
    } finally { setPending(0); }
  }
  return <div className="retry-branches" role="group" tabIndex={-1} aria-label={label}
    data-retry-id={block.id} data-input={input} data-index={index} aria-busy={!!pending}
    onKeyDown={event => {
      if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
      const step = retryStep(event.key, event.currentTarget.matches(":dir(rtl)"));
      if (step) {
        event.preventDefault();
        event.stopPropagation();
        if (!event.repeat) move(step);
      }
    }}>
    <IconButton icon="chevron_left" className="directional" label={t("previous_branch")}
      disabled={locked || !previous} onClick={() => move(-1)} />
    <bdi dir="ltr" aria-hidden="true" key={current}>{formatMessage("%1$d / %2$d", locale, [index + 1, count])}</bdi>
    <IconButton icon="chevron_right" className="directional" label={t("next_branch")}
      disabled={locked || !next} onClick={() => move(1)} />
  </div>;
}
