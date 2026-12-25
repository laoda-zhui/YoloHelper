'use strict';
const $ = id => document.getElementById(id);
const root = document.documentElement;
const products = { installer:'安装包', portable:'便携版' };
const labels = { updated:'热更新完成', view:'浏览次数', visitors:'独立访客', start:'开始下载', verified:'校验通过',
  starters:'发起人数', downloaders:'校验人数', failed:'失败', cancelled:'取消', bytes:'已校验流量' };
const colors = { updated:'var(--blue)', view:'var(--blue)', visitors:'var(--accent)', starters:'var(--violet)', downloaders:'var(--violet)', bytes:'var(--accent)', verified:'var(--accent)' };
const num = n => n.toLocaleString('zh-CN');
const percent = (part, whole) => whole ? Number((part * 100 / whole).toFixed(1)) + '%' : '—';
const units = ['B','KiB','MiB','GiB','TiB'];
const bytes = (n, precision = 1) => {
  const power = Math.min(units.length - 1, Math.max(0, Math.floor(Math.log2(n || 1) / 10)));
  return Number((n / 1024 ** power).toFixed(precision)) + ' ' + units[power];
};
const icon = id => '<svg aria-hidden="true"><use href="#i-' + id + '"/></svg>';
const marker = (name, color) => '<span class="marker" style="--series:' + color + '">' + name + '</span>';
const shift = (d, n) => new Date(Date.parse(d) + 86400000 * n).toISOString().slice(0, 10);
const system = matchMedia('(prefers-color-scheme: dark)');
let updates = false;
const palette = ['var(--accent)','var(--blue)','var(--violet)'];
let versionColors = {};
let today, offset = 0, report, preset = 'today', mode = 'visits', split = 'products', seq = 0;
let plotInfo, hover = -1, lockTimer;
const tabs = typeof BroadcastChannel === 'function' ? new BroadcastChannel('yh-stats-admin') : null;
if (tabs) tabs.onmessage = event => { if (event.data === 'logout') signIn(); };
function setTheme(value) {
  root.dataset.mode = value || (system.matches ? 'dark' : 'light');
  const dark = root.dataset.mode === 'dark';
  $('theme').innerHTML = icon(dark ? 'sun' : 'moon');
  $('theme').title = dark ? '切换到浅色模式' : '切换到深色模式';
}
function loadTheme() {
  let value;
  try { value = localStorage.getItem('yh-theme'); } catch {}
  setTheme(value);
}
loadTheme();
system.addEventListener('change', loadTheme);
$('theme').onclick = () => {
  setTheme(root.dataset.mode === 'dark' ? 'light' : 'dark');
  try { localStorage.setItem('yh-theme', root.dataset.mode); } catch {}
};
function select(container, dataKey, value) {
  for (const button of $(container).querySelectorAll('button'))
    button.setAttribute('aria-pressed', String(button.dataset[dataKey] === value));
}
function options(id, values) {
  const elm = $(id), before = elm.value;
  elm.replaceChildren(elm.options[0]);
  for (const [key, name] of values) elm.add(new Option(name, key));
  elm.value = before;
  if (elm.selectedIndex < 0) elm.selectedIndex = 0;
}

function spark(key) {
  const items = report.timeline.filter(item => !future(item.key) && collected(item.key)).map(row => row[key]);
  const top = Math.max(...items);
  if (!top || items.length < 2 || String(report.total[key]).length > 6) return '';
  const points = items.map((n,i) => [+(i*100/(items.length-1)).toFixed(2), +(30-27*n/top).toFixed(2)].join(','));
  return '<svg class="spark" aria-hidden="true" viewBox="0 0 100 32" preserveAspectRatio="none">' +
    '<path d="M0,32 L' + points.join(' ') + ' L100,32Z" stroke="none" fill="var(--series)" opacity=".08"/>' +
    '<polyline points="' + points.join(' ') + '" vector-effect="non-scaling-stroke"/></svg>';
}

