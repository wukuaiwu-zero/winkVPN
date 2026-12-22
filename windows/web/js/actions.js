'use strict';
let missedPolls = 0;
async function poll() {
  if (busy) return;
  const seq = ++revision;
  try {
    const s = await api('status', undefined, 4500);
    if (seq === revision) {
      missedPolls = 0;
      receive(s);
    }
  } catch (e) {
    if (seq !== revision) return;
    if (!offline && e.status !== 403 && ++missedPolls < 3) {
      $('host').classList.remove('online');
      $('host').textContent = '正在重连控制台';
      $('notice').textContent = '正在重新连接控制台，暂时显示上次状态。';
      $('notice').hidden = false;
      return;
    }
    offline = true;
    $('notice').classList.remove('info');
    batch?.controller.abort();
    $('notice').textContent = e.message;
    $('notice').hidden = false;
    render();
    if (remote) document.querySelector('dialog[open]:not(#themes)')?.close();
  }
}
async function watch() {
  await poll();
  if ($('remote').open) await refreshClients();
  setTimeout(watch, missedPolls ? 1000 : 2000);
}
async function change(path, body = {}, message) {
  if (busy || offline) return false;
  busy = true;
  revision++;
  render();
  try {
    const s = await api(path, body, 32000);
    if (s.net) {
      missedPolls = 0;
      receive(s);
    }
    if (message) toast(message);
    return true;
  } catch (e) {
    toast(e.message);
    return false;
  } finally {
    busy = false;
    render();
  }
}
async function selectNode(tag) {
  if (tag === statusData.selected_tag) return;
  if (statusData.running && !confirm('切换节点可能影响下载或联机，仍要切换到 ' + tag + ' 吗？')) return;
  await change('node/select', { tag }, '已选择 ' + tag);
}
async function measure(rows) {
  if (batch) {
    batch.controller.abort();
    return;
  }
  if (!statusData?.running) return toast('请先开启加速，再测节点延迟');
  const controller = new AbortController();
  batch = { controller, total: rows.length, done: 0 };
  const count = scene === 'game' ? 3 : 1;
  const queue = rows.slice();
  async function worker() {
    while (queue.length && !controller.signal.aborted) {
      const { tag } = queue.shift();
      const samples = [];
      measurements.set(tag, { pending: true });
      renderNodes();
      if (!offline) renderLink(statusData);
      for (let i = 0; i < count && !controller.signal.aborted; i++) {
        try {
          const result = await api(
            'node/test-delay?tag=' + encodeURIComponent(tag),
            undefined,
            8000,
            controller.signal,
          );
          if (Number.isFinite(result.delay_ms)) samples.push(result.delay_ms);
        } catch {
          /* Count failed probes separately. */
        }
      }
      if (controller.signal.aborted) {
        measurements.delete(tag);
        return;
      }
      samples.sort((a, b) => a - b);
      const n = samples.length;
      const median = n
        ? Math.round((samples[Math.floor(n / 2)] + samples[Math.floor((n - 1) / 2)]) / 2)
        : null;
      measurements.set(tag, {
        delay: median,
        spread: n >= 2 ? samples[n - 1] - samples[0] : null,
        count: n,
        total: count,
      });
      batch.done++;
      renderNodes();
    }
  }
  try {
    await Promise.all(Array.from({ length: Math.min(4, rows.length) }, worker));
  } finally {
    batch = null;
    if (!offline) render();
  }
}
async function checkCurrent() {
  const node = selected();
  if (offline || busy || batch) return;
  if (!node || (remote && !statusData.running)) return openSheet('diagnosis');
  if (statusData.running) return measure([node]);
  const tag = node.tag;
  busy = true;
  revision++;
  measurements.set(tag, { pending: true });
  render();
  try {
    const result = await api('node/preflight?tag=' + encodeURIComponent(tag), {}, 16000);
    measurements.set(tag, { delay: result.delay_ms, count: 1, total: 1 });
    toast('当前线路 HTTP 延迟 ' + result.delay_ms + ' ms');
  } catch (e) {
    measurements.set(tag, { delay: null, count: 0, total: 1 });
    toast(e.message);
  } finally {
    busy = false;
    render();
  }
}
$('httpProbe').onclick = checkCurrent;
$('routeCheck').onclick = () =>
  scene === 'game' && statusData.running ? openSheet('diagnosis') : checkCurrent();
