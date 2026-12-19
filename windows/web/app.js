const ICON_COPY = `<svg viewBox="0 0 16 16" width="13" height="13" fill="none"><rect x="5.5" y="5.5" width="7.5" height="8" rx="1.6" stroke="currentColor" stroke-width="1.35"/><path d="M10.5 5.5V4A1.5 1.5 0 0 0 9 2.5H4A1.5 1.5 0 0 0 2.5 4v5A1.5 1.5 0 0 0 4 10.5h1.5" stroke="currentColor" stroke-width="1.35"/></svg>`;
const ICON_CHECK = `<svg viewBox="0 0 16 16" width="13" height="13" fill="none"><path d="M3.5 8.5l3 3 6-6.5" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/></svg>`;

const isLanRemote =
  !["127.0.0.1", "localhost", "::1"].includes(location.hostname) ||
  new URLSearchParams(location.search).get("remote") === "1";

const state = {
  status: null,
  filter: "gaming",
  delays: {}, // tag -> number (ms) or -1
  lastQRUrl: "",
  lastNodeKey: "",
};

const $ = (id) => document.getElementById(id);

// --- Contextual Desktop vs LAN Remote chrome ---
function applyEnvironmentChrome() {
  const qrBtn = $("openRemoteQrBtn");
  const powerCard = $("powerCard");
  if (isLanRemote) {
    qrBtn.hidden = true;
    powerCard.hidden = false;
  } else {
    qrBtn.hidden = false;
    powerCard.hidden = true;
  }
}

// --- Top-layer dialog helpers ---
function canTransitionTopLayer() {
  if (!window.CSS?.supports?.("overlay", "auto") || !window.CSS?.supports?.("transition-behavior", "allow-discrete")) {
    return false;
  }
  return true;
}

function openDialog(dialog) {
  if (!dialog.open) dialog.showModal();
}

function closeDialog(dialog) {
  if (!dialog.open) return;
  dialog.close();
}

document.querySelectorAll("[data-close-dialog]").forEach((btn) => {
  btn.addEventListener("click", () => {
    const dlg = $(btn.dataset.closeDialog);
    if (dlg) closeDialog(dlg);
  });
});

document.querySelectorAll("dialog.modal-dialog").forEach((dlg) => {
  dlg.addEventListener("click", (ev) => {
    if (ev.target === dlg) closeDialog(dlg);
  });
});

// --- Toast ---
let toastTimer = null;
function showToast(msg, kind = "info") {
  const el = $("toast");
  const msgEl = $("toastMsg");
  msgEl.textContent = msg;
  el.classList.remove("success", "error", "info");
  if (kind) el.classList.add(kind);

  clearTimeout(toastTimer);
  try {
    if (typeof el.showPopover === "function") {
      if (el.matches(":popover-open")) el.hidePopover();
      el.showPopover();
    } else {
      el.classList.add("show");
    }
  } catch {
    el.classList.add("show");
  }

  toastTimer = setTimeout(() => {
    try {
      if (typeof el.hidePopover === "function" && el.matches(":popover-open")) {
        el.hidePopover();
      }
    } catch {
      /* ignore */
    }
    el.classList.remove("show");
  }, 2400);
}

// --- Confirmation modal ---
function confirmAction({ title, desc, okText = "确认", danger = true }) {
  const dlg = $("confirmDialog");
  $("confirmTitle").textContent = title;
  $("confirmDesc").textContent = desc;
  const okBtn = $("confirmOkBtn");
  okBtn.textContent = okText;
  okBtn.classList.toggle("neutral", !danger);

  return new Promise((resolve) => {
    const onClose = () => {
      dlg.removeEventListener("close", onClose);
      resolve(dlg.returnValue === "confirm");
    };
    dlg.addEventListener("close", onClose);
    dlg.returnValue = "cancel";
    openDialog(dlg);
  });
}

// --- Clipboard ---
async function copyText(text, iconEl = null) {
  if (!text || text === "--") return;
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    const ta = document.createElement("textarea");
    ta.value = text;
    ta.style.position = "fixed";
    ta.style.opacity = "0";
    document.body.appendChild(ta);
    ta.select();
    document.execCommand("copy");
    ta.remove();
  }
  showToast(`已复制：${text.length > 36 ? text.slice(0, 36) + "…" : text}`, "success");
  if (iconEl) {
    iconEl.innerHTML = ICON_CHECK;
    setTimeout(() => (iconEl.innerHTML = ICON_COPY), 1400);
  }
}

