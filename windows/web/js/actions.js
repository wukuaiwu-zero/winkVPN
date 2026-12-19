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
    if (!offline) renderNodes();
  }
}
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
  b =>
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
  b =>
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
    batch?.controller.abort();
    await change('boost/stop', {}, '网关已停止，主机请切回日常 Wi-Fi');
  } else if (!selected()) {
    if (remote) return toast('请先在电脑上导入订阅');
    openSheet('settings');
  } else if (scene === 'game' && !selected().supports_udp) {
    if (!s.nodes.some(n => n.supports_udp)) return openSheet('settings');
    $('search').value = '';
    renderNodes();
    $('nodes').querySelector('.pick')?.focus();
    toast('请在列表中选择支持 UDP 的线路');
  } else if (s.net.platform === 'windows' && !s.net.is_admin) {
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
    $('mode').value = statusData.mode;
    $('ip').value = statusData.custom_switch_ip || '';
    $('ip').placeholder = statusData.net.suggested_ns_ip || '自动建议';
  } else if (id === 'remote') {
    const net = statusData.net;
    const address = 'http://' + net.pc_ip + ':' + statusData.http_port;
    $('qr').innerHTML = net.pc_ip ? window.renderQRSvg(address, 180) : '';
    $('address').textContent = net.pc_ip ? address + ' · MAC ' + net.mac : '未获取到局域网地址';
    refreshClients();
  } else if (id === 'logs') loadLogs();
}
all('[data-open]').forEach(b => (b.onclick = () => openSheet(b.dataset.open)));
$('refreshLogs').onclick = loadLogs;
$('copyLogs').onclick = async () => {
  try {
    await navigator.clipboard.writeText($('lines').textContent);
    toast('日志已复制');
  } catch {
    toast('复制失败，请手动选择文本');
  }
};
$('subscription').onsubmit = async e => {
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
$('gateway').onsubmit = async e => {
  e.preventDefault();
  await change(
    'settings',
    { mode: $('mode').value, custom_switch_ip: $('ip').value.trim() },
    '网关设置已保存',
  );
};
$('auto').onchange = () => change('autostart', { enabled: $('auto').checked }, '自启设置已更新');
$('admin').onclick = () => change('elevate', {}, '请在 Windows 中确认授权');
$('exit').onclick = async () => {
  if (confirm('退出后台将停止加速，请先将主机切回日常 Wi-Fi。确定退出？') && (await change('exit')))
    window.close();
};
all('[data-power]').forEach(
  b =>
    (b.onclick = () => {
      const action = b.dataset.power;
      if (action === 'cancel-shutdown' || confirm('确定让电脑' + b.textContent + '？'))
        change('power', { action }, '指令已发送');
    }),
);
watch();
