const ICON_COPY = `<svg viewBox="0 0 16 16" width="13" height="13" fill="none"><rect x="5.5" y="5.5" width="7.5" height="8" rx="1.6" stroke="currentColor" stroke-width="1.35"/><path d="M10.5 5.5V4A1.5 1.5 0 0 0 9 2.5H4A1.5 1.5 0 0 0 2.5 4v5A1.5 1.5 0 0 0 4 10.5h1.5" stroke="currentColor" stroke-width="1.35"/></svg>`;
const ICON_CHECK = `<svg viewBox="0 0 16 16" width="13" height="13" fill="none"><path d="M3.5 8.5l3 3 6-6.5" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round"/></svg>`;

const SPARK_POINTS = 28;

const state = {
  status: null,
  filter: "gaming",
  delays: {}, // tag -> number (ms) or -1
  lastQRUrl: "",
  lastNodeKey: "",
  activeTabIdx: 0,
  downHistory: new Array(SPARK_POINTS).fill(0),
  upHistory: new Array(SPARK_POINTS).fill(0),
};

const $ = (id) => document.getElementById(id);

// --- Modern Web Guidance: feature-detected dialog exit & light-dismiss fallbacks ---
let supportsDisplayTransition;
function canTransitionDisplay() {
  if (supportsDisplayTransition !== undefined) return supportsDisplayTransition;
  if (!window.CSS?.supports?.("transition-behavior", "allow-discrete") || !document.body) {
    return false;
  }
  const probe = document.createElement("div");
  probe.style.cssText = "transition: display 1s allow-discrete !important; display: block;";
  document.body.appendChild(probe);
  getComputedStyle(probe).display;
  probe.style.display = "none";
  supportsDisplayTransition = getComputedStyle(probe).display === "block";
  probe.remove();
  return supportsDisplayTransition;
}

function supportsTopLayerExit() {
  return Boolean(window.CSS?.supports?.("overlay", "auto") && canTransitionDisplay());
}

async function closeTopLayer(dialog) {
  if (!dialog.open) return;
  if (!supportsTopLayerExit()) {
    dialog.setAttribute("data-closing", "");
    const animations = dialog.getAnimations({ subtree: true });
    if (animations.length > 0) {
      await Promise.race([
        Promise.allSettled(animations.map((a) => a.finished)),
        new Promise((r) => setTimeout(r, 600)),
      ]);
    }
    if (!dialog.hasAttribute("data-closing")) return;
    dialog.removeAttribute("data-closing");
  }
  dialog.close();
}

function setupDialogFallbacks() {
  const dialog = $("confirmDialog");
  if (!dialog) return;

  if (!("closedBy" in HTMLDialogElement.prototype)) {
    const outside = (e) => {
      const r = dialog.getBoundingClientRect();
      return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
    };
    let pressedOutside = false;
    dialog.addEventListener("pointerdown", (e) => {
      pressedOutside = outside(e);
    });
    dialog.addEventListener("pointerup", (e) => {
      if (pressedOutside && outside(e)) closeTopLayer(dialog);
    });
  }

  dialog.addEventListener("cancel", (e) => {
    e.preventDefault();
    closeTopLayer(dialog);
  });
}

function confirmAction({ title, desc, okText = "确认", danger = true }) {
  const dialog = $("confirmDialog");
  if (!dialog || typeof dialog.showModal !== "function") {
    return Promise.resolve(window.confirm(desc));
  }
  $("confirmTitle").textContent = title;
  $("confirmDesc").textContent = desc;
  const okBtn = $("confirmOkBtn");
  okBtn.textContent = okText;
  okBtn.className = danger ? "danger-btn" : "primary-soft-btn";
  dialog.returnValue = "";

  return new Promise((resolve) => {
    const onClose = () => {
      dialog.removeEventListener("close", onClose);
      const accepted = dialog.returnValue === "confirm";
      dialog.returnValue = "";
      resolve(accepted);
    };
    dialog.addEventListener("close", onClose);
    dialog.showModal();
  });
}

// --- Toast Notification (Popover API with class fallback) ---
const hasNativePopover = typeof HTMLElement.prototype.showPopover === "function";

function showToast(msg, tone = "info") {
  const el = $("toast");
  const msgEl = $("toastMsg");
  if (!el || !msgEl) return;

  msgEl.textContent = msg;
  el.classList.remove("success", "error", "info");
  el.classList.add(tone);

  if (hasNativePopover) {
    try {
      if (!el.matches(":popover-open")) el.showPopover();
    } catch {
      el.classList.add("show");
    }
  } else {
    el.classList.add("show");
  }

  if (typeof document.ariaNotify === "function") {
    document.ariaNotify(msg);
  }

  clearTimeout(showToast._t);
  showToast._t = setTimeout(() => {
    if (hasNativePopover) {
      try {
        if (el.matches(":popover-open")) el.hidePopover();
      } catch {
        el.classList.remove("show");
      }
    }
    el.classList.remove("show");
  }, 2600);
}