// --- Sliding Gliders ---
function updateGlider(container, activeBtn, gliderSelector, instant = false) {
  if (!container || !activeBtn) return;
  const glider = container.querySelector(gliderSelector);
  if (!glider) return;
  const cRect = container.getBoundingClientRect();
  const bRect = activeBtn.getBoundingClientRect();
  if (bRect.width === 0) return;
  const left = bRect.left - cRect.left - parseFloat(getComputedStyle(container).paddingLeft || 0);
  if (instant) {
    const prev = glider.style.transition;
    glider.style.transition = "none";
    glider.style.width = `${bRect.width}px`;
    glider.style.transform = `translateX(${left}px)`;
    glider.offsetWidth; // flush layout
    glider.style.transition = prev;
  } else {
    glider.style.width = `${bRect.width}px`;
    glider.style.transform = `translateX(${left}px)`;
  }
}

function syncAllGliders(instant = false) {
  const navBar = document.querySelector("[data-tab-bar]");
  const activeNav = navBar?.querySelector(".nav-btn.active");
  updateGlider(navBar, activeNav, ".nav-glider", instant);

  const filterBar = document.querySelector("[data-filter-bar]");
  const activeFilter = filterBar?.querySelector(".filter-btn.active");
  updateGlider(filterBar, activeFilter, ".filter-glider", instant);
}

// --- Tabs ---
function switchTab(tab) {
  document.querySelectorAll(".nav-btn").forEach((b) => {
    const on = b.dataset.tab === tab;
    b.classList.toggle("active", on);
    b.setAttribute("aria-selected", on ? "true" : "false");
  });
  document.querySelectorAll(".panel").forEach((p) => {
    p.classList.toggle("active", p.id === `panel-${tab}`);
  });
  syncAllGliders();
  if (tab === "settings") loadLogs();
}

document.querySelectorAll(".nav-btn").forEach((btn) => {
  btn.addEventListener("click", () => switchTab(btn.dataset.tab));
});

// --- Filter ---
document.querySelectorAll(".filter-btn").forEach((btn) => {
  btn.addEventListener("click", () => {
    state.filter = btn.dataset.filter;
    document.querySelectorAll(".filter-btn").forEach((b) => {
      b.classList.toggle("active", b === btn);
    });
    syncAllGliders();
    renderNodes(state.status);
  });
});

// --- Helpers ---
const REGION_CODE_MAP = {
  "日本": "JP",
  "香港": "HK",
  "台湾": "TW",
  "新加坡": "SG",
  "韩国": "KR",
  "美国": "US",
  "英国": "UK",
  "德国": "DE",
  "法国": "FR",
  "加拿大": "CA",
  "澳洲": "AU",
  "澳大利亚": "AU",
  "其他": "GL",
};

function regionCode(region) {
  if (!region) return "GL";
  const trimmed = String(region).trim();
  if (REGION_CODE_MAP[trimmed]) return REGION_CODE_MAP[trimmed];
  if (/^[A-Z]{2,3}$/i.test(trimmed)) return trimmed.toUpperCase();
  return trimmed.slice(0, 2).toUpperCase();
}

function splitSpeed(bps) {
  if (!bps || bps <= 0) return { val: "0", unit: "B/s" };
  if (bps < 1024) return { val: String(Math.round(bps)), unit: "B/s" };
  if (bps < 1024 * 1024) return { val: (bps / 1024).toFixed(1), unit: "KB/s" };
  return { val: (bps / (1024 * 1024)).toFixed(2), unit: "MB/s" };
}