function cards() {
  const t = report.total;
  const values = [
    ['visitors','people','按浏览器去重'],
    ['view','eye','人均浏览 ' + (t.visitors ? (t.view / t.visitors).toFixed(1) + ' 次' : '—')],
    ['starters','user','发起率 ' + percent(t.starters, t.visitors)],
    ['verified','shield','开始下载 ' + num(t.start) + ' 次']
  ];
  $('overview').innerHTML = values.map(([key,symbol,note]) =>
    '<article class="metric" style="--series:' + colors[key] + '"><div class="metric-title">' + icon(symbol) + labels[key] +
    '</div><strong>' + (allMissing() ? '—' : num(t[key])) + '</strong><span>' + (allMissing() ? '未采集' : note) + '</span>' + spark(key) + '</article>').join('');
  const list = report.products;
  $('breakdown').innerHTML = allMissing() ? '<div class="empty">未采集</div>' : '<div class="volume">' + bytes(t.bytes) + '</div><p>已校验流量 · 按完整文件大小累计</p>' +
    '<div class="stack">' + list.map((x,i) => x.bytes ? '<i style="--series:' + (i ? 'var(--blue)' : 'var(--accent)') + ';flex:' + x.bytes + '"></i>' : '').join('') + '</div>' +
    list.map((x,i) => '<div class="data-row">' + marker(products[x.key], i ? 'var(--blue)' : 'var(--accent)') +
      '<div><strong>' + bytes(x.bytes) + '</strong><span class="sub">' + num(x.verified) + ' 次</span></div></div>').join('') +
    ['failed','cancelled'].map(key => '<div class="data-row"><span>' + (key === 'failed' ? '下载或校验失败' : '主动取消') + '</span><strong>' + num(t[key]) + ' 次</strong></div>').join('');

}

const fileKeys = ['start','starters','verified','downloaders','failed','cancelled','bytes'];
const webKeys = ['visitors','view',...fileKeys];
const allKeys = [...webKeys,'updated'];
const future = key => report.hourly && report.to === report.generated.slice(0,10) && key > report.generated.slice(11,16);
const collected = key => !!report.since && (report.hourly ? report.from + 'T' + key.slice(0,2) >= report.since.slice(0,13)
  : key >= report.since.slice(0,10));
