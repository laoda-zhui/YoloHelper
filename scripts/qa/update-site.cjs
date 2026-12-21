// Browser checks use an isolated Edge profile and a private scratch download directory.
const { chromium } = require('playwright-core');
const fs = require('node:fs');
const path = require('node:path');
const { createHash } = require('node:crypto');
const assert = require('node:assert/strict');
const [site, release, shots, live] = process.argv.slice(2);
const host = 'https://update.huchengrui.me';
const hash = file => createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const expected = JSON.parse(fs.readFileSync(path.join(release,'release-receipt.json'),'utf8'));
(async () => {
  const browser = await chromium.launch({channel:'msedge', headless:true});
  try {
    const context = await browser.newContext({locale:'zh-CN',acceptDownloads:true,viewport:{width:1180,height:850}});
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(String(error)));
    let scenario = 'ok', broken = 0, saves = 0;
    page.on('download', () => saves++);
    if (live !== 'True') {
      await page.route(host+'/**', async route => {
        const mode = scenario;
        const url = new URL(route.request().url());
        const file = path.join(site, url.pathname === '/' ? 'index.html' : url.pathname);
        if (!fs.existsSync(file)) return route.fulfill({status:404});
        if (mode === 'unsigned' && file.endsWith('stable.json')) {
          const env = JSON.parse(fs.readFileSync(file));
          env.signature = (env.signature[0]==='a'?'b':'a') + env.signature.slice(1);
          return route.fulfill({json:env});
        }
        if (file.endsWith('.part000')) {
          if (mode === 'cancel') await new Promise(ok => setTimeout(ok, 1500));
          if (mode==='corrupt' || (mode==='retry' && broken++ === 0)) {
            const data = fs.readFileSync(file);
            data[1] ^= 1;
            return route.fulfill({body:data});
          }
        }
        return route.fulfill({path:file});
      });
    }
    await page.goto(host, {waitUntil:'domcontentloaded',timeout:45000});
    await page.waitForSelector('#setup:enabled');
    assert.match(await page.locator('#version').textContent(), new RegExp(expected.version));
    if (shots) await page.screenshot({path:path.join(shots,'downloads.png')});
    async function save(type) {
      const [file] = await Promise.all([page.waitForEvent('download',{timeout:240000}),page.locator('#'+type).click()]);
      const name = file.suggestedFilename();
      assert.equal(name,'YoloHelper-'+expected.version.slice(1)+'-win-x64'+(type==='setup'?'-setup.exe':'.zip'));
      const local = await file.path();
      assert.equal(hash(local),expected.assets[name].sha256);
      assert.equal(fs.statSync(local).size,expected.assets[name].size);
      await file.delete();
      console.log('Browser verified',name,expected.assets[name].sha256);
    }
    if (live !== 'True') {
      scenario='cancel';
      await page.locator('#setup').click();
      await page.locator('#cancel').click();
      await page.waitForSelector('#zip:enabled');
      assert.match(await page.locator('#status').textContent(), /取消/);
      scenario='corrupt';
      await page.locator('#setup').click();
      await page.waitForSelector('#zip:enabled');
      assert.match(await page.locator('#status').textContent(), /失败/);
      assert.equal(saves,0);
      scenario='retry';
    }
    await save('setup');
    if (live !== 'True') assert.equal(broken,2);
    await page.locator('#language').click();
    await page.emulateMedia({colorScheme:'dark'});
    await page.setViewportSize({width:365,height:820});
    assert.match(await page.locator('#setup').textContent(),/Installer/);
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth),365);
    if (shots) await page.screenshot({path:path.join(shots,'downloads-en-dark.png'),fullPage:true});
    scenario='ok';
    await save('zip');
    if (live !== 'True') {
      scenario='unsigned';
      await page.reload();
      await page.waitForFunction(()=>document.querySelector('#status').textContent.includes('未能验证'));
      assert(await page.locator('#setup').isDisabled());
    }
    assert.equal(saves,2);
    assert.deepEqual(errors,[]);
    console.log('PASS Edge browser tests, live='+live);
  } finally { await browser.close(); }
})().catch(e=>{ console.error(e);process.exitCode=1; });
