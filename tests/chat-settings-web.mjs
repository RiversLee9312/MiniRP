import assert from "node:assert/strict";
import { join } from "node:path";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
import { createRoot } from "react-dom/client";
import { ChatSettingsDialog } from "./ChatAvatar.jsx";
import { translator, loadLanguage, setDocumentLocale } from "./i18n.js";
import "./styles.css";
const root=createRoot(document.getElementById("app"));
window.show=async (locale, size, editable, dark) => {
  await loadLanguage(locale);
  setDocumentLocale(locale);
  document.documentElement.dataset.theme=dark ? "dark" : "light";
  document.documentElement.style.fontSize=size+"px";
  const name=locale === "ar" ? "برج المراقبة" : "Lookout";
  root.render(<ChatSettingsDialog key={locale+size+editable} t={translator(locale)}
    close={()=>root.render(null)} target={{name, preset:"voyage",chat:"island",conversation:"",
      canRename:editable, canGenerateTitle:editable, focusName:editable}}/>);
};`;

await withWebFixture(fixture, async page => {
  const errors = [], calls = [];
  page.on("pageerror",error => errors.push(error.message));
  await page.route("**/api/command",async route => {
    const body=route.request().postDataJSON();
    calls.push(body);
    if (calls.length===2) return route.fulfill({status:503,json:{message:"offline"}});
    await route.fulfill({json:{ok:true}});
  });
  await page.waitForFunction(() => window.show);
  const editor = page.locator(".chat-settings-dialog[open]");
  const field = editor.getByRole("textbox");
  const save = editor.locator('[type="submit"]');
  const show = async (lang,size,editable,dark) => {
    await page.evaluate(args=>window.show(...args),[lang,size,editable,dark]);
    await editor.waitFor();
    if (editable) await editor.locator("input[type=text]:focus").waitFor();
  };
  const capture = process.env.MINIRP_VISUAL_CAPTURE;
  for (const [lang,width,height,size,editable,dark] of [
    ["en",1060,780,16,true,false],["de",320,640,32,true,true],
    ["ar",376,740,26,true,false],["zh-Hans",410,770,22,false,true],
  ]) {
    await page.setViewportSize({width,height});
    await show(lang,size,editable,dark);
    assert.equal(await field.count(),Number(editable));
    assert.ok(await save.isDisabled());
    assert.equal(await editor.evaluate(el => getComputedStyle(el).direction),lang==="ar"?"rtl":"ltr");
    assert.ok(await editor.evaluate(el => [el,...el.querySelectorAll(".dialog-content,.chat-profile,button")]
      .every(node => node.scrollWidth <= node.clientWidth+1)));
    await editor.locator(".dialog-content").evaluate(el => el.scrollTop=0);
    if (capture) await page.screenshot({path:join(capture,"chat-settings-"+lang+".png"),animations:"disabled"});
    await save.scrollIntoViewIfNeeded();
    assert.ok(await save.evaluate(el => {
      const rect=el.getBoundingClientRect();
      return rect.top>=0 && rect.bottom<=innerHeight;
    }));
    await page.keyboard.press("Escape");
    await editor.waitFor({state:"detached"});
  }
  await page.emulateMedia({reducedMotion:"reduce"});
  await show("en",16,true,false);
  assert.equal(await editor.evaluate(el => el.getAnimations({subtree:true}).length),0);
  await field.fill("   ");
  assert.ok(await save.isDisabled());
  await field.fill("   Watchtower  ");
  await editor.getByText("W",{exact:true}).waitFor();
  const data = await page.evaluate(() => document.createElement("canvas").toDataURL().split(",")[1]);
  await editor.locator("input[type=file]").setInputFiles({name:"image.png",mimeType:"image/png",buffer:Buffer.from(data,"base64")});
  await editor.locator(".chat-avatar img").waitFor();
  await field.press("Enter");
  await editor.getByRole("alert").waitFor();
  assert.equal(await field.inputValue(),"   Watchtower  ");
  await save.click();
  await editor.waitFor({state:"detached"});
  assert.deepEqual(calls.map(command=>command.op),["set_chat_avatar","rename","rename"]);
  assert.deepEqual(calls[2],{preset:"voyage",chat:"island",conversation:"",name:"Watchtower",op:"rename"});
  assert.deepEqual(errors,[]);
});
