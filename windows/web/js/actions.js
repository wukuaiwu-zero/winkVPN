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

// --- Event Wiring ---
$("openSwitchGuideBtn").onclick = () => openDialog($("switchGuideDialog"));
$("cabinGuideLink").onclick = () => openDialog($("switchGuideDialog"));
$("openRemoteQrBtn").onclick = () => openDialog($("remoteQrDialog"));
if ($("exitAppBtn")) {
  $("exitAppBtn").onclick = async () => {
    const running = Boolean(state.status?.running);
    const ok = await confirmAction({
      title: "确认完全退出 WinkVPN？",
      desc: running
        ? "退出后将立即停止 Switch 加速，并关闭后台服务与系统托盘进程。"
        : "将关闭 WinkVPN 后台服务与系统托盘进程。",
      okText: "退出后台",
      danger: true,
    });
    if (!ok) return;
    try {
      await api("/api/exit", { method: "POST" });
      showToast("WinkVPN 正在退出…", "info");
      setTimeout(() => {
        try {
          window.close();
        } catch {
          /* ignore */
        }
      }, 220);
    } catch (e) {
      showToast(e.message, "error");
    }
  };
}

$("lanUrlIco").innerHTML = ICON_COPY;
$("macIco").innerHTML = ICON_COPY;
$("lanUrlBtn").onclick = () => copyText($("lanUrlText").textContent, $("lanUrlIco"));
$("macCopyBtn").onclick = () => copyText($("macText").textContent, $("macIco"));

// --- Theme Switcher ---
$("themeToggleBtn").onclick = () => {
  const next = toggleTheme();
  syncAllGliders(true);
  showToast(`已切换至 ${THEME_LABELS[next]} 主题`, "success");
};

document.querySelectorAll("[data-theme-choice]").forEach((card) => {
  card.addEventListener("click", () => {
    const choice = card.dataset.themeChoice;
    applyTheme(choice, true);
    syncAllGliders(true);
    showToast(`已切换至 ${THEME_LABELS[state.theme]} 主题`, "success");
  });
});

$("boostBtn").onclick = async () => {
  const btn = $("boostBtn");
  btn.disabled = true;
  try {
    const running = Boolean(state.status?.running);
    const next = await api(running ? "/api/boost/stop" : "/api/boost/start", { method: "POST" });
    renderStatus(next);
    if (typeof triggerQuantumSurge === "function") triggerQuantumSurge();
    if (running) {
      showToast("已停止 Switch 加速", "success");
    } else if (next.dns_port_busy) {
      showToast("加速已开启（53 端口被占用，已自动由 WinkTun 接管公网 DNS）", "info");
    } else {
      showToast("Switch 透明网关已开启", "success");
    }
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

applyTheme(resolveInitialTheme(), false);
applyEnvironmentChrome();
syncAllGliders(true);
requestAnimationFrame(() => syncAllGliders(true));
refreshStatus();
setInterval(refreshStatus, 2000);