const allMissing = () => !report.since || report.to < report.since.slice(0,10);
function table(caption, items, keys, time = false) {
  if (!items.length) return '<p class="empty">当前条件下暂无记录</p>';
  return '<table aria-label="' + caption + '明细"><thead><tr><th scope="col">' + caption + '</th>' +
    keys.map(key => '<th scope="col">' + (key === 'updated' ? '合计' : labels[key] || key) + '</th>').join('') + '</tr></thead><tbody>' +
    items.map(item => {
      let name = products[item.key] || item.key;
      if (time && !collected(item.key)) return '<tr><td>' + name + '</td><td class="missing" colspan="' + keys.length + '">未采集</td></tr>';
      if (time && !report.hourly) name = '<button data-day="' + item.key + '">' + name + '</button>';
      return '<tr><td>' + name + '</td>' + keys.map(key => '<td>' +
        (key === 'bytes' ? bytes(item[key]) : num(item[key] ?? 0)) + '</td>').join('') + '</tr>';
    }).join('') + '</tbody></table>';
}
function fileTable() {
  const items = split === 'products' ? report.products : report.releases.filter(row => row.visitors);
  $('files').innerHTML = table(split === 'products' ? '文件' : '版本', allMissing() ? [] : items, fileKeys);
}
function updateRows() {
  const target = $('target').value;
  return report.timeline.map(row => ({
    key: row.key,
    updated: target ? row.updates?.[target] || 0 : row.updated,
    ...row.updates
  }));
}
function updateVersions() {
  const selected = $('target').value;
  if (!selected) return report.releases.filter(row => row.updated);
  return [{ key:selected, updated:report.releases.find(row => row.key === selected)?.updated || 0 }];
}
function showUpdates() {
  const rows = report.releases.filter(row => row.updated);
  const previous = $('target').value;
  if (previous && !rows.some(row => row.key === previous)) rows.push({key:previous,updated:0});
  versionColors = Object.fromEntries(rows.map((row,i) => [row.key,palette[i % palette.length]]));
  options('target', rows.map(row => [row.key,row.key]));
  const target = $('target').value;
  const count = report.total.updated;
  const button = (tag, value) => {
    const share = percent(value,count);
    return '<button class="release" style="--series:' + (versionColors[tag] || 'var(--accent)') + '" data-target="' + tag + '" aria-pressed="' + (tag === target) + '">' +
      '<span>' + (tag || '全部版本') + '</span><strong>' + num(value) + '</strong>' +
      (tag ? '<span class="sub">' + share + '</span><i><b style="width:' + share + '"></b></i>' : '<span class="sub">次</span>') +
      '</button>';
  };
  $('versions').innerHTML = count ? button('', count) + rows.map(row => button(row.key,row.updated)).join('') :
    '<p class="empty">' + (allMissing() ? '未采集' : '所选时段暂无更新记录') + '</p>';
  $('update-scope').textContent = target || '全部版本';
}
function render() {
  if (!updates) {
    const versions = new Set([report.version, ...report.versions].filter(Boolean));
    options('version', Array.from(versions, v => [v,v]));
  }
  if (updates) showUpdates();
  else { cards(); fileTable(); }
  $('chart-title').textContent = updates ? '更新完成趋势' : report.hourly ? '分时趋势' : '每日趋势';
  $('table-title').textContent = report.hourly ? '时段明细' : '每日明细';
  $('drill').textContent = report.hourly ? report.from + ' · 北京时间' : report.from + ' 至 ' + report.to;
  const start = report.since?.replace('T',' ');
  $('coverage').hidden = !start || report.from > report.since.slice(0,10);
  $('coverage').textContent = start ? '采集始于 ' + start + '，此前的时段没有记录。' : '';
  $('no-trend').textContent = allMissing() ? '未采集' : '这段时间还没有数据';
  const timeline = updates ? updateRows() : report.timeline;
  const tags = updates ? updateVersions().map(row => row.key) : [];
  const keys = updates ? (tags.length === 1 ? tags : ['updated',...tags]) : webKeys;
  $('times').innerHTML = table(report.hourly ? '时间' : '日期', timeline.filter(row => !future(row.key)).reverse(), keys, true);
  $('times').scrollTop = 0;
  $('since').textContent = report.since ? '开始统计于 ' + report.since.replace('T',' ') + '（北京时间）' : '统计尚未启用';
  $('results').hidden = false;
  draw();
}