function escapeHtml(s) {
  return String(s ?? "")
    .replace(/&/g, "&amp;")
    .replace(/</g, "&lt;")
    .replace(/>/g, "&gt;")
    .replace(/"/g, "&quot;");
}

function delayClass(ms) {
  if (ms == null) return "";
  if (ms < 0) return "bad";
  if (ms < 80) return "good";
  if (ms < 160) return "warn";
  return "bad";
}

function signalBarsHtml(ms) {
  const cls = delayClass(ms);
  return `<span class="signal-bars ${cls}" aria-hidden="true"><i></i><i></i><i></i><i></i></span>`;
}

// --- API ---
async function api(path, opts = {}) {
  const res = await fetch(path, {
    headers: { "Content-Type": "application/json", ...(opts.headers || {}) },
    ...opts,
  });
  const data = await res.json().catch(() => ({}));
  if (!res.ok) {
    throw new Error(data.error || `请求失败 (${res.status})`);
  }
  return data;
}

// --- Renderers ---
function renderStatus(st) {
  if (!st) return;
  state.status = st;

  const isWin = st.net?.platform === "windows";
  const running = Boolean(st.running);

  document.body.classList.toggle("is-boosting", running);

  // Header status chip
  $("statusSub").textContent = running ? "透明网关运行中" : "网关待机中";

  // Elevate button (Windows non-admin only)
  $("elevateBtn").hidden = !(isWin && !st.net?.is_admin);

  // Auto-start row (Windows only)
  $("autoStartRow").style.display = isWin ? "flex" : "none";
  $("autoStartToggle").checked = Boolean(st.auto_start);

  // Mode buttons (sync cabin + settings)
  const mode = st.mode || "console_only";
  document.querySelectorAll("[data-mode]").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.mode === mode);
  });

  // Current selected node inside Obsidian Cabin
  const nodes = Array.isArray(st.nodes) ? st.nodes : [];
  const curNode = nodes.find((n) => n.tag === st.selected_tag) || null;
  if (curNode) {
    $("curRegionBadge").textContent = regionCode(curNode.region);
    $("curNodeName").textContent = curNode.tag;
    const parts = [curNode.type.toUpperCase()];
    if (curNode.supports_udp) parts.push("UDP 联机");
    if (Array.isArray(curNode.tags) && curNode.tags.length > 0) parts.push(curNode.tags[0]);
    $("curNodeProto").textContent = parts.join(" · ");
  } else {
    $("curRegionBadge").textContent = "--";
    $("curNodeName").textContent = "未选择节点";
    $("curNodeProto").textContent = "请在右侧列表中选择游戏节点";
  }

  // Primary ignition bar
  const boostBtn = $("boostBtn");
  boostBtn.setAttribute("aria-pressed", running ? "true" : "false");
  if (running) {
    $("boostTitle").textContent = "Switch 加速运行中";
    $("boostSub").textContent = mode === "console_only" ? "已接管主机流量 · 电脑保持直连" : "全局规则分流运行中";
    $("boostPill").textContent = "停止";
  } else {
    $("boostTitle").textContent = "开启 Switch 加速";
    $("boostSub").textContent = mode === "console_only" ? "启动透明网关 · 默认仅加速主机" : "启动透明网关 · 全局规则分流";
    $("boostPill").textContent = "启动";
  }

  // NAT instrument deck
  const natDeck = $("natDeck");
  const natBadge = $("natBadge");
  natDeck.classList.remove("nat-good", "nat-warn", "nat-bad");
  if (st.nat && st.nat.nat_type) {
    const nt = st.nat.nat_type;
    $("natValue").textContent = nt;
    $("natDetail").textContent = st.nat.detail || st.nat.label || "";
    natBadge.hidden = false;
    if (nt === "NAT A" || nt === "NAT B") {
      natDeck.classList.add("nat-good");
      natBadge.textContent = nt === "NAT A" ? "全锥形 · 极佳" : "P2P 畅通";
    } else if (nt === "NAT C" || nt === "NAT D") {
      natDeck.classList.add("nat-warn");
      natBadge.textContent = "受限联机";
    } else {
      natDeck.classList.add("nat-bad");
      natBadge.textContent = "UDP 不可用";
    }
  } else {
    $("natValue").textContent = "未检测";
    $("natDetail").textContent = running ? "点击右侧「测 NAT」验证 P2P 联机等级" : "开启加速后点击右侧检测 UDP 穿透";
    natBadge.hidden = true;
  }

  // 3-Column Tabular Telemetry Strip
  const curDelay = curNode ? state.delays[curNode.tag] : null;
  const natRtt = st.nat?.rtt_ms;
  if (curDelay != null && curDelay >= 0) {
    $("metricLatency").textContent = String(curDelay);
    $("metricLatencyUnit").textContent = "ms";
  } else if (curDelay === -1) {
    $("metricLatency").textContent = "超时";
    $("metricLatencyUnit").textContent = "";
  } else if (running && natRtt) {
    $("metricLatency").textContent = String(natRtt);
    $("metricLatencyUnit").textContent = "ms";
  } else {
    $("metricLatency").textContent = "--";
    $("metricLatencyUnit").textContent = "ms";
  }

  const down = splitSpeed(st.traffic?.down_bps || 0);
  $("metricDown").textContent = down.val;
  $("metricDownUnit").textContent = down.unit;

  const up = splitSpeed(st.traffic?.up_bps || 0);
  $("metricUp").textContent = up.val;
  $("metricUpUnit").textContent = up.unit;

  // Gateway & Switch Manual Setup Modal fields
  const pcIp = st.net?.pc_ip || "--";
  const mask = st.net?.subnet_mask || "255.255.255.0";
  const nsIp = st.net?.suggested_ns_ip || "--";
  const mac = st.net?.mac || "--";
  $("cabinGatewayIp").textContent = pcIp;
  $("ipVal").textContent = nsIp;
  $("maskVal").textContent = mask;
  $("gwVal").textContent = pcIp;
  $("dns1Val").textContent = pcIp;
  $("dns2Val").textContent = "223.5.5.5";

  // Remote QR modal
  const lanUrl = pcIp !== "--" ? `http://${pcIp}:${st.http_port || 17890}` : `http://127.0.0.1:${st.http_port || 17890}`;
  $("lanUrlText").textContent = lanUrl;
  $("macText").textContent = mac;
  if (lanUrl !== state.lastQRUrl && typeof window.renderQRSvg === "function") {
    $("qrBox").innerHTML = window.renderQRSvg(lanUrl, 144);
    state.lastQRUrl = lanUrl;
  }

  // Settings subscription input (only seed if unfocused and empty)
  const subInput = $("subUrlInput");
  if (document.activeElement !== subInput && !subInput.value && st.sub_url) {
    subInput.value = st.sub_url;
  }
  $("subMeta").textContent = st.last_updated ? `更新于 ${st.last_updated}` : "尚未拉取";

  // Render node workbench if key changed
  renderNodes(st);
}

