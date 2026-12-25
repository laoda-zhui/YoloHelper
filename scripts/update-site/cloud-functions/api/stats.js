// EdgeOne Makers Cloud Function. The publisher substitutes values from the verified feed.
import { getStore } from '@edgeone/pages-blob';
import { createHash, createHmac, randomBytes, timingSafeEqual } from 'node:crypto';

const origin = 'https://update.huchengrui.me';
const build = '__STATS_REVISION__';
const release = { version: '__RELEASE_TAG__', installer: Number('__SETUP_SIZE__'), portable: Number('__ZIP_SIZE__') };
const cookie = '__Host-yh-stats';
const sessionAge = 8 * 3600;
const dayMs = 86400000;
const privateWrite = { cacheControl: 'private, no-store' };
const strong = { consistency: 'strong' };
const kinds = ['view', 'start', 'verified', 'failed', 'cancelled'];
const products = ['installer', 'portable'];
const versionPattern = /^v\d{1,5}\.\d{1,5}\.\d{1,5}$/;
const idPattern = /^[0-9a-f]{32}$/;
const json = (body, status = 200, extra = {}) => Response.json(body, {
  status, headers: {
    'Cache-Control': 'private, no-store, max-age=0', 'X-Content-Type-Options': 'nosniff',
    'X-Robots-Tag': 'noindex, nofollow', 'Vary': 'Cookie, Origin', ...extra
  }
});
const error = (code, status = 400) => json({ error: code }, status);
const chinaTime = ms => new Date(ms + 8 * 3600000).toISOString();
const shiftDay = (day, n) => new Date(Date.parse(day) + n * dayMs).toISOString().slice(0, 10);
const validDate = s => typeof s === 'string' && /^20\d\d-\d\d-\d\d$/.test(s) &&
  Number.isFinite(Date.parse(s)) && shiftDay(s, 0) === s;

function sessionCookie(token) {
  return { 'Set-Cookie': cookie + '=' + token + '; Path=/; HttpOnly; Secure; SameSite=Strict; Max-Age=' + (token ? sessionAge : 0) };
}

async function readBody(request) {
  if (!/^application\/json(?:\s*;|$)/i.test(request.headers.get('content-type') || '') ||
      Number(request.headers.get('content-length')) > 1024) return null;
  try {
    // EdgeOne buffers uploads and replaces Request.body with a parsed legacy
    // getter. text() still returns the original payload on EdgeOne and Node.
    const text = await request.text();
    if (Buffer.byteLength(text) > 1024) return null;
    const body = JSON.parse(text);
    return body && typeof body === 'object' && !Array.isArray(body) ? body : null;
  } catch { return null; }
}

// Immutable keys avoid lost increments under concurrency. One list operation reads
// up to 1,000 events, without a separate GET per visitor or returning IDs to the UI.
function eventKey(body, now, mac, current) {
  const { id, visitor, kind, product, version } = body;
  if (![id, visitor].every(x => typeof x === 'string' && idPattern.test(x)) ||
      !kinds.includes(kind) ||
      (kind === 'view' ? product !== '' : !products.includes(product)) ||
      version !== current.version) return null;
  const at = chinaTime(now);
  const who = mac('visitor/' + visitor).slice(0, 24);
  const event = mac('event/' + visitor + '/' + id).slice(0, 24);
  const bytes = kind === 'verified' ? current[product] : 0;
  return at.slice(0, 10) + '/' + [at.slice(11, 13), kind, who, event, version, product || 'page', bytes].join('_');
}

function updateKey(body, now, mac, current) {
  const { id, version } = body;
  if (Object.keys(body).length !== 3 || typeof id !== 'string' || !idPattern.test(id) ||
      version !== current.version) return null;
  const at = chinaTime(now);
  const event = mac('updated/' + version + '/' + id).slice(0, 24);
  return at.slice(0, 10) + '/' + [at.slice(11, 13), 'updated', '-', event, version, 'desktop', 0].join('_');
}

function group() {
  const visitors = new Set(), downloaders = new Set(), starters = new Set();
  const totals = { updated: 0, view: 0, start: 0, verified: 0, failed: 0, cancelled: 0, bytes: 0 };
  return {
    add(kind, who, bytes) {
      totals[kind]++;
      if (kind === 'updated') return;
      visitors.add(who);
      if (kind === 'start') starters.add(who);
      if (kind === 'verified') { downloaders.add(who); totals.bytes += bytes; }
    },
    result() { return { ...totals, starters: starters.size, visitors: visitors.size, downloaders: downloaders.size }; }
  };
}

function getGroup(groups, key) {
  if (!groups.has(key)) groups.set(key, group());
  return groups.get(key);
}
const rows = groups => Array.from(groups, ([key, value]) => ({ key, ...value.result() }));

