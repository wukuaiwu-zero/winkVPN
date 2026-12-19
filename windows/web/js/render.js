'use strict';
const sortButton = field => document.querySelector('[data-sort="' + field + '"]');
function selected() {
  return statusData?.nodes?.find(n => n.tag === statusData.selected_tag);
}
function quality(tag) {
  return scene === 'game' ? measurements.get(tag)?.spread : statusData.console?.peaks?.[tag];
}
// One per region first. Do not treat protocol support as a successful UDP probe.
function shortlist(nodes, selectedTag) {
  const priority = ['日本', '香港', '新加坡', '台湾', '韩国'];
  const rank = n => {
    const i = priority.indexOf(n.region);
    return i < 0 ? priority.length : i;
  };
  const eligible = nodes.filter(n => n.supports_udp);
  const pool = (eligible.length ? eligible : nodes.slice()).sort((a,b) => rank(a) - rank(b));
  const picked = new Set(nodes.filter(n => n.tag === selectedTag));
  const areas = new Set([...picked].map(n => n.region));
  for (const n of pool) {
    if (areas.has(n.region)) continue;
    picked.add(n);
    areas.add(n.region);
  }
  return [...new Set([...picked, ...pool])].slice(0, 4);
}
function sceneNodes() {
  return (statusData?.nodes || []).filter(n => scene === 'download' || n.supports_udp);
}
function filteredNodes() {
  const term = $('search').value.trim().toLowerCase();
  const candidates = sceneNodes();
  const rows = expanded
    ? candidates.filter(n => [n.tag, n.region, n.type, regions[n.region]].some(v => v?.toLowerCase().includes(term)))
    : shortlist(candidates, statusData?.selected_tag);
  if (sortBy === 'default') return rows;
  const metric = n => (sortBy === 'quality' ? quality(n.tag) : measurements.get(n.tag)?.delay);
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
  $('listTitle').textContent = expanded ? (game ? '联机线路' : '全部线路') : '常用线路';
  $('expand').hidden = !expanded && rows.length === total;
  $('expand').setAttribute('aria-expanded', expanded);
  $('expand').textContent = expanded ? '收起' : '更多线路';
  $('search').parentElement.hidden = !expanded;
  $('batch').hidden = !s?.running;
  $('count').textContent = rows.length + ' 条';
  const qualityLabel = game ? '延迟波动' : '本次峰值';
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
    : '批量测延迟';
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
  rows.forEach((node, index) => {
    const tag = node.tag;
    if (!rowCache.has(tag)) rowCache.set(tag, makeRow(node));
    const row = rowCache.get(tag);
    visible.add(row);
    const [pick, , metric, delay, , choose] = row.children;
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
  $('hint').textContent = !s?.running
    ? game ? '仅显示支持 UDP 的候选线路，开启后可检测联机。'
      : expanded ? '仅下载线路不支持 UDP 联机。' : '优先显示支持联机的线路，开启后可测延迟。'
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
  const network = [
    ['主机 IP', net.suggested_ns_ip],
    ['子网掩码', net.subnet_mask],
    ['网关', net.pc_ip],
    ['首选 DNS', s.switch_dns],
  ];
  details('network', network);
  details('quickNetwork', network);
  $('nextStep').textContent = !s.running ? '手动填写 IP 和 DNS，关闭代理'
    : s.console?.seen ? '已检测到主机流量'
    : s.dns_port_busy ? '请核对首选 DNS，再测试连接' : '在 Switch 上选择「测试连接」';
  $('dnsNote').textContent =
    s.dns_note || '开启加速后，主机的 DNS 请求由网关处理。';
  details('health', [
    ['网关', s.running ? '已启动' : '已停止'],
    [
      '运行时长',
      s.running && s.started_at
        ? Math.max(0, Math.floor((Date.now() - s.started_at) / 60000)) + ' 分钟'
        : '—',
    ],
    ['主机代理连接', s.console ? s.console.active + ' 条' : '未采样'],
    ['网卡', net.interface_name],
    ['电脑 IP', net.pc_ip],
    ['当前节点', s.selected_tag],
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
  $('auto').disabled = busy || offline;
  all('#gateway input,#gateway select,#gateway button,#subscription input,#subscription button').forEach(
    el => (el.disabled = s.running || busy || offline),
  );
  $('modeNote').textContent = s.running
    ? '停止加速后可修改网关设置和订阅。'
    : '主机 IP 留空使用建议值。仅加速主机会将其他 TUN 流量直连，不修改系统代理设置。';
}
function render() {
  const s = statusData;
  const game = scene === 'game';
  all('[data-scene]').forEach(b => b.setAttribute('aria-pressed', b.dataset.scene === scene));
  $('boost').disabled = offline || busy;
  $('host').classList.toggle('online', !offline);
  $('host').textContent = offline ? '控制台离线' : remote ? '已连接电脑' : s.net.pc_ip || '本机';
  if (offline) {
    $('headline').textContent = '控制台离线';
    $('quickNetwork').replaceChildren();
    $('nextStep').textContent = '等待重新连接';
    $('subtitle').textContent = '连接恢复后自动刷新';
    $('device').textContent = 'Nintendo Switch 2';
    $('boost').querySelector('span').textContent = '等待连接';
    $('batch').disabled = true;
    all('.row button,dialog form button,#probe,#auto').forEach(b => (b.disabled = true));
    return;
  }
  const cur = selected(),
    needsUDP = game && !cur?.supports_udp;
  const running = s.running;
  const noUDP = game && !s.nodes.some(n => n.supports_udp);
  let title = !cur ? '添加订阅' : game ? '准备联机' : '准备下载';
  if (needsUDP && cur) title = noUDP ? '暂无联机线路' : '请选择联机线路';
  if (s.core_failed) title = '加速意外停止';
  if (running) {
    title = !s.console ? '正在检测主机' : s.console.active ? '主机已连接'
      : s.console.seen ? '主机暂无流量' : '等待主机连接';
    if (needsUDP) title = '需要联机线路';
  }
  const activity = s.console?.active
    ? (game ? s.console.active + ' 条连接' : rate(s.console.down_bps)) : '网关已启动';
  $('device').textContent = 'Nintendo Switch 2 · ' + (game ? '游戏联机' : '下载与更新');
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
        : needsUDP
          ? noUDP ? '查看设置' : '选择联机线路'
          : s.core_failed ? '重新加速' : '开启加速';
  const notice = [
    s.core_failed ? '加速内核意外退出。可在电脑「连接诊断 → 运行日志」查看原因。' : '',
    s.mode === 'global_rule' ? '全局分流已选中，电脑流量也会参与分流。' : '',
  ]
    .filter(Boolean)
    .join(' ');
  $('notice').hidden = !notice;
  $('notice').textContent = notice;
  renderNodes();
  renderDetails(s);
}
function receive(s) {
  s.nodes ||= [];
  if (s.last_updated !== statusData?.last_updated) {
    rowCache.clear();
    measurements.clear();
  }
  if (s.started_at !== statusData?.started_at) {
    batch?.controller.abort();
    measurements.clear();
  }
  offline = false;
  statusData = s;
  render();
}
