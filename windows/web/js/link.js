'use strict';

const isDownload = (s) => s?.mode === 'download_proxy';
const needsAdmin = (s) => !isDownload(s) && s.net.platform === 'windows' && !s.net.is_admin;
const missingForwarding = (s) =>
  s.running && !isDownload(s) && (s.link?.lan_forwarding === false || s.link?.tun_forwarding === false);
const modeHelp = {
  console_only:
    '主机网关支持下载和 UDP 联机。电脑公网 IPv4 流量也经过 TUN，再由原网卡直连。请先关闭其他 TUN。',
  global_rule: '全局分流会同时影响电脑和主机，部分国内域名直连。请先关闭其他 TUN。',
  download_proxy: '仅处理指定 IP 发来的 HTTP 代理请求。无需 TUN 或更改电脑路由，不支持 UDP 联机。',
};
function modeNote() {
  $('modeNote').textContent = statusData?.running
    ? '停止加速后可修改接入模式、主机 IP 和订阅。'
    : modeHelp[$('mode').value] + ' 主机 IP 留空使用建议值。';
}

function elapsed(ms) {
  const seconds = Math.max(0, Math.floor(ms / 1000));
  return [Math.floor(seconds / 3600), Math.floor(seconds / 60) % 60, seconds % 60]
    .map((v) => String(v).padStart(2, '0'))
    .join(':');
}
function drawGraph(history = []) {
  // Respect sample times. A failed poll should leave a gap in the curve.
  const max = Math.max(1, ...history.map((p) => Math.max(p.down, p.up)));
  const end = history.at(-1)?.at;
  for (const key of ['down', 'up']) {
    const points = history.map((p, i) => {
      const x = 132 - ((end - p.at) / 60000) * 132;
      const y = 36 - (33 * p[key]) / max;
      return (i && p.at - history[i - 1].at < 2300 ? 'L' : 'M') + x.toFixed(1) + ' ' + y.toFixed(1);
    });
    $(key + 'Graph').setAttribute('d', points.join(' '));
  }
}
function state(id, label, tone = '') {
  $(id).textContent = label;
  $(id).dataset.tone = tone;
}
function advice(s) {
  const link = s.link || {};
  if (!s.net.pc_ip || link.lan_ready === false) return '请确认网线或 Wi-Fi，换网后停止并重新开启加速。';
  if (link.address_valid === false) return '请在设置中填写与电脑同网段的可用主机 IP。';
  if (!selected()) return '先在电脑上导入订阅，选择一条线路。';
  if (missingForwarding(s)) return '网关转发未就绪，先停止加速，检查其他 TUN 后重试。';
  if (!s.running) return modeHelp[s.mode];
  if (!isDownload(s) && link.other_route)
    return '主机首选 DNS 的路由没有指向 WinkTun。请检查其他代理的 TUN 设置并重启加速。';
  if (!s.console) return '暂时没有内核采样结果，若一直未恢复请查看运行日志。';
  if (scene === 'game' && !isDownload(s) && udpFailed(s))
    return 'UDP 未确认。请在连接诊断中复测，或在联机视图选择其他 UDP 线路。HTTP 延迟不能验证联机。';
  if (scene === 'game' && !isDownload(s) && s.console.active && !s.console.udp)
    return '仅观察到 TCP。打开游戏进入房间，再检查主机 UDP 连接。';
  if (s.console.active)
    return '已观察到指定主机 IP 的代理连接。HTTP 延迟仅供选线参考，游戏体验请在主机上确认。';
  if (isDownload(s))
    return '核对 Switch 当前 IP 和代理端口，确认家庭网络允许入站访问，然后打开 eShop 下载。';
  return '请在 Switch 上测试连接或打开 eShop。核对主机 IP、网关及 DNS，短连接可能未被采样。';
}
function renderLink(s) {
  const lite = isDownload(s),
    link = s.link || {},
    stats = s.console;
  const ready = s.running && !missingForwarding(s) && link.lan_ready !== false;
  const test = measurements.get(s.selected_tag);
  const last = stats?.last_active
    ? new Date(stats.last_active).toLocaleTimeString('zh-CN', { hour12: false })
    : '';
  $('serviceLabel').textContent = lite ? '下载代理' : '电脑网关';
  $('elapsed').textContent = s.running && s.started_at ? elapsed(Date.now() - s.started_at) : '';
  $('downRate').textContent = rate(stats?.down_bps);
  $('upRate').textContent = rate(stats?.up_bps);
  drawGraph(stats?.history);

  if (link.lan_ready === false) state('pcState', '检查网卡', 'bad');
  else if (missingForwarding(s)) state('pcState', '转发异常', 'bad');
  else if (s.running && !lite && link.other_route) state('pcState', '检查路由', 'bad');
  else if (s.core_failed) state('pcState', '异常停止', 'bad');
  else if (ready) state('pcState', '已启动', 'good');
  else state('pcState', needsAdmin(s) ? '需管理员权限' : '待启动');
  const game = scene === 'game' && !lite;
  if (game && stats?.active)
    state('consoleState', stats.udp ? stats.udp + ' 条 UDP' : '仅 TCP', stats.udp ? 'good' : '');
  else if (stats?.active) state('consoleState', stats.active + ' 条连接', 'good');
  else
    state(
      'consoleState',
      !s.running ? '未检测' : !stats ? '等待采样' : stats.seen ? '暂无连接' : '等待接入',
    );
  if (!selected()) state('nodeState', '未选线路');
  else if (game && s.running && udpFailed(s)) state('nodeState', 'UDP 未确认', 'bad');
  else if (
    game &&
    s.running &&
    (s.nat?.supports_udp || (s.health?.source === 'stun' && s.health.rtt_ms))
  )
    state('nodeState', 'UDP 已响应', 'good');
  else if (game && s.running) state('nodeState', 'UDP 待测');
  else if (test?.pending) state('nodeState', '检测中…');
  else if (test?.delay != null) state('nodeState', test.delay + ' ms', 'good');
  else if (test) state('nodeState', '检测失败', 'bad');
  else if (s.nat?.supports_udp) state('nodeState', 'UDP 已响应', 'good');
  else if (s.nat) state('nodeState', 'UDP 无响应', 'bad');
  else state('nodeState', s.running || !remote ? '测延迟 ↗' : '尚未检测');
  $('routeCheck').disabled = busy || offline || !!batch;
  $('routeCheck').title =
    game && s.running
      ? '查看 UDP 诊断'
      : !selected() || (remote && !s.running)
        ? '查看启动条件'
        : s.running
          ? '测当前线路 HTTP 延迟'
          : '只测当前线路的 HTTP 延迟，不启动网关';
  $('httpProbe').disabled = (remote && !s.running) || !selected() || busy || offline || !!batch;
  $('httpProbe').textContent = test?.pending
    ? '检测中…'
    : test?.delay != null
      ? '重测 · ' + test.delay + ' ms'
      : '测 HTTP 延迟';
  $('probe').hidden = $('udpHelp').hidden = lite;
  const checks = [];
  function check(title, text, ok) {
    const row = element('li');
    row.dataset.tone = ok == null ? '' : ok ? 'good' : 'bad';
    row.append(element('strong', title), element('span', text));
    checks.push(row);
  }
  check(
    '电脑网络',
    link.lan_ready === false ? '网卡或地址已变化' : s.net.interface_name || '未识别',
    link.lan_ready,
  );
  if (link.route_interface && !lite)
    check('到 ' + s.switch_dns + ' 的路由', link.route_interface, !link.other_route);
  check(
    '主机地址',
    link.address_valid === false ? '请修改主机 IP' : s.net.suggested_ns_ip,
    link.address_valid,
  );
  check('运行权限', lite ? '无需提权' : needsAdmin(s) ? '需要管理员权限' : '可用', !needsAdmin(s));
  if (!lite) {
    const flag = (v) => (v == null ? '未知' : v ? '已开启' : '未开启');
    check(
      '网卡转发',
      s.running
        ? '局域网 ' + flag(link.lan_forwarding) + ' · TUN ' + flag(link.tun_forwarding)
        : '启动时配置',
      missingForwarding(s) ? false : (s.running && link.lan_forwarding && link.tun_forwarding) || null,
    );
  }
  check(
    '线路 HTTP',
    test?.pending ? '检测中' : test?.delay != null ? test.delay + ' ms' : test ? '失败' : '未检测',
    !test || test.pending ? null : test.delay != null,
  );
  if (!lite)
    check('主机游戏 UDP', stats?.udp ? stats.udp + ' 条连接' : '尚未观察到', stats?.udp ? true : null);
  check(
    '主机接入',
    stats?.active ? '有代理连接' : last ? '上次连接 ' + last : '未观察到连接',
    stats?.active ? true : null,
  );
  $('checks').replaceChildren(...checks);
  $('advice').textContent = advice(s);
}