async function report(store, params, now, since, root = 'events/') {
  const { from, to, version = '' } = params;
  const stamp = chinaTime(now);
  if (!validDate(from) || !validDate(to) || from > to || to > stamp.slice(0, 10) ||
      to > shiftDay(from, 89) || typeof version !== 'string' || (version && !versionPattern.test(version))) return null;
  const hourly = from === to;
  const total = group(), byTime = new Map(), byVersion = new Map(), byProduct = new Map();
  const updatesByTime = new Map();
  const versions = new Set(), seen = new Set(), prefixes = new Set();
  for (const product of products) getGroup(byProduct, product);
  for (let day = from; day <= to; day = shiftDay(day, 1)) {
    if (!hourly) getGroup(byTime, day);
    if (since && day < since.slice(0, 10)) continue;
    // Small ranges avoid listing a busy whole month. Longer ones use at most four monthly prefixes.
    prefixes.add(root + (to <= shiftDay(from, 2) ? day + '/' : day.slice(0, 7) + '-'));
  }
  if (hourly) for (let i = 0; i < 24; i++) getGroup(byTime, String(i).padStart(2, '0') + ':00');
  let pages = 0;
  async function list(prefix) {
    let cursor;
    do {
      if (++pages > 64) throw new RangeError('volume');
      const batch = await store.list({ ...strong, prefix, cursor, paginate: false });
      for (const entry of batch.blobs) {
        if (!entry.key.startsWith(prefix)) continue;
        const [day, tail] = entry.key.slice(root.length).split('/');
        if (day < from || day > to || !tail) continue;
        // Ignore the obsolete penultimate field in legacy eight-field records.
        const parts = tail.split('_');
        if (parts.length !== 7 && parts.length !== 8) continue;
        const [hour, kind, who, id, tag, product] = parts;
        const size = parts[parts.length - 1];
        const desktop = kind === 'updated';
        if ((!desktop && !kinds.includes(kind)) || !versionPattern.test(tag) ||
            !/^(?:[01]\d|2[0-3])$/.test(hour) || !/^\d{1,9}$/.test(size) ||
            (desktop ? product !== 'desktop' : kind === 'view' ? product !== 'page' : !products.includes(product))) continue;
        versions.add(tag);
        if (version && version !== tag) continue;
        const unique = kind + '/' + id;
        if (seen.has(unique)) continue;
        seen.add(unique);
        const time = hourly ? hour + ':00' : day;
        const bucket = byTime.get(time);
        if (!bucket) continue;
        if (desktop) {
          if (!updatesByTime.has(time)) updatesByTime.set(time, {});
          const counts = updatesByTime.get(time);
          counts[tag] = (counts[tag] || 0) + 1;
        }
        const groups = [total, bucket, getGroup(byVersion, tag)];
        if (!desktop && kind !== 'view') groups.push(byProduct.get(product));
        for (const item of groups) item.add(kind, who, Number(size));
      }
      if (batch.cursor && cursor === batch.cursor) throw new Error('invalid paging');
      cursor = batch.cursor;
    } while (cursor);
  }
  await Promise.all(Array.from(prefixes, list));
  return {
    from, to, version, hourly, since, generated: stamp.slice(0, 19), total: total.result(),
    timeline: rows(byTime).map(row => ({ ...row, updates: updatesByTime.get(row.key) || {} })),
    products: rows(byProduct),
    releases: rows(byVersion).sort((a,b) => b.key.localeCompare(a.key, 'en', { numeric: true })),
    versions: Array.from(versions).sort((a,b) => b.localeCompare(a, 'en', { numeric: true }))
  };
}

// Exercise writes and the production aggregation path in a disposable namespace.
async function checkStorage(store, now, mac, current) {
  const root = 'checks/' + randomBytes(12).toString('hex') + '/';
  const sample = { visitor: randomBytes(16).toString('hex'), id: randomBytes(16).toString('hex'),
    product: 'installer', version: current.version, kind: 'verified' };
  const day = chinaTime(now).slice(0, 10);
  const keys = [
    { ...sample, kind: 'view', product: '', id: randomBytes(16).toString('hex') },
    { ...sample, kind: 'start' },
    sample
  ].map(event => root + eventKey(event, now, mac, current));
  keys.push(root + updateKey({ op: 'updated', version: current.version, id: sample.id }, now, mac, current));
  const written = [];
  try {
    for (const key of keys) {
      await store.set(key, '1', privateWrite);
      written.push(key);
    }
    const data = await report(store, { from: day, to: day }, now, day, root);
    const t = data.total;
    if (t.visitors !== 1 || t.view !== 1 || t.start !== 1 || t.downloaders !== 1 || t.verified !== 1 ||
        t.updated !== 1 || t.bytes !== current.installer) throw new Error('storage check');
  } finally { await Promise.all(written.map(key => store.delete(key))); }
}

