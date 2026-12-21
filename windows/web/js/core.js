'use strict';
const $ = id => document.getElementById(id);
const all = selector => document.querySelectorAll(selector);
const root = document.documentElement;
const query = new URLSearchParams(location.search);
const remote =
  !['localhost', '127.0.0.1', '[::1]'].includes(location.hostname) || query.get('remote') === '1';
root.toggleAttribute('data-remote', remote);

const themes = {
  tide: '深海薄荷',
  system: '跟随系统',
  silver: '晨雾白',
  quantum: '午夜黑',
  sea: '海盐青',
  switch: '经典红蓝',
  zelda: '塞尔达 · 海拉鲁',
  pika: '皮卡丘 · 闪电',
  kirby: '星之卡比 · 星梦',
};
const systemDark = matchMedia('(prefers-color-scheme: dark)');
const key = 'winkvpn_theme';
let theme = query.get('theme');
try {
  theme ||= localStorage.getItem(key);
} catch {}
function setTheme(value, save = false) {
  theme = Object.hasOwn(themes, value) ? value : 'system';
  root.dataset.theme = theme === 'system' ? (systemDark.matches ? 'quantum' : 'silver') : theme;
  if (save) {
    if (query.has('theme')) {
      query.set('theme', theme);
      history.replaceState(null, '', '?' + query);
    }
    try {
      localStorage.setItem(key, theme);
    } catch {}
  }
  all('[data-choice]').forEach(el => el.setAttribute('aria-pressed', el.dataset.choice === theme));
  document.querySelector('meta[name="theme-color"]').content = getComputedStyle(root)
    .getPropertyValue('--bg')
    .trim();
}
setTheme(theme || 'tide');
systemDark.addEventListener('change', () => setTheme(theme));

let statusData = null,
  expanded = false,
  scene = 'download',
  sortBy = 'default',
  reversed = false;
let offline = true,
  busy = false,
  batch = null,
  revision = 0;
const measurements = new Map();
const regions = {
  日本: 'JP',
  香港: 'HK',
  新加坡: 'SG',
  美国: 'US',
  韩国: 'KR',
  台湾: 'TW',
  东南亚: 'SEA',
  欧洲: 'EU',
};

function element(tag, text, cls) {
  const el = document.createElement(tag);
  if (text != null) el.textContent = text;
  if (cls) el.className = cls;
  return el;
}
function button(text, action, cls) {
  const b = element('button', text, cls);
  b.type = 'button';
  b.onclick = action;
  return b;
}
function rate(n) {
  if (!Number.isFinite(n)) return '—';
  if (n === 0) return '0 MB/s';
  return n < 1e6 ? Math.ceil(n / 1000) + ' KB/s' : (n / 1e6).toFixed(1) + ' MB/s';
}
let toastTimer;
function toast(text) {
  const box = $('toast');
  (document.querySelector('dialog[open]') || document.body).append(box);
  box.hidden = false;
  box.textContent = text;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => (box.hidden = true), 4000);
}

async function api(path, body, timeout = 8000, signal) {
  const controller = new AbortController();
  const abort = () => controller.abort();
  signal?.addEventListener('abort', abort);
  const timer = setTimeout(abort, timeout);
  try {
    const options = { signal: controller.signal, cache: 'no-store' };
    if (body !== undefined)
      Object.assign(options, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(body),
      });
    const res = await fetch('/api/' + path, options);
    const value = await res.json();
    if (!res.ok) throw Object.assign(new Error(value.error || '请求失败'), { status: res.status });
    return value;
  } catch (e) {
    if (e.name === 'AbortError') throw new Error('请求超时，请检查电脑连接');
    if (e instanceof TypeError) throw new Error('无法连接 WinkVPN，请确认电脑已开机并连接同一网络');
    throw e;
  } finally {
    clearTimeout(timer);
    signal?.removeEventListener('abort', abort);
  }
}
