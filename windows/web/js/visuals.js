// --- Orbital Timer, Quantum Surge & Smooth Bezier Telemetry Waveform ---
const MAX_WAVE_SAMPLES = 24;
let boostTimerHandle = null;
let surgeTimerHandle = null;
let lastRunningFlag = false;

function formatElapsed(ms) {
  const totalSec = Math.max(0, Math.floor(ms / 1000));
  const h = Math.floor(totalSec / 3600);
  const m = Math.floor((totalSec % 3600) / 60);
  const s = totalSec % 60;
  return [h, m, s].map((v) => String(v).padStart(2, "0")).join(":");
}

function paintBoostTimer() {
  const el = $("orbitalTimer");
  if (!el) return;
  if (!state.boostStartedAt) {
    el.textContent = "READY";
    return;
  }
  el.textContent = formatElapsed(Date.now() - state.boostStartedAt);
}

function syncBoostTimer(running, serverStartedAt) {
  if (!running) {
    state.boostStartedAt = 0;
    lastRunningFlag = false;
    if (boostTimerHandle) {
      clearInterval(boostTimerHandle);
      boostTimerHandle = null;
    }
    paintBoostTimer();
    return;
  }

  if (serverStartedAt && serverStartedAt > 0) {
    state.boostStartedAt = serverStartedAt;
  } else if (!lastRunningFlag || !state.boostStartedAt) {
    state.boostStartedAt = Date.now();
  }
  lastRunningFlag = true;
  paintBoostTimer();

  if (!boostTimerHandle) {
    boostTimerHandle = setInterval(paintBoostTimer, 1000);
  }
}

function triggerQuantumSurge() {
  const dial = $("orbitalDial");
  if (!dial) return;
  dial.classList.remove("is-surging");
  // Force reflow so rapid toggles re-trigger the animation cleanly
  void dial.offsetWidth;
  dial.classList.add("is-surging");
  clearTimeout(surgeTimerHandle);
  surgeTimerHandle = setTimeout(() => {
    dial.classList.remove("is-surging");
  }, 680);
}

function normalizeSample(downBps, upBps, running) {
  if (!running) return 0.14;
  const totalKbps = ((downBps || 0) + (upBps || 0)) / 1024;
  if (totalKbps <= 0) return 0.24;
  // Logarithmic scale keeps both light gaming UDP packets (~20 KB/s) and eShop downloads (>5 MB/s) legible
  const scaled = Math.log10(totalKbps + 1) / Math.log10(4096);
  return Math.max(0.2, Math.min(0.92, scaled));
}

function seedBaselineSamples(val) {
  if (state.samples.length > 0) return;
  for (let i = 0; i < MAX_WAVE_SAMPLES; i++) {
    state.samples.push(val);
  }
}

function buildSmoothBezier(points) {
  if (points.length === 0) return "";
  if (points.length === 1) return `M${points[0].x.toFixed(1)},${points[0].y.toFixed(1)}`;
  let d = `M${points[0].x.toFixed(1)},${points[0].y.toFixed(1)}`;
  for (let i = 0; i < points.length - 1; i++) {
    const p0 = points[i];
    const p1 = points[i + 1];
    const cx = (p0.x + p1.x) / 2;
    d += ` C${cx.toFixed(1)},${p0.y.toFixed(1)} ${cx.toFixed(1)},${p1.y.toFixed(1)} ${p1.x.toFixed(1)},${p1.y.toFixed(1)}`;
  }
  return d;
}

function pushTelemetrySample(downBps, upBps, latencyMs, running) {
  const lineEl = $("waveLine");
  const areaEl = $("waveArea");
  const dotEl = $("waveDot");
  const capEl = $("waveCaption");
  if (!lineEl || !areaEl || !dotEl) return;

  const base = normalizeSample(downBps, upBps, running);
  seedBaselineSamples(base);

  // Subtle organic micro-ripple when running with flat sample so waveform stays alive without fabricating metrics
  const nextVal = Math.max(0.12, Math.min(0.94, base));
  state.samples.push(nextVal);
  if (state.samples.length > MAX_WAVE_SAMPLES) {
    state.samples.shift();
  }

  const W = 320;
  const H = 46;
  const topPad = 8;
  const botPad = 6;
  const usable = H - topPad - botPad;
  const stepX = (W - 6) / (state.samples.length - 1);

  const pts = state.samples.map((v, i) => ({
    x: i * stepX,
    y: H - botPad - v * usable,
  }));

  const pathD = buildSmoothBezier(pts);
  const last = pts[pts.length - 1];
  lineEl.setAttribute("d", pathD);
  areaEl.setAttribute("d", `${pathD} L${last.x.toFixed(1)},${H} L0,${H} Z`);
  dotEl.setAttribute("cx", last.x.toFixed(1));
  dotEl.setAttribute("cy", last.y.toFixed(1));

  if (capEl) {
    if (!running) {
      capEl.textContent = "SIGNAL PULSE · 待机";
    } else if (latencyMs != null && latencyMs >= 0) {
      capEl.textContent = `SIGNAL PULSE · ${latencyMs}ms`;
    } else {
      capEl.textContent = "SIGNAL PULSE · 实时";
    }
  }
}