function draw() {
  closeTip();
  if (!report || $('results').hidden || $('app').hidden) return;
  const span = report.from === report.to ? report.to : report.from + ' — ' + report.to;
  const traffic = !updates && mode === 'traffic';
  const tags = updates ? updateVersions().map(row => row.key) : [];
  const compare = tags.length > 1 && tags.length <= palette.length;
  const keys = updates ? (compare ? tags : ['updated']) : traffic ? ['bytes'] : ['visitors','view','starters'];
  const series = updates ? { ...versionColors, updated:versionColors[tags[0]] || 'var(--accent)' } : colors;
  $('legend').innerHTML = keys.map(k => marker(labels[k] || k, series[k])).join('') + '<b>' + span + '</b>';
  const svg = $('chart'), data = updates ? updateRows() : report.timeline;
  if (compare) for (const row of data) for (const key of keys) row[key] ??= 0;
  const w = svg.clientWidth, h = svg.clientHeight;
  if (!w) return;
  const max = Math.max(...data.flatMap(item => keys.map(key => item[key])));
  const scale = max > 4 ? 10 ** Math.max(0, Math.floor(Math.log10(max / 4))) : 1;
  const delta = Math.max(1, Math.ceil(max / 4 / scale)) * scale;
  const left = traffic ? 65 : 39, right = 18, top = 14, bottom = h - 27;
  const step = (w - left - right) / (data.length-1);
  const x = i => Math.round((left + i * step) * 10) / 10;
  const y = n => Math.round((bottom - (bottom-top) * n / (4 * delta)) * 10) / 10;
  const tick = Math.max(1, Math.ceil(55 / step));
  svg.setAttribute('viewBox', '0 0 ' + w + ' ' + h);
  let html = '<defs><linearGradient id="fill" x1="0" x2="0" y1="0" y2="1"><stop stop-color="var(--accent)" stop-opacity=".15"/>' +
    '<stop offset="1" stop-color="var(--accent)" stop-opacity="0"/></linearGradient></defs>';
  for (let i = 0; i <= 4; i++) {
    const n = delta * i;
    const value = !max && i ? '' : traffic ? bytes(n) : n >= 10000 ? n / 10000 + '万' : num(n);
    html += '<path class="grid" d="M' + left + ' ' + y(n) + 'H' + (w-right) + '"/><text text-anchor="end" x="' +
      (left-9) + '" y="' + (y(n)+4) + '">' + value + '</text>';
  }
  data.forEach((item, i) => {
    if (i !== data.length-1 && (i % tick || data.length-1-i < tick)) return;
    html += '<text x="' + x(i) + '" y="' + (h-4) + '" text-anchor="middle">' +
      (report.hourly ? item.key : item.key.slice(5).replace('-','/')) + '</text>';
  });
  const active = data.filter(item => !future(item.key));
  const first = active.findIndex(item => collected(item.key));
  if (max) for (const key of keys) {
    if (!updates && !report.total[key]) continue;
    const points = active.slice(first).map((item,i) => x(first+i) + ',' + y(item[key]));
    if (!compare && key === keys[0]) html += '<path d="M' + x(first) + ',' + bottom + ' L' + points.join(' ') + ' L' + x(active.length-1) +
      ',' + bottom + ' Z" fill="url(#fill)"/>';
    html += '<polyline points="' + points.join(' ') + '" stroke="' + series[key] + '" stroke-width="2.3" fill="none"/>';
    for (let i = first; i < active.length; i++) {
      if (!active[i][key] || (points.length > 31 && i !== active.length - 1)) continue;
      html += '<circle cx="' + x(i) + '" cy="' + y(active[i][key]) + '" r="3.5" fill="' + series[key] + '" stroke="var(--panel)" stroke-width="1.5"/>';
    }
  }
  svg.innerHTML = html;
  $('no-trend').hidden = !!max;
  plotInfo = { active, left, step, x, keys, series, w };
}
function showTip(index) {
  if (!plotInfo || !report) return;
  const { active, x, keys, series, w } = plotInfo;
  hover = Math.max(0, Math.min(active.length-1,index));
  const item = active[hover];
  if (!item) return;
  const tip = $('tip');
  tip.innerHTML = '<b>' + (report.hourly ? report.to + ' ' : '') + item.key + '</b>' +
    (collected(item.key) ? keys.map(key => '<div class="data-row">' + marker(labels[key] || key, series[key]) +
      '<b>' + (key === 'bytes' ? bytes(item[key]) : num(item[key])) + '</b></div>').join('') : '<div>未采集</div>');
  tip.hidden = $('cursor').hidden = false;
  const pos = x(hover);
  $('cursor').style.left = pos + 'px';
  tip.style.left = Math.max(0, Math.min(w-tip.offsetWidth, pos > w/2 ? pos-tip.offsetWidth-10 : pos+10)) + 'px';
}
function closeTip() { $('tip').hidden = $('cursor').hidden = true; hover = -1; }
function point(event) {
  if (!plotInfo) return;
  const index = Math.round((event.clientX - $('plot').getBoundingClientRect().left - plotInfo.left) / plotInfo.step);
  if (index >= plotInfo.active.length) return closeTip();
  showTip(index);
}
$('plot').onpointermove = point;
$('plot').onpointerdown = point;
$('plot').onpointerleave = event => { if (event.pointerType !== 'touch') closeTip(); };
$('plot').onblur = closeTip;
$('plot').onkeydown = e => {
  if (e.key === 'Escape') closeTip();
  if (!['ArrowLeft','ArrowRight'].includes(e.key)) return;
  e.preventDefault();
  showTip(hover + (e.key === 'ArrowRight' ? 1 : -1));
};
new ResizeObserver(draw).observe($('plot'));
function setSection(isUpdates) {
  updates = isUpdates;
  select('sections','section',updates ? 'updates' : 'web');
  $('results').classList.toggle('updates',updates);
  for (const id of ['version','overview','outcomes','download-detail','mode']) $(id).hidden = updates;
  for (const id of ['target','target-label','distribution','update-scope']) $(id).hidden = !updates;
}
$('sections').onclick = event => {
  const tab = event.target.closest('[data-section]');
  if (!tab || updates === (tab.dataset.section === 'updates')) return;
  setSection(tab.dataset.section === 'updates');
  if (!report || report.version || $('version').value || $('app').getAttribute('aria-busy') === 'true') load();
  else render();
};
$('versions').onclick = event => {
  const button = event.target.closest('[data-target]');
  if (!button) return;
  $('target').value = button.dataset.target;
  render();
  $('versions').querySelector('[aria-pressed=true]')?.focus({preventScroll:true});
};
$('target').onchange = () => { if (report) render(); };
$('mode').onclick = event => {
  if (!event.target.dataset.mode) return;
  mode = event.target.dataset.mode;
  select('mode','mode',mode);
  draw();
};
$('split').onclick = event => {
  if (!event.target.dataset.split) return;
  split = event.target.dataset.split;
  select('split','split',split);
  if (report) fileTable();
};