function renderNodes(st) {
  const listEl = $("nodeList");
  const nodes = Array.isArray(st?.nodes) ? st.nodes : [];
  const filtered = state.filter === "gaming" ? nodes.filter((n) => n.supports_udp || n.category === "gaming") : nodes;

  $("nodeCountText").textContent =
    state.filter === "gaming" ? `${filtered.length} 个游戏节点 · 共 ${nodes.length}` : `共 ${nodes.length} 个节点`;

  if (filtered.length === 0) {
    listEl.innerHTML = `<div class="empty-state">${
      nodes.length === 0 ? "暂无节点，请先在「设置」中填入订阅链接并更新。" : "当前筛选下无匹配节点，试试切换到「全部节点」。"
    }</div>`;
    return;
  }

  const key = JSON.stringify({
    f: state.filter,
    sel: st.selected_tag,
    d: state.delays,
    tags: filtered.map((n) => n.tag),
  });
  if (key === state.lastNodeKey) return;
  state.lastNodeKey = key;

  listEl.innerHTML = filtered
    .map((n) => {
      const selected = n.tag === st.selected_tag;
      const delay = state.delays[n.tag];
      const delayText = delay == null ? "--" : delay < 0 ? "超时" : `${delay} ms`;
      const dCls = delayClass(delay);
      const metaParts = [n.type.toUpperCase()];
      if (Array.isArray(n.tags) && n.tags.length) metaParts.push(...n.tags.slice(0, 2));
      return `
        <button type="button" class="node-row ${selected ? "selected" : ""}" role="option" aria-selected="${selected}" data-tag="${escapeHtml(n.tag)}">
          <div class="node-row-left">
            <span class="region-badge">${escapeHtml(regionCode(n.region))}</span>
            <div class="node-row-text">
              <div class="node-row-title">${escapeHtml(n.tag)}</div>
              <div class="node-row-meta">${escapeHtml(metaParts.join(" · "))}</div>
            </div>
          </div>
          <div class="node-row-right">
            <span class="latency-pill ${dCls}">${delayText}</span>
            ${signalBarsHtml(delay)}
            ${selected ? `<span class="node-check" aria-hidden="true">${ICON_CHECK}</span>` : ""}
          </div>
        </button>`;
    })
    .join("");

  listEl.querySelectorAll(".node-row").forEach((row) => {
    row.addEventListener("click", async () => {
      const tag = row.dataset.tag;
      try {
        const next = await api("/api/node/select", {
          method: "POST",
          body: JSON.stringify({ tag }),
        });
        state.lastNodeKey = "";
        renderStatus(next);
        showToast(`已切换节点：${tag}`, "success");
      } catch (e) {
        showToast(e.message, "error");
      }
    });
  });
}

