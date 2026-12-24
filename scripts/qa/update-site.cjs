// Browser checks use an isolated Edge profile and a private scratch download directory.
const { chromium } = require('playwright-core');
const fs = require('node:fs');
const path = require('node:path');
const { createHash } = require('node:crypto');
const assert = require('node:assert/strict');
const [site, release, shots, live] = process.argv.slice(2);
let host = 'https://update.huchengrui.me';
const hash = file => createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const expected = JSON.parse(fs.readFileSync(path.join(release,'release-receipt.json'),'utf8'));
(async () => {
  const browser = await chromium.launch({channel:'msedge', headless:true});
  let server;
  try {
    const context = await browser.newContext({locale:'zh-CN',acceptDownloads:true,viewport:{width:1180,height:850}});
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', error => errors.push(String(error)));
    let scenario = 'ok', broken = 0, saves = 0;
    page.on('download', () => saves++);
    let releaseLast, passedLast=false;
    const held = new Promise(resolve=>{releaseLast=resolve;});
    if (live !== 'True') {
      const http=require('node:http');
      const types={'.html':'text/html; charset=utf-8','.js':'application/javascript','.webp':'image/webp','.json':'application/json'};
      server=http.createServer(async(req,res)=>{
        const pathname=new URL(req.url,'http://localhost').pathname;
        const file=path.join(site,pathname==='/'?'index.html':pathname);
        if(!file.startsWith(site+path.sep)||!fs.existsSync(file)||!fs.statSync(file).isFile()){
          res.writeHead(404);res.end();return;
        }
        res.setHeader('Content-Type',types[path.extname(file)]||'application/octet-stream');
        res.setHeader('Cache-Control','no-store');
        if(scenario==='unsigned' && file.endsWith('stable.json')){
          const env=JSON.parse(fs.readFileSync(file));
          env.signature=(env.signature[0]==='a'?'b':'a')+env.signature.slice(1);
          res.end(JSON.stringify(env));return;
        }
        if(file.endsWith('.part000') && (scenario==='corrupt'||(scenario==='retry'&&broken++===0))){
          const data=fs.readFileSync(file);data[1]^=1;res.end(data);return;
        }
        if(scenario==='retry' && file.endsWith('.part003')){
          await held;
          passedLast=true;
        }
        fs.createReadStream(file).pipe(res);
      });
      await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
      host='http://127.0.0.1:'+server.address().port;
    }
    await page.goto(host, {waitUntil:'domcontentloaded',timeout:45000});
    await page.waitForSelector('#setup:enabled');
    assert.match(await page.locator('#version').textContent(), new RegExp(expected.version));
    await page.evaluate(()=>document.fonts.ready);
    assert.equal(await page.locator('#trust').isVisible(),true);
    await page.locator('#scene').evaluate(img=>img.decode());
    assert.match(await page.locator('#boxes').textContent(),/bird/);
    if (shots) await page.screenshot({path:path.join(shots,'downloads.png'),fullPage:true});
    for(const scene of ['car','surf','eagle']){
      await page.locator('[data-scene="'+scene+'"]').click();
      await page.waitForSelector('[data-scene="'+scene+'"][aria-pressed="true"]');
      await page.locator('#scene').evaluate(img=>img.decode());
      assert.equal(await page.locator('.box').count(),scene==='surf'?2:1);
    }
    await page.locator('#toggle-boxes').click();
    assert(await page.locator('#boxes').isHidden());
    await page.locator('#toggle-boxes').click();
    assert(await page.locator('#boxes').isVisible());
    await page.locator('#checksum').click();
    for(const [name,sel] of [['-setup.exe','#exe-hash'],['.zip','#zip-hash']]){
      assert.equal(await page.locator(sel).textContent(),expected.assets['YoloHelper-'+expected.version.slice(1)+'-win-x64'+name].sha256);
    }
    await page.keyboard.press('Escape');
    assert(await page.locator('#checks').isHidden());
    await page.waitForFunction(()=>previews.size>=4 && [...previews.values()].every(img=>img.naturalWidth));
    assert.equal(await page.locator('progress,#cancel').count(),0);
    assert.equal(await page.evaluate(()=>streamReady),true);
    for(const entry of ['deploy','train','predict','label']){
      await page.locator('[data-preview="'+entry+'"]').click();
      await page.locator('#screenshot').evaluate(img=>img.decode());
      assert.match(await page.locator('#screenshot').getAttribute('src'),new RegExp(entry+'-zh[.]webp'));
    }
    await page.locator('#open-preview').click();
    await page.locator('#large').evaluate(img=>img.decode());
    assert(await page.locator('#lightbox').isVisible());
    await page.locator('#lightbox .close').click();
    assert.match(await page.locator('#releases details').first().textContent(),new RegExp(expected.version));
    await page.locator('#help summary').first().click();
    assert(await page.locator('#help p').first().isVisible());
    await page.locator('#help summary').first().click();
    await page.locator('#theme').click();
    assert.equal(await page.locator('html').getAttribute('data-mode'),'dark');
    await page.locator('#theme').click();
    await page.evaluate(()=>localStorage.removeItem('yh-theme'));
    await page.evaluate(()=>window.scrollTo({top:0,behavior:'instant'}));
    async function save(type) {
      const [file] = await Promise.all([page.waitForEvent('download',{timeout:30000}),page.locator('#'+type).click()]);
      const name = file.suggestedFilename();
      assert.equal(name,'YoloHelper-'+expected.version.slice(1)+'-win-x64'+(type==='setup'?'-setup.exe':'.zip'));
      assert(file.url().startsWith(host+'/get/'),file.url());
      if(type==='setup' && live!=='True'){
        assert(!passedLast);
        releaseLast();
      }
      const local = await file.path();
      assert.equal(hash(local),expected.assets[name].sha256);
      assert.equal(fs.statSync(local).size,expected.assets[name].size);
      await file.delete();
      console.log('Browser verified',name,expected.assets[name].sha256);
    }
    if (live !== 'True') {
      scenario='corrupt';
      await page.click('#setup');
      await page.waitForFunction(()=>document.querySelector('#status').textContent.includes('失败'),null,{timeout:10000});
      saves=0;
      scenario='retry';
    }
    await save('setup');
    if (live !== 'True') {assert.equal(broken,2);assert(passedLast);}
    await page.locator('#language').click();
    await page.emulateMedia({colorScheme:'dark'});
    await page.setViewportSize({width:365,height:820});
    await page.waitForSelector('html[data-mode="dark"]');
    await page.locator('#menu').click();
    assert(await page.locator('#nav').isVisible());
    await page.keyboard.press('Escape');
    assert(await page.locator('#nav').isHidden());
    assert.match(await page.locator('#screenshot').getAttribute('src'),/label-en[.]webp/);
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
      assert(await page.locator('#fallback').isVisible());
      assert(await page.locator('#trust').isHidden());
    }
    assert.equal(saves,2);
    assert.deepEqual(errors,[]);
    console.log('PASS Edge browser tests, live='+live);
  } finally { server?.closeAllConnections(); server?.close(); await browser.close(); }
})().catch(e=>{ console.error(e);process.exitCode=1; });
