'use strict';
const presets = {
  balanced: '均衡',
  eshop_fast: '下载优先',
  p2p_strict: '严格联机',
  global: '全部走主线路',
};
const games = {
  eshop: ['eShop', 'eshop_fast', '先登录商店，再试下载。推荐优先比较实际持续速度。'],
  update: ['游戏更新', 'eshop_fast', '从游戏菜单检查更新，观察下载线路连接数。'],
  hunter: ['怪猎', 'p2p_strict', '先测试连接，再验证进房和完成任务。联机期间锁定线路。'],
  dance: ['舞力全开', 'balanced', '分别验证育碧登录、歌曲播放和多人房间。联机期间锁定线路。'],
  kart: ['马力欧卡丁车', 'p2p_strict', '请在主机测试 NAT，再尝试加入房间。联机期间锁定线路。'],
  play: ['游戏联机', 'balanced', '测试连接后再验证进房。联机期间锁定线路。'],
};
const multiplayer = (game) => ['hunter', 'dance', 'kart', 'play'].includes(game);
const splitOn = (s) =>
  !isDownload(s) && s.split_download && s.download_tag && s.scene_preset !== 'global';
function fillLines(id, tag, optional = false) {
  const select = $(id),
    nodes = statusData.nodes;
  const key = JSON.stringify(nodes.map((n) => n.tag));
  if (key !== select.dataset.key) {
    select.replaceChildren(
      ...(optional ? [new Option('跟随主线路', '')] : []),
      ...nodes.map((n) => new Option(n.tag, n.tag)),
    );
    select.dataset.key = key;
  }
  if (select.value !== tag) select.value = tag;
}
function strategyNote() {
  const lite = $('mode').value === 'download_proxy',
    global = $('preset').value === 'global';
  $('routing').hidden = lite;
  $('downloadLabel').hidden = global || !$('split').checked;
  $('split').disabled = global || statusData.running || busy || offline;
  $('splitNote').textContent = global
    ? '所有主机代理流量走主线路，暂停下载分流。'
    : '仅已识别的任天堂内容下载 TCP 可走第二条线路。登录、联机和未知流量沿用主策略。';
  $('gameNote').textContent =
    lite && multiplayer($('game').value)
      ? '轻量下载仅支持 HTTP。联机请选择主机网关。'
      : games[$('game').value]?.[2] || '';
}
function openStrategy(s) {
  $('autoFailover').checked = !!s.auto_failover;
  $('game').value = s.game || '';
  $('preset').value = s.scene_preset || 'balanced';
  $('split').checked = !!s.split_download;
  fillLines('downloadTag', s.download_tag || '', true);
  strategyNote();
}
function renderStrategy(s) {
  $('strategyName').disabled = false;
  const game = games[s.game]?.[0] || '通用';
  $('strategyName').textContent =
    (isDownload(s) ? 'HTTP 下载' : game + ' · ' + presets[s.scene_preset || 'balanced']) + '  ›';
  $('liveLabel').hidden = !splitOn(s);
  if (splitOn(s)) fillLines('liveDownload', s.download_tag);
  $('liveDownload').disabled = busy || offline;
  $('favoriteLine').textContent = (s.favorites || []).includes(s.selected_tag)
    ? '★ 已收藏'
    : '☆ 收藏线路';
  $('favoriteLine').hidden = !!s.running;
  $('favoriteLine').disabled = !selected() || busy || offline || s.running;
  $('favoriteLine').title = s.running ? '停止后可修改收藏' : '收藏当前主线路';
  if ($('settings').open) strategyNote();
}
$('favoriteLine').onclick = () => {
  const tag = selected()?.tag,
    favorites = new Set(statusData.favorites);
  if (!tag) return;
  if (favorites.has(tag)) favorites.delete(tag);
  else favorites.add(tag);
  change('settings', { favorites: [...favorites] });
};
$('liveDownload').onchange = async (e) => {
  const tag = e.target.value;
  if (!statusData.running || confirm('更换下载线路可能中断当前下载，继续吗？'))
    await change('node/select', { tag, download: true }, '已切换下载线路');
  renderStrategy(statusData);
};
$('game').onchange = () => {
  $('preset').value = games[$('game').value]?.[1] || 'balanced';
  strategyNote();
};
for (const id of ['split', 'preset', 'mode']) $(id).addEventListener('change', strategyNote);
function udpFailed(s) {
  return s.nat?.supports_udp === false || (s.health?.source === 'stun' && s.health.state === 'bad');
}
function renderPulse(s) {
  const h = s.health;
  $('pulseStrip').hidden = !s.running || !h;
  if ($('pulseStrip').hidden) return;
  const points = h.history || [],
    ms = (n) => (n ? n + ' ms' : '—');
  const udp = h.source === 'stun';
  $('probeKind').textContent = udp ? 'UDP · STUN' : 'HTTP 探测';
  state('rtt', ms(h.rtt_ms), h.state === 'bad' ? 'bad' : h.state === 'good' ? 'good' : '');
  $('meanRTT').textContent = ms(h.avg_ms);
  $('jitter').textContent =
    points.slice(-10).filter((p) => p.ok).length >= 2 ? h.jitter_ms + ' ms' : '—';
  state('loss', points.length ? h.loss_rate + '%' : '—', h.loss_rate >= 10 ? 'bad' : '');
  $('lockNote').textContent = udp
    ? s.line_locked || s.console?.udp
      ? '联机保护 · 已锁线'
      : s.auto_failover
        ? '自动备选已开'
        : '手动切线'
    : '仅测 HTTP';
  const peak = Math.max(1, ...points.map((p) => p.rtt_ms));
  for (const key of ['latency', 'loss']) {
    const loss = key === 'loss';
    let d = '',
      join = false;
    points.forEach((p, i) => {
      if (!loss && !p.ok) {
        join = false;
        return;
      }
      const v = loss ? p.loss_rate / 100 : p.rtt_ms / peak;
      d +=
        (join ? 'L' : 'M') +
        (2 + (i * 176) / Math.max(1, points.length - 1)).toFixed(1) +
        ' ' +
        (34 - v * 31).toFixed(1);
      join = true;
    });
    $(key + 'Path').setAttribute('d', d);
  }
}