// The route below is also exercised with an injected clock and isolated storage in QA.
export function createHandler(openStore, getDigest, current, clock = Date.now) {
  let enabledSince;
  return async function handle({ request }) {
    try {
      const now = clock(), day = chinaTime(now).slice(0, 10);
      const digest = getDigest();
      const configured = /^[a-f0-9]{64}$/.test(digest || '');
      if (request.method === 'GET') return json({ build, version: current.version, day, configured });
      if (request.method !== 'POST') return error('method', 405);
      // A Cloud Function can see a provider URL instead of the external domain.
      // Verify the browser origin and a non-simple header. Never enable CORS here.
      const from = request.headers.get('origin'), site = request.headers.get('sec-fetch-site');
      if ((from !== null && from !== origin) || (site && site !== 'same-origin') ||
          request.headers.get('x-yh-stats') !== '1') return error('origin', 403);
      const body = await readBody(request);
      if (!body) return error('input');
      if (!configured) return error('setup', 503);
      const mac = text => createHmac('sha256', digest).update(text).digest('hex');
      const token = (request.headers.get('cookie') || '').split(/;\s*/).find(s => s.startsWith(cookie + '='))?.slice(cookie.length + 1);
      const session = /^[a-f0-9]{64}$/.test(token || '') ? 'sessions/' + mac('session/' + token) : null;
      const desktop = body.op === 'updated';
      if (desktop || body.op === 'event') {
        if (session || request.headers.get('dnt') === '1' || request.headers.get('sec-gpc') === '1' ||
            (!desktop && /bot\b|crawler|spider|headless|lighthouse|yolohelper\//i.test(request.headers.get('user-agent') || '')))
          return new Response(null, { status: 204 });
        if (desktop && body.version !== current.version) return error('version', 409);
        const key = (desktop ? updateKey : eventKey)(body, now, mac, current);
        if (!key) return error('input');
        const store = openStore();
        enabledSince ||= await store.get('config/since', strong);
        if (!enabledSince) return error('paused', 503);
        await store.set('events/' + key, '1', privateWrite);
        return new Response(null, { status: 204, headers: { 'Cache-Control': 'no-store' } });
      }
      if (!session && !['login','logout'].includes(body.op)) return error('login', 401);
      if (body.op === 'login') {
        const secret = typeof body.key === 'string' ? body.key : '';
        const hash = createHash('sha256').update(secret).digest();
        if (!timingSafeEqual(hash, Buffer.from(digest, 'hex'))) return error('login', 401);
        const id = randomBytes(32).toString('hex');
        await openStore().set('sessions/' + mac('session/' + id), String(now + sessionAge * 1000), privateWrite);
        return json({ day }, 200, sessionCookie(id));
      }
      if (body.op === 'logout') {
        if (session) await openStore().delete(session);
        return json({ ok: true }, 200, sessionCookie(''));
      }
      const store = openStore();
      const expires = Number(await store.get(session, strong));
      if (!Number.isFinite(expires) || expires <= now) {
        if (expires > 0) await store.delete(session);
        return json({ error: 'login' }, 401, sessionCookie(''));
      }
      if (body.op === 'check' || body.op === 'activate') {
        await checkStorage(store, now, mac, current);
        enabledSince = await store.get('config/since', strong);
        if (body.op === 'activate' && !enabledSince) {
          const value = chinaTime(now).slice(0, 19);
          await store.set('config/since', value, privateWrite);
          enabledSince = await store.get('config/since', strong);
          if (!enabledSince) throw new Error('setup');
        }
        return json({ ok: true, since: enabledSince });
      }
      if (body.op !== 'report') return error('input');
      enabledSince ||= await store.get('config/since', strong);
      const result = await report(store, body, now, enabledSince);
      return result ? json({ ...result, validForMs: Math.max(0,expires - clock()) }) : error('range');
    } catch (e) {
      if (e instanceof RangeError && e.message === 'volume') return error('volume', 422);
      if (e?.code === 'QUOTA_EXCEEDED') return error('quota', 503);
      if (e?.code === 'MISSING_ENVIRONMENT') return error('store_config', 503);
      if (e?.name === 'PagesBlobError') return error('storage', 503);
      if (e?.code === 'RATE_LIMITED') return error('busy', 429);
      return error('unavailable', 503);
    }
  };
}

export const onRequest = createHandler(
  () => getStore('yolohelper-stats-v1'),
  () => process.env.YH_STATS_ADMIN_SHA256,
  release
);
