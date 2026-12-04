// Detour browser extension: the open site's connection rule, set through Detour's local server
// (127.0.0.1 only, pairing code as a Bearer token). Nothing else leaves the browser.
const api = globalThis.browser ?? globalThis.chrome;
const t = (key, ...subs) => api.i18n.getMessage(key, subs) || key;
const $ = (id) => document.getElementById(id);
const DEFAULT_PORT = 10970;
const MODE_NAMES = { vpn: 'modeVpn', zapret: 'modeZapret', 'zapret-vpn': 'modeZapretVpn', direct: 'modeDirect', block: 'modeBlock', warp: 'modeWarp' };

let host = null;
let settings = { code: '', port: DEFAULT_PORT };

for (const el of document.querySelectorAll('[data-i18n]')) {
  el.textContent = t(el.dataset.i18n);
}

/** "https://www.YouTube.com/watch" -> "youtube.com"; null for browser pages, files, IPs. */
function siteOf(url) {
  try {
    const u = new URL(url);
    if (!['http:', 'https:'].includes(u.protocol)) return null;
    const h = u.hostname.toLowerCase().replace(/\.$/, '');
    if (!h.includes('.') || /^[\d.]+$/.test(h) || h.includes(':')) return null;
    return h.startsWith('www.') ? h.slice(4) : h;
  } catch {
    return null;
  }
}

async function call(method, path, body) {
  const res = await fetch(`http://127.0.0.1:${settings.port}${path}`, {
    method,
    headers: { Authorization: `Bearer ${settings.code}`, 'Content-Type': 'application/json' },
    body: body ? JSON.stringify(body) : undefined,
  });
  let data = null;
  try { data = await res.json(); } catch { /* empty */ }
  return { status: res.status, data };
}

function status(text) { $('status').textContent = text; }

function showPair(show) {
  $('pair').hidden = !show;
  $('modes').hidden = show || !host;
  $('code').value = settings.code;
  $('port').value = settings.port;
}

function render(rule) {
  for (const b of document.querySelectorAll('#modes .grid button')) {
    b.classList.toggle('active', rule?.own && b.dataset.mode === rule.mode);
  }
  $('remove').hidden = !rule?.own;
  if (!rule?.mode) {
    status(t('noRule'));
  } else {
    const mode = t(MODE_NAMES[rule.mode] ?? rule.mode);
    status(rule.own ? t('current', mode) : `${t('current', mode)} (${t('viaRule', rule.target)})`);
  }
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

async function setMode(mode) {
  try {
    const r = await call('POST', '/v1/rule', { host, mode });
    if (r.status !== 200) { explain(r); return; }
    render(r.data);
    status(`${$('status').textContent} — ${t('done')}`);
  } catch {
    status(t('noDetour'));
  }
}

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

document.querySelectorAll('[data-mode]').forEach((b) => b.addEventListener('click', () => setMode(b.dataset.mode)));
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