function pastBest(use) {
  if (statusData?.learned) return statusData.learned[use] || '';
  let best = '',
    score = -Infinity;
  for (const session of statusData?.sessions || []) {
    if (session.failed || (use === 'game' && (session.game || '') !== (statusData.game || ''))) continue;
    for (const l of session.lines || []) {
      let value;
      if (use === 'game' && l.source === 'stun' && l.samples >= 3 && l.avg_ms > 0 && l.loss_rate < 50)
        value = -l.loss_rate * 10 - l.jitter_ms * 2 - l.avg_ms;
      if (use === 'download' && l.millis >= 5000 && l.bytes >= 1e6) value = l.bytes / l.millis;
      if (value > score) {
        best = l.tag;
        score = value;
      }
    }
  }
  return best;
}
function showSessions(s) {
  const box = $('sessions');
  box.replaceChildren();
  for (const entry of s.sessions || []) {
    const row = element('section');
    row.append(
      element('h4', (games[entry.game]?.[0] || '通用') + ' · ' + entry.main),
      element('small', new Date(entry.at).toLocaleString() + (entry.failed ? ' · 内核意外退出' : '')),
      element(
        'p',
        '主机累计 ' + (entry.bytes / 1e6).toFixed(1) + ' MB · 均速 ' + rate(entry.average_bps),
      ),
    );
    for (const l of entry.lines || []) {
      const speed = l.millis
        ? '均速 ' + rate((l.bytes * 1000) / l.millis) + ' · 峰值 ' + rate(l.peak_bps)
        : '';
      const health = l.samples
        ? [
            l.source.toUpperCase(),
            l.avg_ms ? l.avg_ms + ' ms' : '未响应',
            '抖动 ' + l.jitter_ms + ' ms',
            '探测丢失 ' + l.loss_rate + '%',
          ].join(' · ')
        : '';
      row.append(element('p', [l.tag, speed, health].filter(Boolean).join('　')));
    }
    box.append(row);
  }
  if (!box.childElementCount) box.textContent = '停止加速后即可查看本次记录。';
}
let evaluating = null,
  quietSince = 0,
  quietAlert = false;