// --- Clipboard with non-HTTPS fallback ---
async function copyText(val, btnEl) {
  if (!val || val === "--" || val.startsWith("未")) return;
  let ok = false;
  if (window.isSecureContext && navigator.clipboard?.writeText) {
    try {
      await navigator.clipboard.writeText(val);
      ok = true;
    } catch {
      ok = false;
    }
  }
  if (!ok) {
    const ta = document.createElement("textarea");
    ta.value = val;
    ta.setAttribute("readonly", "");
    ta.style.cssText = "position:fixed;left:-9999px;opacity:0;";
    document.body.appendChild(ta);
    ta.select();
    try {
      ok = document.execCommand("copy");
    } catch {
      ok = false;
    }
    ta.remove();
  }
  if (!ok) {
    showToast("复制失败，请手动长按复制", "error");
    return;
  }

  if (btnEl) {
    btnEl.classList.add("copied");
    const ico = btnEl.querySelector(".copy-ico");
    if (ico) ico.innerHTML = ICON_CHECK;
    clearTimeout(btnEl._copyTimer);
    btnEl._copyTimer = setTimeout(() => {
      btnEl.classList.remove("copied");
      if (ico) ico.innerHTML = ICON_COPY;
    }, 1300);
  }
  showToast(`已复制：${val}`, "success");
}

function initCopyButtons() {
  document.querySelectorAll(".kv-copy").forEach((btn) => {
    const ico = btn.querySelector(".copy-ico");
    if (ico) ico.innerHTML = ICON_COPY;
    btn.addEventListener("click", () => {
      const targetId = btn.dataset.copyTarget;
      const val = targetId ? $(targetId)?.textContent?.trim() : "";
      copyText(val, btn);
    });
  });

  const macBtn = $("pcMacBtn");
  if (macBtn) {
    macBtn.addEventListener("click", () => {
      const val = $("pcMacVal")?.textContent?.trim();
      copyText(val, macBtn);
    });
  }
}

// --- API Helper ---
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

// --- Sparkline Chart ---
function buildLinePath(values, maxVal, w, h) {
  const padY = 4;
  const usableH = h - padY * 2;
  const stepX = w / (values.length - 1);
  return values
    .map((v, i) => {
      const x = (i * stepX).toFixed(1);
      const y = (h - padY - (Math.min(v, maxVal) / maxVal) * usableH).toFixed(1);
      return `${i === 0 ? "M" : "L"}${x},${y}`;
    })
    .join(" ");
}

function updateSparkline(downBps, upBps) {
  state.downHistory.push(Math.max(0, downBps || 0));
  if (state.downHistory.length > SPARK_POINTS) state.downHistory.shift();

  state.upHistory.push(Math.max(0, upBps || 0));
  if (state.upHistory.length > SPARK_POINTS) state.upHistory.shift();

  const maxVal = Math.max(16 * 1024, ...state.downHistory, ...state.upHistory);
  const w = 320;
  const h = 44;

  const downLine = buildLinePath(state.downHistory, maxVal, w, h);
  const upLine = buildLinePath(state.upHistory, maxVal, w, h);

  $("sparkDownLine")?.setAttribute("d", downLine);
  $("sparkDownArea")?.setAttribute("d", `${downLine} L${w},${h} L0,${h} Z`);
  $("sparkUpLine")?.setAttribute("d", upLine);
}

// --- Sliding Glider Sync ---
function syncSegGlider(segEl) {
  if (!segEl) return;
  const active = segEl.querySelector(".seg-btn.active");
  const glider = segEl.querySelector(".seg-glider");
  if (!active || !glider || active.offsetWidth === 0) return;
  glider.style.width = `${active.offsetWidth}px`;
  glider.style.transform = `translateX(${active.offsetLeft}px)`;
}

function syncAllGliders() {
  syncSegGlider($("nodeFilterSeg"));
  syncSegGlider($("modeSeg"));
}

