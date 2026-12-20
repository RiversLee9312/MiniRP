import { createContext, lazy, memo, Suspense, useContext, useLayoutEffect, useState } from "react";
import { assetUrl } from "./api.js";
import { AttachmentList } from "./AttachmentPreview.jsx";
import { Trace } from "./ConversationTrace.jsx";
import { RetryBranches } from "./RetryBranches.jsx";
import { DetailsButton } from "./ConversationDetails.jsx";
import { conversationScope } from "./conversation-details.js";
import { OpenUi } from "./OpenUi.jsx";
import { DisclosureChevron, Icon, IconButton } from "./ui.jsx";

const ReplyMarkdown = lazy(() => import("./ReplyMarkdown.jsx"));
export const ReadingAnimationSince = createContext(-Infinity);

export function QuoteAttachment({ file, t, onRemove }) {
  return <div className="attachment quote-attachment">
    <details>
      <summary aria-label={t("quote_reply")}>
        <Icon name="format_quote" />
        <span className="quote-label">{t("quote_reply")}</span>
        <span className="quote-preview" dir="auto" aria-hidden="true">{file.text}</span>
        <DisclosureChevron />
      </summary>
      <blockquote dir="auto">{file.text}</blockquote>
    </details>
    {onRemove && <IconButton icon="close" label={t("remove_attachment", t("quote_reply"))} onClick={onRemove} />}
  </div>;
}

