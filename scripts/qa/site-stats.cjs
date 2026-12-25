// No live writes. The deployed code handles browser requests against a disposable Blob adapter.
const { chromium } = require('playwright-core');
const { createHash, randomBytes } = require('node:crypto');
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { pathToFileURL } = require('node:url');
const [site,shots] = process.argv.slice(2);
const host = 'https://update.huchengrui.me';
const file = name => path.join(site, name);
const id = () => randomBytes(16).toString('hex');
const key = id() + id();
const digest = createHash('sha256').update(key).digest('hex');
const meta = JSON.parse(Buffer.from(JSON.parse(fs.readFileSync(file('YoloHelper-stable.json'))).payload,'base64'));
const released = { version:meta.version, installer:meta.setup.size, portable:meta.size };
const event = (kind = 'view', visitor = id(), product = 'installer') =>
  ({ op:'event',id:id(),visitor,kind,version:released.version,product:kind === 'view' ? '' : product });
const record = (day,last = day) => ({op:'report',from:day,to:last});
let now, handler, cookie, writes = 0, lastError;
const entries = new Map();
const store = {
  set:async (name,value) => { writes++; entries.set(name,value); },
  get:async name => entries.get(name) ?? null,
  delete:async name => entries.delete(name),
  list:async ({prefix,cursor=0,consistency,paginate}) => {
    assert.equal(consistency,'strong');
    assert.equal(paginate,false);
    const keys = [...entries.keys()].filter(k => k.startsWith(prefix)).sort();
    const end = cursor + 200;
    return {blobs:keys.slice(cursor,end).map(key => ({key})),cursor:keys.length > end ? end : undefined};
  }
};
function call(body, headers = {}) {
  const request = new Request(host+'/api/stats',{method:'POST',
    headers:{origin:host,'content-type':'application/json','x-yh-stats':'1',...headers},body:JSON.stringify(body)});
  // Match EdgeOne's Cloud Function legacy getter; .text() still sees the raw bytes.
  Object.defineProperty(request,'body',{get:()=>body});
  return handler({request});
}
async function admin(body) {
  const response = await call(body,{cookie});
  assert.equal(response.status,200,body.op);
  const data = await response.json();
  assert(!JSON.stringify(data).includes(key));
  return data;
}
async function signIn() {
  const resp = await call({op:'login',key});
  assert.equal(resp.status,200);
  const header = resp.headers.get('set-cookie');
  assert.match(header,/HttpOnly; Secure; SameSite=Strict/);
  cookie = header.split(';')[0];
}
async function apiChecks(createHandler) {
  const create = (binding,release=released) => createHandler(() => binding, () => digest, release, () => now);
  handler = create(store);
  now = Date.parse('2026-11-30T15:59:42Z');
  const day = '2026-11-30', next = '2026-12-01';
  assert.equal((await call(record(day))).status,401);
  assert.equal((await call({op:'login',key:id()})).status,401);
  assert.equal((await call(event(),{origin:'https://example.org'})).status,403);
  assert.equal((await call(event(),{'x-yh-stats':''})).status,403);
  assert.equal((await call(event(),{'sec-fetch-site':'cross-site'})).status,403);
  const viaEdge = await handler({request:new Request('https://internal.invalid/api/stats',{method:'POST',
    headers:{origin:host,'sec-fetch-site':'same-origin','content-type':'application/json','x-yh-stats':'1'},
    body:JSON.stringify(record(day))})});
  assert.equal(viaEdge.status,401);
  assert.equal((await call(event())).status,503);
  assert.equal((await call({...event(),version:'unknown'})).status,400);
  assert.equal((await call({...event(),kind:'imaginary'})).status,400);
  assert.equal((await call({...event(),visitor:'x'.repeat(2000)})).status,400);
  assert.equal((await call(event(),{'content-type':'text/plain'})).status,400);
  assert.equal(writes,0);
  await signIn();
  assert((await admin({op:'activate'})).since.startsWith(day));
  assert.equal([...entries.keys()].filter(k=>k.startsWith('checks/')).length,0);
  for (const args of [record('2026-02-29'),record('2026-03-01',day),record(next),record(day,'2026-11-10')])
    assert.equal((await call(args,{cookie})).status,400);
  for (const headers of [{cookie},{dnt:'1'},{'sec-gpc':'1'},{'user-agent':'HeadlessChrome'}])
    assert.equal((await call(event(),headers)).status,204);
  assert.equal((await admin(record(day))).total.visitors,0);
  const update = {op:'updated',id:id(),version:released.version};
  const desktop = {'user-agent':'YoloHelper/1.36.17'};
  assert.equal((await call({...update,version:'v0.1.2'},desktop)).status,409);
  assert.equal((await call({...update,visitor:id()},desktop)).status,400);
  assert.equal((await call({...update,id:'bad'},desktop)).status,400);
  assert.equal((await call({...event(),kind:'updated'})).status,400);
  await call(update,{dnt:'1'});
  assert.equal((await admin(record(day))).total.updated,0);
  const resultsDesktop = await Promise.all(Array.from({length:64},()=>call(update,desktop)));
  assert(resultsDesktop.every(r=>r.status===204));
  const isolated = await admin(record(day));
  assert.equal(isolated.total.updated,1);
  assert.equal(isolated.total.visitors,0);
  assert.equal(isolated.total.bytes,0);
  assert.equal(isolated.releases[0].updated,1);
  assert.equal(isolated.timeline[23].updated,1);
  assert.deepEqual(isolated.timeline[23].updates,{[released.version]:1});
  assert.deepEqual(isolated.timeline[0].updates,{});
  assert(![...entries.keys()].some(k=>k.includes(update.id)));
  assert.equal((await admin({...record(day),version:'v0.1.2'})).total.updated,0);
  const visitor = id();
  const first = event('view',visitor);
  await Promise.all(Array.from({length:24},()=>call(first)));
  const second = event('verified',visitor,'portable');
  await call({...second,kind:'start'});
  await call({...second,bytes:1});
  const original = await admin(record(day));
  assert.equal(original.timeline.length,24);
  assert.equal(original.timeline[23].view,1);
  assert.equal(original.total.starters,1);
  const savedKey=[...entries.keys()].find(k=>k.startsWith('events/') && k.includes('_view_'));
  assert.equal(savedKey.split('_').length,7);
  entries.delete(savedKey);
  entries.set(savedKey.replace('_page_','_page_github_'),'1');
  const legacy=await admin(record(day));
  assert.equal(legacy.total.view,1);
  assert(!JSON.stringify(legacy).includes('github'));
  assert.equal(original.total.bytes,released.portable);
  assert.equal(original.total.start,1);
  assert(!JSON.stringify(original).includes(visitor));
  assert(![...entries.keys()].join().includes(visitor));
  now += 3600000;
  await call(event('verified',visitor,'installer'));
  await call(event('cancelled',visitor,'installer'));
  await call(event('failed',id(),'portable'));
  const across = await admin(record(day,next));
  assert.equal(across.total.downloaders,1);
  assert.equal(across.total.visitors,2);
  assert.equal(across.total.bytes,released.installer+released.portable);
  assert.equal(across.total.cancelled,1);
  assert.equal(across.total.failed,1);
  assert.equal(across.timeline.length,2);
  assert(!('sources' in across) && !('source' in across));
  assert.equal((await admin({...record(day,next),version:'v0.1.2'})).total.visitors,0);
  // 4,096 events across 32 parallel batches, including multiple pages of object keys.
  const visitors = Array.from({length:128},id);
  for (let i=0;i<32;i++) {
    const results = await Promise.all(visitors.map(v=>call(event('view',v))));
    assert(results.every(r=>r.status===204));
  }
  const stressed = await admin(record(next));
  assert.equal(stressed.total.view,4096);
  assert.equal(stressed.total.visitors,130);
  assert.equal(stressed.timeline[0].view,4096);
  await admin({op:'logout'});
  assert.equal((await call(record(next),{cookie})).status,401);
  await signIn();
  now += 9*3600000;
  assert.equal((await call(record(next),{cookie})).status,401);
  handler = create({...store,set:async()=>{throw Object.assign(Error('diagnostic'),{code:'QUOTA_EXCEEDED'});}});
  const unavailable = await call(event());
  assert.equal(unavailable.status,503);
  assert.deepEqual(await unavailable.json(),{error:'quota'});
  console.log('PASS concurrent events, paging, range, China midnight, de-duplication, logout/expiry, privacy and quota errors');
  // Populate isolated, deterministic samples for visual and interaction checks.
  entries.clear();
  handler = create(store);
  const old = { ...released,version:'v1.0.0' };
  now = Date.parse('2026-11-23T00:00:00+08:00');
  await signIn();
  await admin({op:'activate'});
  const end = Date.parse('2026-12-16T19:30:00+08:00');
  for (let i=0;i<23;i++) {
    const version = i<13 ? old.version : released.version;
    handler = create(store,i<13 ? old : released);
    for (let j=0;j<18;j++) {
      now = end - (22-i)*86400000 - (17-j)*3600000;
      for (let k=0; k<1+(i+j)%3; k++) await call({op:'updated',id:id(),version});
      const n = 1 + (i + 3*j + j*j) % 12;
      for (let k=0;k<n;k++) {
        const v = event('view',visitors[(i*13+j*9+k)%visitors.length],'');
        v.version = version;
        await call(v);
        if (!(k%4)) await call({...v,id:id()});
        if (!(k%3)) {
          const d = {...v,id:id(),product:k%2?'portable':'installer'};
          await call({...d,kind:'start'});
          await call({...d,kind:j===13?'cancelled':j===10?'failed':'verified'});
        }
      }
    }
  }
  now = end;
}

