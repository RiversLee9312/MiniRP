import assert from "node:assert/strict";
import { withWebFixture } from "./web-component-fixture.mjs";

const fixture = `
import React,{useRef,useState} from 'react';
import {createRoot} from 'react-dom/client';
import {Transcript} from './Conversation.jsx';
import './styles.css';
const lines = prefix => Array.from({length:30}, (_, i) => ({ id: prefix+i, kind:'user', content:prefix+i }));
const blocks = lines("latest");
const pair = {retry_branches:['source','target'], retry_index:1, version:'saved'};
const reply = [{...pair,kind:'user',id:'input',content:'Prompt'}, {...pair,kind:'reply_end',id:'reply',retry_block:'input',reply:'Answer'}];
function App({mode}) {
  const anchor = useRef({target:'target', current:'source', role:'chat', scene:'', input:false});
  const [history,setHistory]=useState({version:1,pages:mode==='cached'?[reply]:[],before:'second'});
  const loadPage=async (scope,before,locale,signal) => {
    window.calls.push(before);
    if (mode==='fail') throw Error('offline');
    if (mode==='slow') await new Promise(resolve => {
      window.release=resolve;
      signal.addEventListener('abort',()=>{window.aborted=true;resolve()});
    });
    if (mode==='cycle') return {blocks:[], before:before==='second'?'third':'second'};
    return before==='second'?{blocks:lines('middle'),before:'third'}:
      {blocks:[...lines('before'),...reply,...lines('after')],before:'unneeded'};
  };
  return <main style={{display:'flex',height:'100vh'}}><Transcript blocks={blocks} contextKey={mode}
    pane="chat" history={history} retryAnchor={anchor} addHistory={(pane,version,before,page)=>
    setHistory(h=>({...h,before:page.before,pages:[page.blocks,...h.pages]}))} loadPage={loadPage}
    t={s=>s} branch={()=>{throw Error('unexpected replay')}} locale="en" scope={{room:'target',preset:'fixture',agent:'chat'}}
    onHistoryError={message=>window.historyError=message}/></main>
}
const root=createRoot(document.getElementById('app'));
window.start=mode=>{
  if (mode) { window.calls=[];window.aborted=false;window.historyError=null;window.release=null; }
  root.render(mode?<App key={mode} mode={mode}/>:null);
};`;

await withWebFixture(fixture, async page => {
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await page.waitForFunction(() => !!window.start);
  const start = mode => page.evaluate(value => window.start(value),mode);
  const calls = () => page.evaluate(() => window.calls);
  for (const mode of ['cached','paged']) {
    await start(mode);
    await page.locator('[data-retry-id="reply"]:focus').waitFor();
    await page.waitForFunction(() => {
      const bounds = document.activeElement.getBoundingClientRect();
      return bounds.top >= 0 && bounds.bottom <= innerHeight;
    });
    assert.deepEqual(await calls(), mode==='cached'?[]:['second','third']);
  }
  for (const mode of ['fail','cycle']) {
    await start(mode);
    await page.waitForFunction(() => !!window.historyError);
    assert.deepEqual(await calls(), mode==='fail'?['second']:['second','third']);
  }
  for (const action of ['scroll','leave']) {
    await start('slow');
    await page.waitForFunction(() => !!window.release);
    if (action==='scroll') {
      await page.locator('.transcript').hover();
      await page.mouse.wheel(0,-200);
    } else await page.evaluate(() => window.start(null));
    await page.waitForFunction(() => window.aborted);
    assert.deepEqual(await calls(), ['second']);
    await start(null);
    await page.locator('.transcript').waitFor({state:'detached'});
  }
  assert.deepEqual(errors, []);
});
console.log("Paged retry focus, early stop, error, scroll and unmount checks passed.");
