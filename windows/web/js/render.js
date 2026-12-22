'use strict';
const sortButton = (field) => document.querySelector('[data-sort="' + field + '"]');
function selected() {
  return statusData?.nodes?.find((n) => n.tag === statusData.selected_tag);
}
function quality(tag) {
  return scene === 'game' ? measurements.get(tag)?.spread : statusData.console?.peaks?.[tag];
}
// One per region first. Do not treat protocol support as a successful UDP probe.
function shortlist(nodes, selectedTag) {
  const priority = ['日本', '香港', '新加坡', '台湾', '韩国'];
  const rank = (n) => {
    const i = priority.indexOf(n.region);
    return i < 0 ? priority.length : i;
  };
  const eligible = nodes.filter((n) => n.supports_udp);
  const pool = (scene === 'game' && eligible.length ? eligible : nodes.slice()).sort(
    (a, b) => rank(a) - rank(b),
  );
  const picked = new Set(nodes.filter((n) => n.tag === selectedTag));
  for (const n of nodes) if (statusData?.favorites?.includes(n.tag)) picked.add(n);
  const best = pastBest(scene);
  if (best) for (const n of nodes) if (n.tag === best) picked.add(n);
  const areas = new Set([...picked].map((n) => n.region));
  for (const n of pool) {
    if (areas.has(n.region)) continue;
    picked.add(n);
    areas.add(n.region);
  }
  return [...new Set([...picked, ...pool])].slice(0, 4);
}
function sceneNodes() {
  return (statusData?.nodes || []).filter((n) => scene === 'download' || n.supports_udp);
}
function filteredNodes() {
  const term = $('search').value.trim().toLowerCase();
  const candidates = sceneNodes();
  const rows = expanded
    ? candidates.filter((n) =>
        [n.tag, n.region, n.type, regions[n.region]].some((v) => v?.toLowerCase().includes(term)),
      )
    : shortlist(candidates, statusData?.selected_tag);
  if (sortBy === 'default') return rows;
  const metric = (n) => (sortBy === 'quality' ? quality(n.tag) : measurements.get(n.tag)?.delay);
  const desc = (sortBy === 'quality' && scene === 'download') !== reversed;
  return rows.sort((a, b) => {
    const x = metric(a),
      y = metric(b);
    if (!Number.isFinite(x)) return Number.isFinite(y) ? 1 : 0;
    if (!Number.isFinite(y)) return -1;
    return desc ? y - x : x - y;
  });
}
function makeRow(node) {
  const row = element('div', null, 'row');
  const pick = button('', () => selectNode(node.tag), 'pick');
  const code = element('span', regions[node.region] || '•', 'code');
  const name = element('span', node.tag.replace(/^\p{Regional_Indicator}{2}\s*/u, ''), 'name');
  name.dataset.type = node.type.toUpperCase();
  pick.title = node.tag + ' · ' + (node.supports_udp ? 'UDP 候选' : '仅 TCP');
  pick.append(code, name);
  row.append(
    pick,
    element('span', name.dataset.type, 'protocol'),
    element('span', null, 'metric'),
    button('', () => measure([node]), 'delay'),
    element('span', node.supports_udp ? '下载与联机' : '仅下载', 'usage'),
    button('', () => selectNode(node.tag), 'choose'),
  );
  return row;
}
const rowCache = new Map();
function renderNodes() {
  const rows = filteredNodes(),
    game = scene === 'game',
    s = statusData;
  const list = $('nodes');
  const total = sceneNodes().length;
  const panel = list.closest('.panel');
  panel.classList.toggle('idle', !s?.running);
  panel.classList.toggle('expanded', expanded);
  panel.classList.toggle('lite', isDownload(s));
  $('listTitle').textContent = expanded ? (game ? '联机线路' : '全部线路') : '常用线路';
  $('expand').hidden = !expanded && rows.length === total;
  $('expand').setAttribute('aria-expanded', expanded);
  $('expand').textContent = expanded ? '收起' : '更多线路';
  $('search').parentElement.hidden = !expanded;
  $('batch').hidden = !s?.running;
  $('count').textContent = rows.length + ' 条';
  $('lineMeta').textContent = expanded ? '协议' : '地区';
  const qualityLabel = game ? 'HTTP 波动' : '本次峰值';
  for (const field of ['quality', 'delay']) {
    const sort = sortButton(field);
    const active = sortBy === field;
    const asc = (field === 'delay' || game) !== reversed;
    sort.textContent =
      (field === 'quality' ? qualityLabel : 'HTTP 延迟') + (active ? (asc ? ' ↑' : ' ↓') : ' ↕');
    sort.classList.toggle('sorted', active);
  }
  $('batch').disabled = (!batch && !rows.length) || offline || busy;
  $('batch').querySelector('span').textContent = batch
    ? '取消 ' + batch.done + '/' + batch.total
    : '批量测 HTTP';
  $('empty').hidden = !!rows.length;
  if (!rows.length) {
    $('empty').textContent = !s?.nodes?.length
      ? remote
        ? '请先在电脑上导入订阅'
        : '暂无节点'
      : $('search').value
        ? '没有匹配的线路'
        : '没有可用的 UDP 候选线路';
    if (!remote && !s?.nodes?.length) $('empty').append(button('导入订阅', () => openSheet('settings')));
  }
  // Reuse rows so regular status polls preserve scroll position and keyboard focus.
  const visible = new Set();
  const best = pastBest(scene);
  rows.forEach((node, index) => {
    const tag = node.tag;
    if (!rowCache.has(tag)) rowCache.set(tag, makeRow(node));
    const row = rowCache.get(tag);
    visible.add(row);
    const [pick, meta, metric, delay, usage, choose] = row.children;
    const region = (s.favorites?.includes(tag) ? '★ ' : '') + (node.region || '其他');
    meta.textContent = expanded ? node.type.toUpperCase() : region;
    pick.querySelector('.name').dataset.type = meta.textContent;
    usage.textContent = isDownload(s) ? 'HTTP 下载' : node.supports_udp ? '下载与联机' : '仅下载';
    if (tag === best) {
      usage.textContent = '历史优选';
      if (s.running && !expanded) meta.textContent = '历史优选';
    } else if (s.favorites?.includes(tag)) usage.textContent = '★ 收藏';
    const active = tag === s.selected_tag;
    row.classList.toggle('active', active);
    pick.setAttribute('aria-pressed', active);
    pick.disabled = offline || busy;
    choose.disabled = offline || busy || active;
    choose.textContent = active ? '使用中' : '选择';
    if (active && !s.running) choose.textContent = '已选中';
    choose.setAttribute('aria-label', choose.textContent + ' ' + tag);
    if (active && !pick.querySelector('svg')) pick.append(icon('check'));
    if (!active) pick.querySelector('svg')?.remove();
    const value = quality(tag);
    metric.textContent = game ? (value == null ? '—' : value + ' ms') : rate(value);
    const m = measurements.get(tag);
    delay.textContent = m?.pending
      ? '检测中'
      : m?.delay != null
        ? m.delay + ' ms'
        : m
          ? '失败'
          : '测延迟';
    delay.title =
      m?.count != null
        ? 'HTTP 成功 ' + m.count + ' / ' + m.total + ' 次，点击重测'
        : '检测 ' + tag + ' 的 HTTP 延迟';
    delay.className = 'delay' + (m && !m.pending ? (m.count ? ' success' : ' error') : '');
    if (m?.total === 3 && m.count < 3) delay.append(element('small', m.count + '/3'));
    delay.disabled = !!batch || offline || busy;
    if (list.children[index] !== row) list.insertBefore(row, list.children[index] || null);
  });
  for (const row of Array.from(list.children)) if (!visible.has(row)) row.remove();
  $('hint').textContent = splitOn(s)
    ? '列表切换主线路。仅更换下载线路请使用上方的「下载线路」选择框。'
    : isDownload(s)
      ? '只加速使用 HTTP 代理的下载。游戏联机请改用主机网关。'
      : !s?.running
        ? game
          ? '仅显示支持 UDP 的候选线路，开启后可检测联机。'
          : expanded
            ? '仅下载线路不支持 UDP 联机。'
            : remote
              ? '开启后可测延迟。'
              : '点击「线路检测」可先测当前线路，无需启动网关。'
        : game
          ? 'HTTP 三次探测取中位数，波动为最大与最小值之差。'
          : '峰值按本次加速中主机的持续连接采样。HTTP 延迟不代表下载速度。';
}
function details(id, pairs) {
  $(id).replaceChildren(
    ...pairs.flatMap(([key, value]) => [element('dt', key), element('dd', value || '—')]),
  );
}
function renderDetails(s) {
  const net = s.net;
  renderNetwork(s);
  renderLink(s);
  details('health', [
    [
      '接入模式',
      isDownload(s) ? '轻量下载 · HTTP' : s.mode === 'global_rule' ? '全局分流 · TUN' : '主机网关 · TUN',
    ],
    ['服务', s.running ? '已启动' : '已停止'],
    [
      '运行时长',
      s.running && s.started_at
        ? Math.max(0, Math.floor((Date.now() - s.started_at) / 60000)) + ' 分钟'
        : '—',
    ],
    ['主机代理连接', s.console ? s.console.active + ' 条' : '未采样'],
    ['主机 TCP / UDP', s.console ? s.console.tcp + ' / ' + s.console.udp : '—'],
    ['网卡', net.interface_name],
    ['路由器', net.router_gateway],
    ['电脑 IP', net.pc_ip],
    ['当前节点', s.selected_tag],
    ...(splitOn(s)
      ? [
          ['下载线路', s.download_tag],
          ['下载线路连接', String(s.console?.download_active ?? '—')],
        ]
      : []),
    ['主机平均下载', rate(s.console?.average_bps)],
    ['最近 HTTP 探测', s.health?.http_ms ? s.health.http_ms + ' ms' : '—'],
    ['网关总下载', s.running ? rate(s.traffic.down_bps) : '—'],
    ['网关总上传', s.running ? rate(s.traffic.up_bps) : '—'],
  ]);
  $('result').textContent = s.nat
    ? (s.nat.supports_udp ? '收到 UDP 响应 · ' + s.nat.rtt_ms + ' ms' : '未确认 UDP 可用') +
      ' · ' +
      s.nat.detail
    : '';
  $('probe').disabled = busy || offline || !s.running;
  $('probe').textContent = s.running ? '检测当前线路 UDP' : '请先开启加速';
  $('source').textContent = s.has_subscription
    ? s.sub_format + ' · ' + s.nodes.length + ' 条 · ' + s.last_updated + ' 更新，留空可刷新。'
    : '可导入 Clash 或 sing-box 订阅。';
  $('update').textContent = s.has_subscription ? '更新订阅' : '导入订阅';
  $('admin').hidden = net.is_admin || net.platform !== 'windows';
  $('auto').checked = s.auto_start;
  $('automationNote').textContent = s.automation_note || (s.console_bound ? '已绑定主机 MAC' : '尚未绑定主机');
  $('auto').disabled = busy || offline;
  all('#gateway input,#gateway select,#gateway button,#subscription input,#subscription button').forEach(
    (el) => (el.disabled = s.running || busy || offline),
  );
  modeNote();
}
function render() {
  const s = statusData;
  $('idleNotice').hidden = offline || !(s?.idle_seconds || s?.download_watch);
  if (s?.idle_seconds || s?.download_watch) $('idleMessage').textContent = s.idle_seconds
    ? '主机空闲，' + s.idle_seconds + ' 秒后停止加速' + (s.download_watch ? '并睡眠' : '')
    : '手机下载守候中 · 电脑正在检测主机流量';
  const game = scene === 'game';
  all('[data-scene]').forEach((b) => b.setAttribute('aria-pressed', b.dataset.scene === scene));
  $('boost').disabled = offline || busy;
  $('host').classList.toggle('online', !offline);
  $('host').textContent = offline ? '控制台离线' : remote ? '已连接电脑' : s.net.pc_ip || '本机';
  if (offline) {
    $('headline').textContent = '控制台离线';
    $('quickNetwork').replaceChildren();
    $('editAddress').hidden = true;
    $('nextStep').textContent = '等待重新连接';
    $('subtitle').textContent = '连接恢复后自动刷新';
    for (const id of ['pcState', 'consoleState', 'nodeState', 'downRate', 'upRate']) state(id, '—');
    $('elapsed').textContent = '';
    drawGraph();
    $('pulseStrip').hidden = true;
    all('.strategy button,.strategy select').forEach((b) => (b.disabled = true));
    all('[data-engine],#routeCheck,#httpProbe').forEach((b) => (b.disabled = true));
    $('boost').querySelector('span').textContent = '等待连接';
    $('batch').disabled = true;
    all('.row button,dialog form button,#probe,#auto').forEach((b) => (b.disabled = true));
    return;
  }
  const cur = selected(),
    needsUDP = game && !cur?.supports_udp;
  const running = s.running;
  const noUDP = game && !s.nodes.some((n) => n.supports_udp);
  const lite = isDownload(s);
  $('gatewayLabel').textContent = s.mode === 'global_rule' ? '全局分流' : '主机网关';
  all('[data-engine]').forEach((b) => {
    const active = (b.dataset.engine === 'download_proxy') === lite;
    b.setAttribute('aria-pressed', active);
    b.disabled = busy || (running && !active);
    b.title = running ? '请先停止加速再切换模式' : modeHelp[active ? s.mode : b.dataset.engine];
  });
  document.querySelector('.filters').hidden = lite;
  let title = !cur ? '添加订阅' : lite ? '准备下载' : game ? '准备联机' : '准备加速';
  if (needsUDP && cur) title = noUDP ? '暂无联机线路' : '请选择联机线路';
  if (s.core_failed) title = '加速意外停止';
  if (running) {
    title = !s.console
      ? '正在检测主机'
      : s.console.active
        ? '主机已连接'
        : s.console.seen
          ? '主机暂无流量'
          : '等待主机连接';
    if (game && !lite && s.console?.active) title = s.console.udp ? '检测到主机 UDP' : '仅有 TCP 连接';
    if (game && !lite && udpFailed(s)) title = '联机待验证';
    if (needsUDP) title = '需要联机线路';
  }
  const activity = s.console?.active
    ? game
      ? s.console.active + ' 条连接'
      : rate(s.console.down_bps)
    : lite
      ? '代理已启动'
      : '网关已启动';
  if (s.link?.lan_ready === false) title = '请检查网络';
  else if (missingForwarding(s)) title = '网关转发异常';
  else if (s.link?.address_valid === false) title = '请确认主机 IP';
  $('headline').textContent = title;
  $('subtitle').textContent = cur
    ? (needsUDP ? '仅支持下载' : running ? activity : '当前线路') + ' · ' + cur.tag
    : remote
      ? '请在电脑上导入订阅'
      : '导入订阅，开始为主机加速';
  $('subtitle').title = $('subtitle').textContent;
  $('boost').querySelector('span').textContent = busy
    ? '处理中…'
    : running
      ? '停止加速'
      : !cur
        ? '导入订阅'
        : s.link?.lan_ready === false
          ? '连接诊断'
          : s.link?.address_valid === false
            ? '修改主机 IP'
            : needsUDP
              ? noUDP
                ? '查看设置'
                : '选择联机线路'
              : s.core_failed
                ? '重新加速'
                : '开启加速';
  const conflicts = s.conflicts || [];
  const blocked = conflicts.some((issue) => issue.level === 'block');
  if (blocked && cur && !running && !busy) $('boost').querySelector('span').textContent = '查看冲突';
  $('notice').classList.toggle(
    'info',
    !blocked &&
      !s.core_failed &&
      s.health?.state !== 'bad' &&
      !missingForwarding(s) &&
      s.link?.lan_ready !== false &&
      s.link?.address_valid !== false &&
      !udpFailed(s),
  );
  $('conflicts').replaceChildren(
    ...conflicts.map((issue) => {
      const row = element(
        'p',
        (issue.level === 'block' ? '阻塞 · ' : '警告 · ') + issue.reason + '。' + issue.advice,
      );
      if (issue.level === 'block') row.dataset.tone = 'bad';
      return row;
    }),
  );
  const notice = [
    s.recovery_note,
    s.failover_note,
    s.running && game && !lite && udpFailed(s)
      ? 'UDP 探测未确认，请在诊断中复测或尝试其他联机线路。'
      : '',
    s.health?.state === 'bad' && (!game || lite)
      ? s.health.source === 'stun'
        ? 'UDP 探测异常，请在联机前复测。'
        : 'HTTP 探测未通过，请核对实际下载进度。'
      : '',
    s.health?.state === 'warn' ? '近期探测波动较大，请在联机前查看抖动和探测丢失。' : '',
    ...conflicts.filter((c) => c.level === 'block').map((c) => c.reason + '。' + c.advice),
    conflicts.length && !conflicts.some((c) => c.level === 'block')
      ? '有 ' + conflicts.length + ' 条兼容性提示，可在连接诊断中查看。'
      : '',
    s.core_failed ? '加速内核意外退出。可在电脑「连接诊断 → 运行日志」查看原因。' : '',
    s.link?.other_route
      ? '当前到 8.8.8.8 的路由经过 ' +
        s.link.other_route +
        '。' +
        (lite ? '请留意其他代理的影响。' : '请检查是否有其他 TUN 正在运行。')
      : '',
    s.link?.lan_ready === false || missingForwarding(s)
      ? '请打开连接诊断，检查电脑网卡和转发状态。'
      : '',
    s.link?.address_valid === false && s.net.pc_ip ? '请在设置中修改主机 IP，确保与电脑同网段。' : '',
    s.mode === 'global_rule' ? '全局分流已选中，电脑流量也会参与分流。' : '',
  ]
    .filter(Boolean)
    .join(' ');
  $('notice').hidden = !notice;
  $('notice').textContent = notice;
  renderNodes();
  renderDetails(s);
  renderStrategy(s);
  renderPulse(s);
  renderSmart(s);
}
function receive(s) {
  s.nodes ||= [];
  if (s.started_at !== statusData?.started_at || s.mode !== statusData?.mode) {
    $('diagResults').replaceChildren();
    $('repair').hidden = true;
  }
  if (s.last_updated !== statusData?.last_updated) {
    rowCache.clear();
    measurements.clear();
  }
  if (s.started_at !== statusData?.started_at) {
    batch?.controller.abort();
    measurements.clear();
  }
  if (s.game !== statusData?.game || (isDownload(statusData) && !isDownload(s) && s.game))
    scene = multiplayer(s.game) ? 'game' : 'download';
  if (isDownload(s) && scene !== 'download') {
    scene = 'download';
    sortBy = 'default';
    reversed = false;
    expanded = false;
    $('search').value = '';
  }
  offline = false;
  statusData = s;
  render();
}