export function useRevealedText(text, duration, started) {
  const since = useContext(ReadingAnimationSince);
  const enabled = since !== null && (started == null || started >= since);
  const [sample, setSample] = useState(null);
  useLayoutEffect(() => {
    if (!enabled || !text || !duration || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    const start = started ?? performance.now();
    if (performance.now() >= start + duration) return;
    const segments = typeof Intl.Segmenter === "function" ? new Intl.Segmenter().segment(text) : text;
    const ends = [];
    let end = 0;
    for (const segment of segments) {
      end += (segment.segment ?? segment).length;
      ends.push(end);
    }
    let frame;
    let shown = -1;
    function reveal(time) {
      const count = Math.floor(ends.length * Math.min(1, Math.max(0, (time - start) / duration)));
      if (count !== shown) {
        shown = count;
        setSample(count < ends.length ? { text, duration, started, visible: text.slice(0, ends[count - 1] ?? 0) } : null);
      }
      if (count < ends.length) frame = requestAnimationFrame(reveal);
    }
    reveal(performance.now());
    return () => cancelAnimationFrame(frame);
  }, [enabled, text, duration, started]);
  return enabled && sample && sample.text === text && sample.duration === duration && sample.started === started ? sample.visible : null;
}

function BlockView({ block, scope, detailsScope, locale, dark, theme, expanded, busy, t, branch, branchBusy = busy, openAction, runExport, rowPrefix, nested = false, renderMarkdown = true, suppressTrace = false }) {
  if (block.conversation && block.conversation !== scope.conversation)
    scope = { ...scope, conversation: block.conversation };
  const user = ["user", "system"].includes(block.kind || block.role);
  const narration = (block.kind || block.role) === "system" && block.speaker && ["ChatAgent", "chat", undefined].includes(block.agent);
  const plugin = block.plugin_agent_name && block.plugin_status;
  const row = nested ? undefined : block.id;
  const display = (url, inline = false) => assetUrl(url, scope, { mode: "display", block: block.id, inline: inline ? "1" : "0" });
  const canBranch = branch && block.version && !nested;
  const edit = canBranch && ["user", "system"].includes(block.kind || block.role) && !narration && !branchBusy;
  const canCopy = user && !narration && !nested && Boolean(block.content?.trim());
  const [showFullMessage, setShowFullMessage] = useState(false);
  const clipped = user && block.content?.length > 12000 && !showFullMessage;
  const text = clipped ? block.content.slice(0, 12000).replace(/[\uD800-\uDBFF]$/, "") + "…" : block.content;
  const playerLine = user && scope.conversation && Boolean(block.speaker) && !narration;
  const revealed = useRevealedText(block.content, block.reveal_ms, block.reveal_started);
  const visible = revealed ?? text;
  const formatted = visible !== block.content ? { ...block, content: visible } : block;
  const markdown = renderMarkdown ?
    <Suspense fallback={<p className="plain" dir="auto">{visible}</p>}>
      <ReplyMarkdown block={formatted} {...{ openAction: user || revealed !== null ? undefined : openAction, display, t }} />
    </Suspense> : <p className="plain" dir="auto">{visible}</p>;

  const picker = canBranch && block.retry_branches && <RetryBranches {...{ block, scope, branch, t, locale }}
    disabled={branchBusy} input={user} />;
  if (block.kind === "reply_end") {
    return <div className="message-actions" data-transcript-row={row}>
      {block.reply && <IconButton icon="content_copy" label={t("copy")} onClick={() => navigator.clipboard.writeText(block.reply)} />}
      {canBranch && block.retry_block && <IconButton icon="refresh" label={t("retry")}
        disabled={branchBusy} onClick={() => branch(block.retry_block, "replay", scope.conversation)} />}
      {canBranch && <IconButton icon="fork_right" label={t("branch_chat")}
        disabled={branchBusy} onClick={() => branch(block.id, "reply", scope.conversation)} />}
      {!nested && scope.agent && <DetailsButton scope={detailsScope || scope} block={block.id} sentAt={block.sent_at_ms} t={t} />}
      {picker}
    </div>;
  }

  const trace = !suppressTrace && (block.reasoning || block.tool || block.compaction);
  if (!trace && !block.content && !block.open_ui && !plugin && !block.attachments?.length) return null;

  return <><article id={row && rowPrefix ? rowPrefix + row : undefined} data-transcript-row={row}
    data-branch-message={edit ? block.id : undefined} data-copy-message={canCopy || undefined}
    tabIndex={edit || canCopy ? 0 : undefined} aria-haspopup={edit || canCopy ? "menu" : undefined}
    className={narration ? "message room-narration-card" : user ? "message user-message" : "message"}>
    {(block.speaker || plugin || (block.kind || block.role) === "system") &&
      <header className="message-label">
        {block.speaker || block.plugin_agent_name || t("system_message")}
        {plugin && <span className="muted">{t(block.plugin_status === "running" ? "running" : "plugin_run_" + block.plugin_status)}</span>}
        {plugin && block.plugin_status !== "running" && block.plugin_run && runExport &&
          <IconButton icon="share" label={t("export_transcript")} disabled={busy} onClick={() => runExport(block.plugin_run)} />}
      </header>}
    {trace && <Trace block={block} expanded={expanded && Boolean(block.reasoning)} t={t} view={{ scope, locale, dark, theme }} />}
    {text && (user && !playerLine
      ? <p className="plain" dir="auto" aria-label={revealed !== null ? text : undefined}>{visible}</p>
      : <div className="markdown assistant-reply" dir="auto">{markdown}</div>)}
    {user && block.content?.length > 12000 && <button type="button" className="text-button long-message-toggle"
      aria-expanded={showFullMessage} onClick={() => setShowFullMessage(!showFullMessage)}>
      {t(showFullMessage ? "collapse" : "expand")}
    </button>}
    {block.open_ui && <OpenUi block={block} scope={scope} identity={JSON.stringify([scope.preset, scope.room, scope.conversation, block.id])}
      locale={locale} dark={dark} theme={theme} t={t} readOnly={!openAction}
      onAction={openAction && ((action) => openAction(block, action))} />}
    {block.attachments?.length > 0 && <AttachmentList files={block.attachments} scope={scope} t={t}
      quote={(file) => <QuoteAttachment key={file.id} file={file} t={t} />} />}
    {!nested && scope.conversation && (block.role === "assistant" || canBranch && narration) &&
      <div className="message-actions">
        {canBranch && !narration && block.retry_block && <IconButton icon="refresh" label={t("retry")}
          disabled={branchBusy} onClick={() => branch(block.retry_block, "replay", scope.conversation)} />}
        {canBranch && <IconButton icon="fork_right" label={t(narration ? "branch_edit_message" : "branch_chat")} disabled={branchBusy}
          onClick={() => branch(block.id, narration ? "edit" : "reply", scope.conversation)} />}
        {!narration && <DetailsButton scope={detailsScope || conversationScope(scope, true)} block={block.id} sentAt={block.sent_at_ms} t={t} />}
        {picker}
      </div>}
  </article>
  {picker && user && !narration && <div className="message-actions input-branch-actions">{picker}</div>}</>;
}

export const MessageBlock = memo(BlockView);