$('mode').onchange = modeNote;
$('discover').onclick = async () => {
  const list = $('devices');
  list.textContent = '正在读取本机设备记录…';
  try {
    const { devices } = await api('lan/devices');
    list.textContent = devices?.length
      ? '核对 Switch 设置里的 IP 和 MAC，点击确认后保存。'
      : '暂无记录，请让主机联网，或手动填写 IP。';
    for (const d of devices || []) {
      const label = d.remembered ? '已绑定主机' : d.is_nintendo ? '疑似 Nintendo' : '其他设备';
      const b = button(label + ' · ' + d.ip + (d.recent ? '' : ' · 缓存'), async () => {
        if (!confirm('确认 Switch 地址为 ' + d.ip + '？将保存此 IP 和设备记录。')) return;
        if (await change('settings', { custom_switch_ip: d.ip, console_mac: d.mac }, '已绑定主机，下次启动会核对 IP')) {
          $('ip').value = d.ip;
          list.replaceChildren();
        }
      });
      b.append(element('small', d.mac));
      b.setAttribute('aria-pressed', d.selected);
      b.classList.toggle('likely', d.is_nintendo || d.remembered);
      list.append(b);
    }
  } catch (e) {
    list.textContent = e.message;
  }
};
$('editAddress').onclick = () => {
  openSheet('settings');
  $('ip').focus();
  $('ip').select();
};
all('[data-engine]').forEach((b) => {
  b.onclick = async () => {
    if (offline || busy || statusData.running || b.getAttribute('aria-pressed') === 'true') return;
    const mode = b.dataset.engine;
    const lite = mode === 'download_proxy';
    if (await change('settings', { mode })) {
      toast(
        lite
          ? '已切到轻量下载，主机请使用路由器网关和 HTTP 代理'
          : '已切到主机网关，请关闭主机代理并更新网关和 DNS',
      );
    }
  };
});
$('batch').onclick = () => measure(filteredNodes());
$('expand').onclick = () => {
  expanded = !expanded;
  $('search').value = '';
  renderNodes();
  $('nodes').scrollTop = 0;
};
$('search').oninput = () => {
  renderNodes();
  $('nodes').scrollTop = 0;
};
all('[data-scene]').forEach(
  (b) =>
    (b.onclick = () => {
      if (b.dataset.scene === scene) return;
      batch?.controller.abort();
      scene = b.dataset.scene;
      expanded = false;
      sortBy = 'default';
      reversed = false;
      $('search').value = '';
      $('nodes').scrollTop = 0;
      render();
    }),
);
all('[data-sort]').forEach(
  (b) =>
    (b.onclick = () => {
      reversed = sortBy === b.dataset.sort && !reversed;
      sortBy = b.dataset.sort;
      renderNodes();
      $('nodes').scrollTop = 0;
    }),
);
$('boost').onclick = async () => {
  const s = statusData;
  if (s.running) {
    if (
      s.console?.active &&
      !confirm(
        isDownload(s)
          ? '主机仍有连接，停用后请关闭 Switch 代理。继续停止吗？'
          : '主机仍有连接，请先切回日常 Wi-Fi，避免断网。继续停止吗？',
      )
    )
      return;
    batch?.controller.abort();
    await change(
      'boost/stop',
      {},
      isDownload(s) ? '代理已停止，请关闭 Switch 代理' : '网关已停止，主机请切回日常 Wi-Fi',
    );
  } else if (!selected()) {
    if (remote) return toast('请先在电脑上导入订阅');
    openSheet('settings');
  } else if (s.link?.lan_ready === false || s.conflicts?.some((issue) => issue.level === 'block')) {
    openSheet('diagnosis');
  } else if (s.link?.address_valid === false) {
    openSheet('settings');
    $('ip').focus();
  } else if (scene === 'game' && !selected().supports_udp) {
    if (!s.nodes.some((n) => n.supports_udp)) return openSheet('settings');
    $('search').value = '';
    renderNodes();
    $('nodes').querySelector('.pick')?.focus();
    toast('请在列表中选择支持 UDP 的线路');
  } else if (needsAdmin(s)) {
    if (remote) return toast('请在电脑上以管理员身份重启 WinkVPN');
    if (confirm('开启网关需要管理员权限，立即重启 WinkVPN？')) $('admin').click();
  } else await change('boost/start');
};
$('probe').onclick = () => change('node/test-nat', {}, 'UDP 检测已完成');

