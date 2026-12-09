function hasTrace(block) {
  return block && (block.reasoning?.trim() || block.tool?.trim() || block.compaction) &&
    !["user", "system", "reply_end"].includes(block.kind || block.role) && !block.plugin_status;
}

export const traceOnly = (block) => hasTrace(block) && !block.content?.trim() && !block.open_ui && !block.attachments?.length;

const roles = { ChatAgent: "chat", EnvAgent: "env", PresetAgent: "preset", CopilotAgent: "copilot",
  SearchAgent: "search", BrowserAgent: "fetch", FetchAgent: "fetch", PluginAgent: "plugin" };

export function groupTraceRows(rows, blockOf = (row) => row, startsSection = () => false) {
  const groups = [];
  for (const row of rows) {
    const block = blockOf(row);
    if (!hasTrace(block)) {
      // Empty turn-end placeholders exist only while receiving live events.
      if (block && !block.content && !block.open_ui && !block.attachments?.length &&
        !block.plugin_status && block.kind !== "reply_end" &&
        !["user", "system"].includes(block.kind || block.role)) continue;
      groups.push({ id: row.id, stamp: row.id, row });
      continue;
    }
    const conversation = row.branch_conversation || block.conversation || "";
    const scope = JSON.stringify([conversation,
      roles[block.agent] || block.agent || "", block.participant || "", block.plugin_run || ""]);
    const last = groups.at(-1);
    if (last?.trace && last.scope === scope && !startsSection(row)) {
      last.trace.push(block);
    } else {
      groups.push({ id: "activity:" + row.id, stamp: row.id, trace: [block], scope, conversation });
    }
    if (!traceOnly(block)) groups.push({ id: row.id, row, suppressTrace: true });
  }
  return groups;
}