async function refreshStatus() {
  try {
    const st = await api("/api/status");
    renderStatus(st);
  } catch {
    /* ignore transient polling failures */
  }
}

async function loadLogs() {
  try {
    const data = await api("/api/logs");
    const lines = Array.isArray(data.logs) ? data.logs : [];
    const box = $("logBox");
    box.textContent = lines.length ? lines.join("\n") : "暂无日志";
    box.scrollTop = box.scrollHeight;
  } catch (e) {
    showToast(e.message, "error");
  }
}

// --- Event Wiring ---
$("openSwitchGuideBtn").onclick = () => openDialog($("switchGuideDialog"));
$("cabinGuideLink").onclick = () => openDialog($("switchGuideDialog"));
$("openRemoteQrBtn").onclick = () => openDialog($("remoteQrDialog"));

$("lanUrlIco").innerHTML = ICON_COPY;
$("macIco").innerHTML = ICON_COPY;
$("lanUrlBtn").onclick = () => copyText($("lanUrlText").textContent, $("lanUrlIco"));
$("macCopyBtn").onclick = () => copyText($("macText").textContent, $("macIco"));

$("boostBtn").onclick = async () => {
  const btn = $("boostBtn");
  btn.disabled = true;
  try {
    const running = Boolean(state.status?.running);
    const next = await api(running ? "/api/boost/stop" : "/api/boost/start", { method: "POST" });
    renderStatus(next);
    showToast(running ? "已停止 Switch 加速" : "Switch 透明网关已开启", "success");
  } catch (e) {
    showToast(e.message, "error");
  } finally {
    btn.disabled = false;
  }
};

$("testNatBtn").onclick = async () => {
  const btn = $("testNatBtn");
  btn.disabled = true;
  const label = btn.querySelector("span");
  const prev = label.textContent;
  label.textContent = "检测中…";
  try {
    const next = await api("/api/node/test-nat", { method: "POST" });
    renderStatus(next);
    showToast(`NAT 检测完成：${next.nat?.nat_type || "未知"}`, "success");
  } catch (e) {
    showToast(e.message, "error");
  } finally {
    label.textContent = prev;
    btn.disabled = false;
  }
};

$("testAllBtn").onclick = async () => {
  const nodes = Array.isArray(state.status?.nodes) ? state.status.nodes : [];
  const targets = state.filter === "gaming" ? nodes.filter((n) => n.supports_udp || n.category === "gaming") : nodes;
  if (!targets.length) {
    showToast("暂无可测速节点", "info");
    return;
  }
  if (!state.status?.running) {
    showToast("请先开启加速后再批量测速", "info");
    return;
  }

  const btn = $("testAllBtn");
  const label = btn.querySelector("span");
  btn.disabled = true;
  label.textContent = "测速中…";

  await Promise.all(
    targets.map(async (n) => {
      try {
        const res = await api(`/api/node/test-delay?tag=${encodeURIComponent(n.tag)}`);
        state.delays[n.tag] = res.delay_ms;
      } catch {
        state.delays[n.tag] = -1;
      }
      state.lastNodeKey = "";
      renderNodes(state.status);
    })
  );

  renderStatus(state.status);
  label.textContent = "批量测速";
  btn.disabled = false;
  showToast(`已完成 ${targets.length} 个节点测速`, "success");
};