function renderNetwork(s) {
  const n = s.net,
    lite = isDownload(s);
  $('editAddress').hidden = s.running;
  const pairs = lite
    ? [
        ['主机 IP', n.suggested_ns_ip],
        ['代理服务器', n.pc_ip],
        ['代理端口', String(s.proxy_port)],
        ['DNS', '自动'],
      ]
    : [
        ['主机 IP', n.suggested_ns_ip],
        ['子网掩码', n.subnet_mask],
        ['网关', n.pc_ip],
        ['首选 DNS', s.switch_dns],
      ];
  if (!s.custom_switch_ip) pairs[0][0] = '建议 IP';
  details('quickNetwork', pairs);
  details('network', pairs);
  $('nextStep').textContent = s.console?.active
    ? '已检测到主机的代理连接'
    : !s.custom_switch_ip
      ? '建议值尚未确认，点「修改 IP」核对地址'
      : lite
        ? '核对主机 IP，网关填路由器，开启代理'
        : s.running
          ? '在 Switch 上选择「测试连接」'
          : '手动填写 IP 和 DNS，关闭代理';
  $('guideMode').textContent =
    '在「设置 → 互联网 → 互联网设置」选择 Wi-Fi，进入「更改设置」。' +
    (lite
      ? '保留原来的路由器网关和自动 DNS。将主机当前 IPv4 填入 WinkVPN 设置，建议预留该地址。开启代理服务器，填写下方地址和端口，不使用认证。'
      : '将 IP 和 DNS 设为手动，网关填电脑地址，关闭代理服务器。');
  $('dnsNote').textContent = lite
    ? '电脑只接受上述主机 IP 的代理请求。目前路由器地址为 ' +
      (n.router_gateway || '未识别，请保持原设置') +
      '。'
    : s.dns_note || '主机 DNS 请求由网关处理。';
  $('guideTest').textContent = lite
    ? '打开 eShop 下载，查看首页主机流量。没有连接时请核对主机 IP、电脑防火墙及 Wi-Fi 设备隔离。仅支持使用 HTTP 代理的应用。停用前请关闭主机代理。'
    : '主机测试通过后，再打开 eShop 或加入游戏房间。停止加速前先切回日常 Wi-Fi。无法连接时检查访客隔离、IP 冲突与其他 TUN。';
}