function switchTab(tabName) {
  const tabs = Array.from(document.querySelectorAll(".tab"));
  const nextBtn = tabs.find((b) => b.dataset.tab === tabName);
  if (!nextBtn) return;

  const nextIdx = Number(nextBtn.dataset.idx || 0);
  const dirClass = nextIdx >= state.activeTabIdx ? "enter-right" : "enter-left";
  state.activeTabIdx = nextIdx;

  const tabsNav = document.querySelector(".tabs");
  if (tabsNav) tabsNav.style.setProperty("--tab-index", String(nextIdx));

  tabs.forEach((b) => {
    const isSel = b === nextBtn;
    b.classList.toggle("active", isSel);
    b.setAttribute("aria-selected", isSel ? "true" : "false");
  });

  document.querySelectorAll(".panel").forEach((p) => {
    p.classList.remove("active", "enter-right", "enter-left");
  });

  const targetPanel = $(`tab-${tabName}`);
  if (targetPanel) {
    targetPanel.classList.add("active", dirClass);
  }

  requestAnimationFrame(syncAllGliders);
  if (tabName === "settings") loadLogs();
}

// --- Status & Node Rendering ---
function renderStatus(s) {
  state.status = s;
  const running = !!s.running;

  document.body.classList.toggle("is-boosting", running);
  $("statusDot").classList.toggle("on", running);
  $("statusSub").textContent = running ? "Switch 透明网关运行中" : "网关待机中";

  $("boostLabel").textContent = running ? "停止加速" : "开启加速";
  $("boostSubLabel").textContent = running ? "Switch 透明加速中" : "点击启动透明网关";

  $("currentNode").textContent = s.selected_tag || "未选择节点";

  const down = s.traffic?.down_bps || 0;
  const up = s.traffic?.up_bps || 0;
  $("downSpeed").textContent = formatBps(down);
  $("upSpeed").textContent = formatBps(up);
  updateSparkline(running ? down : 0, running ? up : 0);

  const mode = s.mode || "console_only";
  $("modeBadge").textContent = mode === "global_rule" ? "全局分流" : "仅 Switch";
  document.querySelectorAll("#modeSeg .seg-btn").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.mode === mode);
  });
  syncSegGlider($("modeSeg"));

  const net = s.net || {};
  $("nsIP").textContent = net.suggested_ns_ip || "--";
  $("nsMask").textContent = net.subnet_mask || "255.255.255.0";
  $("nsGateway").textContent = net.pc_ip || "--";
  $("nsDNS1").textContent = net.pc_ip || "--";

  const macBtn = $("pcMacBtn");
  if (net.mac) {
    $("pcMac").textContent = `MAC ${net.mac}`;
    $("pcMacVal").textContent = net.mac;
    macBtn.classList.remove("hidden");
  } else {
    macBtn.classList.add("hidden");
  }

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
    $("qrBox").innerHTML = window.renderQRSvg(remoteUrl, 92);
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
    $("natDetail").textContent = running
      ? "可点击右侧「测 NAT」检测当前节点 UDP 联机等级"
      : "启动后点击右侧「测 NAT」检测联机等级";
  }

  if (document.activeElement !== $("subUrlInput")) {
    $("subUrlInput").value = s.sub_url || "";
  }
  $("subUpdated").textContent = s.last_updated ? `更新于 ${s.last_updated}` : "未更新";
  $("autoStartToggle").checked = !!s.auto_start;

  const isWin = net.platform === "windows";
  $("autoStartRow").classList.toggle("hidden", !isWin);
  $("powerCard").classList.toggle("hidden", !isWin);

  const countBadge = $("nodeCountBadge");
  const totalNodes = (s.nodes || []).length;
  if (totalNodes > 0) {
    countBadge.textContent = String(totalNodes);
    countBadge.classList.remove("hidden");
  } else {
    countBadge.classList.add("hidden");
  }

  renderNodes();
}

function protoClass(type) {
  const t = (type || "").toLowerCase();
  if (t === "tuic") return "proto-tuic";
  if (t === "hysteria2" || t === "hysteria") return "proto-hy2";
  if (t === "vless") return "proto-vless";
  return "";
}

function applyDelayState(rightEl, tag, selectedTag) {
  const d = state.delays[tag];
  const delayEl = rightEl.querySelector(".node-delay");
  const barsEl = rightEl.querySelector(".sig-bars");

  delayEl.className = "node-delay";
  barsEl.className = "sig-bars";

  if (d === undefined) {
    if (tag === selectedTag) {
      delayEl.classList.add("cur");
      delayEl.textContent = "当前";
      barsEl.classList.add("fast");
    } else {
      delayEl.textContent = "未测";
    }
  } else if (d < 0) {
    delayEl.classList.add("fail");
    barsEl.classList.add("fail");
    delayEl.textContent = "超时";
  } else {
    const tier = d < 100 ? "fast" : "mid";
    delayEl.classList.add(tier);
    barsEl.classList.add(tier);
    delayEl.textContent = `${d} ms`;
  }
}

