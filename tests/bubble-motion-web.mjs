import assert from "node:assert/strict";
import { mkdir } from "node:fs/promises";
import { join } from "node:path";
import { withWebFixture } from "./web-component-fixture.mjs";

// All content and identifiers in this fixture are synthetic.
const fixture = `
import React, {useState} from 'react';
import {createRoot} from 'react-dom/client';
import {ChatBubbles} from './ChatBubbles.jsx';
import './styles.css';
const initial = ['Bridge','Lab'].map(name => ({id:name,name,bubble_eligible:true,player_joined:true,
  recent_messages:[{id:name+'-1',role:'assistant',speaker:'Ada',content:'A synthetic message.'}]}));
function App() {
  const [visible, setVisible] = useState("Other");
  const [scenes,setScenes]=useState(initial), [paused,setPaused]=useState(false), [copilot,setCopilot]=useState(false);
  window.fixture={history:()=>setScenes(s=>s.map(x=>x.id==='Lab'?{...x,recent_messages:
    Array.from({length:4},(_,i)=>({id:'history-'+i,role:'assistant',speaker:'Ada',content:('Line '+i+' ').repeat(46)}))}:x)),
    tail:()=>setScenes(s=>s.map(x=>x.id==='Lab'?{...x,recent_messages:[...x.recent_messages,
      {id:'tail',role:'assistant',content:'New while reading.'}]}:x)),
    advance:()=>setScenes(s=>s.map(x=>x.id==='Lab'?{...x,recent_messages:[...x.recent_messages.slice(1),
      {id:'next',role:'assistant',content:'Short update.'}]}:x)),
    stream:()=>setScenes(s=>s.map(x=>x.id==='Lab'?{...x,recent_messages:x.recent_messages.map(m=>
      m.id==='next'?{...m,content:'Streaming text. '.repeat(33)}:m)}:x)),
    visible:setVisible,
    joined:player_joined=>setScenes(s=>s.map(x=>x.id==='Lab'?{...x,player_joined}:x)),
    picture:avatar=>setScenes(s=>s.map(x=>x.id==='Lab'?{...x,avatar}:x)),
    incoming:()=>setScenes(s=>s.map(x=>x.id==='Lab'?{...x,recent_messages:[...x.recent_messages,{id:'new',role:'assistant',speaker:'Bryn',content:'New synthetic update.'}]}:x)), pause:setPaused, copilot:setCopilot};
  const workspace={preset:'test',chat:'room',ensemble:scenes,config:{},copilot:{enabled:copilot},roomPause:{room:'room',paused}};
  const labels={latest_message:'Latest message',chat_bubbles:'Chat bubbles',bubble_quick_reply:'Quick reply',core_error_room_paused:'Paused',bubble_unread:'Unread',send:'Send',close:'Close'};
  return <main style={{position:'relative',height:'100vh'}}><ChatBubbles workspace={workspace} visible={visible} connected locale='en' t={s=>labels[s]||s} openScene={()=>{}} onError={console.error}/></main>;
}
createRoot(document.getElementById('app')).render(<App/>);`;

