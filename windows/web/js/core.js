const ICON_COPY = `<svg viewBox="0 0 16 16" width="13" height="13" fill="none"><rect x="5.5" y="5.5" width="7.5" height="8" rx="1.6" stroke="currentColor" stroke-width="1.35"/><path d="M10.5 5.5V4A1.5 1.5 0 0 0 9 2.5H4A1.5 1.5 0 0 0 2.5 4v5A1.5 1.5 0 0 0 4 10.5h1.5" stroke="currentColor" stroke-width="1.35"/></svg>`;
const ICON_CHECK = `<svg viewBox="0 0 16 16" width="13" height="13" fill="none"><path d="M3.5 8.5l3 3 6-6.5" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/></svg>`;

const isLanRemote =
  !["127.0.0.1", "localhost", "::1"].includes(location.hostname) ||
  new URLSearchParams(location.search).get("remote") === "1";

const THEME_STORAGE_KEY = "winkvpn_theme";
const THEMES = ["quantum", "silver", "switch", "kirby"];
const THEME_LABELS = {
  quantum: "量子星轨",
  silver: "银白极昼",
  switch: "Switch OLED",
  kirby: "星之卡比",
};

const state = {
  status: null,
  filter: "gaming",
  delays: {}, // tag -> number (ms) or -1
  lastQRUrl: "",
  lastNodeKey: "",
  theme: "quantum",
  boostStartedAt: 0,
  samples: [],
};

function resolveInitialTheme() {
  try {
    const q = new URLSearchParams(location.search).get("theme");
    if (THEMES.includes(q)) return q;
    const saved = localStorage.getItem(THEME_STORAGE_KEY);
    if (THEMES.includes(saved)) return saved;
  } catch {
    /* ignore storage errors */
  }
  return "quantum";
}

function applyTheme(theme, persist = false) {
  const next = THEMES.includes(theme) ? theme : "quantum";
  state.theme = next;
  document.documentElement.dataset.theme = next;
  if (persist) {
    try {
      localStorage.setItem(THEME_STORAGE_KEY, next);
    } catch {
      /* ignore */
    }
  }
  const after = THEMES[(THEMES.indexOf(next) + 1) % THEMES.length];
  const labelEl = document.getElementById("themeToggleLabel");
  const btnEl = document.getElementById("themeToggleBtn");
  if (labelEl) {
    labelEl.textContent = THEME_LABELS[next];
  }
  if (btnEl) {
    btnEl.title = `当前：${THEME_LABELS[next]}（点击切换至 ${THEME_LABELS[after]}）`;
    btnEl.setAttribute("aria-label", btnEl.title);
  }
  document.querySelectorAll("[data-theme-choice]").forEach((card) => {
    const active = card.dataset.themeChoice === next;
    card.classList.toggle("active", active);
    card.setAttribute("aria-pressed", active ? "true" : "false");
  });
}

function toggleTheme() {
  const idx = THEMES.indexOf(state.theme);
  const next = THEMES[(idx + 1) % THEMES.length];
  applyTheme(next, true);
  return next;
}

const $ = (id) => document.getElementById(id);

// --- Contextual Desktop vs LAN Remote chrome ---
function applyEnvironmentChrome() {
  const qrBtn = $("openRemoteQrBtn");
  const powerCard = $("powerCard");
  const exitBtn = $("exitAppBtn");
  if (isLanRemote) {
    qrBtn.hidden = true;
    powerCard.hidden = false;
    if (exitBtn) exitBtn.hidden = true;
  } else {
    qrBtn.hidden = false;
    powerCard.hidden = true;
    if (exitBtn) exitBtn.hidden = false;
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

