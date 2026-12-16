import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
import React,{useState} from "react";
import {createRoot} from "react-dom/client";
import {Transcript} from "./Conversation.jsx";
import {applyEvents,initial,prependHistory} from "./workspace.js";
import "./styles.css";
const rows = (prefix, count) => Array.from({length:count}, (_, i) =>
  ({id:prefix+i,kind:"user",content:prefix+i}));
const snapshot = (name, count) => ({kind:"loaded",preset:"test",config:{},
  chat:{id:name,blocks:rows(name,count)}, history:{chat:"A"}});
function App({name, count}) {
  const [workspace,set] = useState(() => applyEvents(initial,[snapshot(name,count)]));
  const [locale,language] = useState("en");
  window.replace = (id,n) => set(w => applyEvents(w,[snapshot(id,n)]));
  window.language = language;
  const addHistory = (...args) => set(w => prependHistory(w,...args));
  const loadPage = (scope,before,lang,signal) => new Promise((resolve,reject) => {
    const call = {before,room:scope.room,lang};
    window.calls.push(call);
    signal.addEventListener("abort",()=>call.aborted=true);
    window.replies.push((prefix,size,next) => prefix === "fail" ?
      reject(Error("offline")) : resolve({blocks:rows(prefix,size),before:next}));
  });
  return <main className="main" style={{height:"100vh"}}><Transcript blocks={workspace.panes.chat}
    contextKey={workspace.chat} history={workspace.history.chat} addHistory={addHistory} loadPage={loadPage}
    scope={{preset:"test",room:workspace.chat,agent:"chat"}} pane="chat" t={key=>key} locale={locale}
    onHistoryError={message=>window.failure=message}/></main>;
}
const root = createRoot(document.getElementById("app"));
window.openChat = (name,count) => {
  window.calls = [];
  window.replies = [];
  window.failure = null;
  root.render(<App key={name} name={name} count={count}/>);
};
`;

await withWebFixture(fixture, async page => {
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  await page.waitForFunction(() => window.openChat);
  const list = page.locator(".transcript");
  const waitCalls = count => page.waitForFunction(n => window.calls.length >= n, count);
  const requests = () => page.evaluate(() => window.calls.map(call => call.before));
  const answer = (...args) => page.evaluate(([index,...args]) => window.replies[index](...args), args);
  const frame = () => page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  const open = async (name,count) => {
    await page.evaluate(args => window.openChat(...args), [name,count]);
    await page.getByText(name+"0", {exact:true}).waitFor({state:"attached"});
    await frame();
  };
  const waitIdle = () => page.locator('.transcript[aria-busy="false"]').waitFor();
  const retry = page.getByRole("button",{name:"retry",exact:true});
  await open("recent", 50);
  assert.deepEqual(await requests(), []);
  // One fast fling, followed by repeated events while a single fetch is pending.
  await list.hover();
  await page.mouse.wheel(0,-100000);
  await waitCalls(1);
  await list.evaluate(el => {
    for (let i=0;i<80;i++) el.dispatchEvent(new Event("scroll"));
    window.anchor=el.querySelector('[data-transcript-row="recent0"]');
    window.offset=window.anchor.getBoundingClientRect().top;
  });
  assert.equal(await list.getAttribute("aria-busy"),"true");
  await page.getByRole("status").getByText("agent_session_loading").waitFor();
  await frame();
  assert.deepEqual(await requests(),["A"]);
  await answer(0,"empty",0,"B");
  await waitCalls(2);
  await answer(1,"recent",3,"C"); // Every row overlaps.
  await waitCalls(3);
  await answer(2,"tiny",1,"D");
  await waitCalls(4);
  await answer(3,"older",32,"E");
  await waitIdle();
  await frame();
  assert.deepEqual(await requests(),["A","B","C","D"]);
  assert.equal(await list.locator("[data-transcript-row]").count(),83);
  await page.waitForFunction(() => window.anchor.isConnected &&
    Math.abs(window.anchor.getBoundingClientRect().top-window.offset)<3);
  // Scroll back to the end before the response. Preserve the latest position.
  await list.focus();
  await list.press("Home");
  await waitCalls(5);
  await page.waitForFunction(() => document.querySelector(".transcript").scrollTop === 0);
  await list.evaluate(el => el.scrollTop=el.scrollHeight);
  await page.locator('.transcript[data-following="true"]').waitFor();
  await answer(4,"distant",30,"F");
  await waitIdle();
  await frame();
  assert.ok(await list.evaluate(el => el.scrollHeight-el.scrollTop-el.clientHeight<3));
  assert.deepEqual(await requests(),["A","B","C","D","E"]);
  // A short first screen cannot generate a scroll event. Check automatically,
  // stop on failures and cursor cycles, and leave keyboard focus on the reader.
  await open("tiny",1);
  await waitCalls(1);
  await answer(0,"fail");
  await retry.waitFor();
  await frame();
  assert.deepEqual(await requests(),["A"]);
  await retry.press("Enter");
  await waitCalls(2);
  assert.ok(await list.evaluate(el => document.activeElement === el));
  await answer(1,"first",1,"B");
  await waitCalls(3);
  await answer(2,"cycle",1,"A");
  await retry.waitFor();
  await frame();
  assert.deepEqual(await requests(),["A","A","B"]);
  assert.equal(await page.getByText("cycle0").count(),0);
  await retry.click();
  await waitCalls(4);
  await answer(3,"final",2,null);
  await waitIdle();
  assert.equal(await list.locator("[data-transcript-row]").count(),4);
  await page.setViewportSize({width:900,height:260});
  await open("resize",10);
  assert.deepEqual(await requests(),[]);
  await page.setViewportSize({width:900,height:1024});
  await waitCalls(1);
  await answer(0,"resizeOlder",12,null);
  await waitIdle();
  assert.equal(await list.locator("[data-transcript-row]").count(),22);
  // Scope changes and language changes invalidate even a transport that ignores abort.
  await open("old",1);
  await waitCalls(1);
  await page.evaluate(() => window.replace("current",1));
  await waitCalls(2);
  await page.evaluate(() => window.language("ar"));
  await waitCalls(3);
  assert.deepEqual(await page.evaluate(() => window.calls),[
    {before:"A",room:"old",lang:"en",aborted:true},
    {before:"A",room:"current",lang:"en",aborted:true},
    {before:"A",room:"current",lang:"ar"},
  ]);
  await answer(2,"correct",2,null);
  await answer(1,"stale",5,"B");
  await answer(0,"fail");
  await waitIdle();
  assert.equal(await page.evaluate(() => window.failure),null);
  assert.equal(await list.locator("[data-transcript-row]").count(),3);
  assert.deepEqual(errors,[]);
});
console.log("Automatic history paging, fling, anchor, overlap, cursor, retry, keyboard and cancellation checks passed.");