function renderSmart(s) {
  $('historyBtn').hidden = false;
  $('historyBtn').disabled = offline;
  $('smart').hidden = !s.nodes.length;
  $('smart').textContent = evaluating ? '检测中…' : scene === 'game' ? '联机智能推荐' : '下载智能推荐';
  $('smart').disabled = offline || busy || !!evaluating || !!batch;
  $('quickNetwork').hidden = !!s.running && !!s.console?.seen;
  $('liveSummary').hidden = !$('quickNetwork').hidden;
  $('setupTitle').textContent = $('quickNetwork').hidden ? '主机实况' : 'Switch 配网';
  if ($('quickNetwork').hidden) {
    const c = s.console;
    details('liveSummary', [
      ['主机 IP', s.net.suggested_ns_ip],
      ['TCP / UDP', c.tcp + ' / ' + c.udp],
      ['下载均速', rate(c.average_bps)],
      ['本次下载', ((c.bytes || 0) / 1e6).toFixed(1) + ' MB'],
    ]);
    $('nextStep').textContent =
      scene === 'game'
        ? udpFailed(s)
          ? 'UDP 未确认，请打开连接诊断'
          : c.udp
            ? '已观察到游戏主机 UDP 流量'
            : '尚未观察到主机 UDP 流量'
        : c.down_bps > 50000
          ? '正在下载 · 配网参数见教程'
          : '请在主机确认下载进度';
  }
  if (!s.running || !s.console || s.console.bytes < 10000000 || s.console.down_bps > 10000) {
    quietSince = 0;
    quietAlert = false;
  } else if (s.console.bytes >= 10000000 && scene === 'download') {
    quietSince ||= Date.now();
    if (!quietAlert && Date.now() - quietSince > 60000) {
      quietAlert = true;
      toast('下载流量已低于 10 KB/s 一分钟，请检查主机进度。');
    }
    if (quietAlert) $('nextStep').textContent = '下载已安静一分钟，请在主机确认进度';
  }
}
$('recommend').addEventListener('close', () => evaluating?.abort());
$('smart').onclick = async () => {
  const s = statusData,
    use = scene,
    game = use === 'game',
    split = !game && !!splitOn(s);
  const nodes = filteredNodes();
  if (!nodes.length) return toast('当前没有候选线路');
  const tags = nodes.slice(0, 6).map((n) => n.tag);
  const current = split ? s.download_tag : s.selected_tag;
  if (!expanded) {
    for (const tag of [current, pastBest(use)])
      if (tag && !tags.includes(tag) && sceneNodes().some((n) => n.tag === tag)) tags.push(tag);
    const region = selected()?.region;
    const nearby = sceneNodes().find((n) => n.region === region && !tags.includes(n.tag));
    if (game && nearby) {
      if (tags.length >= 6) tags.splice(3, 1);
      tags.push(nearby.tag);
    }
  }
  openSheet('recommend');
  const controller = (evaluating = new AbortController());
  renderSmart(s);
  $('ranking').replaceChildren();
  $('applyBest').hidden = true;
  $('explain').textContent =
    '正在检测 ' + tags.length + ' 条候选线路，每批最多 3 条。关闭即可取消。';
  try {
    const data = await api('node/smart-select', { scene: use, tags }, 75000, controller.signal);
    if (controller.signal.aborted) return;
    $('explain').textContent = game
      ? '优先考虑 UDP 响应次数、往返延迟和稳定性。探测结果无法直接判断游戏 NAT。'
      : '优先比较主机持续下载均速，缺少实际下载记录时只比较 HTTP 可达性与延迟。';
    for (const r of data.results || []) {
      const row = element('section');
      row.append(
        element('strong', (r.tag === data.best ? '推荐 · ' : '') + r.tag),
        element(
          'p',
          [
            r.hint,
            game && r.score ? r.score + ' 分' : '',
            r.http_ms ? 'HTTP ' + r.http_ms + ' ms' : '',
            r.speed_bps ? rate(r.speed_bps) : '',
          ]
            .filter(Boolean)
            .join(' · '),
        ),
      );
      $('ranking').append(row);
    }
    if (!data.best) $('explain').textContent += ' 暂无足够可靠的结果，保持原线。';
    if (current === data.best) $('explain').textContent += ' 当前已是推荐线路。';
    if (!data.best || current === data.best) return;
    $('applyBest').hidden = false;
    $('applyBest').textContent = split ? '切换下载线路' : '使用推荐主线路';
    $('applyBest').onclick = async () => {
      if (
        statusData.started_at !== s.started_at ||
        statusData.last_updated !== s.last_updated ||
        statusData.selected_tag !== s.selected_tag ||
        statusData.download_tag !== s.download_tag ||
        statusData.mode !== s.mode ||
        statusData.game !== s.game ||
        !!splitOn(statusData) !== !!splitOn(s)
      )
        return toast('当前配置有变化，请重新推荐');
      if (s.running && !confirm('切换可能影响下载或联机，确认切换至 ' + data.best + '？')) return;
      if (await change('node/select', { tag: data.best, download: split }, '推荐线路已选中'))
        $('recommend').close();
    };
  } catch (e) {
    if (!controller.signal.aborted) $('explain').textContent = e.message;
  } finally {
    if (evaluating === controller) evaluating = null;
    renderSmart(statusData);
  }
};