const capture = process.env.MINIRP_VISUAL_CAPTURE;
if (capture) await mkdir(capture, { recursive: true });
await withWebFixture(fixture, async page => {
  const errors = [];
  const submissions = [];
  await page.route('**/api/command', async route => { submissions.push(route.request().postDataJSON()); await route.fulfill({ json: {} }); });
  page.on("pageerror", error => errors.push(error.message));
  const trigger = page.getByRole("button", { name: /^Chat bubbles/ });
  const panel = page.getByRole("dialog", { name: "Chat bubbles" });
  const shot = async name => { if (capture) await page.screenshot({ path: join(capture, name), animations: "disabled" }); };
  for (const [name, width, height] of [["desktop", 1280, 800], ["mobile", 390, 844]]) {
    await page.setViewportSize({ width, height });
    await trigger.click();
    await panel.waitFor();
    // Seek the browser's own animation so a slow CI runner cannot skip the intermediate frames.
    const frames = await panel.evaluate(element => {
      const animations = element.getAnimations().filter(item => ["transform", "opacity"].includes(item.transitionProperty));
      if (animations.length !== 2) throw new Error("Missing panel transition");
      for (const animation of animations) animation.pause();
      const duration = Math.max(...animations.map(item => item.effect.getTiming().duration));
      const samples = [0, .1, .25, .5, .75, 1].map(fraction => {
        for (const animation of animations) animation.currentTime = duration * fraction;
        const { left, top, right, bottom, width } = element.getBoundingClientRect();
        return { left, top, right, bottom, width, opacity: Number(getComputedStyle(element).opacity) };
      });
      for (const animation of animations) animation.finish();
      return samples;
    });
    for (const frame of frames) {
      assert.ok(frame.left >= 0 && frame.top >= 0 && frame.right <= width + 1 && frame.bottom <= height + 1);
    }
    assert.ok(frames[0].width < frames.at(-1).width);
    assert.ok(frames.some(frame => frame.opacity > 0 && frame.opacity < 1));
    assert.equal(frames.at(-1).opacity, 1);
    await shot(`bubble-${name}.png`);
    const closing = await panel.evaluate(element => {
      element.querySelector('button[aria-label="Close"]').click();
      const opacity = element.getAnimations().find(item => item.transitionProperty === "opacity");
      if (!opacity) throw new Error("Missing panel exit");
      opacity.pause();
      opacity.currentTime = opacity.effect.getTiming().duration / 2;
      const mid = Number(getComputedStyle(element).opacity);
      opacity.play();
      return mid;
    });
    assert.ok(closing > 0 && closing < 1);
    await page.locator(".bubble-panel").waitFor({ state: "hidden" });
    // Interrupt opening and reopen repeatedly; final state and focus remain usable.
    for (let i = 0; i < 4; i++) {
      await trigger.click();
      await page.keyboard.press("Escape");
      await panel.waitFor({ state: "hidden" });
    }
    await trigger.click();
    await panel.getByRole("button", { name: "Lab", exact: true }).click();
    await panel.getByRole("textbox", { name: "Quick reply" }).fill("Synthetic draft");
    await panel.getByRole("button", { name: "Bridge", exact: true }).click();
    await panel.getByRole("button", { name: "Lab", exact: true }).click();
    assert.equal(await panel.getByRole("textbox", { name: "Quick reply" }).inputValue(), "Synthetic draft");
    await page.evaluate(() => window.fixture.pause(true));
    await panel.getByText("Paused", { exact: true }).waitFor();
    assert.equal(await panel.getByRole("button", { name: "Send", exact: true }).count(), 0);
    assert.equal(await panel.getByRole("textbox", { name: "Quick reply" }).count(), 0);
    await page.evaluate(() => window.fixture.pause(false));
    assert.equal(await panel.getByRole("textbox", { name: "Quick reply" }).inputValue(), "Synthetic draft");
    await panel.getByRole('button', { name: 'Send', exact: true }).click();
    await page.waitForFunction(() => !document.querySelector('.bubble-panel input')?.value);
    assert.equal(submissions.at(-1).text, 'Synthetic draft');
    assert.equal(submissions.at(-1).conversation, 'Lab');
    await panel.evaluate(element => {
      element.hidePopover();
      const fade = element.getAnimations().find(animation => animation.transitionProperty === "opacity");
      fade.pause();
      fade.currentTime = fade.effect.getTiming().duration / 2;
    });
    await page.waitForFunction(() => document.querySelector(".bubble-trigger").getAttribute("aria-expanded") === "false");
    const exiting = page.locator(".bubble-panel");
    assert.equal(await exiting.locator("header h2").textContent(), "Lab");
    assert.equal(await exiting.locator("header .chat-avatar").textContent(), "L");
    await exiting.evaluate(element => element.getAnimations().forEach(animation => animation.finish()));
    await exiting.waitFor({ state: "hidden" });
  }
  await trigger.click();
  await panel.getByRole("button", { name: "Lab", exact: true }).click();
  const quickReply = panel.getByRole("textbox", { name: "Quick reply" });
  await quickReply.fill("Local draft");
  for (const revoked of [false, true]) {
    await page.evaluate(revoke => revoke ? window.fixture.joined(false) : window.fixture.visible("Lab"), revoked);
    await panel.waitFor({ state: "hidden" });
    await page.evaluate(revoke => revoke ? window.fixture.joined(true) : window.fixture.visible("Other"), revoked);
    await trigger.click();
    await panel.getByRole("button", { name: "Lab", exact: true }).click();
    assert.equal(await quickReply.inputValue(), revoked ? "" : "Local draft");
  }
  await page.keyboard.press("Escape");
  await panel.waitFor({ state: "hidden" });
  await page.evaluate(() => window.fixture.incoming());
  await page.waitForFunction(() => document.querySelector('.bubble-trigger')?.getAttribute('aria-label').includes('Unread'));
  await shot("bubble-unread.png");
  await trigger.click();
  await panel.getByText("New synthetic update.").waitFor();
  await page.waitForFunction(() => !document.querySelector('.bubble-trigger')?.getAttribute('aria-label').includes('Unread'));
  await page.evaluate(() => window.fixture.copilot(true));
  await page.waitForFunction(() => !document.querySelector('.bubble-panel input'));
  await shot("bubble-copilot.png");
  await page.evaluate(() => window.fixture.copilot(false));
  await panel.getByRole("textbox", { name: "Quick reply" }).waitFor();
  await page.evaluate(() => document.documentElement.dataset.theme = 'dark');
  await shot("bubble-dark.png");
  const image = await page.evaluate(() => {
    const canvas = document.createElement("canvas");
    canvas.width = canvas.height = 16;
    return canvas.toDataURL("image/png").split(",")[1];
  });
  await page.route("**/api/asset?**", route => {
    const query = new URL(route.request().url()).searchParams;
    assert.equal(query.get("mode"), "chat_avatar");
    assert.equal(query.get("conversation"), "Lab");
    return route.fulfill({ contentType: "image/png", body: Buffer.from(image, "base64") });
  });
  await page.evaluate(() => window.fixture.picture({ id: "sample" }));
  await page.waitForFunction(() => document.querySelector(".bubble-panel header .chat-avatar img")?.naturalWidth === 16);
  assert.equal(await trigger.locator(".chat-avatar img").count(), 1);
  assert.equal(await panel.locator('.bubble-scenes [aria-pressed="true"] .chat-avatar img').count(), 1);
  await page.evaluate(() => window.fixture.picture(null));
  await panel.locator("header .chat-avatar").filter({ hasText: /^L$/ }).waitFor();
  assert.equal(await trigger.locator(".chat-avatar").textContent(), "L");
  assert.deepEqual(await panel.locator(".bubble-scenes .chat-avatar").allTextContents(), ["B", "L"]);
  const colors = element => [getComputedStyle(element).backgroundColor, getComputedStyle(element).color];
  await trigger.locator(".chat-avatar").evaluate(element =>
    Promise.all(element.getAnimations().map(animation => animation.finished)));
  assert.deepEqual(await trigger.locator(".chat-avatar").evaluate(colors),
    await panel.locator(".room-thinking-avatar").first().evaluate(colors));
  await page.evaluate(() => window.fixture.history());
  const log = panel.getByRole("log");
  await page.waitForFunction(() => document.querySelector(".bubble-messages")?.scrollTop > 20);
  // The keyboard can shrink the visual viewport without a new message arriving.
  await page.setViewportSize({ width: 390, height: 410 });
  await page.waitForFunction(() =>
    document.querySelector(".bubble-panel")?.style.getPropertyValue("--view-height") === "410px");
  await log.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  assert.ok(await log.evaluate(box => box.scrollHeight - box.scrollTop - box.clientHeight < 12),
    "Shrinking the viewport detached the latest message");
  await page.setViewportSize({ width: 390, height: 844 });
  await page.waitForFunction(() =>
    document.querySelector(".bubble-panel")?.style.getPropertyValue("--view-height") === "844px");
  await log.evaluate(box => { box.scrollTop = 0; });
  await page.waitForFunction(() => document.querySelector(".bubble-messages")?.scrollTop === 0);
  const jump = panel.getByRole("button", { name: "Latest message" });
  await jump.waitFor();
  await page.evaluate(() => window.fixture.tail());
  await log.getByText("New while reading.").waitFor();
  assert.equal(await log.evaluate(box => box.scrollTop), 0);
  await page.waitForFunction(() => document.querySelector(".bubble-trigger")?.getAttribute("aria-label").includes("Unread"));
  await jump.locator(".bubble-dot").waitFor();
  await jump.evaluate(button => Promise.allSettled(button.getAnimations().map(animation => animation.finished)));
  await shot("bubble-reading.png");
  const anchor = log.locator(".bubble-message").filter({ hasText: "Line 2 " });
  await anchor.evaluate(row => {
    const box = row.parentElement;
    box.scrollTop += row.getBoundingClientRect().top - box.getBoundingClientRect().top + 18;
  });
  const offset = () => anchor.evaluate(row =>
    row.getBoundingClientRect().top - row.parentElement.getBoundingClientRect().top);
  const before = await offset();
  assert.ok(Math.abs(before + 18) <= 1);
  await page.evaluate(() => window.fixture.advance());
  await log.getByText("Short update.").waitFor();
  assert.ok(Math.abs(await offset() - before) <= 1, "Dropping an old message moved the reading position");
  await page.evaluate(() => window.fixture.stream());
  await log.getByText(/Streaming text/).waitFor();
  assert.ok(Math.abs(await offset() - before) <= 1, "Streaming moved the reading position");
  await jump.locator(".bubble-dot").waitFor();
  await page.evaluate(() => {
    document.documentElement.dir = "rtl";
    document.documentElement.style.fontSize = "180%";
  });
  await page.setViewportSize({ width: 320, height: 640 });
  await page.waitForFunction(() =>
    document.querySelector(".bubble-panel")?.style.getPropertyValue("--view-width") === "320px");
  await shot("bubble-reading-rtl.png");
  const bounds = await jump.boundingBox();
  const historyBounds = await log.boundingBox();
  assert.ok(bounds.x >= 0 && bounds.x + bounds.width <= 320 && bounds.y + bounds.height <= historyBounds.y);
  await jump.click();
  await jump.waitFor({ state: "hidden" });
  assert.ok(await log.evaluate(box => document.activeElement === box && box.scrollHeight - box.scrollTop - box.clientHeight < 12));
  await page.waitForFunction(() => !document.querySelector(".bubble-trigger")?.getAttribute("aria-label").includes("Unread"));
  await panel.getByRole("button", { name: "Close", exact: true }).click();
  await page.evaluate(() => {
    document.documentElement.dir = "ltr";
    document.documentElement.style.fontSize = "";
  });
  await page.emulateMedia({ reducedMotion: "reduce" });
  await trigger.click();
  assert.equal(await panel.evaluate(element => element.getAnimations().length), 0);
  await shot("bubble-reduced-motion.png");
  assert.equal(submissions.length, 2);
  assert.deepEqual(errors, []);
  console.log("Bubbles motion and state checks passed in Chrome.");
});
