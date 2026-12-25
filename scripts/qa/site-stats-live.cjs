// Authenticated dashboard smoke test. Only run from Test-SiteStats.ps1 -Online.
// No visitor samples are sent. Store probes use a separate disposable prefix.
const { chromium } = require('playwright-core');
const { createHash } = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const [site,shots] = process.argv.slice(2);
const origin = 'https://update.huchengrui.me';
let step = 'start';
(async()=>{
  const browser = await chromium.launch({channel:'msedge',headless:true});
  try {
    const ctx = await browser.newContext({locale:'zh-CN',viewport:{width:1270,height:920},acceptDownloads:true,serviceWorkers:'block'});
    const page = await ctx.newPage();
    page.setDefaultTimeout(28000);
    const errors = [], assets = new Set(), expected = ['/admin/','/admin/admin.js','/admin/admin.css','/media/manrope-latin.woff2'];
    const sha = b=>createHash('sha256').update(b).digest('hex');
    page.on('pageerror',e=>errors.push(e.name));
    await ctx.route('**/*',async route=>{
      const req=route.request(), url=new URL(req.url());
      if (url.origin !== origin) return route.abort();
      if (url.pathname === '/api/stats') return route.continue();
      if (!expected.includes(url.pathname)) return route.abort();
      const resource = await route.fetch({maxRedirects:0,timeout:23000});
      const local = url.pathname === '/admin/' ? 'admin/index.html' : url.pathname;
      if (resource.status() !== 200 || sha(await resource.body()) !== sha(fs.readFileSync(path.join(site,local)))) return route.abort();
      assets.add(url.pathname);
      return route.fulfill({response:resource});
    });
    step = 'verify dashboard files';
    await page.goto(origin+'/admin/');
    await page.waitForSelector('#key');
    await page.evaluate(()=>document.fonts.ready);
    assert(expected.every(p=>assets.has(p)));
    assert.equal(await page.textContent('#login-error'),'');
    step = 'admin login';
    const secret = fs.readFileSync(0,'utf8').trim();
    assert(/^yh_[a-zA-Z0-9_-]{43}$/.test(secret));
    await page.fill('#key',secret);
    await page.press('#key','Enter');
    await page.waitForSelector('#results:visible');
    const cookies = await ctx.cookies(origin);
    const c = cookies.find(x=>x.name==='__Host-yh-stats');
    assert(c?.secure && c?.httpOnly && c?.sameSite==='Strict');
    assert.equal(await page.locator('.metric').count(),4);
    assert(!await page.evaluate(()=>Object.keys(sessionStorage).some(k=>k.includes('token'))));
    if(shots) await page.screenshot({path:path.join(shots,'live-admin.png'),fullPage:true});
    const ready=()=>page.waitForSelector('#app[aria-busy=false] #results:visible');
    step = 'hour and day reports';
    await page.reload();
    await ready();
    for(const days of [7,30]) {
      await page.click('[data-preset="'+days+'"]');
      await ready();
      assert.equal(await page.locator('#times tbody tr').count(),days);
    }
    step = 'download CSV';
    const [download] = await Promise.all([page.waitForEvent('download'),page.click('#export')]);
    assert(fs.readFileSync(await download.path(),'utf8').includes('已校验字节数'));
    await download.delete();
    step = 'updates by target version';
    await page.click('[data-section="updates"]');
    await page.waitForSelector('#distribution:visible');
    assert(!await page.isVisible('#overview'));
    assert.equal(await page.locator('#times tbody tr').count(),30);
    const [updates]=await Promise.all([page.waitForEvent('download'),page.click('#export')]);
    assert(fs.readFileSync(await updates.path(),'utf8').includes('目标版本'));
    await updates.delete();
    step = 'storage check';
    await page.click('#notes summary');
    await page.click('#check');
    await page.waitForFunction(()=>document.querySelector('#checked').textContent.includes('读写和汇总正常'));
    step = 'logout';
    await page.click('#logout');
    await page.waitForSelector('#key:visible');
    await page.reload();
    await page.waitForSelector('#key:visible');
    assert(!await page.isVisible('#results'));
    assert(!(await ctx.cookies(origin)).some(x=>x.name==='__Host-yh-stats'));
    assert.deepEqual(errors,[]);
    console.log('PASS live admin assets, HttpOnly login, refresh, 7/30 days, CSV, isolated store check, logout');
  } finally { await browser.close(); }
})().catch(()=>{console.error('Live dashboard check failed during '+step+'.');process.exitCode=1;});