function exportReport() {
  if (!report) return;
  const data = [['YoloHelper', '起始日期', '结束日期', '版本筛选', '导出数据截至（北京时间）', '开始采集（北京时间）'],
    [updates ? '热更新统计' : '网页与热更新统计', report.from, report.to, (updates ? $('target').value : report.version) || '全部', report.generated.replace('T',' '), report.since?.replace('T',' ') || '未采集']];
  if (updates) {
    const rows = updateVersions();
    const total = rows.reduce((sum,row) => sum + row.updated,0);
    data.push([],['目标版本','热更新完成','占全部版本比例']);
    for (const row of rows) data.push([row.key,row.updated,percent(row.updated,report.total.updated)]);
    data.push(['合计',allMissing() ? '未采集' : total,percent(total,report.total.updated)]);
    const columns = rows.length === 1 ? [] : rows.map(r => r.key);
    data.push([],[report.hourly ? '小时' : '日期','完成次数',...columns]);
    for (const row of updateRows().filter(x => !future(x.key))) {
      data.push([row.key,...['updated',...columns].map(k => collected(row.key) ? row[k] ?? 0 : '未采集')]);
    }
  } else for (const [name,rows,keys] of [
    ['汇总',[{key:'合计',...report.total}],allKeys], [report.hourly ? '小时' : '日期',report.timeline.filter(x => !future(x.key)),allKeys],
    ['文件',report.products,fileKeys], ['版本',report.releases,allKeys]
  ]) {
    data.push([], [name,...keys.map(k => k === 'bytes' ? '已校验字节数' : labels[k])]);
    for (const row of rows) {
      const missing = allMissing() || (['小时','日期'].includes(name) && !collected(row.key));
      data.push([products[row.key] || row.key,...keys.map(k => missing ? '未采集' : row[k])]);
    }
  }
  const csv = data.map(row => row.map(value => '"' + String(value).replaceAll('"','""') + '"').join(',')).join('\r\n');
  const url = URL.createObjectURL(new Blob(['\ufeff', csv], {type:'text/csv;charset=utf-8'}));
  const a = document.createElement('a');
  a.href = url;
  a.download = (updates ? 'YoloHelper-updates-' : 'YoloHelper-stats-') + report.from + '_' + report.to + '.csv';
  document.body.append(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 30000);
}
$('export').onclick = exportReport;

