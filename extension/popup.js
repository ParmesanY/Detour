// Detour browser extension: the open site's connection rule, set through Detour's local server
// (127.0.0.1 only, pairing code as a Bearer token). Nothing else leaves the browser.
const api = globalThis.browser ?? globalThis.chrome;
const t = (key, ...subs) => api.i18n.getMessage(key, subs) || key;
const $ = (id) => document.getElementById(id);
const DEFAULT_PORT = 10970;
const MODE_NAMES = { vpn: 'modeVpn', zapret: 'modeZapret', 'zapret-vpn': 'modeZapretVpn', direct: 'modeDirect', block: 'modeBlock', warp: 'modeWarp' };

let host = null;
let settings = { code: '', port: DEFAULT_PORT };
let pending = null;
const HEALTH = { Working: 'pageOk', Unavailable: 'pageFailed', Checking: 'checking', CoreOffline: 'offline' };

for (const el of document.querySelectorAll('[data-i18n]')) {
  el.textContent = t(el.dataset.i18n);
}

/** Send only the hostname. Detour decides whether www has a separate rule. */
function siteOf(url) {
  try {
    const u = new URL(url);
    if (!['http:', 'https:'].includes(u.protocol)) return null;
    const h = u.hostname.toLowerCase().replace(/\.$/, '');
    if (!h.includes('.') || /^[\d.]+$/.test(h) || h.includes(':')) return null;
    return h;
  } catch {
    return null;
  }
}

async function call(method, path, body) {
  const res = await fetch(`http://127.0.0.1:${settings.port}${path}`, {
    method,
    redirect: 'error',
    cache: 'no-store',
    headers: { Authorization: `Bearer ${settings.code}`, 'Content-Type': 'application/json' },
    body: body ? JSON.stringify(body) : undefined,
  });
  let data = null;
  try { data = await res.json(); } catch { /* empty */ }
  return { status: res.status, data };
}

function status(text) { $('status').textContent = text; }

function showPair(show) {
  cancelPreview();
  $('pair').hidden = !show;
  $('modes').hidden = show || !host;
  $('code').value = settings.code;
  $('port').value = settings.port;
}

function modeName(mode) {
  return t(MODE_NAMES[mode] ?? 'defaultMode');
}

function describe(rule) {
  const target = rule?.target && !rule.own ? ' · ' + rule.target : '';
  const effective = rule?.effective && rule.effective !== rule.mode
    ? ' · ' + t('effective') + ' ' + modeName(rule.effective) : '';
  return modeName(rule?.mode) + target + effective;
}

function cancelPreview() {
  pending = null;
  $('preview').hidden = true;
  for (const b of document.querySelectorAll('[data-mode]')) b.removeAttribute('aria-pressed');
}

function render(rule) {
  cancelPreview();
  $('host').textContent = rule?.host ?? host;
  for (const b of document.querySelectorAll('#modes .grid button')) {
    b.classList.toggle('active', rule?.own && b.dataset.mode === rule.mode);
  }
  $('remove').hidden = !(rule?.hasRule ?? rule?.own);
  $('service').hidden = !rule?.service;
  $('serviceName').textContent = rule?.service ?? '';
  $('health').textContent = [t(HEALTH[rule?.health] ?? 'unknown'), rule?.checkedAt].filter(Boolean).join(' · ');
  $('route').textContent = rule?.route ? t('observed') + ' · ' + modeName(rule.route) : '';
  status(rule?.mode || rule?.effective ? t('current', describe(rule)) : t('noRule'));
}

function explain(result) {
  if (result.status === 401) { status(t('badCode')); showPair(true); return; }
  if (result.status === 429) { status(t('tooMany')); return; }
  status(t('error', String(result.status)));
}

async function refresh() {
  if (!host) { status(t('notASite')); showPair(!settings.code); return; }
  if (!settings.code) { showPair(true); return; }
  try {
    const r = await call('GET', `/v1/rule?host=${encodeURIComponent(host)}`);
    if (r.status !== 200) { explain(r); return; }
    showPair(false);
    render(r.data);
  } catch {
    status(t('noDetour'));
    showPair(true);
  }
}