async function loadLogs() {
  try {
    const { logs } = await api('logs');
    $('lines').textContent = logs.join('\n') || '暂无日志';
    $('lines').scrollTop = $('lines').scrollHeight;
  } catch (e) {
    toast(e.message);
  }
}
async function refreshClients(body) {
  try {
    const { trusted, pending } = await api('remote', body);
    $('clients').replaceChildren();
    function client(ip, allowed) {
      const row = element('div', ip);
      row.append(
        button(
          allowed ? '撤销授权' : '允许此地址',
          () => refreshClients(allowed ? { revoke: ip } : { approve: ip }),
          allowed ? 'danger' : 'primary',
        ),
      );
      $('clients').append(row);
    }
    if (pending) client(pending, false);
    for (const ip of trusted || []) client(ip, true);
    if (!pending && !trusted?.length) $('clients').textContent = '等待手机访问…';
  } catch (e) {
    toast(e.message);
  }
}
function openSheet(id) {
  if (offline && id !== 'themes') return toast('请先连接电脑');
  document.querySelector('dialog[open]')?.close();
  $(id).showModal();
  $(id).scrollTop = 0;
  if (id === 'settings') {
    $('onConnect').checked = !!statusData.automation?.on_connect;
    $('stopIdle').checked = !!statusData.automation?.stop_idle;
    $('devices').replaceChildren();
    $('mode').value = statusData.mode;
    openStrategy(statusData);
    modeNote();
    $('ip').value = statusData.custom_switch_ip || '';
    $('ip').placeholder = statusData.net.suggested_ns_ip || '自动建议';
  } else if (id === 'reports') {
    showSessions(statusData);
  } else if (id === 'remote') {
    const net = statusData.net;
    const address = 'http://' + net.pc_ip + ':' + statusData.http_port;
    $('qr').innerHTML = net.pc_ip ? window.renderQRSvg(address, 180) : '';
    $('address').textContent = net.pc_ip ? address + ' · MAC ' + net.mac : '未获取到局域网地址';
    refreshClients();
  } else if (id === 'logs') loadLogs();
}
all('[data-open]').forEach((b) => (b.onclick = () => openSheet(b.dataset.open)));
$('refreshLogs').onclick = loadLogs;
$('copyLogs').onclick = async () => {
  try {
    await navigator.clipboard.writeText($('lines').textContent);
    toast('日志已复制');
  } catch {
    toast('复制失败，请手动选择文本');
  }
};
$('subscription').onsubmit = async (e) => {
  e.preventDefault();
  if (await change('sub/update', { sub_url: $('url').value.trim() }, '订阅已更新')) {
    $('url').value = '';
    expanded = false;
    $('search').value = '';
    rowCache.clear();
    measurements.clear();
    renderNodes();
    $('settings').close();
  }
};
$('gateway').onsubmit = async (e) => {
  e.preventDefault();
  await change(
    'settings',
    {
      mode: $('mode').value,
      custom_switch_ip: $('ip').value.trim(),
      auto_failover: $('autoFailover').checked,
      scene_preset: $('preset').value,
      game: $('game').value,
      split_download: $('split').checked,
      download_tag: $('downloadTag').value,
    },
    '网关设置已保存',
  );
};
$('automation').onsubmit = async (event) => {
  event.preventDefault();
  await change('automation', { on_connect: $('onConnect').checked, stop_idle: $('stopIdle').checked }, '自动化设置已保存');
};
$('keepRunning').onclick = () => change('automation/cancel', {started_at: statusData.started_at}, '已取消本次自动停止');
$('auto').onchange = () => change('autostart', { enabled: $('auto').checked }, '自启设置已更新');
$('admin').onclick = () => change('elevate', {}, '请在 Windows 中确认授权');
$('exit').onclick = async () => {
  if (confirm('退出后台将停止加速，请先将主机切回日常 Wi-Fi。确定退出？') && (await change('exit')))
    window.close();
};
all('[data-power]').forEach(
  (b) =>
    (b.onclick = () => {
      const action = b.dataset.power;
      if (action === 'cancel-shutdown' || confirm('确定让电脑' + b.textContent + '？'))
        change('power', { action }, '指令已发送');
    }),
);
watch();
async function diagnostics(repair) {
  if (repair && !confirm('仅为本模式的 WinkVPN 程序和端口补充专用网络、本地子网入站规则。继续吗？'))
    return;
  const box = $('diagResults'),
    session = statusData.started_at,
    mode = statusData.mode;
  $('repair').hidden = true;
  $('diagnose').disabled = true;
  box.textContent = '正在核对本机设置…';
  try {
    const data = await api(repair ? 'diagnosis/firewall' : 'diagnosis/check', {}, 16000);
    if (statusData.started_at !== session || statusData.mode !== mode) return;
    box.replaceChildren(
      ...[data.dns, data.firewall].map((d) => {
        const p = element('p', (d.level === 'ok' ? '正常 · ' : '警告 · ') + d.text);
        p.dataset.tone = d.level === 'ok' ? 'good' : '';
        return p;
      }),
    );
    $('repair').hidden = !data.can_repair;
  } catch (e) {
    box.textContent = e.message;
  } finally {
    $('diagnose').disabled = false;
  }
}
$('diagnose').onclick = () => diagnostics(false);
$('repair').onclick = () => diagnostics(true);