function renderNodes(forceAnimate = false) {
  const s = state.status;
  const listEl = $("nodeList");
  const summaryEl = $("nodeSummary");
  const nodes = (s && s.nodes) || [];
  const filtered = state.filter === "gaming" ? nodes.filter((n) => n.category === "gaming") : nodes;

  if (!nodes.length) {
    state.lastNodeKey = "";
    summaryEl.textContent = "";
    listEl.innerHTML = `<div class="empty">暂无节点，请先在「设置」中填入订阅链接并更新。</div>`;
    return;
  }
  if (!filtered.length) {
    state.lastNodeKey = "";
    summaryEl.textContent = `共 ${nodes.length} 个节点 · 当前筛选 0 个`;
    listEl.innerHTML = `<div class="empty">当前订阅未识别到独立 UDP 游戏节点，可切换到「全部节点」查看。</div>`;
    return;
  }

  summaryEl.textContent =
    state.filter === "gaming"
      ? `已筛选 ${filtered.length} 个支持 UDP 联机的游戏节点（总计 ${nodes.length}）`
      : `显示全部 ${filtered.length} 个节点`;

  const nodeKey = `${state.filter}::${filtered.map((n) => n.tag).join("\x00")}`;
  if (!forceAnimate && nodeKey === state.lastNodeKey) {
    // Patch existing DOM nodes in-place without destroying scroll/hover or re-triggering entrance animation
    listEl.querySelectorAll(".node-item").forEach((item) => {
      const tag = item.dataset.tag;
      item.classList.toggle("selected", tag === s.selected_tag);
      const right = item.querySelector(".node-right");
      if (right) applyDelayState(right, tag, s.selected_tag);
    });
    return;
  }

  state.lastNodeKey = nodeKey;
  const frag = document.createDocumentFragment();

  filtered.forEach((n, idx) => {
    const item = document.createElement("div");
    item.className = "node-item stagger-in" + (n.tag === s.selected_tag ? " selected" : "");
    item.dataset.tag = n.tag;
    item.style.setProperty("--i", String(idx));
    item.setAttribute("role", "button");
    item.tabIndex = 0;
    item.onclick = () => selectNode(n.tag);
    item.onkeydown = (e) => {
      if (e.key === "Enter" || e.key === " ") {
        e.preventDefault();
        selectNode(n.tag);
      }
    };

    const main = document.createElement("div");
    main.className = "node-main";

    const title = document.createElement("div");
    title.className = "node-name";
    title.textContent = n.tag;

    const meta = document.createElement("div");
    meta.className = "node-meta";

    const protoTag = document.createElement("span");
    const pCls = protoClass(n.type);
    protoTag.className = "tag" + (pCls ? ` ${pCls}` : n.supports_udp ? " udp" : "");
    protoTag.textContent = n.type.toUpperCase();
    meta.appendChild(protoTag);

    for (const t of n.tags || []) {
      const sp = document.createElement("span");
      sp.className = "tag" + (t === "移动优化" ? " cm" : "");
      sp.textContent = t;
      meta.appendChild(sp);
    }

    main.appendChild(title);
    main.appendChild(meta);

    const right = document.createElement("div");
    right.className = "node-right";
    right.innerHTML = `<span class="node-delay"></span><span class="sig-bars" aria-hidden="true"><i></i><i></i><i></i></span>`;
    applyDelayState(right, n.tag, s.selected_tag);

    item.appendChild(main);
    item.appendChild(right);
    frag.appendChild(item);
  });

  listEl.innerHTML = "";
  listEl.appendChild(frag);
}

// --- Actions ---
async function refreshStatus() {
  try {
    const s = await api("/api/status");
    renderStatus(s);
  } catch {
    // ignore transient poll errors
  }
}

async function selectNode(tag) {
  try {
    const res = await api("/api/node/select", {
      method: "POST",
      body: JSON.stringify({ tag }),
    });
    showToast(`已切换至 ${tag}`, "success");
    renderStatus(res);
  } catch (e) {
    showToast(e.message, "error");
  }
}

async function testAllNodes() {
  if (!state.status?.running) {
    showToast("请先开启 Switch 加速后再批量测速", "info");
    return;
  }
  const nodes = (state.status?.nodes || []).filter((n) =>
    state.filter === "gaming" ? n.category === "gaming" : true
  );
  if (!nodes.length) return;

  const btn = $("testAllBtn");
  const labelSpan = btn.querySelector("span");
  btn.disabled = true;
  if (labelSpan) labelSpan.textContent = "测速中...";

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
    showToast("节点批量测速完成", "success");
  } finally {
    btn.disabled = false;
    if (labelSpan) labelSpan.textContent = "批量测速";
  }
}