const messages = {
  setup: '后台尚未配置管理员密钥。', range: '请选择有效日期，单次最多查询 90 天，结束日期不能晚于北京时间今天。',
  volume: '该时间段的数据量较大，请缩短日期范围后重试。', origin: '请通过正式下载中心的网址打开后台。',
  quota: '统计存储的免费额度已用完，请查看 EdgeOne 用量。', busy: '统计服务繁忙，请稍后重试。',
  store_config: '统计存储尚未配置，请检查 EdgeOne 的 Blob 绑定。', storage: '暂时无法访问统计存储，请稍后重试。',
  unavailable: '统计服务暂时不可用，请稍后重试。', network: '无法连接统计服务，请检查网络后重试。',
  login: '密钥不正确，请重新输入。'
};
async function api(body) {
  const ctrl = new AbortController(), timeout = setTimeout(() => ctrl.abort(), 30000);
  try {
    const resp = await fetch('/api/stats', { cache:'no-store', redirect:'error', credentials:'same-origin',
      signal:ctrl.signal, ...(body ? { method:'POST', headers:{'Content-Type':'application/json','X-YH-Stats':'1'}, body:JSON.stringify(body) } : {}) });
    const data = await resp.json();
    if (!resp.ok) throw new Error(data.error || 'unavailable');
    return data;
  } catch (e) { if (e instanceof TypeError || e.name === 'AbortError') throw new Error('network'); throw e; }
  finally { clearTimeout(timeout); }
}
const explanation = e => messages[e.message] || messages.unavailable;
function notice(id, message) { $(id).textContent = message; $(id).hidden = !message; }
function status(message, state = '') { $('status').textContent = message; $('status').dataset.state = state; }
function reveal(yes) {
  $('key').type = yes ? 'text' : 'password';
  $('reveal').setAttribute('aria-pressed',String(yes));
  $('reveal').innerHTML = icon(yes ? 'eye-off' : 'eye');
  $('reveal').title = yes ? '隐藏密钥' : '显示密钥';
  $('reveal').setAttribute('aria-label',$('reveal').title);
}
$('reveal').onclick = () => reveal($('key').type === 'password');
function signIn(message = '') {
  seq++;
  clearTimeout(lockTimer);
  $('app').hidden = $('logout').hidden = $('results').hidden = $('waiting').hidden = true;
  report = plotInfo = null;
  versionColors = {};
  for (const id of ['overview','breakdown','files','times','chart','legend','tip','since','checked','coverage','versions','update-scope']) $(id).replaceChildren();
  options('version', []);
  options('target', []);
  setSection(false);
  $('login').hidden = false;
  $('key').value = '';
  reveal(false);
  $('enter').disabled = false;
  notice('login-error',message);
  if (message || matchMedia('(pointer:fine)').matches) $('key').focus({ preventScroll:true });
}
function syncDay(day) {
  if (day) offset = Date.parse(day) - Date.parse(new Date(Date.now()+8*3600000).toISOString().slice(0,10));
  today = new Date(Date.now()+offset+8*3600000).toISOString().slice(0,10);
  $('from').max = $('to').max = today;
}
function setPeriod(name) {
  syncDay();
  preset = name;
  const custom = name === 'custom';
  $('dates').hidden = !custom;
  select('period','preset',name);
  document.querySelector('[data-preset="custom"]').setAttribute('aria-expanded', String(custom));
  if (custom) return;
  $('from').value = shift(today, name === 'today' ? 0 : name === 'yesterday' ? -1 : 1 - Number(name));
  $('to').value = name === 'yesterday' ? shift(today,-1) : today;
}
async function load(initial = false) {
  const request = ++seq;
  setPeriod(preset);
  const from = $('from').value, to = $('to').value;
  $('export').disabled = true;
  $('app').setAttribute('aria-busy','true');
  notice('error','');
  status('正在读取数据…','loading');
  try {
    if (!from || !to || from > to || to > today || shift(from,89) < to) throw new Error('range');
    const data = await api({op:'report', from, to, version:updates ? '' : $('version').value});
    if (request !== seq) return;
    report = data;
    clearTimeout(lockTimer);
    lockTimer = setTimeout(() => signIn('登录已过期，请重新登录。'), data.validForMs);
    $('login').hidden = $('waiting').hidden = true;
    $('app').hidden = $('logout').hidden = false;
    render();
    $('export').disabled = false;
    status('更新于 ' + report.generated.slice(11));
    if (!report.since) notice('error','采集尚未开启，请先使用部署脚本验证存储并启用。');
  } catch (e) {
    if (request !== seq) return;
    if (e.message === 'login') return signIn(initial ? '' : '登录已过期，请重新登录。');
    if ($('app').hidden) return signIn(explanation(e));
    report = null;
    $('results').hidden = true;
    status('读取失败','failed');
    notice('error',explanation(e));
  } finally { if (request === seq) $('app').setAttribute('aria-busy','false'); }
}
$('access').onsubmit = async event => {
  event.preventDefault();
  if ($('enter').disabled) return;
  $('enter').disabled = true;
  notice('login-error','');
  try {
    const pending = api({op:'login',key:$('key').value.trim()});
    $('key').value = '';
    reveal(false);
    syncDay((await pending).day);
    preset = 'today';
    $('version').value = '';
    await load();
  } catch (e) { signIn(explanation(e)); }
  finally { $('enter').disabled = false; }
};
$('logout').onclick = async () => {
  $('logout').disabled = true;
  seq++;
  $('results').hidden = true;
  try { await api({op:'logout'}); tabs?.postMessage('logout'); signIn(); }
  catch {
    $('app').setAttribute('aria-busy','false');
    notice('error','未能确认退出，请检查网络并重新点击退出。');
  } finally { $('logout').disabled = false; }
};
$('refresh').onclick = () => load();
$('period').onclick = event => {
  const name = event.target.dataset.preset;
  if (!name) return;
  setPeriod(name);
  if (name === 'custom') $('from').focus();
  else load();
};
$('dates').onsubmit = event => { event.preventDefault(); load(); };
$('version').onchange = () => load();
$('times').onclick = event => {
  const day = event.target.dataset.day;
  if (!day) return;
  setPeriod('custom');
  $('from').value = $('to').value = day;
  load();
  window.scrollTo({top:0});
};
$('check').onclick = async () => {
  $('check').disabled = true;
  $('checked').textContent = '正在验证读写…';
  const turn = seq;
  try {
    const result = await api({op:'check'});
    if (turn === seq) $('checked').textContent = result.since ? '读写和汇总正常，测试记录已清理。' : '读写正常，统计尚未启用。';
  } catch (e) {
    if (turn === seq && e.message === 'login') signIn('登录已过期，请重新登录。');
    else if (turn === seq) $('checked').textContent = explanation(e);
  } finally { $('check').disabled = false; }
};

async function init() {
  try {
    const info = await api();
    if (!info.configured) throw new Error('setup');
    syncDay(info.day);
    await load(true);
  } catch (e) { signIn(explanation(e)); }
}
window.addEventListener('pageshow', e => { if (e.persisted) location.reload(); });
init();
