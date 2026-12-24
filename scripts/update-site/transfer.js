// Generated from the verified release payload. Never intercept pages or updater requests.
const files = __DOWNLOAD_FILES__;
const partSize = 8388608;
self.addEventListener('install',event=>event.waitUntil(self.skipWaiting()));
self.addEventListener('fetch',event=>{
  const url=new URL(event.request.url);
  const name=url.pathname.slice(5);
  if (url.origin!==self.location.origin || !url.pathname.startsWith('/get/') ||
      !Object.hasOwn(files,name) || event.request.method!=='GET') return;
  const file=files[name], id=url.searchParams.get('id');
  const abort=new AbortController();
  let index=0, finished=false, settle;
  event.waitUntil(new Promise(resolve=>{settle=resolve}));
  async function finish(kind){
    if (finished) return;
    finished=true;
    abort.abort();
    try {
      const windows=await self.clients.matchAll({type:'window',includeUncontrolled:true});
      for (const page of windows) if (new URL(page.url).origin===self.location.origin) page.postMessage({id,kind});
    } finally { settle(); }
  }
  async function block(i){
    const suffix=file.parts.length===1?'':'.part'+String(i).padStart(3,'0');
    const size=Math.min(partSize,file.size-i*partSize);
    for(let attempt=0;;attempt++){
      const ctrl=new AbortController(), stop=()=>ctrl.abort();
      abort.signal.addEventListener('abort',stop);
      const timer=setTimeout(stop,90000);
      try {
        if(abort.signal.aborted) throw Error('cancel');
        const res=await fetch('/releases/__RELEASE_TAG__/'+name+suffix,
          {credentials:'omit',redirect:'error',cache:'no-store',signal:ctrl.signal});
        if(res.status!==200 || Number(res.headers.get('content-length'))>size) throw Error('size');
        const bytes=new Uint8Array(await res.arrayBuffer());
        if(bytes.length!==size) throw Error('truncated');
        const hash=await crypto.subtle.digest('SHA-256',bytes);
        if(Array.from(new Uint8Array(hash),b=>b.toString(16).padStart(2,'0')).join('')!==file.parts[i]) throw Error('checksum');
        return bytes;
      } catch(err) { if(attempt || abort.signal.aborted) throw err; }
      finally {clearTimeout(timer);abort.signal.removeEventListener('abort',stop);}
    }
  }
  const pending=[];
  const stream=new ReadableStream({
    async pull(controller){
      try {
        while(index+pending.length<file.parts.length && pending.length<3)
          pending.push(block(index+pending.length).catch(()=>null));
        const data=await pending[0];
        if(finished) return;
        if(!data) throw Error('invalid block');
        pending.shift();
        controller.enqueue(data);
        if(++index===file.parts.length){controller.close();await finish('verified');}
      } catch(e){if(!finished){controller.error(e);await finish('failed');}}
    },
    cancel(){return finish('cancelled');}
  });
  event.respondWith(new Response(stream,{headers:{
    'Content-Type':'application/octet-stream','Content-Length':String(file.size),
    'Content-Disposition':'attachment; filename="'+name+'"',
    'Cache-Control':'no-store','X-Content-Type-Options':'nosniff','Accept-Ranges':'none'
  }}));
});