async function loadLogs() {
  try {
    const res = await api("/api/logs");
    const box = $("logBox");
    box.textContent = (res.logs || []).join("\n") || "暂无日志";
    box.scrollTop = box.scrollHeight;
  } catch (e) {
    showToast(e.message, "error");
  }
}

// --- Event Bindings ---
document.querySelectorAll(".tab").forEach((btn) => {
  btn.onclick = () => switchTab(btn.dataset.tab);
});

$("currentNodeBtn").onclick = () => switchTab("nodes");

document.querySelectorAll("#nodeFilterSeg .seg-btn").forEach((btn) => {
  btn.onclick = () => {
    document.querySelectorAll("#nodeFilterSeg .seg-btn").forEach((b) => b.classList.remove("active"));
    btn.classList.add("active");
    syncSegGlider($("nodeFilterSeg"));
    state.filter = btn.dataset.filter;
    renderNodes(true);
  };
});

document.querySelectorAll("#modeSeg .seg-btn").forEach((btn) => {
  btn.onclick = async () => {
    const mode = btn.dataset.mode;
    if (!mode || mode === state.status?.mode) return;
    document.querySelectorAll("#modeSeg .seg-btn").forEach((b) => b.classList.remove("active"));
    btn.classList.add("active");
    syncSegGlider($("modeSeg"));
    try {
      const s = await api("/api/settings", {
        method: "POST",
        body: JSON.stringify({ mode }),
      });
      renderStatus(s);
      showToast("分流模式已更新（若正在加速可重启生效）", "success");
    } catch (e) {
      showToast(e.message, "error");
    }
  };
});

const guideDisclosure = $("guideDisclosure");
const guideTrigger = guideDisclosure?.querySelector(".disclosure-trigger");
if (guideTrigger) {
  guideTrigger.onclick = () => {
    const open = guideDisclosure.classList.toggle("is-open");
    guideTrigger.setAttribute("aria-expanded", open ? "true" : "false");
  };
}

$("boostBtn").onclick = async () => {
  const btn = $("boostBtn");
  btn.disabled = true;
  btn.classList.add("is-loading");
  try {
    const path = state.status?.running ? "/api/boost/stop" : "/api/boost/start";
    const s = await api(path, { method: "POST" });
    renderStatus(s);
    showToast(s.running ? "Switch 加速已开启" : "已停止加速", "success");
  } catch (e) {
    showToast(e.message, "error");
  } finally {
    btn.disabled = false;
    btn.classList.remove("is-loading");
  }
};

$("testNatBtn").onclick = async () => {
  if (!state.status?.running) {
    showToast("请先开启加速后再测 NAT 类型", "info");
    return;
  }
  const btn = $("testNatBtn");
  const labelSpan = btn.querySelector("span");
  btn.disabled = true;
  if (labelSpan) labelSpan.textContent = "检测中...";
  try {
    const res = await api("/api/node/test-nat", { method: "POST" });
    renderStatus(res);
    showToast(`检测完成：${res.nat?.nat_type || "未知"}`, "success");
  } catch (e) {
    showToast(e.message, "error");
  } finally {
    btn.disabled = false;
    if (labelSpan) labelSpan.textContent = "测 NAT";
  }
};

$("testAllBtn").onclick = testAllNodes;

$("saveSubBtn").onclick = async () => {
  const sub_url = $("subUrlInput").value.trim();
  if (!sub_url) {
    showToast("请先输入订阅链接", "info");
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
    state.lastNodeKey = "";
    renderStatus(res);
    showToast(`订阅更新成功，共 ${res.nodes?.length || 0} 个节点`, "success");
  } catch (e) {
    showToast(e.message, "error");
  } finally {
    btn.disabled = false;
    btn.textContent = "保存并更新订阅";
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
    showToast(enabled ? "已开启开机静默自启" : "已关闭开机自启", "success");
  } catch (e) {
    $("autoStartToggle").checked = !enabled;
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
    desc: "台式机将立刻进入睡眠状态并断开当前远程连接；之后可通过手机端 WOL 一键唤醒。",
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
    showToast("已设置 60 秒后关机（可点击取消关机撤回）", "info");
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

window.addEventListener("resize", syncAllGliders);

setupDialogFallbacks();
initCopyButtons();
refreshStatus();
setInterval(refreshStatus, 2000);
