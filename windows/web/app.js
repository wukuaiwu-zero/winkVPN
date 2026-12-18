const state = {
  status: null,
  filter: "gaming",
  delays: {}, // tag -> number (ms) or -1
  lastQRUrl: "",
};

const $ = (id) => document.getElementById(id);

function showToast(msg) {
  const el = $("toast");
  el.textContent = msg;
  el.classList.remove("hidden");
  clearTimeout(showToast._t);
  showToast._t = setTimeout(() => el.classList.add("hidden"), 2800);
}

async function api(path, opts = {}) {
  const res = await fetch(path, {
    headers: { "Content-Type": "application/json" },
    ...opts,
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) {
    throw new Error(data.error || `请求失败 (${res.status})`);
  }
  return data;
}

function formatBps(bps) {
  if (!bps || bps <= 0) return "0 B/s";
  if (bps < 1024) return `${bps} B/s`;
  if (bps < 1024 * 1024) return `${(bps / 1024).toFixed(1)} KB/s`;
  return `${(bps / 1024 / 1024).toFixed(2)} MB/s`;
}

function renderStatus(s) {
  state.status = s;

  $("statusDot").classList.toggle("on", !!s.running);
  $("statusSub").textContent = s.running ? "Switch 透明网关运行中" : "未启动";

  const boostBtn = $("boostBtn");
  boostBtn.textContent = s.running ? "停止 Switch 加速" : "开启 Switch 加速";
  boostBtn.classList.toggle("stop", !!s.running);

  $("currentNode").textContent = s.selected_tag || "未选择节点";
  $("downSpeed").textContent = formatBps(s.traffic?.down_bps);
  $("upSpeed").textContent = formatBps(s.traffic?.up_bps);

  $("modeBadge").textContent = s.mode === "global_rule" ? "全局分流" : "仅 Switch";
  $("modeSelect").value = s.mode || "console_only";

  const net = s.net || {};
  $("nsIP").textContent = net.suggested_ns_ip || "--";
  $("nsMask").textContent = net.subnet_mask || "255.255.255.0";
  $("nsGateway").textContent = net.pc_ip || "--";
  $("nsDNS1").textContent = net.pc_ip || "--";
  $("pcMac").textContent = net.mac ? `MAC: ${net.mac}` : "";

  const elevateBtn = $("elevateBtn");
  if (net.platform === "windows" && !net.is_admin) {
    elevateBtn.classList.remove("hidden");
  } else {
    elevateBtn.classList.add("hidden");
  }

  const remoteUrl = net.pc_ip ? `http://${net.pc_ip}:${s.http_port || 17890}` : "";
  $("remoteUrl").textContent = remoteUrl || "未检测到局域网 IP";
  if (remoteUrl && remoteUrl !== state.lastQRUrl && window.renderQRSvg) {
    state.lastQRUrl = remoteUrl;
    $("qrBox").innerHTML = window.renderQRSvg(remoteUrl, 96);
  }

  // NAT result
  const nat = s.nat;
  const natBadge = $("natBadge");
  natBadge.classList.remove("good", "warn", "bad");
  if (nat && nat.nat_type) {
    natBadge.textContent = nat.nat_type;
    $("natRtt").textContent = nat.rtt_ms > 0 ? `${nat.rtt_ms} ms` : "--";
    $("natDetail").textContent = nat.detail || "";
    if (nat.nat_type === "NAT A" || nat.nat_type === "NAT B") natBadge.classList.add("good");
    else if (nat.nat_type === "NAT D") natBadge.classList.add("warn");
    else natBadge.classList.add("bad");
  } else {
    natBadge.textContent = "NAT 未测";
    $("natRtt").textContent = "--";
    $("natDetail").textContent = s.running ? "可点击右下角「测 NAT」检测当前节点 UDP 联机等级" : "";
  }

  if (document.activeElement !== $("subUrlInput")) {
    $("subUrlInput").value = s.sub_url || "";
  }
  $("subUpdated").textContent = s.last_updated ? `更新于 ${s.last_updated}` : "未更新";
  $("autoStartToggle").checked = !!s.auto_start;

  const isWin = net.platform === "windows";
  $("autoStartRow").classList.toggle("hidden", !isWin);
  $("powerCard").classList.toggle("hidden", !isWin);

  renderNodes();
}

function renderNodes() {
  const s = state.status;
  const listEl = $("nodeList");
  const nodes = (s && s.nodes) || [];
  const filtered = state.filter === "gaming" ? nodes.filter((n) => n.category === "gaming") : nodes;

  if (!nodes.length) {
    listEl.innerHTML = `<div class="empty">暂无节点，请先在「设置」中填入订阅链接并更新。</div>`;
    return;
  }
  if (!filtered.length) {
    listEl.innerHTML = `<div class="empty">当前订阅没有识别到独立 UDP 游戏节点，可切换到「全部节点」查看。</div>`;
    return;
  }

  listEl.innerHTML = "";
  for (const n of filtered) {
    const item = document.createElement("div");
    item.className = "node-item" + (n.tag === s.selected_tag ? " selected" : "");
    item.onclick = () => selectNode(n.tag);

    const left = document.createElement("div");
    const title = document.createElement("div");
    title.className = "node-name";
    title.textContent = n.tag;

    const meta = document.createElement("div");
    meta.className = "node-meta";
    const protoTag = document.createElement("span");
    protoTag.className = "tag" + (n.supports_udp ? " udp" : "");
    protoTag.textContent = n.type.toUpperCase();
    meta.appendChild(protoTag);

    for (const t of n.tags || []) {
      const sp = document.createElement("span");
      sp.className = "tag" + (t === "移动优化" ? " cm" : "");
      sp.textContent = t;
      meta.appendChild(sp);
    }

    left.appendChild(title);
    left.appendChild(meta);

    const right = document.createElement("div");
    const d = state.delays[n.tag];
    right.className = "node-delay";
    if (d === undefined) {
      right.textContent = n.tag === s.selected_tag ? "当前" : "";
    } else if (d < 0) {
      right.classList.add("fail");
      right.textContent = "超时";
    } else {
      right.classList.add(d < 100 ? "fast" : "mid");
      right.textContent = `${d} ms`;
    }

    item.appendChild(left);
    item.appendChild(right);
    listEl.appendChild(item);
  }
}

async function refreshStatus() {
  try {
    const s = await api("/api/status");
    renderStatus(s);
  } catch (e) {
    // ignore transient poll errors
  }
}

async function selectNode(tag) {
  try {
    const res = await api("/api/node/select", {
      method: "POST",
      body: JSON.stringify({ tag }),
    });
    showToast(`已切换至 ${tag}`);
    renderStatus(res);
  } catch (e) {
    showToast(e.message);
  }
}

async function testAllNodes() {
  if (!state.status?.running) {
    showToast("请先点击「开启 Switch 加速」后再批量测速");
    return;
  }
  const nodes = (state.status?.nodes || []).filter((n) =>
    state.filter === "gaming" ? n.category === "gaming" : true
  );
  if (!nodes.length) return;

  const btn = $("testAllBtn");
  btn.disabled = true;
  btn.textContent = "测速中...";

  try {
    const concurrency = 4;
    let idx = 0;
    async function worker() {
      while (idx < nodes.length) {
        const cur = nodes[idx++];
        try {
          const r = await api(`/api/node/test-delay?tag=${encodeURIComponent(cur.tag)}`);
          state.delays[cur.tag] = r.delay_ms > 0 ? r.delay_ms : -1;
        } catch {
          state.delays[cur.tag] = -1;
        }
        renderNodes();
      }
    }
    await Promise.all(Array.from({ length: Math.min(concurrency, nodes.length) }, worker));
    showToast("节点测速完成");
  } finally {
    btn.disabled = false;
    btn.textContent = "批量测速";
  }
}

async function loadLogs() {
  try {
    const res = await api("/api/logs");
    $("logBox").textContent = (res.logs || []).join("\n") || "暂无日志";
  } catch (e) {
    showToast(e.message);
  }
}

// Event bindings
document.querySelectorAll(".tab").forEach((btn) => {
  btn.onclick = () => {
    document.querySelectorAll(".tab").forEach((b) => b.classList.remove("active"));
    document.querySelectorAll(".panel").forEach((p) => p.classList.remove("active"));
    btn.classList.add("active");
    $(`tab-${btn.dataset.tab}`).classList.add("active");
    if (btn.dataset.tab === "settings") loadLogs();
  };
});

document.querySelectorAll(".seg-btn").forEach((btn) => {
  btn.onclick = () => {
    document.querySelectorAll(".seg-btn").forEach((b) => b.classList.remove("active"));
    btn.classList.add("active");
    state.filter = btn.dataset.filter;
    renderNodes();
  };
});

$("boostBtn").onclick = async () => {
  const btn = $("boostBtn");
  btn.disabled = true;
  try {
    const path = state.status?.running ? "/api/boost/stop" : "/api/boost/start";
    const s = await api(path, { method: "POST" });
    renderStatus(s);
    showToast(s.running ? "Switch 加速已开启" : "已停止加速");
  } catch (e) {
    showToast(e.message);
  } finally {
    btn.disabled = false;
  }
};

$("testNatBtn").onclick = async () => {
  if (!state.status?.running) {
    showToast("请先开启加速后再测 NAT 类型");
    return;
  }
  const btn = $("testNatBtn");
  btn.disabled = true;
  btn.textContent = "检测中...";
  try {
    const res = await api("/api/node/test-nat", { method: "POST" });
    renderStatus(res);
    showToast(`检测完成：${res.nat?.nat_type || "未知"}`);
  } catch (e) {
    showToast(e.message);
  } finally {
    btn.disabled = false;
    btn.textContent = "测 NAT";
  }
};

$("testAllBtn").onclick = testAllNodes;

$("saveSubBtn").onclick = async () => {
  const sub_url = $("subUrlInput").value.trim();
  if (!sub_url) {
    showToast("请先输入订阅链接");
    return;
  }
  const btn = $("saveSubBtn");
  btn.disabled = true;
  btn.textContent = "更新中...";
  try {
    const res = await api("/api/sub/update", {
      method: "POST",
      body: JSON.stringify({ sub_url }),
    });
    renderStatus(res);
    showToast(`订阅更新成功，共 ${res.nodes?.length || 0} 个节点`);
  } catch (e) {
    showToast(e.message);
  } finally {
    btn.disabled = false;
    btn.textContent = "保存并更新订阅";
  }
};

$("modeSelect").onchange = async () => {
  try {
    const s = await api("/api/settings", {
      method: "POST",
      body: JSON.stringify({ mode: $("modeSelect").value }),
    });
    renderStatus(s);
    showToast("分流模式已更新（若正在加速可重启生效）");
  } catch (e) {
    showToast(e.message);
  }
};

$("autoStartToggle").onchange = async () => {
  const enabled = $("autoStartToggle").checked;
  try {
    const s = await api("/api/autostart", {
      method: "POST",
      body: JSON.stringify({ enabled }),
    });
    renderStatus(s);
    showToast(enabled ? "已开启开机静默自启" : "已关闭开机自启");
  } catch (e) {
    $("autoStartToggle").checked = !enabled;
    showToast(e.message);
  }
};

$("elevateBtn").onclick = async () => {
  try {
    await api("/api/elevate", { method: "POST" });
    showToast("请在系统弹出的 UAC 窗口中点击「是」");
  } catch (e) {
    showToast(e.message);
  }
};

$("sleepBtn").onclick = async () => {
  if (!confirm("确认让台式机立即进入休眠吗？")) return;
  try {
    await api("/api/power", { method: "POST", body: JSON.stringify({ action: "sleep" }) });
    showToast("休眠指令已发送");
  } catch (e) {
    showToast(e.message);
  }
};

$("shutdownBtn").onclick = async () => {
  if (!confirm("台式机将在 60 秒后关机，确认执行？")) return;
  try {
    await api("/api/power", { method: "POST", body: JSON.stringify({ action: "shutdown" }) });
    showToast("已设置 60 秒后关机（可点击「取消关机」撤回）");
  } catch (e) {
    showToast(e.message);
  }
};

$("cancelShutdownBtn").onclick = async () => {
  try {
    await api("/api/power", { method: "POST", body: JSON.stringify({ action: "cancel-shutdown" }) });
    showToast("已取消定时关机");
  } catch (e) {
    showToast(e.message);
  }
};

$("refreshLogsBtn").onclick = loadLogs;

refreshStatus();
setInterval(refreshStatus, 2000);