document.querySelectorAll("[data-mode]").forEach((btn) => {
  btn.addEventListener("click", async () => {
    const mode = btn.dataset.mode;
    try {
      const next = await api("/api/settings", {
        method: "POST",
        body: JSON.stringify({ mode }),
      });
      renderStatus(next);
      showToast(mode === "console_only" ? "已切换为「仅 Switch」分流" : "已切换为「全局规则」分流", "success");
    } catch (e) {
      showToast(e.message, "error");
    }
  });
});

$("saveSubBtn").onclick = async () => {
  const url = $("subUrlInput").value.trim();
  if (!url) {
    showToast("请先填写订阅链接", "error");
    return;
  }
  const btn = $("saveSubBtn");
  btn.disabled = true;
  btn.textContent = "正在更新订阅…";
  try {
    const next = await api("/api/sub/update", {
      method: "POST",
      body: JSON.stringify({ sub_url: url }),
    });
    state.delays = {};
    state.lastNodeKey = "";
    renderStatus(next);
    showToast(`订阅已更新，共解析 ${next.nodes?.length || 0} 个节点`, "success");
  } catch (e) {
    showToast(e.message, "error");
  } finally {
    btn.disabled = false;
    btn.textContent = "保存并更新订阅";
  }
};

$("autoStartToggle").onchange = async (ev) => {
  const enabled = ev.target.checked;
  try {
    const next = await api("/api/autostart", {
      method: "POST",
      body: JSON.stringify({ enabled }),
    });
    renderStatus(next);
    showToast(enabled ? "已开启开机静默自启" : "已关闭开机自启", "success");
  } catch (e) {
    ev.target.checked = !enabled;
    showToast(e.message, "error");
  }
};

$("elevateBtn").onclick = async () => {
  try {
    await api("/api/elevate", { method: "POST" });
    showToast("请在系统弹出的 UAC 窗口中点击「是」", "info");
  } catch (e) {
    showToast(e.message, "error");
  }
};

$("sleepBtn").onclick = async () => {
  const ok = await confirmAction({
    title: "确认让台式机立即休眠？",
    desc: "台式机将立刻进入睡眠状态并断开远程连接；之后可通过手机端 WOL 一键唤醒。",
    okText: "立即休眠",
    danger: false,
  });
  if (!ok) return;
  try {
    await api("/api/power", { method: "POST", body: JSON.stringify({ action: "sleep" }) });
    showToast("休眠指令已发送", "success");
  } catch (e) {
    showToast(e.message, "error");
  }
};

$("shutdownBtn").onclick = async () => {
  const ok = await confirmAction({
    title: "确认 60 秒后关闭台式机？",
    desc: "发送后将开始 60 秒倒计时关机；倒计时内随时可以点击「取消关机」撤回。",
    okText: "60秒后关机",
    danger: true,
  });
  if (!ok) return;
  try {
    await api("/api/power", { method: "POST", body: JSON.stringify({ action: "shutdown" }) });
    showToast("已设置 60 秒后关机", "info");
  } catch (e) {
    showToast(e.message, "error");
  }
};

$("cancelShutdownBtn").onclick = async () => {
  try {
    await api("/api/power", { method: "POST", body: JSON.stringify({ action: "cancel-shutdown" }) });
    showToast("已取消定时关机", "success");
  } catch (e) {
    showToast(e.message, "error");
  }
};

$("copyLogsBtn").onclick = () => copyText($("logBox").textContent);
$("refreshLogsBtn").onclick = loadLogs;

window.addEventListener("resize", () => syncAllGliders(true));
if (typeof ResizeObserver === "function") {
  const ro = new ResizeObserver(() => syncAllGliders(true));
  document.querySelectorAll("[data-tab-bar], [data-filter-bar]").forEach((el) => ro.observe(el));
}

applyEnvironmentChrome();
syncAllGliders(true);
requestAnimationFrame(() => syncAllGliders(true));
refreshStatus();
setInterval(refreshStatus, 2000);
