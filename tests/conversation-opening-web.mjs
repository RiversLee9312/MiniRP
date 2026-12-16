import assert from "node:assert/strict";
import { join } from "node:path";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
import React, {useRef, useState} from "react";
import {createRoot} from "react-dom/client";
import {WorkspaceConversation} from "./WorkspaceConversation.jsx";
import {useConversationNavigation} from "./useConversationNavigation.js";
import {useWorkspaceHistory} from "./useWorkspaceHistory.js";
import {applyEvents, initial} from "./workspace.js";
import "./styles.css";
const preset = "test";
const lines = text => Array.from({length:80}, (_, i) => ({id:text+i, kind:"user", content:text+i}));
const room = id => ({kind:"loaded", preset, config:{}, chat:{id, blocks:lines(id)}});
const t = key => key === "agent_session_loading" ? "Loading conversation…" : key;
const onError = message => window.failure = message;
const run = fn => fn().catch(e => onError(e.message));
window.commands = [];
window.fetch = async (url, options) => {
  const command = JSON.parse(options.body);
  window.commands.push(command);
  if (command.id === "http-error") throw Error("offline");
  return Response.json({ok:true});
};
function Fixture() {
  const [workspace, change] = useState(() => applyEvents({...initial, ready:true}, [room("first")]));
  const [connected, connect] = useState(true);
  const chatBody = useRef(null);
  const {chat, conversation} = workspace;
  const {opening, navigate, select, openScene} = useConversationNavigation({
    workspace, connected, locale:"en", run, t, setSidebar:()=>{},
  });
  useWorkspaceHistory({preset, chat, conversation, connected, ready:true, navigate, opening, onError});
  window.emit = (...events) => change(w => applyEvents(w, events));
  window.connect = connect;
  window.load = id => window.emit(room(id));
  window.choose = id => select("select_chat", {preset,id});
  window.scene = openScene;
  window.loadedScene = id => window.emit({kind:"ensemble_chat_loaded",preset,chat,conversation:id,blocks:lines(id)});
  const pane = conversation ? "ensemble" : "chat";
  return <main className="main" style={{height:"100vh"}}>
    <WorkspaceConversation {...{workspace,chatBody,chat,preset,conversation,connected,t,opening,openScene}}
      composer={<button>Send</button>}
      transcript={{role:"chat", scope:{preset, room:chat, agent:"chat"}, locale:"en", pane, preferences:{},
        transcriptKey:workspace.historyVersion, mainBlocks:workspace.panes[pane], mainHistory:workspace.history[pane]}}/>
  </main>;
}
createRoot(document.getElementById("app")).render(<Fixture/>);`;

await withWebFixture(fixture, async page => {
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  const status = page.getByRole("status").filter({ hasText: "Loading conversation…" });
  const body = page.locator(".chat-body");
  const ready = async () => {
    await page.locator('.chat-body[aria-busy="false"]:not([inert])').waitFor();
    await status.waitFor({ state: "detached" });
  };
  const pending = async () => {
    await status.waitFor();
    assert.equal(await body.getAttribute("aria-busy"), "true");
    assert.equal(await body.evaluate(node => node.inert), true);
  };
  await ready();
  await page.evaluate(() => window.choose("second"));
  await pending();
  await page.waitForFunction(() => getComputedStyle(document.querySelector(".chat-body")).opacity === "0");
  if (process.env.MINIRP_VISUAL_CAPTURE) {
    await page.screenshot({ path: join(process.env.MINIRP_VISUAL_CAPTURE, "conversation-opening.png"), animations: "disabled" });
  }
  await page.evaluate(() => {
    const body = document.querySelector(".chat-body");
    body.addEventListener("transitionrun", event => {
      if (event.target === body && event.propertyName === "opacity") window.fadedIn = true;
    });
    window.load("second");
  });
  await ready();
  await page.waitForFunction(() => window.fadedIn && getComputedStyle(document.querySelector(".chat-body")).opacity === "1");
  assert.ok(await page.locator(".transcript").evaluate(el =>
    el.innerText.includes("second79") && el.scrollHeight > el.clientHeight &&
    el.scrollHeight - el.clientHeight - el.scrollTop < 2));
  await page.evaluate(() => {
    const body = document.querySelector(".chat-body");
    body.addEventListener("transitionrun", event => {
      if (event.target === body && event.propertyName === "opacity") window.flashed = true;
    });
    new MutationObserver(() => {
      if (document.querySelector(".agent-session-opening")) window.flashed = true;
    }).observe(document.body, {subtree:true,childList:true});
    window.choose("fast");
    window.load("fast");
  });
  await page.getByText("fast79", {exact:true}).waitFor();
  await ready();
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  assert.equal(await page.evaluate(() => !!window.flashed), false);
  await page.evaluate(async () => {
    await window.choose("old");
    await window.choose("new");
    window.load("old");
    window.emit({kind:"cancelled", request:window.commands.at(-2).request});
  });
  await pending();
  await page.evaluate(() => window.load("new"));
  await ready();
  await page.goBack();
  await pending();
  assert.equal(await page.evaluate(() => window.commands.at(-1).id), "fast");
  await page.evaluate(() => window.load("fast"));
  await ready();
  await page.goForward();
  await pending();
  assert.equal(await page.evaluate(() => window.commands.at(-1).id), "new");
  await page.evaluate(() => {
    window.emit({kind:"room_loading", value:true});
    window.load("new");
  });
  await status.waitFor({state:"detached"});
  await page.getByText("new79", {exact:true}).waitFor();
  assert.equal(await body.getAttribute("aria-busy"), "true");
  await page.evaluate(() => window.emit({kind:"room_loading", value:false}));
  await ready();
  await page.evaluate(() => window.choose("http-error"));
  await ready();
  assert.equal(await page.evaluate(() => window.failure), "offline");
  await page.emulateMedia({ reducedMotion:"reduce" });
  for (const kind of ["error", "cancelled", "disconnect"]) {
    await page.evaluate(() => window.choose("new"));
    await pending();
    assert.equal(await body.evaluate(el => el.getAnimations().length), 0);
    await page.evaluate(kind => kind === "disconnect" ? window.connect(false) :
      window.emit({kind, request:window.commands.at(-1).request}), kind);
    await ready();
  }
  await page.evaluate(() => window.connect(true));
  for (const id of ["scene", ""]) {
    await page.evaluate(value => window.scene(value), id);
    await pending();
    await page.evaluate(value => window.loadedScene(value), id);
    await ready();
  }
  assert.deepEqual(errors, []);
});
