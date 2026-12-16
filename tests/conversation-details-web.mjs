import assert from "node:assert/strict";
import { join } from "node:path";
import { withWebFixture } from "./web-component-fixture.mjs";
import { verifyDetails } from "./desktop-web-smoke/conversation-details.mjs";

const fixture = `
  import { useLayoutEffect } from "react";
  import { createRoot } from "react-dom/client";
  import { flushSync } from "react-dom";
  import { DetailsContext, useConversationDetails } from "./ConversationDetails.jsx";
  import { MessageBlock } from "./MessageBlock.jsx";
  import { WorkspaceToolbar } from "./WorkspaceToolbar.jsx";
  import { buildWorkspaceMenus } from "./workspaceMenus.jsx";
  import { useWorkspacePreferences } from "./useWorkspacePreferences.js";
  import { loadLanguage, setDocumentLocale, translator } from "./i18n.js";
  import "./styles.css";
  const scope = { preset: "island", agent: "chat", room: "watch" };
  const block = { id: "answer", version: "v7", kind: "reply_end", reply: "A reply", sent_at_ms: Date.UTC(2025, 0, 2) };
  const root = createRoot(document.getElementById("app"));
  const skipPrefetch = () => {};
  function Sample({ enabled, locale }) {
    const t = translator(locale);
    const { preferences: { professionalMode }, setProfessionalMode } = useWorkspacePreferences(skipPrefetch);
    useLayoutEffect(() => setProfessionalMode(enabled), [enabled]);
    const { openDetails, detailsDialog } = useConversationDetails(professionalMode, setProfessionalMode, locale, t);
    const menus = buildWorkspaceMenus({ t, professionalMode, subagents: {}, config: {}, role: "chat",
      editChat: () => window.selected = true, contextSettingsTitle: t("system_prompt") + " · " + t("agentic_search"),
      preset: scope.preset, chat: scope.room, showDetails: () => openDetails(scope) });
    return <DetailsContext value={openDetails}>
      <WorkspaceToolbar {...menus} t={t} title="Watch" preset={scope.preset} role="chat" />
      <main><div className="chat-body" aria-busy="false"><div className="transcript" style={{ position: "relative" }}>
        <MessageBlock block={block} scope={scope} branch={() => {}} t={t} />
      </div></div></main>
      {detailsDialog}
    </DetailsContext>;
  }
  window.show = async (enabled, locale = "en") => {
    await loadLanguage(locale);
    setDocumentLocale(locale);
    flushSync(() => root.render(<Sample {...{ enabled, locale }} />));
  };
  window.show(false);
`;

