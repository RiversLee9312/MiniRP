import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdir, rm, writeFile } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { chromium } from 'playwright';
import { verifyDesktopSettings } from './desktop-web-smoke/settings.mjs';
import { workspace, service, createPresetRequest, presetInterview, presetEdit, extendScrollReply,
  finishScrollReply, readiness } from './desktop-web-smoke/fixture.mjs';

// The model service and workspace are fresh fixtures with their own ephemeral ports.
const host = spawn(resolve(process.argv[2] || 'artifacts/desktop/win-x64/minirp.exe'), ['--web', '--no-open', workspace],
  { env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, 'no-container') }, stdio: ['ignore', 'pipe', 'pipe'] });
const exited = once(host, 'exit');
let browser;
try {
  const url = await new Promise((ok, fail) => {
    let output = ''; const timer = setTimeout(() => fail(Error('Host startup timed out')), 30000);
    host.stdout.on('data', data => { output += data; const match = output.match(/MiniRP WebUI: (\S+)/); if (match) { clearTimeout(timer); ok(match[1]); } });
    host.once('error', fail); host.once('exit', code => fail(Error('Host exited: ' + code)));
  });
  browser = await chromium.launch({ channel: process.env.MINIRP_TEST_BROWSER || 'chrome' });
  const page = await browser.newPage({ baseURL: new URL(url).origin, viewport: {width:1200,height:800}, locale:'en-US' });
  page.setDefaultTimeout(15000);
  const errors = []; page.on('pageerror', error => errors.push(error.message));
  await page.goto(url);
  const { home } = await verifyDesktopSettings(page);
  const createResponse = page.waitForResponse(response => response.url().endsWith('/api/command') && response.request().postDataJSON()?.op === 'create_preset');
  createPresetRequest.resolve();
  await home.getByRole('button', {name:'Create preset',exact:true}).click();
  assert.ok((await createResponse).ok());
  await page.getByRole('heading', {name:'Edit preset'}).waitFor();
  presetInterview.resolve();
  await page.locator('.transcript').getByText('Choose the experience for this preset.', {exact:true}).waitFor();
  await page.getByRole('button', {name:'Stop',exact:true}).waitFor({state:'hidden'});
  const message = page.getByRole('textbox', {name:'Message',exact:true});
  await message.fill('Confirm this fixture preset.');
  await message.press('Enter');
  await page.locator('.transcript').getByText('The fixture preset is ready.', {exact:true}).waitFor();
  await page.locator('.toolbar-title').getByRole('button', {name:'Back',exact:true}).click();
  const title = home.getByRole('button', {name:'Fixture preset',exact:true});
  await title.waitFor();
  const other = 'c15a0bce-21b9-46cc-a2c0-8d4c992e1a1a';
  await mkdir(join(workspace,'presets'), {recursive:true});
  await writeFile(join(workspace,'presets',other+'.json'), JSON.stringify({name:'Fixture preset',chat_agent:{greeting_system_message:'Synthetic second preset.'}}));
  assert.ok((await page.request.post('/api/command',{data:{op:'list_presets'}})).ok());
  await page.locator('#preset-select').click();
  const choices = page.locator('#sidebar-preset-choices');
  const original = choices.locator('button[aria-current=true]');
  await original.waitFor();
  const otherTitle = 'Fixture preset · ' + other.slice(0,8);
  await choices.getByRole('button',{name:otherTitle,exact:true}).waitFor();
  const originalTitle = await original.getAttribute('title');
  assert.match(originalTitle, /^Fixture preset · [0-9a-f]{8}$/);
  assert.notEqual(originalTitle, otherTitle);
  for (const name of [originalTitle, otherTitle]) {
    const suffix = choices.getByRole('button',{name,exact:true}).locator('.preset-suffix');
    assert.equal(await suffix.isVisible(), true);
    assert.ok(await suffix.evaluate(e => e.getBoundingClientRect().width > 0 && e.scrollWidth <= e.clientWidth));
  }
  await page.locator('#preset-select').click();
  await title.click();
  await page.getByRole('heading',{name:'Edit preset'}).waitFor();
  const started = Promise.withResolvers();
  const matchingCalls = [];
  const onModelRequest = request => {
    if (!request.url.endsWith('/chat/completions')) return;
    let body = '';
    request.on('data', chunk => { body += chunk; });
    request.on('end', () => {
      const completion = JSON.parse(body);
      if (completion.messages.some(item => item.role === 'user' && item.content === 'Hold this preset edit.')) {
        matchingCalls.push(completion);
        started.resolve();
      }
    });
  };
  service.on('request', onModelRequest);
  await message.fill('Hold this preset edit.');
  await message.press('Enter');
  const stop = page.getByRole('button',{name:'Stop',exact:true});
  await stop.waitFor();
  await Promise.race([started.promise, new Promise((_, reject) => setTimeout(() => reject(Error('Preset run did not reach model')), 15000))]);
  await page.locator('#preset-select:enabled').click();
  await choices.getByRole('button',{name:otherTitle,exact:true}).click();
  await page.waitForFunction(title => [...document.querySelectorAll('#sidebar-preset-choices button')]
    .some(button => button.title === title && button.getAttribute('aria-current') === 'true'), otherTitle);
  assert.equal(await page.locator('#preset-select').getAttribute('title'), otherTitle);
  await page.locator('#preset-select').click();
  assert.equal(await choices.getByRole('button',{name:otherTitle,exact:true}).getAttribute('aria-current'), 'true');
  await choices.getByRole('button',{name:originalTitle,exact:true}).click();
  await page.waitForFunction(title => document.querySelector('#preset-select')?.title === title, originalTitle);
  await home.getByRole('button',{name:'Fixture preset',exact:true}).click();
  await page.getByRole('heading',{name:'Edit preset'}).waitFor();
  await page.getByRole('button',{name:'Continue generating',exact:true}).waitFor();
  const [resumed] = await Promise.all([
    page.waitForResponse(response => response.url().endsWith('/api/command') && response.request().postDataJSON()?.op === 'resume_run'),
    page.getByRole('button',{name:'Continue generating',exact:true}).click(),
  ]);
  assert.ok(resumed.ok(), 'Resume command failed');
  await stop.waitFor();
  presetEdit.resolve();
  try { await page.locator('.transcript').getByText('The preset edit is complete.',{exact:true}).waitFor(); }
  catch (error) {
    console.log('Fixture model calls:', matchingCalls.length, 'Transcript:', await page.locator('.transcript').innerText());
    throw error;
  }
  service.off('request', onModelRequest);
  assert.equal(matchingCalls.length, 2);
  assert.match(matchingCalls[1].messages.findLast(item => item.role === 'user').content, /Continue the interrupted task/);
  assert.equal(await page.locator('.transcript').getByText(/Continue the interrupted task/).count(), 0);
  assert.equal(await page.locator('.transcript').getByText('Choose the experience for this preset.', {exact:true}).count(), 1);
  assert.equal(matchingCalls[1].messages.filter(item => item.role === 'user' && item.content === 'Hold this preset edit.').length, 1);
  assert.equal(await page.locator('.transcript').getByText('Hold this preset edit.', {exact:true}).count(), 1);
  await stop.waitFor({state:'hidden'});
  await page.locator('.toolbar-title').getByRole('button', {name:'Back',exact:true}).click();
  const longName = 'Synthetic long preset name '.repeat(5).trim();
  const longIds = ['feedface-1111-4111-8111-111111111111', 'feedface-2222-4222-8222-222222222222'];
  for (const id of longIds) await writeFile(join(workspace, 'presets', id + '.json'), JSON.stringify({name:longName}));
  assert.ok((await page.request.post('/api/command',{data:{op:'list_presets'}})).ok());
  await page.locator('#preset-select').click();
  for (const id of longIds) {
    const button = choices.locator('button').filter({has:page.locator('.preset-suffix')}).filter({hasText:id.slice(0,12)});
    await button.waitFor();
    assert.equal(await button.getAttribute('title'), longName + ' · ' + id.slice(0,12));
    assert.equal(await button.locator('.preset-suffix').evaluate(e => {
      const rect=e.getBoundingClientRect(), bounds=e.closest('button').getBoundingClientRect();
      return rect.width > 0 && e.scrollWidth <= e.clientWidth && rect.left >= bounds.left && rect.right <= bounds.right;
    }), true, 'Duplicate suffix should remain visible for long names');
  }
  assert.deepEqual(errors, []);
  console.log('Duplicate preset switching and in-flight generation passed.');
} finally {
  createPresetRequest.resolve(); presetInterview.resolve(); presetEdit.resolve(); extendScrollReply.resolve(); finishScrollReply.resolve();
  for (const gate of Object.values(readiness)) gate.resolve();
  await browser?.close(); host.kill(); await exited.catch(()=>{}); service.closeAllConnections(); service.close();
  await rm(workspace,{recursive:true,force:true,maxRetries:3});
}
