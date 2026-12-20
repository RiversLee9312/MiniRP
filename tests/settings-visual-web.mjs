import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdir, rm } from 'node:fs/promises';
import { join, resolve } from 'node:path';
import { chromium } from 'playwright';
import { workspace, service } from './desktop-web-smoke/fixture.mjs';

const capture = process.env.MINIRP_VISUAL_CAPTURE;
if (capture) await mkdir(capture, { recursive: true });
const host = spawn(resolve(process.argv[2] || ('artifacts/desktop/' + (process.platform === 'win32' ? 'win-x64/minirp.exe' : 'linux-x64/minirp'))), ['--web', '--no-open', workspace],
  { env: { ...process.env, MINIRP_CONTAINER_IMAGE: join(workspace, 'no-container') }, stdio: ['ignore', 'pipe', 'pipe'] });
const exited = once(host, 'exit');
let browser;
try {
  const url = await new Promise((ok, fail) => {
    let output = ''; const timer = setTimeout(() => fail(Error('Host startup timed out')), 30000);
    host.stdout.on('data', chunk => { output += chunk; const match = output.match(/MiniRP WebUI: (\S+)/); if (match) { clearTimeout(timer); ok(match[1]); } });
    host.once('error', fail); host.once('exit', code => fail(Error('Host exited: ' + code)));
  });
  browser = await chromium.launch({ channel: process.env.MINIRP_TEST_BROWSER || 'chrome' });
  const page = await browser.newPage({ viewport: { width: 320, height: 844 }, locale: 'en-US' });
  page.setDefaultTimeout(12000);
  const errors=[]; page.on('pageerror', error => errors.push(error.message));
  await page.emulateMedia({ colorScheme: 'light' });
  // Optionally verify a current UI build against the packaged host's synthetic data.
  if (process.env.MINIRP_WEB_DIST) {
    const origin = new URL(url).origin;
    const dist = resolve(process.env.MINIRP_WEB_DIST);
    await page.route('**/*', async route => {
      const request = new URL(route.request().url());
      if (request.origin === origin && (request.pathname === '/' || request.pathname.startsWith('/assets/')))
        return route.fulfill({ path: join(dist, request.pathname === '/' ? 'index.html' : request.pathname.slice(1)) });
      return route.continue();
    });
    await page.context().request.get(url);
    await page.goto(origin + '/');
  } else await page.goto(url);
  await page.getByRole('button', { name: 'Settings', exact: true }).click();
  const dialog = page.locator('.settings-modal');
  const screenshot = async name => { if (capture) await page.screenshot({ path: join(capture, 'settings-' + name + '.png'), animations: 'disabled' }); };
  const inspect = async name => {
    await dialog.waitFor();
    await page.waitForTimeout(300);
    const overflow = await dialog.evaluate(d => [...d.querySelectorAll('.settings-page, .setting-group, .settings-form')].filter(e => e.scrollWidth > e.clientWidth + 2).map(e => e.className));
    await screenshot(name);
    assert.deepEqual(overflow, [], `${name}: horizontal overflow`);
  };
  await inspect('normal');
  await page.addStyleTag({ content: 'html { font-size: 200% !important; }' });
  assert.ok(await page.evaluate(() => parseFloat(getComputedStyle(document.documentElement).fontSize)) >= 32);
  await inspect('large-home');
  const full = await dialog.boundingBox();
  assert.ok(full && full.x === 0 && full.width === 320 && full.height === 844, 'Settings should fill the narrow viewport');
  await dialog.getByRole('button', { name: 'Appearance and behavior' }).click();
  if (capture) for (let frame = 0; frame < 4; frame++) {
    await page.screenshot({ path: join(capture, `settings-appearance-frame-${frame}.png`) });
    await page.waitForTimeout(35);
  }
  await inspect('large-appearance');
  const appearance = dialog.getByRole('combobox', {name:'Appearance',exact:true});
  const expectTheme = theme => page.locator(`html[data-theme="${theme}"]`).waitFor({ state: 'attached' });
  assert.equal(await appearance.inputValue(), 'system_default');
  await expectTheme('light');
  await page.emulateMedia({ colorScheme: 'dark' });
  await expectTheme('dark');
  await appearance.selectOption('light');
  await expectTheme('light');
  await page.emulateMedia({ colorScheme: 'light' });
  await page.emulateMedia({ colorScheme: 'dark' });
  await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
  assert.equal(await page.locator('html').getAttribute('data-theme'), 'light');
  await appearance.selectOption('system_default');
  await expectTheme('dark');
  await page.emulateMedia({ colorScheme: 'light' });
  await expectTheme('light');
  if (await page.evaluate(() => CSS.supports('appearance', 'base-select'))) {
    assert.equal(await appearance.locator('selectedcontent .select-label').evaluate(e =>
      getComputedStyle(e).whiteSpace === 'normal' && e.scrollWidth <= e.clientWidth + 1), true,
    'The selected appearance must remain readable at 200%');
  }
  await dialog.getByRole('button', { name: 'Language', exact: true }).click();
  await inspect('large-language');
  await dialog.getByRole('combobox', { name: 'Language', exact: true }).selectOption('de');
  await page.locator('html[lang=de]').waitFor({state:'attached'});
  await inspect('large-german');
  await page.keyboard.press('Escape');
  await inspect('large-german-appearance');
  await dialog.locator('[data-route="language"]').click();
  await dialog.locator('select').first().selectOption('ar');
  await page.locator('html[dir=rtl]').waitFor({state:'attached'});
  await inspect('large-arabic');
  await page.keyboard.press('Escape');
  await inspect('large-arabic-appearance');
  await dialog.locator('[data-route="language"]').click();
  await dialog.locator('select').first().selectOption('en');
  await page.locator('html[lang=en]').waitFor({state:'attached'});
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('combobox', {name:'Appearance',exact:true}).selectOption('dark');
  await page.locator('html[data-theme=dark]').waitFor({state:'attached'});
  await inspect('large-dark');
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Search and fetch APIs'}).click();
  await inspect('large-search');
  await dialog.getByRole('button', {name:'Providers',exact:true}).click();
  await inspect('large-search-providers');
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Models and providers'}).click();
  await inspect('large-model-group');
  await dialog.getByRole('button', {name:'Models',exact:true}).click();
  await inspect('large-models');
  assert.equal(await dialog.locator('.dialog-actions .symbol').innerText(), 'help');
  assert.equal(await dialog.locator('.model-mode').count(), 0, 'Model assignment modes belong to agent settings');
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Providers',exact:true}).click();
  await inspect('large-providers');
  await dialog.getByRole('button', {name:'Add provider'}).click();
  await inspect('large-provider-editor');
  await dialog.locator('.dialog-content').evaluate(e => e.scrollTop = e.scrollHeight);
  await screenshot('large-provider-editor-bottom');
  await dialog.getByText('Manage models', { exact: true }).click();
  await inspect('large-provider-models');
  await dialog.getByLabel('Name', {exact:true}).fill('Synthetic provider');
  await dialog.locator('input[type=url]').fill('http://127.0.0.1:' + service.address().port);
  await dialog.getByRole('button', {name:'Fetch models'}).click();
  await dialog.getByText('fixture-audio', {exact:true}).waitFor();
  await dialog.getByRole('button', {name:'Save',exact:true}).click();
  await dialog.getByRole('button', {name:/Synthetic provider/}).click();
  await dialog.getByRole('button', {name:'Delete provider'}).click();
  const confirm = page.getByRole('dialog', {name:/Delete.*Synthetic provider/});
  await confirm.waitFor();
  assert.equal(await confirm.getByRole('button', {name:'Cancel', exact:true}).isVisible(), true);
  assert.equal(await confirm.getByRole('button', {name:'Delete', exact:true}).isVisible(), true);
  await screenshot('large-delete-confirm');
  await confirm.getByRole('button', {name:'Cancel'}).click();
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Models',exact:true}).click();
  await dialog.getByRole('button', {name:/Model settings · fixture-audio/}).click();
  const options = page.getByRole('dialog', {name:'Model settings',exact:true});
  await options.waitFor();
  await screenshot('large-model-options');
  const mediaToggle = options.getByRole('switch').first();
  await mediaToggle.uncheck();
  assert.equal(await mediaToggle.isChecked(), false);
  assert.ok(await mediaToggle.evaluate(input =>
    getComputedStyle(input.closest('.settings-row')).backgroundColor !== getComputedStyle(input.closest('dialog')).backgroundColor),
    'An off model setting must retain a visible container');
  await screenshot('large-model-options-off');
  const optionScroll = options.locator('.model-option-scroll');
  assert.ok(await optionScroll.evaluate(e => e.scrollHeight > e.clientHeight));
  await optionScroll.evaluate(e => e.scrollTop = e.scrollHeight);
  await screenshot('large-model-options-bottom');
  const compactToggle = options.locator('.settings-toggle').last();
  assert.equal(await compactToggle.evaluate(e => {
    const label = e.querySelector('.setting-label').getBoundingClientRect();
    const control = e.querySelector('.setting-switch').getBoundingClientRect();
    return control.top >= label.bottom - 1;
  }), true, 'Narrow model toggles must leave a full line for their labels');
  assert.equal(await options.getByRole('button', {name:'Save',exact:true}).isVisible(), true);
  await page.keyboard.press('Escape');
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'About',exact:true}).click();
  await inspect('large-about');
  await dialog.getByRole('button', {name:'Open source licenses'}).click();
  await inspect('large-licenses');
  await dialog.getByRole('button', {name:'.NET', exact:true}).click();
  await inspect('large-license-text');
  await dialog.locator('.dialog-content').evaluate(e => e.scrollTop = e.scrollHeight);
  await screenshot('large-license-text-bottom');
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Back',exact:true}).click();
  await dialog.getByRole('button', {name:'Plugins',exact:true}).click();
  await page.waitForTimeout(300);
  await screenshot('large-plugins');
  await page.getByRole('dialog', {name:'Plugins',exact:true}).getByRole('button', {name:/MiniRP/}).click();
  await page.waitForTimeout(300);
  await screenshot('large-plugin-detail');
  assert.deepEqual(errors, []);
  console.log('Settings visual checks passed in Chrome.');
} finally {
  await browser?.close(); host.kill(); await exited.catch(() => {});
  service.closeAllConnections(); service.close();
  await rm(workspace, { recursive: true, force: true, maxRetries: 3 });
}