async function change(action) {
  const buttons = document.querySelectorAll('#modes button, #toggleSettings');
  for (const b of buttons) b.disabled = true;
  try {
    await action();
  } catch {
    cancelPreview();
    status(t('noDetour'));
  } finally {
    for (const b of buttons) b.disabled = false;
  }
}

async function preview(mode) {
  cancelPreview();
  const r = await call('POST', '/v1/preview', { host, mode });
  if (r.status === 404) { status(t('upgrade')); return; }
  if (r.status !== 200 || !r.data?.ticket || !r.data.after) { explain(r); return; }
  const rule = r.data;
  render(rule);
  if (!rule.changed) { status(t('unchanged')); return; }
  pending = { host, mode, ticket: rule.ticket };
  $('before').textContent = describe(rule);
  $('after').textContent = describe(rule.after);
  const notes = [];
  if (rule.manual) notes.push(t(mode === 'remove' ? 'removeManual' : 'replaceManual'));
  if (rule.pinned) notes.push(t('clearServer'));
  notes.push(t(rule.protected ? 'protectedReload' : 'reload'));
  $('impact').textContent = notes.join(' ');
  $('preview').hidden = false;
  for (const b of document.querySelectorAll('[data-mode]')) b.setAttribute('aria-pressed', String(b.dataset.mode === mode));
}

$('cancel').addEventListener('click', cancelPreview);
$('apply').addEventListener('click', () => change(async () => {
  if (!pending) return;
  const r = await call('POST', '/v1/rule', pending);
  cancelPreview();
  if (r.status === 409) {
    await refresh();
    if ($('pair').hidden) status(t('stale'));
    return;
  }
  if (r.status !== 200) { explain(r); return; }
  render(r.data);
  status($('status').textContent + ' · ' + t('done'));
}));

$('openService').addEventListener('click', () => change(async () => {
  const r = await call('POST', '/v1/service', { host });
  if (r.status !== 204) explain(r);
}));

// WebRTC: with the system proxy, browsers send WebRTC (UDP) around the proxy and a site can read the real IP.
// "disable_non_proxied_udp" keeps it on the proxy (or off); calls and meets then need TCP/TURN, which works.
const webrtc = api.privacy?.network?.webRTCIPHandlingPolicy;
async function initWebrtc() {
  if (!webrtc) { $('webrtc').disabled = true; return; }
  try {
    const s = await webrtc.get({});
    $('webrtc').checked = s.value === 'disable_non_proxied_udp';
    // Another extension or a policy owns the setting: say so by disabling the box.
    $('webrtc').disabled = !['controllable_by_this_extension', 'controlled_by_this_extension'].includes(s.levelOfControl);
  } catch {
    $('webrtc').disabled = true;
  }
}
$('webrtc').addEventListener('change', async (e) => {
  try {
    if (e.target.checked) await webrtc.set({ value: 'disable_non_proxied_udp' });
    else await webrtc.clear({});
  } catch { /* keep the box as it was */ }
  await initWebrtc();
});
initWebrtc();

document.querySelectorAll('[data-mode]').forEach((b) => b.addEventListener('click', () => change(() => preview(b.dataset.mode))));
$('toggleSettings').addEventListener('click', () => showPair($('pair').hidden));
$('save').addEventListener('click', async () => {
  const port = parseInt($('port').value, 10);
  settings = { code: $('code').value.trim(), port: port > 0 && port < 65536 ? port : DEFAULT_PORT };
  await api.storage.local.set(settings);
  await refresh();
});

(async () => {
  const saved = await api.storage.local.get(['code', 'port']);
  settings = { code: saved.code ?? '', port: saved.port ?? DEFAULT_PORT };
  const [tab] = await api.tabs.query({ active: true, currentWindow: true });
  host = tab?.url ? siteOf(tab.url) : null;
  $('host').textContent = host ?? '—';
  await refresh();
})();
