// Deliberately independent of manifest verification, file assembly, and the updater.
(() => {
  'use strict';
  const choice = document.getElementById('usage-choice');
  const storageKey = 'yh-stats-browser';
  const blocked = navigator.globalPrivacyControl || navigator.doNotTrack === '1' || window.doNotTrack === '1';
  const automatic = navigator.webdriver || /bot\b|crawler|spider|headless|lighthouse/i.test(navigator.userAgent);
  const random = () => Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('');
  let visitor, viewed = false;

  function identity() {
    if (visitor) return visitor;
    try {
      const saved = JSON.parse(localStorage.getItem(storageKey));
      if (saved?.until > Date.now() && /^[a-f0-9]{32}$/.test(saved.id)) return visitor = saved.id;
    } catch {}
    visitor = random();
    try { localStorage.setItem(storageKey, JSON.stringify({ id: visitor, until: Date.now() + 30 * 86400000 })); } catch {}
    return visitor;
  }
  function send(kind, product = '', version = '__RELEASE_TAG__') {
    try {
      if (!choice.checked || blocked || automatic || location.origin !== 'https://update.huchengrui.me') return;
      const id = random();
      const body = JSON.stringify({ op: 'event', kind, id, visitor: identity(), product, version });
      fetch('/api/stats', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-YH-Stats':'1' }, body,
        cache: 'no-store', referrerPolicy: 'no-referrer', keepalive: true, redirect: 'error' }).catch(() => {});
    } catch { /* Analytics must never break a download. */ }
  }
  function onVisible() {
    if (!viewed && document.visibilityState === 'visible' && !document.prerendering && choice.checked) {
      viewed = true;
      send('view');
    }
  }
  function update(enabled) {
    choice.checked = enabled && !blocked;
    if (!choice.checked) {
      visitor = null;
      try { localStorage.removeItem(storageKey); } catch {}
    } else onVisible();
  }
  choice.disabled = !!blocked;
  document.getElementById('privacy-signal').hidden = !blocked;
  choice.onchange = () => {
    try { localStorage.setItem('yh-stats-off', choice.checked ? '0' : '1'); } catch {}
    update(choice.checked);
  };
  addEventListener('storage', e => { if (e.key === 'yh-stats-off') update(e.newValue !== '1'); });
  document.addEventListener('visibilitychange', onVisible);
  document.addEventListener('prerenderingchange', onVisible);
  window.yhReport = send;
  let enabled = true;
  try { enabled = localStorage.getItem('yh-stats-off') !== '1'; } catch {}
  update(enabled);
})();