await withWebFixture(fixture, async page => {
  const usage = { input_tokens: 8192, output_tokens: 468, cached_tokens: 512, reasoning_tokens: 0,
    messages: 6, requests: 3, tools: 2, duration_ms: 1526, first_text_ms: 125, context_tokens: 4096,
    context_window: 8192, estimated: true, partial: true, model: "demo/medium" };
  let payload = usage;
  const requests = [];
  await page.route("**/api/conversation/details?*", async route => {
    requests.push(route.request().url());
    await route.fulfill({ json: payload });
  });
  const show = (...args) => page.evaluate(args => window.show(...args), args);
  const reply = page.getByRole("button", { name: "Reply details", exact: true });
  const dialog = page.locator(".usage-dialog[open]");
  await page.getByRole("button", { name: "Branch from here" }).waitFor();
  assert.equal(await reply.count(), 0);
  assert.equal(await page.locator(".action-menu-item", { hasText: "Conversation details" }).count(), 0);
  assert.equal(requests.length, 0);
  assert.equal(await page.locator(".toolbar-title .chat-avatar").count(), 0);
  const more = page.getByRole("button", { name: "More options", exact: true });
  await more.press("Enter");
  await page.getByRole("menuitem", { name: "Chat settings", exact: true }).press("Enter");
  assert.equal(await page.evaluate(() => window.selected), true);
  assert.ok(await more.evaluate(node => node === document.activeElement));
  await show(true);
  await verifyDetails(page, "chat");
  await verifyDetails(page, "chat", { reply: true, check: async details => {
    assert.equal(await details.locator("time").getAttribute("datetime"), "2025-01-02T00:00:00.000Z");
    assert.equal(await details.getByText("Messages", { exact: true }).count(), 0);
    assert.equal(await details.locator(".usage-total strong").textContent(), "8,660");
    const meter = details.getByRole("meter", { name: "Context window" });
    assert.equal(await meter.getAttribute("aria-valuetext"), "50%");
    assert.ok(await meter.evaluate(node => node.getAnimations({ subtree: true }).some(a => a.animationName === "usage-fill")));
    await details.getByText("Estimated", { exact: true }).waitFor();
    await details.getByText("Some usage wasn’t recorded.").waitFor();
    if (process.env.MINIRP_VISUAL_CAPTURE)
      await details.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-reply.png"), animations: "disabled" });
  } });
  assert.equal(requests.length, 2);
  payload = { error: "unavailable" };
  await reply.click();
  await dialog.getByRole("alert").waitFor();
  payload = { messages: 4, requests: 0, tools: 0 };
  await dialog.getByRole("button", { name: "Retry" }).click();
  await dialog.getByText("No usage data available").waitFor();
  assert.equal(await dialog.getByRole("meter").count(), 0);
  assert.equal(requests[2], requests[3]);
  await page.keyboard.press("Escape");
  await dialog.waitFor({ state: "hidden" });

  payload = { ...usage, model: "very-long-model-name".repeat(12) };
  await page.emulateMedia({ reducedMotion: "reduce", colorScheme: "dark" });
  await page.setViewportSize({ width: 320, height: 540 });
  await page.evaluate(() => { document.documentElement.dataset.theme = "dark"; });
  for (const locale of ["ar", "ur", "fa", "he", "zh-Hans", "de", "bn"]) {
    await show(true, locale);
    await page.locator(".message-actions button[aria-haspopup=dialog]").press("Enter");
    await dialog.getByRole("meter").waitFor();
    assert.ok(await dialog.evaluate(box => {
      const content = box.querySelector(".dialog-content");
      return content.scrollWidth <= content.clientWidth + 1 && box.scrollHeight <= box.clientHeight + 1 &&
        box.getAnimations({ subtree: true }).length === 0;
    }), locale);
    if (process.env.MINIRP_VISUAL_CAPTURE && ["ar", "zh-Hans"].includes(locale))
      await dialog.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "web-reply-" + locale + ".png") });
    await page.keyboard.press("Escape");
    await dialog.waitFor({ state: "hidden" });
  }
  await show(true);
  await reply.press("Enter");
  await dialog.getByRole("meter").waitFor();
  const second = await page.context().newPage();
  await second.goto(page.url());
  const changeMode = value => second.evaluate(professionalMode =>
    localStorage.setItem("minirp.ui", JSON.stringify({ professionalMode })), value);
  await changeMode(false);
  await dialog.waitFor({ state: "detached" });
  await reply.waitFor({ state: "detached" });
  await changeMode(true);
  await reply.waitFor();
  assert.equal(await dialog.count(), 0);
  const pending = Promise.withResolvers();
  const release = Promise.withResolvers();
  await page.route("**/api/conversation/details?*", async route => {
    pending.resolve();
    await release.promise;
    await route.fulfill({ json: usage });
  }, { times: 1 });
  await reply.press("Enter");
  await pending.promise;
  await dialog.getByRole("progressbar").waitFor();
  await changeMode(false);
  await dialog.waitFor({ state: "detached" });
  release.resolve();
  await changeMode(true);
  await reply.waitFor();
  assert.equal(await dialog.count(), 0);
  await second.close();
  await page.route("**/api/conversation/details?*", route => route.fulfill({ status: 403 }), { times: 1 });
  await reply.press("Enter");
  await reply.waitFor({ state: "detached" });
  assert.equal(await dialog.count(), 0);
  console.log("Conversation details passed for localized usage, missing data, load errors, motion and keyboard navigation.");
});