async function browserChecks() {
  const browser = await chromium.launch({channel:'msedge',headless:true});
  try {
    const ctx = await browser.newContext({locale:'zh-CN',viewport:{width:1380,height:940},colorScheme:'light',acceptDownloads:true,
      userAgent:'YH-Local-Browser-Fixture'});
    const page = await ctx.newPage();
    page.setDefaultTimeout(9000);
    const errors = [],events = [];
    page.on('pageerror',e=>errors.push(String(e)));
    let lastEventStatus, corrupt=false, resumeTransfer;
    const held = new Promise(resolve=>{resumeTransfer=resolve;});
    await ctx.route('**/*',async route=>{
      if (new URL(route.request().url()).origin !== host) return route.abort();
      const request = route.request(),name = new URL(request.url()).pathname;
      if(name==='/api/stats') {
        const body=request.postDataJSON();
        if(body?.op==='event') {
          events.push(body);

        }
        const headers=await request.allHeaders();
        const response = await handler({request:new Request(request.url(),{method:request.method(),headers,body:request.postData()||undefined})});
        if(body?.op==='event') lastEventStatus=response.status;
        if(response.status>=400) lastError=[body?.op,response.status,await response.clone().text()];
        return route.fulfill({status:response.status,headers:Object.fromEntries(response.headers),body:Buffer.from(await response.arrayBuffer())});
      }
      const src=file(name.endsWith('/') ? name+'index.html' : name);
      if(name.includes('-setup.exe.part')){
        if(!corrupt){await held;return route.abort('aborted').catch(()=>{});}
        if(name.endsWith('.part000'))return route.fulfill({body:Buffer.from('broken')});
      }
      if(!fs.existsSync(src)) return route.fulfill({status:404});
      const headers={};
      if(name==='/admin/') headers['content-security-policy']=JSON.parse(fs.readFileSync(file('edgeone.json'))).headers
        .find(r=>r.source==='/admin/*').headers.find(h=>h.key==='Content-Security-Policy').value;
      return route.fulfill({path:src,headers});
    });
    const shot=async name=>{ if(shots) await page.screenshot({path:path.join(shots,name+'.png'),fullPage:true}); };
    const fit=async(width,height=900)=>{
      await page.setViewportSize({width,height});
      await page.evaluate(()=>document.fonts.ready);
      assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth),width,'overflow at '+width);
    };
    const ready=async()=>page.waitForSelector('#app[aria-busy=false] #results:visible');
    await page.goto(host+'/admin/');
    await page.waitForSelector('#key:visible');
    assert.deepEqual(await page.evaluate(() => [...document.querySelectorAll('[id]')].map(e=>e.id).filter((x,i,all)=>all.indexOf(x)!==i)),[]);
    await shot('login');
    for(const width of [320,365,768,1330]) await fit(width);
    await page.fill('#key','wrong');
    await page.click('#enter');
    await page.waitForSelector('#login-error:visible');
    assert(await page.isHidden('#app'));
    await page.fill('#key',key);
    await page.press('#key','Enter');
    await ready();
    assert.equal(await page.locator('.metric').count(),4);
    assert.equal(await page.locator('#times tbody tr').count(),20);
    await page.hover('#plot');
    assert(await page.isVisible('#tip'));
    await page.locator('#plot').press('ArrowRight');
    await page.locator('#plot').press('Escape');
    assert(await page.isHidden('#tip'));
    await page.locator('#plot').blur();
    await page.mouse.move(0,0);
    await shot('overview');
    assert(!await page.isVisible('#distribution'));
    assert(!/热更新/.test(await page.textContent('#times')));
    await page.click('[data-section="updates"]');
    assert(!await page.isVisible('#overview'));
    assert(!await page.isVisible('#download-detail'));
    assert.equal(await page.textContent('.release:first-child strong'),'36');
    assert.match(await page.textContent('#legend'),/热更新完成/);
    assert(await page.locator('#chart circle').count()>0);
    await page.click('[data-preset="30"]');
    await ready();
    assert.equal(await page.locator('#times tbody tr').count(),30);
    assert.equal(await page.locator('#times .missing').count(),6);
    assert(await page.isVisible('#coverage'));
    assert.equal(await page.locator('.release').count(),3);
    assert.equal(await page.textContent('.release:first-child strong'),'828');
    assert.equal(await page.locator('#times th').count(),4);
    assert.equal(await page.locator('#chart polyline').count(),2);
    assert.match(await page.textContent('#legend'),/v1.0.0/);
    assert.equal(await page.locator('#times tbody tr:first-child td:last-child').textContent(),'0');
    await shot('updates');
    await page.click('[data-target="v1.0.0"]');
    assert.equal(await page.inputValue('#target'),'v1.0.0');
    assert.equal(await page.locator('#times th').count(),2);
    assert.equal(await page.textContent('#times th:last-child'),'v1.0.0');
    const [updatesCsv]=await Promise.all([page.waitForEvent('download'),page.click('#export')]);
    const updated=fs.readFileSync(await updatesCsv.path(),'utf8');
    assert(updated.includes('"v1.0.0","468","56.5%"') && !updated.includes(released.version));
    await updatesCsv.delete();
    await page.click('[data-preset="today"]');
    await ready();
    assert.equal(await page.inputValue('#target'),'v1.0.0');
    assert(await page.isVisible('#no-trend'));
    await page.selectOption('#target','');
    assert(!await page.isVisible('#no-trend'));
    await page.click('[data-preset="30"]');
    await ready();
    await page.click('#theme');
    await shot('updates-dark');
    for(const width of [1024,875,820,680,480,390,365,320]) {
      await fit(width);
      if(width===390) await shot('updates-mobile');
    }
    await fit(1320);
    await page.click('#theme');
    await page.click('[data-section="web"]');
    await page.click('[data-split="releases"]');
    assert.equal(await page.locator('#files tbody tr').count(),2);
    await page.click('[data-mode="traffic"]');
    assert.match(await page.textContent('#legend'),/已校验流量/);
    await page.click('#theme');
    await shot('trend-dark');
    for(const width of [1024,875,820,680,480,390,365,320]) {
      await fit(width);
      if(width===390) await shot('mobile');
    }
    await fit(1320);
    await page.selectOption('#version','v1.0.0');
    await ready();
    assert.equal(await page.locator('#files tbody tr').count(),1);
    assert.equal(await page.locator('#source,#channels').count(),0);
    const [download]=await Promise.all([page.waitForEvent('download'),page.click('#export')]);
    const csv=fs.readFileSync(await download.path(),'utf8');
    assert(csv.startsWith('\ufeff'));
    assert(!csv.includes('来源') && csv.includes('v1.0.0') && !csv.includes(released.version));
    assert(csv.includes('未采集') && csv.includes('2026-11-23 00:00:00'));
    assert(csv.includes('热更新完成'));
    assert(!csv.includes(key));
    await download.delete();
    await page.click('[data-day="2026-12-01"]');
    await ready();
    assert.equal(await page.locator('#times tbody tr').count(),24);
    await page.fill('#from','2026-01-01');
    await page.click('#dates button');
    await page.waitForSelector('#error:visible');
    assert.match(await page.textContent('#error'),/90/);
    await page.click('[data-preset="yesterday"]');
    await ready();
    assert(await page.isVisible('#no-trend'));
    await shot('empty');
    await page.reload();
    await ready();
    await page.click('#notes summary');
    await page.click('#check');
    await page.waitForFunction(()=>document.querySelector('#checked').textContent.includes('读写和汇总正常'));
    const second = await ctx.newPage();
    await second.goto(host+'/admin/');
    await second.waitForSelector('#results:visible');
    await page.bringToFront();
    await page.click('#logout');
    await second.waitForSelector('#key:visible');
    await second.close();
    await page.waitForSelector('#key:visible');
    assert.equal((await ctx.cookies()).length,0);
    assert.equal(await page.textContent('#overview'),'');
    await page.reload();
    await page.waitForSelector('#key:visible');
    assert(await page.isHidden('#app'));
    // Verify public JS separately. Only this local, intercepted browser reports samples.
    await page.addInitScript(()=>Object.defineProperty(navigator,'webdriver',{value:false}));
    await page.goto(host+'/?utm_source=bilibili&ignored=private');
    await page.waitForSelector('#setup:enabled');
    assert.equal(events.length,1);
    assert.equal(lastEventStatus,204);
    assert(!('source' in events[0]));
    assert(!JSON.stringify(events[0]).includes('private'));
    await page.setViewportSize({width:390,height:844});
    await page.click('#setup');
    await page.waitForSelector('#progress:visible');
    try { await page.click('#cancel'); }
    finally { resumeTransfer(); }
    await page.waitForSelector('#zip:enabled');
    corrupt=true;
    await page.click('#setup');
    await page.waitForSelector('#zip:enabled');
    assert.match(await page.textContent('#status'),/失败/);
    const [zip]=await Promise.all([page.waitForEvent('download',{timeout:45000}),page.click('#zip')]);
    assert(zip.url().startsWith('blob:'));
    assert.equal(fs.statSync(await zip.path()).size,meta.size);
    await zip.delete();
    await page.waitForSelector('#progress',{state:'hidden'});
    for(let i=0;events.length<7 && i<50;i++) await page.waitForTimeout(50);
    assert.deepEqual(events.map(x=>x.kind),['view','start','cancelled','start','failed','start','verified']);
    assert(events.every(x=>!('source' in x)));
    await page.click('#privacy-link');
    await page.uncheck('#usage-choice');
    assert.equal(await page.evaluate(()=>localStorage.getItem('yh-stats-browser')),null);
    await page.reload();
    await page.waitForSelector('#setup:enabled');
    assert.equal(events.length,7);
    await page.evaluate(()=>localStorage.removeItem('yh-stats-off'));
    await page.addInitScript(()=>Object.defineProperty(navigator,'doNotTrack',{value:'1'}));
    await page.reload();
    await page.waitForSelector('#setup:enabled');
    await page.click('#privacy-link');
    assert(await page.isDisabled('#usage-choice'));
    assert(await page.isVisible('#privacy-signal'));
    assert.equal(events.length,7);
    assert.deepEqual(errors,[]);
    console.log('PASS Edge login, themes, responsive layouts, drill-through, privacy, failed analytics, download, CSV and logout');
  } finally { await browser.close(); }
}
(async()=>{
  const {createHandler}=await import(pathToFileURL(file('cloud-functions/api/stats.js')));
  await apiChecks(createHandler);
  await browserChecks();
})().catch(e=>{ console.error(e,lastError);process.exitCode=1; });
