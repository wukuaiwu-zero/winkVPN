// --- Renderers ---
function setMetricText(el, val) {
  if (!el) return;
  const next = String(val);
  if (el.textContent === next) return;
  el.textContent = next;
  el.classList.remove("metric-roll");
  void el.offsetWidth;
  el.classList.add("metric-roll");
}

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

  // Primary orbital boost button
  const boostBtn = $("boostBtn");
  boostBtn.setAttribute("aria-pressed", running ? "true" : "false");
  if (running) {
    $("boostTitle").textContent = "停止 Switch 加速";
    $("boostPill").textContent = "停止";
    $("orbitalState").textContent = "已开启加速";
  } else {
    $("boostTitle").textContent = "开启 Switch 加速";
    $("boostPill").textContent = "启动";
    $("orbitalState").textContent = "网关待机";
  }
  if (typeof syncBoostTimer === "function") {
    syncBoostTimer(running, st.started_at || 0);
  }

  // NAT instrument deck
  const natDeck = $("natDeck");
  const natBadge = $("natBadge");
  natDeck.classList.remove("nat-good", "nat-warn", "nat-bad");
  if (st.nat && st.nat.nat_type) {
    const nt = st.nat.nat_type;
    $("natValue").textContent = nt;
    const detailText = st.nat.detail || st.nat.label || "";
    $("natDetail").textContent = detailText;
    $("natDetail").title = detailText;
    natBadge.hidden = false;
    if (nt === "NAT A" || nt === "NAT B") {
      natDeck.classList.add("nat-good");
      natBadge.textContent = nt === "NAT A" ? "全锥形 · 极佳" : "P2P 畅通";
    } else if (nt === "NAT C" || nt === "NAT D") {
      natDeck.classList.add("nat-warn");
      natBadge.textContent = "受限联机";
    } else {
      natDeck.classList.add("nat-bad");
      natBadge.textContent = st.nat.label || "UDP 不可用";
    }
  } else {
    $("natValue").textContent = "未检测";
    const idleDetail = running ? "点击右侧「测 NAT」验证 P2P 联机等级" : "开启加速后点击右侧检测 UDP 穿透";
    $("natDetail").textContent = idleDetail;
    $("natDetail").title = "";
    natBadge.hidden = true;
  }

  // 3-Column Tabular Telemetry Strip
  const curDelay = curNode ? state.delays[curNode.tag] : null;
  const natRtt = st.nat?.rtt_ms;
  let effectiveDelay = null;
  if (curDelay != null && curDelay >= 0) {
    effectiveDelay = curDelay;
    setMetricText($("metricLatency"), curDelay);
    $("metricLatencyUnit").textContent = "ms";
  } else if (curDelay === -1) {
    setMetricText($("metricLatency"), "超时");
    $("metricLatencyUnit").textContent = "";
  } else if (running && natRtt) {
    effectiveDelay = natRtt;
    setMetricText($("metricLatency"), natRtt);
    $("metricLatencyUnit").textContent = "ms";
  } else {
    setMetricText($("metricLatency"), "--");
    $("metricLatencyUnit").textContent = "ms";
  }

  const orbSub = $("orbitalSub");
  if (orbSub) {
    const dPart = effectiveDelay != null ? `${effectiveDelay}ms` : "-- ms";
    const nPart = st.nat?.nat_type ? st.nat.nat_type : (running ? "待测 NAT" : "未测");
    orbSub.textContent = `${dPart} · ${nPart}`;
  }

  const downBps = st.traffic?.down_bps || 0;
  const upBps = st.traffic?.up_bps || 0;
  const down = splitSpeed(downBps);
  setMetricText($("metricDown"), down.val);
  $("metricDownUnit").textContent = down.unit;

  const up = splitSpeed(upBps);
  setMetricText($("metricUp"), up.val);
  $("metricUpUnit").textContent = up.unit;

  if (typeof pushTelemetrySample === "function") {
    pushTelemetrySample(downBps, upBps, effectiveDelay, running);
  }

  // Gateway & Switch Manual Setup Modal fields
  const pcIp = st.net?.pc_ip || "--";
  const mask = st.net?.subnet_mask || "255.255.255.0";
  const nsIp = st.net?.suggested_ns_ip || "--";
  const mac = st.net?.mac || "--";
  $("cabinGatewayIp").textContent = pcIp;
  $("ipVal").textContent = nsIp;
  $("maskVal").textContent = mask;
  $("gwVal").textContent = pcIp;
  $("dns1Val").textContent = st.dns_port_busy ? "223.5.5.5" : pcIp;
  $("dns2Val").textContent = st.dns_port_busy ? "1.1.1.1" : "223.5.5.5";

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

