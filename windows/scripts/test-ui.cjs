// Run with Node, Playwright and a local Chrome installation. The fixture never
// contacts the gateway, any real subscription service or a public test target.
const { chromium } = require('playwright');
const assert = require('node:assert/strict');
const path = require('node:path');

async function test(browser) {
  const page = await browser.newPage({ viewport: { width: 1180, height: 745 } });
  page.setDefaultTimeout(4000);
  const errors = [];
  page.on('pageerror', (e) => {
    errors.push(e.message);
    console.error(e.message);
  });
  page.on('dialog', (dialog) => dialog.accept());
  const nodes = ['日本', '香港', '新加坡', '韩国', '台湾', '美国'].map((region, i) => ({
    region,
    tag: region + ' ' + i,
    type: i ? 'tuic' : 'http',
    supports_udp: !!i,
  }));
  const s = {
    net: {
      suggested_ns_ip: '192.168.1.210',
      pc_ip: '192.168.1.30',
      router_gateway: '192.168.1.1',
      subnet_mask: '255.255.255.0',
      is_admin: false,
      platform: 'windows',
      interface_name: '以太网',
    },
    link: { lan_ready: true, address_valid: true },
    proxy_port: 17891,
    traffic: {},
    nodes,
    selected_tag: nodes[1].tag,
    mode: 'console_only',
    running: false,
    switch_dns: '8.8.8.8',
  };
  let offline = false;
  await page.route('**/*', (route) => {
    const req = route.request();
    const url = new URL(req.url());
    const p = url.pathname;
    if (!p.startsWith('/api/')) {
      return route.fulfill({
        path: path.resolve(__dirname, '../web', p === '/' ? 'index.html' : p.slice(1)),
      });
    }
    if (offline) return route.abort();
    const body = req.method() === 'POST' ? req.postDataJSON() : {};
    if (p === '/api/node/preflight' || p === '/api/node/test-delay') {
      assert.equal(p, s.running ? '/api/node/test-delay' : '/api/node/preflight');
      return route.fulfill({ json: { delay_ms: 47, tag: url.searchParams.get('tag') } });
    }
    if (p === '/api/settings') Object.assign(s, body);
    if (p === '/api/lan/devices')
      return route.fulfill({
        json: {
          devices: [{ ip: '192.168.1.210', mac: '98:B6:E9:00:00:01', recent: true, is_nintendo: true }],
        },
      });
    if (p === '/api/node/smart-select') {
      assert(body.tags.length <= 6);
      return route.fulfill({
        json: {
          best: nodes[3].tag,
          results: [{ tag: nodes[3].tag, hint: 'UDP 3/3 次响应', score: 89 }],
        },
      });
    }
    if (p === '/api/diagnosis/check')
      return route.fulfill({
        json: {
          dns: { level: 'ok', text: '本地 DNS 正常' },
          firewall: { level: 'warn', text: '请核对规则' },
          can_repair: true,
        },
      });
    if (p === '/api/diagnosis/firewall')
      return route.fulfill({
        json: {
          dns: { level: 'ok', text: '本地 DNS 正常' },
          firewall: { level: 'ok', text: '规则已补充' },
        },
      });
    if (p === '/api/node/select') s[body.download ? 'download_tag' : 'selected_tag'] = body.tag;
    if (p === '/api/boost/start')
      Object.assign(s, { running: true, started_at: Date.now(), console: { active: 0 } });
    if (p === '/api/boost/stop') Object.assign(s, { running: false, started_at: 0, console: null });
    return route.fulfill({ json: s });
  });
  await page.goto('http://localhost:18723/');
  const refresh = () => page.evaluate(() => poll());
  const label = (id) => page.innerText('#' + id);
  const checkSize = async () => {
    for (const [width, height] of [
      [320, 690],
      [390, 844],
      [720, 680],
      [1160, 570],
      [1180, 745],
    ]) {
      await page.setViewportSize({ width, height });
      const overflow = await page.evaluate(() =>
        [
          document.body,
          ...document.querySelectorAll(
            '.telemetry, .setup, .row, .tools, .modes, .panel, .dashboard, .strategy, #pulseStrip, dialog[open], #gateway',
          ),
        ].some((el) => el.scrollWidth > el.clientWidth + 1),
      );
      assert(!overflow, 'overflow at ' + width);
    }
  };
  await page.waitForSelector('.row.active');
  await page.evaluate(() => document.fonts.ready);
  await checkSize();
  assert.equal(await label('pcState'), '需管理员权限');
  await page.click('#routeCheck');
  await page.waitForFunction(() => document.getElementById('nodeState').textContent === '47 ms');
  assert(!s.running);
  await page.click('[data-scene=game]');
  await page.click('#expand');
  await page.fill('#search', '新加坡');
  await page.click('.pick');
  await page.waitForSelector('.row.active');
  assert.equal(s.selected_tag, '新加坡 2');
  await page.click('[data-engine=download_proxy]');
  await page.waitForSelector('.filters', { state: 'hidden' });
  assert.match(await label('quickNetwork'), /17891/);
  await page.click('#boost');
  await page.waitForSelector('#batch');
  assert.equal(await label('pcState'), '已启动');
  assert.equal(await label('consoleState'), '等待接入');
  assert(await page.isDisabled('[data-engine=console_only]'));
  await page.click('#batch');
  await page.waitForSelector('.delay.success');
  await page.waitForFunction(() => !document.getElementById('routeCheck').disabled);
  s.console = {
    active: 2,
    seen: true,
    down_bps: 3100000,
    up_bps: 64000,
    tcp: 2,
    udp: 0,
    history: [
      { at: 1000, down: 123, up: 2 },
      { at: 2000, down: 456, up: 3 },
      { at: 6000, down: 0, up: 0 },
    ],
  };
  await refresh();
  assert.equal(await label('downRate'), '3.1 MB/s');
  assert.equal(await label('upRate'), '64 KB/s');
  assert.equal(await label('headline'), '主机已连接');
  assert.match(await page.getAttribute('#downGraph', 'd'), /^M.+L.+M/);
  await checkSize();
  await page.click('header [data-open=diagnosis]');
  assert(!(await page.isVisible('#probe')));
  await page.click('#diagnosis .close');
  await page.click('#boost');
  await page.click('[data-engine=console_only]');
  await page.waitForSelector('.filters');
  assert.match(await label('quickNetwork'), /8\.8\.8\.8/);
  s.conflicts = [{ level: 'block', reason: '雷神主机加速正在运行', advice: '请先停止。' }];
  await refresh();
  assert.match(await label('notice'), /雷神/);
  assert.match(await label('boost'), /查看冲突/);
  await page.click('#boost');
  assert(!s.running);
  assert.match(await label('conflicts'), /阻塞/);
  await page.click('#diagnosis .close');
  s.conflicts = [];
  await refresh();
  await page.click('#editAddress');
  await page.click('#discover');
  await page.waitForSelector('#devices .likely');
  assert.match(await label('devices'), /疑似 Nintendo/);
  await page.click('#devices .likely');
  await page.waitForFunction(() => document.getElementById('ip').value === '192.168.1.210');
  await page.selectOption('#game', 'hunter');
  assert.equal(await page.inputValue('#preset'), 'p2p_strict');
  await page.check('#split');
  await page.selectOption('#downloadTag', nodes[1].tag);
  await page.check('#autoFailover');
  await checkSize();
  await page.click('#gateway .primary');
  await page.waitForSelector('#liveDownload', { state: 'attached' });
  await page.waitForFunction(() => document.querySelector('#liveDownload').value === '香港 1');
  assert(s.split_download && s.auto_failover);
  await page.click('#settings .close');
  await page.click('#favoriteLine');
  await page.waitForFunction(() =>
    document.querySelector('#favoriteLine').textContent.includes('已收藏'),
  );
  await page.click('#smart');
  await page.waitForSelector('#applyBest');
  assert.match(await label('ranking'), /UDP 3\/3/);
  await page.click('#applyBest');
  await page.waitForSelector('#recommend', { state: 'hidden' });
  assert.equal(s.selected_tag, nodes[3].tag);
  s.net.is_admin = true;
  await refresh();
  await page.click('#boost');
  await page.waitForSelector('#batch');
  await page.selectOption('#liveDownload', nodes[4].tag);
  await page.waitForFunction(
    () =>
      document.getElementById('liveDownload').value === '台湾 4' &&
      !document.getElementById('liveDownload').disabled,
  );
  assert.equal(s.selected_tag, nodes[3].tag);
  assert.equal(s.download_tag, nodes[4].tag);
  s.console = { active: 2, seen: true, tcp: 2, udp: 0, bytes: 64000000, average_bps: 1600000 };
  s.nat = { supports_udp: false, detail: 'UDP 超时' };
  s.health = {
    tag: s.selected_tag,
    source: 'stun',
    rtt_ms: 0,
    avg_ms: 55,
    loss_rate: 50,
    jitter_ms: 8,
    state: 'bad',
    history: [
      { rtt_ms: 51, ok: true, loss_rate: 0 },
      { rtt_ms: 59, ok: true, loss_rate: 0 },
      { rtt_ms: 0, ok: false, loss_rate: 33 },
      { rtt_ms: 0, ok: false, loss_rate: 50 },
    ],
  };
  await refresh();
  await page.click('#routeCheck');
  await page.click('#httpProbe');
  await page.waitForFunction(() => document.querySelector('#httpProbe').textContent.includes('47 ms'));
  assert.equal(await label('nodeState'), 'UDP 未确认');
  assert.equal(await label('headline'), '联机待验证');
  assert.equal(await label('consoleState'), '仅 TCP');
  assert.equal(await label('loss'), '50%');
  assert.equal(await label('jitter'), '8 ms');
  assert.match(await page.getAttribute('#latencyPath', 'd'), /^M.+L/);
  assert.match(await label('advice'), /UDP 未确认/);
  await page.click('#diagnose');
  await page.waitForSelector('#repair');
  await page.click('#repair');
  await page.waitForFunction(() =>
    document.getElementById('diagResults').textContent.includes('规则已补充'),
  );
  await page.click('#diagnosis .close');
  await checkSize();
  s.console.udp = 1;
  s.console.active = 3;
  s.console.down_bps = 86000;
  s.console.up_bps = 32000;
  s.console.history = Array.from({ length: 60 }, (_, i) => ({
    at: 1000 * i,
    down: 72000 + 15000 * Math.sin(i * 0.54) + 4500 * (i % 4),
    up: 21000 + 8000 * Math.cos(i * 0.85) + 3500 * (i % 3),
  }));
  s.nat = { supports_udp: true, detail: '已收到响应', rtt_ms: 55 };
  s.health = {
    ...s.health,
    state: 'good',
    rtt_ms: 54,
    loss_rate: 0,
    jitter_ms: 4,
    history: Array.from({ length: 28 }, (_, i) => ({
      rtt_ms: 45 + (i % 5) * 3,
      loss_rate: 0,
      ok: true,
    })),
  };
  await refresh();
  assert.equal(await label('nodeState'), 'UDP 已响应');
  assert.match(await label('headline'), /主机 UDP/);
  for (const theme of ['silver', 'quantum', 'sea', 'switch', 'zelda', 'pika', 'kirby', 'tide']) {
    await page.evaluate((t) => setTheme(t), theme);
    await checkSize();
  }
  if (process.env.WINK_PREVIEW) {
    await page.waitForSelector('#toast', { state: 'hidden', timeout: 6500 });
    await page.screenshot({ path: process.env.WINK_PREVIEW, fullPage: true });
  }
  s.link.tun_forwarding = false;
  await refresh();
  assert.equal(await label('pcState'), '转发异常');
  s.link.tun_forwarding = true;
  s.link.route_interface = s.link.other_route = '以太网';
  await refresh();
  assert.equal(await label('pcState'), '检查路由');
  assert.match(await label('advice'), /WinkTun/);
  delete s.link.other_route;
  s.link.route_interface = 'WinkTun';
  s.link.lan_ready = false;
  await refresh();
  assert.equal(await label('headline'), '请检查网络');
  s.link.lan_ready = true;
  offline = true;
  await refresh();
  await refresh();
  await refresh();
  assert(await page.isDisabled('#boost'));
  assert.equal(await label('pcState'), '—');
  offline = false;
  await refresh();
  assert(!(await page.isDisabled('#boost')));
  await page.click('#boost');
  await page.waitForSelector('#batch', { state: 'hidden' });
  s.sessions = [
    {
      game: 'hunter',
      at: Date.now(),
      main: s.selected_tag,
      bytes: 10000000,
      average_bps: 1700000,
      lines: [],
    },
  ];
  delete s.nat;
  delete s.health;
  await refresh();
  await page.click('#historyBtn');
  assert.match(await label('sessions'), /1.7 MB/);
  await page.click('#reports .close');
  await page.goto('http://localhost:18723/?remote=1');
  await page.waitForSelector('.row.active');
  await page.click('#routeCheck');
  await page.waitForSelector('#diagnosis[open]');
  assert(await page.isDisabled('#httpProbe'));
  assert(!(await page.isVisible('#diagnose')));
  assert.deepEqual(errors, []);
  console.log('WinkVPN UI checks passed');
}
(async () => {
  const browser = await chromium.launch({ channel: 'chrome', headless: true });
  try {
    await test(browser);
  } finally {
    await browser.close();
  }
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
