// Only navigate explicit siblings emitted by the host. Labels, input text and
// timestamps are not reliable indicators of common ancestry.
export function retryBranches(block, scope) {
  const ids = block.retry_branches;
  if (!Array.isArray(ids) || ids.length < 2 || !block.id || !block.version) return null;
  const current = scope.agent === "preset" ? scope.preset : scope.room;
  const index = block.retry_index;
  if (!current || !Number.isInteger(index) || index < 0 || index >= ids.length ||
      ids[index] !== current || ids.some(id => !id || typeof id !== "string") ||
      new Set(ids).size !== ids.length) return null;
  return { current, index, count: ids.length, previous: ids[index - 1], next: ids[index + 1] };
}

export function retryStep(key, rtl) {
  const forward = rtl ? "ArrowLeft" : "ArrowRight";
  if (key === forward) return 1;
  if (key === (rtl ? "ArrowRight" : "ArrowLeft")) return -1;
  return 0;
}

export function retryCandidates(pages, scope, anchor) {
  const preferred = [], fallback = [];
  for (const page of pages) {
    for (const block of page) {
      if (!block.retry_branches || !retryBranches(block, scope) ||
          !block.retry_branches.includes(anchor.current)) continue;
      const input = ["user", "system"].includes(block.kind || block.role);
      (input === anchor.input ? preferred : fallback).push(block);
    }
  }
  return preferred.concat(fallback);
}
