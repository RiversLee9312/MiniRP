import assert from "node:assert/strict";
import { join } from "node:path";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
  import { createRoot } from "react-dom/client";
  import { flushSync } from "react-dom";
  import { PresetHome } from "./PresetHome.jsx";
  import { useConversationDetails } from "./ConversationDetails.jsx";
  import { loadLanguage, setDocumentLocale, translator } from "./i18n.js";
  import "./styles.css";
  const root = createRoot(document.getElementById("app"));
  function Sample({ locale }) {
    const t = translator(locale);
    const { openDetails, detailsDialog } = useConversationDetails(true, () => {}, locale, t);
    return <><PresetHome upgrade required name={"Island ".repeat(12)} busy={false} dark={false} t={t}
      openPreset={() => { window.edited = (window.edited || 0) + 1; }}
      upgradePreset={() => { window.upgraded = (window.upgraded || 0) + 1; }} />
      <button onClick={() => openDetails({preset:"island",agent:"chat",room:"watch"})}>Details</button>{detailsDialog}</>;
  }
  window.show = async locale => { await loadLanguage(locale); setDocumentLocale(locale);
    flushSync(() => root.render(<Sample locale={locale} />)); };
  window.show("en");
`;
await withWebFixture(fixture, async page => {
  await page.route("**/api/conversation/details?*", route => route.fulfill({json: {
    messages: 4, input_tokens: 8192, output_tokens: 468, context_tokens: 4096, context_window: 8192
  }}));
  await page.setViewportSize({width: 320, height: 540});
  for (const locale of ["en", "zh-Hans"]) {
    await page.evaluate(locale => window.show(locale), locale);
    const home = page.locator(".preset-home");
    await home.locator(".home-preset-name").waitFor();
    assert.ok(await home.evaluate(el => el.scrollWidth <= el.clientWidth + 1));
    const upgrade = home.locator("button.filled");
    assert.ok(await upgrade.isVisible());
    const [edited, upgraded] = await page.evaluate(() => [window.edited ?? 0, window.upgraded ?? 0]);
    await upgrade.click();
    assert.deepEqual(await page.evaluate(() => [window.edited ?? 0, window.upgraded]), [edited, upgraded + 1]);
    await home.locator(".home-preset-name").click();
    assert.deepEqual(await page.evaluate(() => [window.edited, window.upgraded]), [edited + 1, upgraded + 1]);
    if (process.env.MINIRP_VISUAL_CAPTURE) await page.screenshot({path: join(process.env.MINIRP_VISUAL_CAPTURE, `upgrade-${locale}.png`)});
  }
  await page.getByRole("button", {name:"Details"}).click();
  const dialog = page.locator(".usage-dialog[open]");
  const arc = dialog.locator(".usage-arc");
  await arc.waitFor();
  assert.equal(await dialog.evaluate(element => getComputedStyle(element).opacity), "1");
  await dialog.evaluate(element => {
    for (const item of element.getAnimations({ subtree: true })) {
      if (item.animationName !== "usage-fill") item.finish();
    }
  });
  const offset = await arc.evaluate(el => {
    const animation = el.getAnimations().find(a => a.animationName === "usage-fill");
    if (!animation) throw new Error("Missing usage animation");
    animation.pause(); animation.currentTime = 300;
    return getComputedStyle(el).strokeDashoffset;
  });
  assert.ok(Number.parseFloat(offset) > 0.5 && Number.parseFloat(offset) < 1, offset);
  if (process.env.MINIRP_VISUAL_CAPTURE) await page.screenshot({path: join(process.env.MINIRP_VISUAL_CAPTURE, "details-mid-animation.png")});
  await page.keyboard.press("Escape");
  await dialog.waitFor({state:"detached"});
  await page.getByRole("button", {name:"Details"}).click();
  await page.locator(".usage-dialog[open] .usage-arc").waitFor();
  await page.keyboard.press("Escape");
  await dialog.waitFor({state:"detached"});
  await page.emulateMedia({reducedMotion:"reduce"});
  await page.getByRole("button", {name:"Details"}).click();
  await page.locator(".usage-dialog[open] .usage-arc").waitFor();
  assert.equal(await page.locator(".usage-arc").evaluate(el => el.getAnimations().length), 0);
  console.log("Upgrade guidance and details animation passed.");
});
