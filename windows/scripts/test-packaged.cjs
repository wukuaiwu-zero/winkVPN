const { chromium } = require('playwright'),
  assert = require('node:assert/strict');
(async () => {
  const browser = await chromium.launch({ channel: 'chrome', headless: true });
  const errors = [];
  try {
    const page = await browser.newPage({ viewport: { width: 1180, height: 745 } });
    page.setDefaultTimeout(6000);
    page.on('pageerror', (e) => errors.push(e.message));
    await page.goto(process.argv[2]);
    await page.waitForSelector('.active');
    await page.evaluate(() => document.fonts.ready);
    assert.equal(await page.locator('.row').count(), 4);
    assert.match(await page.innerText('#quickNetwork'), /8\.8\.8\.8/);
    await page.screenshot({ path: '.build-cache/desktop3.png', fullPage: true });
    const preflight = page.waitForResponse((r) => r.url().includes('/api/node/preflight'));
    await page.click('#routeCheck');
    assert.equal((await preflight).status(), 502);
    await page.waitForFunction(() => document.querySelector('#nodeState').textContent === '检测失败');
    assert.equal(await page.innerText('#headline'), '准备加速');
    await page.waitForSelector('#toast', { state: 'hidden' });
    await page.click('#editAddress');
    assert.equal(await page.textContent('header .version'), process.argv[3]);
    assert.equal(await page.textContent('#settings h3 small'), 'v' + process.argv[3]);
    await page.fill('#ip', '127.0.0.1');
    await page.click('#gateway .primary');
    await page.waitForSelector('#settings #toast');
    assert.match(await page.innerText('#toast'), /同一网段/);
    await page.click('#settings .close');
    await page.click('[data-scene=game]');
    await page.click('#expand');
    await page.fill('#search', '新加坡');
    await page.locator('.pick').first().click();
    await page.waitForFunction(() => document.querySelector('#subtitle').textContent.includes('新加坡'));
    await page.click('[data-engine=download_proxy]');
    await page.waitForFunction(() =>
      document.querySelector('#quickNetwork').textContent.includes('代理端口'),
    );
    assert.equal(await page.locator('.filters').isVisible(), false);
    await page.click('.setup [data-open=guide]');
    assert.match(await page.innerText('#guide'), /路由器网关/);
    await page.click('#guide .close');
    await page.click('#boost');
    await page.waitForFunction(() => document.querySelector('#pcState').textContent === '已启动');
    await page.waitForFunction(() => document.querySelector('#consoleState').textContent === '等待接入');
    assert.equal(await page.isDisabled('[data-engine=console_only]'), true);
    await page.click('header [data-open=diagnosis]');
    assert.equal(await page.isVisible('#probe'), false);
    assert.match(await page.innerText('#health'), /轻量下载/);
    await page.click('#diagnosis .close');
    await page.waitForSelector('#toast', { state: 'hidden' });
    await page.screenshot({ path: '.build-cache/download3.png', fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    await page.screenshot({ path: '.build-cache/mobile3.png', fullPage: true });
    await page.reload();
    await page.waitForSelector('.active');
    assert.match(await page.innerText('#quickNetwork'), /代理端口/);
    assert.match(await page.innerText('#subtitle'), /新加坡/);
    assert.deepEqual(errors, []);
    console.log('Packaged control panel, validation, persisted mode, web reload, active proxy OK');
  } finally {
    await browser.close();
  }
})().catch((e) => {
  console.error(e);
  process.exitCode = 1;
});
