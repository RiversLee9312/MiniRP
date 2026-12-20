import assert from "node:assert/strict";

export async function verifyDetails(page, agent, { reply = false, container, check } = {}) {
  // A newly mounted transcript is still inert while the viewport restores its position.
  // Playwright's keyboard press does not wait for an interactive target.
  if (!container) await page.locator("main .chat-body[aria-busy=false]:not([inert])").waitFor();
  const name = reply ? "Reply details" : "Conversation details";
  const menu = page.locator(".toolbar-actions").getByRole("button", { name: "More options", exact: true });
  if (!reply && !container) await menu.click();
  const trigger = reply || container
    ? (container || page.locator("main .transcript")).getByRole("button", { name, exact: true }).last()
    : page.getByRole("menuitem", { name, exact: true });
  const row = reply && await trigger.evaluate(button => {
    const branch = button.previousElementSibling?.querySelector(".symbol")?.textContent;
    return { branch, id: button.closest("[data-transcript-row]")?.dataset.transcriptRow };
  });
  if (reply && agent !== "archive") assert.equal(row.branch, "fork_right");
  assert.equal(await trigger.getAttribute("aria-haspopup"), "dialog");
  const [response] = await Promise.all([
    page.waitForResponse(value => new URL(value.url()).pathname === "/api/conversation/details"),
    trigger.press("Enter"),
  ]);
  const params = new URL(response.url()).searchParams;
  assert.equal(params.get("agent"), agent);
  assert.equal(params.has("block"), reply);
  if (row?.id) assert.equal(params.get("block"), row.id);
  if (["ensemble", "archive"].includes(agent)) assert.ok(params.get("conversation"));
  const data = await response.json();
  assert.ok(response.ok() && Number.isSafeInteger(data.messages), agent + " details failed");
  assert.equal(data.error, undefined);
  const dialog = page.getByRole("dialog", { name, exact: true });
  await dialog.locator(".usage-report").waitFor();
  if (!reply) await dialog.getByText("Messages", { exact: true }).waitFor();
  await check?.(dialog, data, params);
  await page.keyboard.press("Escape");
  await dialog.waitFor({ state: "hidden" });
  const restored = reply || container ? trigger : menu;
  await page.waitForFunction(button => button === document.activeElement, await restored.elementHandle());
}
