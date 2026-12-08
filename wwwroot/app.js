'use strict';

const $ = sel => document.querySelector(sel);
const $$ = sel => Array.from(document.querySelectorAll(sel));

// Embedded in GPU Clocksmith's native window (index.html?embed=1&native=settings,…): the native sidebar is used,
// and pages already drawn natively are handed back to it.
const PAGE_PARAMS = new URLSearchParams(location.search);
const EMBED = PAGE_PARAMS.get('embed') === '1';
const NATIVE_PAGES = new Set((PAGE_PARAMS.get('native') || '').split(',').filter(Boolean));
if (EMBED) document.documentElement.classList.add('embed');

// Writes that skip unchanged values. Assigning the same text still replaces the text node, which makes
// Chromium redraw that area and hand DWM a new frame; once a second, for dozens of fields, that adds up.
function setText(el, text) {
  if (!el) return;
  text = text == null ? '' : String(text);
  if (el.textContent !== text) el.textContent = text;
}
function setTitle(el, text) {
  if (!el) return;
  text = text == null ? '' : String(text);
  if (el.title !== text) el.title = text;
}
function setHtml(el, html) {
  if (el && el._html !== html) { el.innerHTML = html; el._html = html; }
}

// "In progress" markers blink once a second. A CSS animation would make the page draw at the monitor's
// refresh rate for as long as one is on screen; this draws one frame a second, and none while hidden.
const BLINK_SEL = '.verify[data-status="checking"] .vdot, .pill.is-run .dot, .perf-run.now';
let blinkOn = false;
setInterval(() => {
  if (document.hidden) return;
  const els = document.querySelectorAll(BLINK_SEL);
  if (!els.length) return;
  blinkOn = !blinkOn;
  els.forEach(el => el.classList.toggle('blink-dim', blinkOn));
}, 1000);

const HISTORY_MAX = 300;
const SWATCHES = ['auto', '#FFFFFF', '#76B900', '#E8262E', '#2B8CFF', '#FF8C1A', '#FCE100'];
const DEFAULT_CURVE = [[30, 30], [50, 38], [60, 48], [70, 62], [80, 82], [88, 100]];
const HOTKEY_NAMES = {
  osd: 'Show / hide overlay',
  profile1: 'Apply profile 1', profile2: 'Apply profile 2', profile3: 'Apply profile 3',
  profile4: 'Apply profile 4', profile5: 'Apply profile 5',
  reset: 'Reset to defaults',
  nextGpu: 'Switch to the next GPU',
  curve: 'Open the curve editor',
  boostLock: 'Toggle boost lock',
  perfRecord: 'Start / stop performance recording'
};

// Messages go to the C# host through WebView2. Opened in a normal browser,
// a mock host with a simulated RTX 4080 SUPER, Arc A770 and AMD iGPU stands in so the UI can be previewed on its own.
const host = window.chrome && window.chrome.webview ? window.chrome.webview : createMockHost();
const send = msg => host.postMessage(msg);

let state = null;          // last state from the host
let pending = null;        // values on screen, not yet applied
let syncNext = false;      // take the host's applied values on the next state
let lastSample = null;
const history = [];        // [{ t, values }]
const dragging = new Set();
let listeningHotkey = null;

// ---------- Helpers ----------

// Fans: index 0 (or all fans, when linked) uses the main fan settings; fans 2+ use fanExtra.
let fanTab = 0;
function fanEnsureExtra() {
  const n = Math.max(0, ((state && state.fanCount) || 1) - 1);
  while (pending.fanExtra.length < n)
    pending.fanExtra.push({ mode: pending.fanMode, fixed: pending.fanFixed, curve: pending.fanCurve.map(p => ({ temp: p.temp, speed: p.speed })), hysteresis: pending.hysteresis });
}
function F() {
  if (pending.fanSync || fanTab === 0) {
    return {
      get mode() { return pending.fanMode; }, set mode(v) { pending.fanMode = v; },
      get fixed() { return pending.fanFixed; }, set fixed(v) { pending.fanFixed = v; },
      get curve() { return pending.fanCurve; }, set curve(v) { pending.fanCurve = v; },
      get hysteresis() { return pending.hysteresis; }, set hysteresis(v) { pending.hysteresis = v; }
    };
  }
  fanEnsureExtra();
  return pending.fanExtra[fanTab - 1];
}

function setFill(input) {
  const pct = (input.value - input.min) / ((input.max - input.min) || 1) * 100;
  input.style.setProperty('--fill', pct + '%');
}

// Offsets fill from zero towards the value, either side.
function setCenterFill(input) {
  const min = Number(input.min), max = Number(input.max), span = (max - min) || 1;
  const zero = Math.min(max, Math.max(min, 0));
  const z = (zero - min) / span * 100, v = (Number(input.value) - min) / span * 100;
  input.style.setProperty('--lo', Math.min(z, v) + '%');
  input.style.setProperty('--hi', Math.max(z, v) + '%');
}

function trackDrag(input) {
  input.addEventListener('pointerdown', () => dragging.add(input));
  input.addEventListener('pointerup', () => dragging.delete(input));
  input.addEventListener('change', () => dragging.delete(input));
}

function signed(v) { v = Math.round(v); return (v > 0 ? '+' : '') + v; }
function fmt(v, d = 0) { return v == null || Number.isNaN(v) ? '–' : Number(v).toFixed(d); }
function clamp(v, a, b) { return Math.min(b, Math.max(a, v)); }

function escapeHtml(s) {
  return String(s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
}

function fromApplied(a) {
  return {
    core: a.tune.coreOffset,
    mem: a.tune.memOffset,
    power: a.tune.powerW || (state && state.limits && state.limits.powerDefaultW ? Math.round(state.limits.powerDefaultW * a.tune.powerPct / 100) : a.tune.powerPct),
    curveOn: a.tune.curveEnabled !== false,
    temp: a.tune.tempLimit,
    maxClock: a.tune.maxClock || 0,
    minClock: a.tune.minClock || 0,
    fanMode: a.fanMode,
    fanFixed: a.fanFixed,
    fanCurve: a.fanCurve.map(p => ({ temp: p.temp, speed: p.speed })),
    hysteresis: a.fanHysteresis,
    fanStop: !!a.fanStop,
    fanStopBelow: a.fanStopBelow == null ? 30 : a.fanStopBelow,
    curve: a.tune.curveDeltas ? a.tune.curveDeltas.map(d => ({ mv: d.mv, mhz: d.mhz })) : null,
    voltageBoost: a.tune.voltageBoost == null ? null : a.tune.voltageBoost,
    memMaxClock: a.tune.memMaxClock || 0,
    memMinClock: a.tune.memMinClock || 0,
    fanSync: a.fanSync !== false,
    fanExtra: (a.fanExtra || []).map(f => ({ mode: f.mode, fixed: f.fixed, curve: f.curve.map(p => ({ temp: p.temp, speed: p.speed })), hysteresis: f.hysteresis }))
  };
}

function isDirty() {
  if (!state || !pending) return false;
  return JSON.stringify(pending) !== JSON.stringify(fromApplied(state.applied));
}

function toast(text, kind = 'ok') {
  const el = document.createElement('div');
  el.className = 'toast ' + kind;
  el.innerHTML = '<span class="dot"></span><span></span>';
  el.lastChild.textContent = text;
  $('#toasts').appendChild(el);
  setTimeout(() => { el.classList.add('out'); setTimeout(() => el.remove(), 300); }, kind === 'error' ? 6000 : 3000);
}

function metricValue(key) {
  return lastSample && lastSample.values ? lastSample.values[key] : null;
}

// ---------- Navigation ----------

let currentPage = 'tune';
function showPage(name) {
  if (EMBED && NATIVE_PAGES.has(name)) { send({ type: 'navigate', page: name }); return; }
  if ((currentPage === 'sensors') !== (name === 'sensors')) send({ type: 'sensorsPage', open: name === 'sensors' });
  if ((currentPage === 'casefans') !== (name === 'casefans')) send({ type: 'caseFansPage', open: name === 'casefans' });
  const from = currentPage;
  currentPage = name;
  document.body.dataset.page = name;
  onPageChangeForCompare(from, name);
  $$('.nav-item').forEach(b => b.classList.toggle('active', b.dataset.page === name));
  $$('.page').forEach(p => p.classList.toggle('active', p.id === 'page-' + name));
  if (name === 'fan') drawCurve();
  if (name === 'monitor') renderCharts(true);
  if (name === 'osd') renderPreview();
  if (name === 'casefans') renderCaseFans(true);
}
$$('.nav-item').forEach(btn => btn.addEventListener('click', () => showPage(btn.dataset.page)));
$$('[data-goto]').forEach(b => b.addEventListener('click', () => showPage(b.dataset.goto)));

// ---------- Tune page ----------

const TUNE = [
  { key: 'core', range: $('#coreRange'), num: $('#coreNum'), center: true, can: l => l.canCore, min: l => l.coreMin, max: l => l.coreMax },
  { key: 'mem', range: $('#memRange'), num: $('#memNum'), center: true, can: l => l.canMem, min: l => l.memMin, max: l => l.memMax },
  { key: 'power', range: $('#powerRange'), num: $('#powerW'), center: false, can: l => l.canPower, min: l => Math.ceil(l.powerMinW - 1e-6), max: l => Math.floor(l.powerMaxW + 1e-6) },
  { key: 'temp', range: $('#tempRange'), num: $('#tempNum'), center: false, can: l => l.canTemp, min: l => l.tempMin, max: l => l.tempMax }
];

function paintRange(t) {
  if (t.center) setCenterFill(t.range); else setFill(t.range);
  t.range.classList.toggle('center', t.center);
}

// The power limit is kept in watts so the exact board maximum (e.g. 357 W) can be set; % is shown alongside.
function powerPctText(w) {
  const d = state && state.limits && state.limits.powerDefaultW;
  return d ? String(Math.round(w / d * 1000) / 10) : '';
}
$('#powerNum').addEventListener('change', e => {
  if (!pending || !state.limits || !state.limits.powerDefaultW) return;
  const l = state.limits;
  pending.power = clamp(Math.round(l.powerDefaultW * Number(e.target.value) / 100), Math.ceil(l.powerMinW - 1e-6), Math.floor(l.powerMaxW + 1e-6));
  renderTune(); renderDirty();
});

/** pending → message: the host takes power as % plus the exact watts. */
function outgoing(p) {
  const m = Object.assign({}, p);
  const d = state && state.limits && state.limits.powerDefaultW;
  m.powerW = d ? p.power : 0;
  m.power = d ? Math.round(p.power / d * 100) : p.power;
  return m;
}

/** Is a custom per-point curve going to be applied? */
function curveActive(p = pending) { return !!(p && p.curveOn !== false && p.curve && p.curve.length); }

/** The curve's offset where the GPU is right now (live voltage, else live clock). */
function liveCurveOffset() {
  if (!curveActive() || !state || !state.vf || !state.vf.points || !state.vf.points.length) return null;
  const pts = state.vf.points.map(q => ({ mv: q.mv, stock: q.stock, delta: ppDelta(q.mv) })).sort((a, b) => a.mv - b.mv);
  let mv = metricValue('gpuVoltage');
  const clk = metricValue('coreClock');
  if (mv == null && clk != null) {
    const hit = pts.find(q => q.stock + q.delta >= clk - 8);
    mv = hit ? hit.mv : pts[pts.length - 1].mv;
  }
  if (mv == null) return null;
  let best = pts[0];
  for (const q of pts) if (Math.abs(q.mv - mv) < Math.abs(best.mv - mv)) best = q;
  return { delta: best.delta, mv: Math.round(mv) };
}

function renderCurveLive() {
  const row = $('.tune-row[data-key="core"]');
  const live = liveCurveOffset();
  row.classList.toggle('curve-live', !!live);
  if (!curveActive()) return;
  const t = TUNE.find(x => x.key === 'core');
  const v = String(live ? live.delta : 0);
  // Only touch the slider when the curve's offset really moved: repainting it every second is wasted drawing.
  if (t.range.value !== v || t.num.value !== v) {
    t.range.value = v;
    t.num.value = v;
    paintRange(t);
  }
  const clk = metricValue('coreClock');
  setText($('#coreNow'), live
    ? `Curve ${signed(live.delta)} MHz at ${live.mv} mV` + (clk != null ? ` · ${fmt(clk)} MHz` : '')
    : 'Curve active');
}

$('#curveToggle').addEventListener('change', e => {
  if (!pending) return;
  pending.curveOn = e.target.checked;
  // Switching on with no saved curve starts one from the current core offset (every point shifted equally).
  if (e.target.checked && !(pending.curve && pending.curve.length)) {
    if (ppReady()) ppEnsureCurve();
    else { renderPending(); openCurve(); return; } // the editor runs the one-time self-test first
  }
  renderPending();
});

TUNE.forEach(t => {
  trackDrag(t.range);
  t.range.addEventListener('input', () => {
    if (!pending) return;
    pending[t.key] = Number(t.range.value);
    t.num.value = t.range.value;
    if (t.key === 'power') $('#powerNum').value = powerPctText(pending.power);
    paintRange(t);
    renderDirty();
  });
  t.num.addEventListener('change', () => {
    if (!pending) return;
    const v = clamp(Math.round(Number(t.num.value) || 0), Number(t.range.min), Number(t.range.max));
    pending[t.key] = v;
    renderTune();
    renderDirty();
  });
  t.range.addEventListener('dblclick', () => {
    if (!pending || !state || !state.defaults) return;
    const dw = state.limits && state.limits.powerDefaultW ? Math.round(state.limits.powerDefaultW * state.defaults.powerPct / 100) : state.defaults.powerPct;
    const d = { core: state.defaults.coreOffset, mem: state.defaults.memOffset, power: dw, temp: state.defaults.tempLimit };
    pending[t.key] = d[t.key];
    renderTune();
    renderDirty();
  });
});

$$('#fanMode button').forEach(b => b.addEventListener('click', () => {
  if (!pending) return;
  F().mode = b.dataset.mode;
  renderFan();
  renderDirty();
}));

// Fan stop (curve mode): no fans below a temperature, capped at 45 °C; they always start again above 60 °C.
const fanStopRange = $('#fanStopRange');
trackDrag(fanStopRange);
function renderFanStopHint() {
  const p = pending, l = state && state.limits;
  if (!p) return;
  const hyst = Math.max(1, p.hysteresis || 0);
  const how = l && l.fanMin > 0
    ? ` This card's lowest manual speed is ${l.fanMin}%, so the fans are handed to the card's own control to stop (cards with a zero-RPM mode stop them).`
    : '';
  $('#fanStopHint').textContent = p.fanStop
    ? `Fans stop while the GPU is below ${p.fanStopBelow} °C and start again at ${p.fanStopBelow + hyst} °C, or at once if the GPU, hot spot or memory passes 60 °C.${how}`
    : 'Off: the fans follow the curve all the way down.';
}
$('#fanStopToggle').addEventListener('change', e => {
  if (!pending) return;
  pending.fanStop = e.target.checked;
  renderFan(); renderDirty();
});
fanStopRange.addEventListener('input', () => {
  if (!pending) return;
  pending.fanStopBelow = Number(fanStopRange.value);
  $('#fanStopVal').textContent = fanStopRange.value + ' °C';
  setFill(fanStopRange);
  renderFanStopHint();
  renderDirty();
});

const fanFixed = $('#fanFixedRange');
trackDrag(fanFixed);
fanFixed.addEventListener('input', () => {
  if (!pending) return;
  F().fixed = Number(fanFixed.value);
  $('#fanFixedVal').textContent = fanFixed.value + '%';
  setFill(fanFixed);
  renderDirty();
});

$('#applyBtn').addEventListener('click', apply);
$$('[data-apply]').forEach(b => b.addEventListener('click', apply));
function apply() {
  if (!pending) return;
  syncNext = true;
  send(Object.assign({ type: 'apply' }, outgoing(pending)));
}
$('#discardBtn').addEventListener('click', () => {
  if (!state) return;
  pending = fromApplied(state.applied);
  renderPending();
});
$('#resetBtn').addEventListener('click', () => { syncNext = true; send({ type: 'reset' }); });
$('#applyStartup').addEventListener('change', e => send({ type: 'applyAtStartup', value: e.target.checked }));
$('#errorDismiss').addEventListener('click', () => send({ type: 'dismissError' }));

// Profiles
const saveMode = $('#saveMode');
saveMode.addEventListener('change', () => {
  $('#profiles').classList.toggle('saving', saveMode.checked);
  $('#profileName').hidden = !saveMode.checked;
  $('#profileSections').hidden = !saveMode.checked;
  $('#profileHint').textContent = saveMode.checked ? 'Click a slot to save · right-click to clear' : 'Click to apply';
  if (saveMode.checked) $('#profileName').focus();
});

function renderProfiles() {
  const box = $('#profiles');
  box.innerHTML = '';
  state.profiles.forEach((p, i) => {
    const slot = i + 1;
    const b = document.createElement('button');
    b.className = 'profile' + (p ? '' : ' empty') + (state.activeProfile === slot ? ' active' : '');
    b.innerHTML = `<b>${slot}</b><small>${p ? escapeHtml(p.name || profileSummary(p.state)) : 'Empty'}</small>`;
    b.title = p ? profileSummary(p.state) + (p.sections && p.sections.length ? `\nOnly changes: ${p.sections.join(', ')}` : '') : 'Empty slot';
    b.addEventListener('click', () => {
      if (saveMode.checked) {
        const sections = $$('#profileSections [data-sec]').filter(c => c.checked).map(c => c.dataset.sec);
        if (!sections.length) { toast('Pick at least one part to include in the profile.', 'error'); return; }
        send(Object.assign({ type: 'saveProfile', slot, name: $('#profileName').value, sections }, outgoing(pending)));
        saveMode.checked = false;
        saveMode.dispatchEvent(new Event('change'));
        $('#profileName').value = '';
      } else if (p) {
        syncNext = true;
        send({ type: 'loadProfile', slot });
      } else {
        toast(`Profile ${slot} is empty. Tick "Save current values" first.`, 'error');
      }
    });
    b.addEventListener('contextmenu', e => {
      e.preventDefault();
      if (p && saveMode.checked) send({ type: 'clearProfile', slot });
    });
    box.appendChild(b);
  });
}

function profileSummary(st) {
  const t = st.tune;
  const fan = st.fanMode === 'fixed' ? `fan ${st.fanFixed}%` : st.fanMode === 'curve' ? 'fan curve' : 'auto fan';
  const cap = t.maxClock ? ` · max ${t.maxClock} MHz` : '';
  const core = t.curveDeltas && t.curveDeltas.length && t.curveEnabled !== false ? `Custom curve (${t.curveDeltas.length} points)` : `Core ${signed(t.coreOffset)}`;
  const volt = t.voltageBoost ? ` · voltage +${t.voltageBoost}%` : '';
  return `${core}${cap} · Mem ${signed(t.memOffset)} · ${t.powerW ? t.powerW + ' W' : t.powerPct + '%'} · ${t.tempLimit}°C${volt} · ${fan}`;
}

/** Why a slider is greyed out, in words, or '' when it isn't. */
function rowReason(key, l, can) {
  if (key === 'core' && can && curveActive())
    return 'The V/F curve is on, so the curve sets the core clock point by point and the slider shows its live offset. Turn "V/F curve" off to use a single core clock offset instead.';
  if (can) return '';
  const generic = 'Not available on this card or driver.';
  if (key === 'core') return l.coreReason || generic;
  if (key === 'mem') return l.memReason || generic;
  if (key === 'power') return 'The driver doesn\'t allow the power limit to be changed on this card.';
  if (key === 'temp') return 'The driver doesn\'t allow the temperature limit to be changed on this card.';
  return generic;
}

function setRowReason(row, text) {
  let el = row.querySelector('.row-reason');
  if (!text) { if (el) el.remove(); return; }
  if (!el) {
    el = document.createElement('small');
    el.className = 'row-reason';
    row.appendChild(el);
  }
  if (el.textContent !== text) el.textContent = text;
}

function renderTune() {
  const l = state && state.limits;
  TUNE.forEach(t => {
    const row = t.range.closest('.tune-row');
    const can = !!(l && t.can(l));
    row.classList.toggle('disabled', !can);
    if (!l) return;
    t.range.min = t.num.min = t.min(l);
    t.range.max = t.num.max = t.max(l);
    if (!dragging.has(t.range)) t.range.value = pending[t.key];
    if (document.activeElement !== t.num) t.num.value = pending[t.key];
    paintRange(t);
    row.classList.toggle('changed', pending[t.key] !== fromApplied(state.applied)[t.key]);
    if (t.key === 'core' && curveActive()) row.classList.add('disabled');
    setRowReason(row, rowReason(t.key, l, can));
  });
  if (l && l.powerDefaultW && document.activeElement !== $('#powerNum')) $('#powerNum').value = powerPctText(pending.power);
  const tw = $('#curveToggleWrap');
  tw.hidden = !(state.vf && state.vf.status !== 'unavailable') && !(pending.curve && pending.curve.length);
  $('#curveToggle').checked = curveActive();
  renderCurveLive();
  // A live range input updates the watts too.
  const bl = $('#boostLockBtn');
  bl.classList.toggle('on', state.clockLock != null);
  bl.textContent = state.clockLock != null ? `Locked ${state.clockLock} MHz` + (state.boostLockMv ? ` · ${state.boostLockMv} mV` : '') : 'Boost lock';
  bl.title = state.clockLock != null ? 'Click to release the lock' : 'Hold the core at its peak boost clock';
  bl.disabled = !(l && (l.canLock || (state.vf && state.vf.canLock)));
  // Core voltage (%), when the card allows it.
  const vb = state.vf && state.vf.canVoltageBoost;
  $('#vboostRow').hidden = !vb;
  if (vb) {
    const v = pending.voltageBoost == null ? (state.vf.voltageBoost || 0) : pending.voltageBoost;
    if (!dragging.has($('#vboostRange'))) $('#vboostRange').value = v;
    if (document.activeElement !== $('#vboostNum')) $('#vboostNum').value = v;
    setFill($('#vboostRange'));
    $('#vboostNow').textContent = `Now ${state.vf.voltageBoost || 0}% · lets the top of the curve use more voltage`;
  }
}

const vboostRange = $('#vboostRange');
trackDrag(vboostRange);
vboostRange.addEventListener('input', () => {
  if (!pending) return;
  pending.voltageBoost = Number(vboostRange.value);
  $('#vboostNum').value = vboostRange.value;
  setFill(vboostRange);
  renderDirty();
});
$('#vboostNum').addEventListener('change', e => {
  if (!pending) return;
  pending.voltageBoost = clamp(Math.round(Number(e.target.value) || 0), 0, 100);
  renderTune(); renderDirty();
});

function renderFan() {
  renderFanTabs();
  const f = F();
  $$('#fanMode button').forEach(b => b.setAttribute('aria-checked', String(b.dataset.mode === f.mode)));
  $('#fanAutoBody').hidden = f.mode !== 'auto';
  $('#fanFixedBody').hidden = f.mode !== 'fixed';
  $('#fanCurveBody').hidden = f.mode !== 'curve';
  const l = state.limits;
  if (l) {
    fanFixed.min = 0;
    fanFixed.max = 100;
    $('#fanFixedHint').textContent = `Holds every fan at this speed. This card allows ${l.fanMin}–${l.fanMax}%.`;
  }
  if (!dragging.has(fanFixed)) fanFixed.value = f.fixed;
  $('#fanFixedVal').textContent = f.fixed + '%';
  setFill(fanFixed);
  $$('#fanMode button').forEach(b => { b.disabled = !(l && (l.canFan || b.dataset.mode === 'auto')); });
  drawMiniCurve();
  const using = state.applied.fanMode === 'curve';
  $('#curveStatus').textContent = using ? 'In use now: GPU Clocksmith is running this curve.' : 'Used when the fan mode is Curve.';
  $('#fanStopToggle').checked = !!pending.fanStop;
  if (!dragging.has(fanStopRange)) fanStopRange.value = pending.fanStopBelow;
  fanStopRange.disabled = !pending.fanStop;
  $('#fanStopVal').textContent = pending.fanStopBelow + ' °C';
  setFill(fanStopRange);
  renderFanStopHint();
  $('#useCurveBtn').disabled = f.mode === 'curve';
  $('#useCurveBtn').textContent = f.mode === 'curve' ? (using ? 'Curve in use' : 'Curve selected') : 'Use this curve';
}

function renderFanTabs() {
  const n = (state && state.fanCount) || 0;
  $('#fanTabs').hidden = n < 2 || !state.gpu.tunable;
  if (n < 2) { fanTab = 0; return; }
  $('#fanSeparate').checked = !pending.fanSync;
  if (pending.fanSync) fanTab = 0;
  const btns = $('#fanTabBtns');
  btns.hidden = pending.fanSync;
  const html = Array.from({ length: n }, (_, i) => `<button role="tab" data-fan="${i}" aria-selected="${i === fanTab}" title="Fan control channel ${i + 1}">Fan ${i + 1}</button>`).join('');
  // The driver controls fan channels, not fans: on many 3-fan cards two fans share one channel.
  const rpmCount = lastSample && lastSample.fanRpms ? lastSample.fanRpms.length : 0;
  const hint = $('#fanChannelHint');
  hint.hidden = false;
  hint.textContent = rpmCount > n
    ? `The driver exposes ${n} fan control channels for ${rpmCount} fans, so two fans share a channel and always run together.`
    : `The driver exposes ${n} fan control channels. If your card has 3 fans, two of them share a channel and run together: that's how the board is wired, not a GPU Clocksmith limit.`;
  if (btns.dataset.html !== html) {
    btns.innerHTML = html;
    btns.dataset.html = html;
    btns.querySelectorAll('button').forEach(b => b.addEventListener('click', () => { fanTab = Number(b.dataset.fan); renderPending(); }));
  }
}

$('#fanSeparate').addEventListener('change', e => {
  if (!pending) return;
  pending.fanSync = !e.target.checked;
  if (!pending.fanSync) fanEnsureExtra(); else fanTab = 0;
  renderPending();
});

function renderDirty() {
  const dirty = isDirty();
  $('#applyBtn').disabled = !dirty || !state || !state.gpu.tunable;
  $$('[data-apply]').forEach(b => { if (b.closest('.modal')) b.disabled = !dirty || !state || !state.gpu.tunable; });
  $('#discardBtn').disabled = !dirty;
  const pill = $('#tunePill');
  pill.classList.remove('is-on', 'is-wait', 'is-error');
  let text;
  if (!state || !state.gpu.available) { text = 'No GPU'; pill.classList.add('is-error'); }
  else if (!state.gpu.tunable) { text = 'Monitoring only'; pill.classList.add('is-wait'); }
  else if (dirty) { text = 'Changes not applied'; pill.classList.add('is-wait'); }
  else if (state.activeProfile) { text = 'Profile ' + state.activeProfile; pill.classList.add('is-on'); }
  else if (isDefault()) { text = 'Default settings'; }
  else { text = 'Tuned'; pill.classList.add('is-on'); }
  $('#tunePillText').textContent = text;
  if (state && pending) {
    const a = fromApplied(state.applied);
    TUNE.forEach(t => t.range.closest('.tune-row').classList.toggle('changed', pending[t.key] !== a[t.key]));
  }
}

function isDefault() {
  const a = state.applied, d = state.defaults;
  if (!d) return true;
  return a.tune.coreOffset === d.coreOffset && a.tune.memOffset === d.memOffset && a.tune.powerPct === d.powerPct
    && a.tune.tempLimit === d.tempLimit && !a.tune.maxClock && !a.tune.minClock && a.fanMode === 'auto';
}

function renderPending() {
  if (!state || !pending) return;
  const badge = $('#curveBadge');
  const parts = [];
  if (pending.maxClock) parts.push(`capped at ${pending.maxClock} MHz`);
  if (pending.minClock) parts.push(`held at least ${pending.minClock} MHz`);
  if (curveActive()) parts.unshift(`custom per-point curve (${pending.curve.length} points)`);
  else if (pending.curve && pending.curve.length) parts.unshift(`saved curve is off (${pending.curve.length} points kept)`);
  badge.hidden = parts.length === 0;
  badge.textContent = 'Curve: ' + parts.join(', ');
  if (!$('#curveModal').hidden) { renderVf(); renderPP(); }
  renderTune();
  renderFan();
  renderDirty();
  $('#hystRange').value = F().hysteresis;
  $('#hystVal').textContent = F().hysteresis + ' °C';
  setFill($('#hystRange'));
  drawCurve();
}

// ---------- Fan curve editor ----------

const SVGNS = 'http://www.w3.org/2000/svg';
const CV = { w: 640, h: 320, l: 44, r: 16, t: 14, b: 30, tMin: 20, tMax: 100 };
const cx = t => CV.l + (t - CV.tMin) / (CV.tMax - CV.tMin) * (CV.w - CV.l - CV.r);
const cy = s => CV.t + (1 - s / 100) * (CV.h - CV.t - CV.b);
const fromX = x => CV.tMin + (x - CV.l) / (CV.w - CV.l - CV.r) * (CV.tMax - CV.tMin);
const fromY = y => (1 - (y - CV.t) / (CV.h - CV.t - CV.b)) * 100;
let dragPoint = -1;

function svgEl(name, attrs, parent) {
  const el = document.createElementNS(SVGNS, name);
  for (const k in attrs) el.setAttribute(k, attrs[k]);
  if (parent) parent.appendChild(el);
  return el;
}

function curvePath(points, x, y, x0, x1) {
  const pts = points.map(p => [x(p.temp), y(p.speed)]);
  if (pts.length === 0) return '';
  const first = [x0, pts[0][1]], last = [x1, pts[pts.length - 1][1]];
  return [first, ...pts, last].map((p, i) => (i ? 'L' : 'M') + p[0].toFixed(1) + ' ' + p[1].toFixed(1)).join(' ');
}

function drawCurve() {
  if (!pending) return;
  const svg = $('#curveSvg');
  svg.innerHTML = '';
  for (let s = 0; s <= 100; s += 20) {
    svgEl('line', { class: 'grid-line', x1: CV.l, x2: CV.w - CV.r, y1: cy(s), y2: cy(s) }, svg);
    svgEl('text', { class: 'axis-label', x: CV.l - 8, y: cy(s) + 4, 'text-anchor': 'end' }, svg).textContent = s + '%';
  }
  for (let t = CV.tMin; t <= CV.tMax; t += 10) {
    svgEl('line', { class: 'grid-line', x1: cx(t), x2: cx(t), y1: CV.t, y2: CV.h - CV.b }, svg);
    svgEl('text', { class: 'axis-label', x: cx(t), y: CV.h - 10, 'text-anchor': 'middle' }, svg).textContent = t + '°';
  }
  const pts = F().curve;
  const line = curvePath(pts, cx, cy, CV.l, CV.w - CV.r);
  svgEl('path', { class: 'area', d: line + ` L${CV.w - CV.r} ${cy(0)} L${CV.l} ${cy(0)} Z` }, svg);
  svgEl('path', { class: 'line', d: line }, svg);

  const temp = metricValue('gpuTemp'), fanNow = metricValue('fan');
  if (temp != null) {
    const x = cx(clamp(temp, CV.tMin, CV.tMax));
    svgEl('line', { class: 'now-line', x1: x, x2: x, y1: CV.t, y2: CV.h - CV.b }, svg);
    if (fanNow != null) svgEl('circle', { class: 'now-dot', cx: x, cy: cy(fanNow), r: 4 }, svg);
    svgEl('text', { class: 'now-label', x: x + 6, y: CV.t + 12 }, svg).textContent =
      `Now ${fmt(temp)}°C` + (fanNow != null ? ` · ${fmt(fanNow)}%` : '');
  }

  pts.forEach((p, i) => {
    const c = svgEl('circle', { class: 'pt' + (i === dragPoint ? ' drag' : ''), cx: cx(p.temp), cy: cy(p.speed), r: 7 }, svg);
    c.dataset.index = i;
  });
}

function svgPoint(evt) {
  const svg = $('#curveSvg');
  const pt = svg.createSVGPoint();
  pt.x = evt.clientX; pt.y = evt.clientY;
  return pt.matrixTransform(svg.getScreenCTM().inverse());
}

function showTip(p, evt) {
  const tip = $('#curveTip');
  const wrap = $('#curveSvg').getBoundingClientRect();
  tip.hidden = false;
  tip.textContent = `${p.temp} °C → ${p.speed}%`;
  tip.style.left = (evt.clientX - wrap.left) + 'px';
  tip.style.top = (evt.clientY - wrap.top) + 'px';
}

const curveSvg = $('#curveSvg');
curveSvg.addEventListener('pointerdown', e => {
  const t = e.target;
  if (!t.classList || !t.classList.contains('pt')) return;
  dragPoint = Number(t.dataset.index);
  curveSvg.setPointerCapture(e.pointerId);
  showTip(F().curve[dragPoint], e);
  drawCurve();
});
curveSvg.addEventListener('pointermove', e => {
  if (dragPoint < 0) return;
  const pts = F().curve;
  const p = svgPoint(e);
  const prev = pts[dragPoint - 1], next = pts[dragPoint + 1];
  const tLo = prev ? prev.temp + 1 : CV.tMin, tHi = next ? next.temp - 1 : CV.tMax;
  const sLo = prev ? prev.speed : 0, sHi = next ? next.speed : 100;
  pts[dragPoint] = {
    temp: clamp(Math.round(fromX(p.x)), tLo, tHi),
    speed: clamp(Math.round(fromY(p.y)), sLo, sHi)
  };
  showTip(pts[dragPoint], e);
  drawCurve();
  drawMiniCurve();
  renderDirty();
});
function endDrag() {
  if (dragPoint < 0) return;
  dragPoint = -1;
  $('#curveTip').hidden = true;
  drawCurve();
}
curveSvg.addEventListener('pointerup', endDrag);
curveSvg.addEventListener('pointercancel', endDrag);
curveSvg.addEventListener('dblclick', e => {
  if (!pending) return;
  const pts = F().curve;
  const t = e.target;
  if (t.classList && t.classList.contains('pt')) {
    if (pts.length > 2) pts.splice(Number(t.dataset.index), 1);
    else toast('A curve needs at least two points.', 'error');
  } else {
    if (pts.length >= 12) { toast('A curve can have up to 12 points.', 'error'); return; }
    const p = svgPoint(e);
    const temp = clamp(Math.round(fromX(p.x)), CV.tMin, CV.tMax);
    if (pts.some(q => q.temp === temp)) return;
    let i = pts.findIndex(q => q.temp > temp);
    if (i < 0) i = pts.length;
    const lo = i > 0 ? pts[i - 1].speed : 0, hi = i < pts.length ? pts[i].speed : 100;
    pts.splice(i, 0, { temp, speed: clamp(Math.round(fromY(p.y)), lo, hi) });
  }
  drawCurve();
  drawMiniCurve();
  renderDirty();
});

$('#curveReset').addEventListener('click', () => {
  if (!pending) return;
  F().curve = DEFAULT_CURVE.map(([temp, speed]) => ({ temp, speed }));
  drawCurve(); drawMiniCurve(); renderDirty();
});
$('#useCurveBtn').addEventListener('click', () => {
  if (!pending) return;
  F().mode = 'curve';
  renderFan(); renderDirty();
});
const hyst = $('#hystRange');
trackDrag(hyst);
hyst.addEventListener('input', () => {
  if (!pending) return;
  F().hysteresis = Number(hyst.value);
  $('#hystVal').textContent = hyst.value + ' °C';
  setFill(hyst);
  renderDirty();
});

function drawMiniCurve() {
  if (!pending) return;
  const svg = $('#miniCurve');
  svg.innerHTML = '';
  const W = 300, H = 110, x = t => (t - CV.tMin) / (CV.tMax - CV.tMin) * W, y = s => 6 + (1 - s / 100) * (H - 12);
  const d = curvePath(F().curve, x, y, 0, W);
  svgEl('path', { d: d + ` L${W} ${H} L0 ${H} Z`, fill: 'var(--chart-fill)' }, svg);
  svgEl('path', { d, fill: 'none', stroke: 'var(--accent)', 'stroke-width': 2, 'vector-effect': 'non-scaling-stroke' }, svg);
  const temp = metricValue('gpuTemp');
  if (temp != null) {
    const xx = x(clamp(temp, CV.tMin, CV.tMax));
    svgEl('line', { x1: xx, x2: xx, y1: 0, y2: H, stroke: 'var(--text-3)', 'stroke-dasharray': '3 4', 'vector-effect': 'non-scaling-stroke' }, svg);
  }
}

// ---------- Monitor ----------

const chartCards = new Map(); // key -> { card, canvas, now, stats, hover }

$('#logToggle').addEventListener('change', e => send({ type: 'logging', value: e.target.checked }));
$('#logOpen').addEventListener('click', () => send({ type: 'openLogFolder' }));
$('#logChoose').addEventListener('click', () => send({ type: 'chooseLogFolder' }));

const sensorMeta = new Map(); // system sensor keys seen on the Sensors page

function metaFor(key) {
  if (!state) return null;
  return state.metrics.find(m => m.key === key)
    || (state.metricNames || []).find(m => m.key === key)
    || sensorMeta.get(key)
    || (key.startsWith('hw:') ? { key, name: 'System sensor (not reading)', shortName: 'Sensor', unit: '' } : null);
}

function chartMetrics() {
  if (!state) return [];
  return (state.graphs || []).map(metaFor).filter(Boolean).filter(m => history.some(h => h.values[m.key] != null));
}

function renderCharts(force) {
  if (!state || !$('#page-monitor').classList.contains('active')) return;
  const box = $('#charts');
  const ms = chartMetrics();
  const keys = ms.map(m => m.key).join(',');
  if (force || box.dataset.keys !== keys) {
    box.dataset.keys = keys;
    box.innerHTML = '';
    chartCards.clear();
    if (ms.length === 0) {
      box.innerHTML = '<div class="charts-empty">No graphs yet. Waiting for readings, or pick some on the Sensors page.</div>';
      return;
    }
    ms.forEach(m => {
      const card = document.createElement('div');
      card.className = 'chart-card';
      card.innerHTML = `<div class="chart-top"><span class="chart-name">${escapeHtml(m.name)}</span><span class="chart-now"><span class="n">–</span><i>${escapeHtml(m.unit)}</i></span></div>
        <canvas></canvas><div class="chart-stats"></div>`;
      const entry = { m, card, canvas: card.querySelector('canvas'), now: card.querySelector('.n'), stats: card.querySelector('.chart-stats'), hover: -1 };
      entry.canvas.addEventListener('mousemove', e => {
        const r = entry.canvas.getBoundingClientRect();
        entry.hover = Math.round((e.clientX - r.left) / r.width * (HISTORY_MAX - 1));
        drawChart(entry);
      });
      entry.canvas.addEventListener('mouseleave', () => { entry.hover = -1; drawChart(entry); });
      chartCards.set(m.key, entry);
      box.appendChild(card);
    });
  }
  chartCards.forEach(drawChart);
}

function decimalsFor(key) {
  if (key === 'frametime') return 1;
  const m = sensorMeta.get(key);
  return m && m.decimals != null ? m.decimals : 0;
}

function drawChart(entry) {
  const { m, canvas } = entry;
  const dpr = window.devicePixelRatio || 1;
  const w = canvas.clientWidth, h = canvas.clientHeight;
  if (!w || !h) return;
  if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
    canvas.width = Math.round(w * dpr);
    canvas.height = Math.round(h * dpr);
  }
  const ctx = canvas.getContext('2d');
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, w, h);

  const vals = history.map(x => x.values[m.key]);
  const present = vals.filter(v => v != null);
  const css = getComputedStyle(document.documentElement);
  const accent = css.getPropertyValue('--accent').trim() || '#ff8c1a';
  const grid = css.getPropertyValue('--chart-grid').trim();
  const fill = css.getPropertyValue('--chart-fill').trim();

  ctx.strokeStyle = grid;
  ctx.lineWidth = 1;
  for (let i = 1; i < 4; i++) {
    const y = Math.round(h * i / 4) + .5;
    ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(w, y); ctx.stroke();
  }

  const d = decimalsFor(m.key);
  if (present.length === 0) { setText(entry.now, '–'); setHtml(entry.stats, ''); return; }
  const max = m.unit === '%' ? 100 : Math.max(...present) * 1.15 || 1;
  const offset = HISTORY_MAX - vals.length; // newest sample sits at the right edge
  const X = i => (offset + i) / (HISTORY_MAX - 1) * w;
  const Y = v => h - 2 - clamp(v / max, 0, 1) * (h - 4);

  ctx.beginPath();
  let started = false, firstX = 0, lastX = 0;
  vals.forEach((v, i) => {
    if (v == null) return;
    const x = X(i), y = Y(v);
    if (!started) { ctx.moveTo(x, y); firstX = x; started = true; } else ctx.lineTo(x, y);
    lastX = x;
  });
  ctx.strokeStyle = accent;
  ctx.lineWidth = 1.6;
  ctx.lineJoin = 'round';
  ctx.stroke();
  ctx.lineTo(lastX, h); ctx.lineTo(firstX, h); ctx.closePath();
  ctx.fillStyle = fill;
  ctx.fill();

  let shown = present[present.length - 1];
  const hi = entry.hover - offset;
  if (entry.hover >= 0 && hi >= 0 && hi < vals.length && vals[hi] != null) {
    shown = vals[hi];
    const x = X(hi);
    ctx.strokeStyle = 'rgba(255,255,255,.5)';
    ctx.lineWidth = 1;
    ctx.beginPath(); ctx.moveTo(x + .5, 0); ctx.lineTo(x + .5, h); ctx.stroke();
    ctx.fillStyle = '#fff';
    ctx.beginPath(); ctx.arc(x, Y(vals[hi]), 3, 0, Math.PI * 2); ctx.fill();
  }
  setText(entry.now, fmt(shown, d));
  const avg = present.reduce((a, b) => a + b, 0) / present.length;
  setHtml(entry.stats, `<span>Min <b>${fmt(Math.min(...present), d)}</b></span><span>Avg <b>${fmt(avg, d)}</b></span><span>Max <b>${fmt(Math.max(...present), d)}</b></span>`);
}

window.addEventListener('resize', () => renderCharts(false));

// ---------- Overlay ----------

function osd() { return JSON.parse(JSON.stringify(state.osd)); }
function sendOsd(o) { send({ type: 'osd', value: o }); }

$('#osdToggle').addEventListener('change', e => { const o = osd(); o.enabled = e.target.checked; sendOsd(o); });
$$('#osdCorner button').forEach(b => b.addEventListener('click', () => { const o = osd(); o.corner = b.dataset.corner; sendOsd(o); }));
$('#captureRetry').addEventListener('click', () => send({ type: 'restartFrameCapture' }));

const OSD_SLIDERS = [
  { el: $('#osdOffset'), val: $('#osdOffsetVal'), get: o => o.offsetX, set: (o, v) => { o.offsetX = o.offsetY = v; }, text: v => v + ' px' },
  { el: $('#osdScale'), val: $('#osdScaleVal'), get: o => Math.round(o.scale * 100), set: (o, v) => { o.scale = v / 100; }, text: v => v + '%' },
  { el: $('#osdOpacity'), val: $('#osdOpacityVal'), get: o => Math.round(o.opacity * 100), set: (o, v) => { o.opacity = v / 100; }, text: v => v + '%' }
];
OSD_SLIDERS.forEach(s => {
  trackDrag(s.el);
  s.el.addEventListener('input', () => {
    setFill(s.el);
    s.val.textContent = s.text(s.el.value);
    const o = osd(); s.set(o, Number(s.el.value)); renderPreview(o);
  });
  s.el.addEventListener('change', () => { const o = osd(); s.set(o, Number(s.el.value)); sendOsd(o); });
});

SWATCHES.forEach(c => {
  const b = document.createElement('button');
  b.className = 'swatch' + (c === 'auto' ? ' auto' : '');
  if (c !== 'auto') b.style.background = c;
  b.dataset.color = c;
  b.title = c === 'auto' ? 'Match the GPU brand' : c;
  b.addEventListener('click', () => { const o = osd(); o.accent = c; sendOsd(o); });
  $('#osdSwatches').appendChild(b);
});

[['#osdGraph', 'graph'], ['#osdOnlyGames', 'onlyInGames'], ['#osdHideCapture', 'hideFromCapture'], ['#osdCompatible', 'compatibleWindow']].forEach(([sel, key]) => {
  $(sel).addEventListener('change', e => { const o = osd(); o[key] = e.target.checked; sendOsd(o); });
});
$('#osdExclude').addEventListener('change', e => {
  const o = osd();
  o.exclude = e.target.value.split(',').map(s => s.trim()).filter(Boolean);
  sendOsd(o);
});

function renderOsdItems() {
  const o = state.osd;
  const list = $('#osdItems');
  list.innerHTML = '';
  const order = [...o.items.filter(k => metaFor(k)), ...state.metrics.map(m => m.key).filter(k => !o.items.includes(k))];
  order.forEach(key => {
    const m = metaFor(key);
    const on = o.items.includes(key);
    const idx = o.items.indexOf(key);
    const row = document.createElement('div');
    row.className = 'item' + (on ? '' : ' off');
    row.innerHTML = `<label class="check"><input type="checkbox" ${on ? 'checked' : ''}><span class="box"></span></label>
      <span class="name">${escapeHtml(m.name)}<small>${escapeHtml(m.unit)}</small></span>
      <span class="order">
        <button title="Move up" ${!on || idx === 0 ? 'disabled' : ''} data-dir="-1"><svg viewBox="0 0 12 12"><path d="M3 7.5l3-3 3 3" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg></button>
        <button title="Move down" ${!on || idx === o.items.length - 1 ? 'disabled' : ''} data-dir="1"><svg viewBox="0 0 12 12"><path d="M3 4.5l3 3 3-3" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg></button>
      </span>`;
    row.querySelector('input').addEventListener('change', e => {
      const n = osd();
      n.items = e.target.checked ? [...n.items, key] : n.items.filter(k => k !== key);
      sendOsd(n);
    });
    row.querySelectorAll('[data-dir]').forEach(b => b.addEventListener('click', () => {
      const n = osd();
      const i = n.items.indexOf(key), j = i + Number(b.dataset.dir);
      if (i < 0 || j < 0 || j >= n.items.length) return;
      [n.items[i], n.items[j]] = [n.items[j], n.items[i]];
      sendOsd(n);
    }));
    list.appendChild(row);
  });
}

const PREVIEW_SAMPLE = { fps: 144, frametime: 6.9, low1: 118, gpuTemp: 63, gpuUsage: 97, coreClock: 2805, memClock: 11501, power: 301, powerPct: 94, fan: 54, vram: 9214, memLoad: 41, video: 0, cpu: 38, ram: 17830 };

function osdAccent(o) { return o.accent === 'auto' ? state.accent : o.accent; }

function renderPreview(override) {
  if (!state) return;
  const o = Object.assign({}, override || state.osd);
  o.accent = osdAccent(o);
  const box = $('#osdPreview');
  const rows = o.items.filter(k => metaFor(k)).map(k => {
    const m = metaFor(k);
    let v = metricValue(k);
    if (v == null) v = PREVIEW_SAMPLE[k];
    return `<tr><td class="l" style="color:${o.accent}">${escapeHtml(m.shortName)}</td><td class="v">${fmt(v, decimalsFor(k))}</td><td class="u">${escapeHtml(m.unit)}</td></tr>`;
  }).join('');
  let graph = '';
  if (o.graph) {
    const pts = [];
    for (let i = 0; i < 60; i++) pts.push(`${(i / 59 * 150).toFixed(1)},${(20 - Math.sin(i / 3) * 2 - (i % 17 === 0 ? 10 : 0)).toFixed(1)}`);
    graph = `<div class="g-label">Frame time</div><svg viewBox="0 0 150 28"><polyline points="${pts.join(' ')}" fill="none" stroke="${o.accent}" stroke-width="1.3"/></svg>`;
  }
  setHtml(box, rows ? `<table>${rows}</table>${graph}` : '<span class="u">Nothing selected</span>');
  const look = [o.opacity, o.scale, o.offsetX, o.mode, o.corner].join('|');
  if (box._look === look) return;
  box._look = look;
  box.style.background = `rgba(22,22,22,${o.opacity})`;
  box.style.borderColor = `rgba(255,255,255,${o.opacity / 4})`;

  // The stage is a small picture of the screen, so distances and size are shown smaller.
  const stage = $('#previewStage');
  const k = 0.45;
  const sc = o.scale * 0.72;
  const off = o.offsetX * k;
  box.style.left = box.style.right = box.style.top = box.style.bottom = '';
  const floating = o.mode === 'floating';
  const right = !floating && (o.corner === 'tr' || o.corner === 'br'), bottom = !floating && (o.corner === 'bl' || o.corner === 'br');
  box.style.transformOrigin = (bottom ? 'bottom ' : 'top ') + (right ? 'right' : 'left');
  box.style.transform = `scale(${sc})`;
  box.style[right ? 'right' : 'left'] = (floating ? 24 : off) + 'px';
  box.style[bottom ? 'bottom' : 'top'] = (floating ? 24 : off) + 'px';
  stage.title = floating
    ? 'Preview: the real overlay is a window you can drag to any monitor'
    : 'Preview: the real overlay appears in the same corner of your main display';
}

$$('#osdMode button').forEach(b => b.addEventListener('click', () => { const o = osd(); o.mode = b.dataset.mode; sendOsd(o); }));
$('#osdLocked').addEventListener('change', e => { const o = osd(); o.locked = e.target.checked; sendOsd(o); });
$('#osdTrack').addEventListener('change', e => { const o = osd(); o.track = e.target.value; sendOsd(o); });

function renderTrackOptions() {
  if (!state || document.activeElement === $('#osdTrack')) return;
  const o = state.osd;
  const apps = new Set((lastSample && lastSample.apps) || []);
  if (o.track) apps.add(o.track);
  const opts = ['<option value="">Automatic: the game in front</option>']
    .concat([...apps].sort().map(a => `<option value="${escapeHtml(a)}">${escapeHtml(a)}${(lastSample && (lastSample.apps || []).includes(a)) ? '' : ' (not running)'}</option>`));
  const html = opts.join('');
  if ($('#osdTrack').dataset.html !== html) { $('#osdTrack').innerHTML = html; $('#osdTrack').dataset.html = html; }
  $('#osdTrack').value = o.track || '';
}

function renderOsd() {
  const o = state.osd;
  $('#osdToggle').checked = o.enabled;
  $$('#osdMode button').forEach(b => b.setAttribute('aria-checked', String(b.dataset.mode === o.mode)));
  const floating = o.mode === 'floating';
  $('#osdModeHint').textContent = floating
    ? (o.locked ? 'Locked in place. Clicks go through it. Turn off "Lock window position" to move it.' : 'Drag the overlay to any monitor. It never takes focus from your game.')
    : 'Sits in a corner of your main display, over the game. Clicks go straight through it.';
  $('#osdCorner').hidden = floating;
  $('#osdOffset').closest('.inline-slider').hidden = floating;
  $('#osdLockRow').hidden = !floating;
  $('#osdLocked').checked = !!o.locked;
  renderTrackOptions();
  $$('#osdCorner button').forEach(b => b.setAttribute('aria-checked', String(b.dataset.corner === o.corner)));
  OSD_SLIDERS.forEach(s => {
    if (dragging.has(s.el)) return;
    s.el.value = s.get(o);
    s.val.textContent = s.text(s.el.value);
    setFill(s.el);
  });
  $$('.swatch').forEach(b => b.classList.toggle('active', b.dataset.color.toLowerCase() === o.accent.toLowerCase()));
  $('#osdGraph').checked = o.graph;
  $('#osdOnlyGames').checked = o.onlyInGames;
  $('#osdHideCapture').checked = o.hideFromCapture;
  $('#osdCompatible').checked = !!o.compatibleWindow;
  if (document.activeElement !== $('#osdExclude')) $('#osdExclude').value = o.exclude.join(', ');
  const hk = state.hotkeys.osd;
  $('#osdHotkeyText').textContent = hk && hk.key ? hk.text : 'a hotkey (set one in Settings)';

  const cap = state.frameCapture;
  $('#captureBar').hidden = !cap.error;
  $('#captureText').textContent = cap.error ? cap.error + ' Frame rate, frame time and 1% low will show "–" until then.' : '';
  renderOsdItems();
  renderOsdStatus();
  renderPreview();
}

function renderOsdStatus() {
  if (!state) return;
  const o = state.osd, game = lastSample && lastSample.game;
  const pill = $('#osdPill');
  let text, title, kind = '';
  if (!o.enabled) { text = 'Off'; title = 'On-screen display is off'; }
  else if (o.items.length === 0) { text = 'Nothing to show'; kind = 'is-wait'; title = 'Pick at least one item below'; }
  else if (o.onlyInGames && !game) { text = 'Waiting for a game'; kind = 'is-wait'; title = 'Shows as soon as a game is in front'; }
  else { text = 'Showing'; kind = 'is-on'; title = game ? `Showing over ${game.name}` : 'Showing on your main display'; }
  // toggle() with the state a class already has changes nothing, so an unchanged pill isn't restyled.
  ['is-on', 'is-wait', 'is-error'].forEach(c => pill.classList.toggle(c, c === kind));
  setText($('#osdPillText'), text);
  setText($('#osdTitle'), title);
  setText($('#osdGame'), game ? `${game.name} · ${fmt(game.fps)} FPS` : 'No game detected');
}

// ---------- Settings ----------

$('#setStartup').addEventListener('change', e => send({ type: 'startWithWindows', value: e.target.checked }));
$('#setMinimized').addEventListener('change', e => send({ type: 'startMinimized', value: e.target.checked }));
$('#setTray').addEventListener('change', e => send({ type: 'closeToTray', value: e.target.checked }));
$('#startupProfile').addEventListener('change', e => send({ type: 'startupProfile', value: Number(e.target.value) }));
$('#dockStartupProfile').addEventListener('change', e => {
  send({ type: 'startupProfile', value: Number(e.target.value) });
  const v = Number(e.target.value);
  toast(v ? `Profile ${v} will load at startup, on its own` : 'Your last applied settings will load at startup', 'ok');
});
const poll = $('#pollRange');
trackDrag(poll);
poll.addEventListener('input', () => { setFill(poll); $('#pollVal').textContent = poll.value + ' ms'; });
poll.addEventListener('change', () => send({ type: 'pollMs', value: Number(poll.value) }));

function renderHotkeys() {
  const list = $('#hotkeyList');
  list.innerHTML = '';
  Object.keys(HOTKEY_NAMES).forEach(id => {
    if (id === 'perfRecord' && !state.perfEnabled) return;
    const hk = state.hotkeys[id] || { key: 0, text: '' };
    const failed = state.hotkeyFailures.includes(id);
    const row = document.createElement('div');
    row.className = 'setting';
    row.innerHTML = `<div class="row-text"><span>${HOTKEY_NAMES[id]}</span>${failed ? '<small class="hint" style="color:var(--danger)">Another app already uses this combination.</small>' : ''}</div>
      <button class="hotkey-btn${hk.key ? '' : ' empty'}${failed ? ' failed' : ''}" data-id="${id}">${hk.key ? escapeHtml(hk.text) : 'Not set'}</button>`;
    const btn = row.querySelector('button');
    if (listeningHotkey === id) { btn.classList.add('listening'); btn.textContent = 'Press keys…'; }
    btn.addEventListener('click', () => {
      listeningHotkey = listeningHotkey === id ? null : id;
      renderHotkeys();
    });
    list.appendChild(row);
  });
}

function keyName(e) {
  if (e.code.startsWith('Key')) return e.code.slice(3);
  if (e.code.startsWith('Digit')) return e.code.slice(5);
  if (e.code.startsWith('Numpad')) return 'Num ' + e.code.slice(6);
  if (/^F\d{1,2}$/.test(e.key)) return e.key;
  return e.key.length === 1 ? e.key.toUpperCase() : e.key;
}

document.addEventListener('keydown', e => {
  if (!listeningHotkey) return;
  e.preventDefault();
  e.stopPropagation();
  if (['Control', 'Alt', 'Shift', 'Meta', 'AltGraph'].includes(e.key)) return;
  const id = listeningHotkey;
  listeningHotkey = null;
  if (e.key === 'Escape') { send({ type: 'hotkey', id, mods: 0, key: 0, text: '' }); return; }
  const mods = (e.altKey ? 1 : 0) | (e.ctrlKey ? 2 : 0) | (e.shiftKey ? 4 : 0) | (e.metaKey ? 8 : 0);
  const isF = e.keyCode >= 112 && e.keyCode <= 135;
  if (!mods && !isF) {
    toast('Use Ctrl, Alt or Shift with the key (F-keys work on their own).', 'error');
    renderHotkeys();
    return;
  }
  const text = [e.ctrlKey && 'Ctrl', e.altKey && 'Alt', e.shiftKey && 'Shift', e.metaKey && 'Win', keyName(e)].filter(Boolean).join(' + ');
  send({ type: 'hotkey', id, mods, key: e.keyCode, text });
}, true);

$('#setCrashGuard').addEventListener('change', e => send({ type: 'crashGuard', value: e.target.checked }));
$('#setResume').addEventListener('change', e => send({ type: 'reapplyOnResume', value: e.target.checked }));
$('#setSync').addEventListener('change', e => send({ type: 'syncSimilar', value: e.target.checked }));
const delay = $('#delayRange');
trackDrag(delay);
delay.addEventListener('input', () => { setFill(delay); $('#delayVal').textContent = delay.value + ' s'; });
delay.addEventListener('change', () => send({ type: 'startupDelay', value: Number(delay.value) }));

function renderSettings(s) {
  $('#setCrashGuard').checked = !!s.crashGuard;
  $('#setResume').checked = !!s.reapplyOnResume;
  $('#setSync').checked = !!s.syncSimilar;
  const vi = $('#verifyInterval');
  const iv = String(s.verifyIntervalSec == null ? 30 : s.verifyIntervalSec);
  if (![...vi.options].some(o => o.value === iv)) vi.insertAdjacentHTML('beforeend', `<option value="${iv}">Every ${iv} s</option>`);
  vi.value = iv;
  $('#setAutoReapply').checked = !!s.autoReapply;
  $('#syncRow').hidden = !s.similarCount;
  $('#syncHint').textContent = s.similarCount ? `${s.similarCount} other card${s.similarCount > 1 ? 's' : ''} identical to this one will get the same settings.` : '';
  if (!dragging.has(delay)) { delay.value = s.startupDelaySec; $('#delayVal').textContent = s.startupDelaySec + ' s'; setFill(delay); }
  $('#setStartup').checked = s.startWithWindows;
  $('#setMinimized').checked = s.startMinimized;
  $('#setTray').checked = s.closeToTray;
  $('#applyStartup').checked = s.applyAtStartup;

  const opts = '<option value="0">Last applied settings</option>' + s.profiles.map((p, i) =>
    `<option value="${i + 1}" ${p ? '' : 'disabled'}>Profile ${i + 1}${p ? (p.name ? ' · ' + escapeHtml(p.name) : '') : ' (empty)'}</option>`).join('');
  ['#startupProfile', '#dockStartupProfile'].forEach(id => {
    const sel = $(id);
    if (sel.dataset.opts !== opts) { sel.innerHTML = opts; sel.dataset.opts = opts; }
    sel.value = String(s.startupProfile);
  });
  $('#dockStartupProfile').disabled = !s.applyAtStartup;

  if (!dragging.has(poll)) { poll.value = s.pollMs; $('#pollVal').textContent = s.pollMs + ' ms'; setFill(poll); }


  $('#logToggle').checked = s.logEnabled;
  $('#logInfo').textContent = s.logEnabled && s.logFile
    ? 'Writing to ' + s.logFile
    : 'Saves every reading to a CSV file in ' + s.logFolder;

  renderHotkeys();
  $('#navVersion').textContent = s.version ? 'v' + s.version : '';
  $('#aboutVersion').textContent = `GPU Clocksmith version ${s.version || ''}` + (s.admin ? '' : ' · not running as administrator: changes and frame rates are unavailable');
}

// ---------- GPU switcher (bottom left) ----------

const VENDOR_NAMES = { nvidia: 'NVIDIA', amd: 'AMD', intel: 'Intel', other: 'GPU' };
const VENDOR_CHIP = { nvidia: 'NV', amd: 'AMD', intel: 'INTEL', other: 'GPU' };

function gpuSubtitle(g) {
  const kind = g.integrated ? 'Integrated' : 'Discrete';
  const mem = g.vramMb ? (g.vramMb >= 1024 ? ` · ${Math.round(g.vramMb / 1024)} GB` : ` · ${Math.round(g.vramMb)} MB`) : '';
  return `${VENDOR_NAMES[g.vendor] || 'GPU'} · ${kind}${mem}` + (g.tunable ? '' : ' · monitor only');
}

function shortName(name) {
  return String(name || '').replace(/^(NVIDIA|AMD|Intel\(R\))\s+/i, '').replace(/\(TM\)|\(R\)/gi, '');
}

function renderGpuSwitch(s) {
  const cur = s.gpus.find(g => g.key === s.gpu.key);
  const chip = $('#gpuCurVendor');
  chip.className = 'vendor-chip ' + (cur ? cur.vendor : 'other');
  chip.textContent = cur ? VENDOR_CHIP[cur.vendor] || 'GPU' : '–';
  $('#gpuCurName').textContent = cur ? shortName(cur.name) : 'No GPU';
  $('#gpuCurSub').textContent = cur ? (s.gpus.length > 1 ? `GPU ${s.gpus.indexOf(cur) + 1} of ${s.gpus.length} · ` : '') + (cur.integrated ? 'Integrated' : 'Discrete') : '';
  $('#gpuCurrent').title = s.gpus.length > 1 ? 'Switch GPU' : (cur ? cur.name : 'No GPU');

  const menu = $('#gpuMenu');
  menu.innerHTML = `<div class="gpu-menu-title">Graphics</div>` + s.gpus.map((g, i) => `
    <button class="gpu-opt" role="option" aria-selected="${g.key === s.gpu.key}" data-key="${escapeHtml(g.key)}">
      <span class="vendor-chip ${g.vendor}">${VENDOR_CHIP[g.vendor] || 'GPU'}</span>
      <span class="gpu-cur-text"><span class="gpu-cur-name">${i + 1}. ${escapeHtml(shortName(g.name))}</span><span class="gpu-cur-sub">${escapeHtml(gpuSubtitle(g))}</span></span>
      <svg class="tick" viewBox="0 0 16 16"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/></svg>
    </button>`).join('') +
    `<div class="gpu-menu-foot">${state.hotkeys.nextGpu && state.hotkeys.nextGpu.key ? 'Next GPU: ' + escapeHtml(state.hotkeys.nextGpu.text) : 'Set a "next GPU" hotkey in Settings'}</div>`;
  menu.querySelectorAll('.gpu-opt').forEach(b => b.addEventListener('click', () => {
    closeGpuMenu();
    if (b.dataset.key !== state.gpu.key) { syncNext = true; send({ type: 'gpu', key: b.dataset.key }); }
  }));
}

// ---------- Settings: graphics cards GPU Clocksmith uses ----------

function gpuUseNote(g) {
  const kind = g.tunable ? 'Tuning + monitoring' : 'Monitor only';
  return g.ignored ? `${kind} · hidden` : `${kind} · in the GPU switcher`;
}

function renderGpuList(s) {
  const list = $('#gpuList');
  const all = s.allGpus || [];
  $('#gpuListCard').hidden = all.length === 0;
  list.innerHTML = all.map(g => `
    <div class="setting gpu-use${g.ignored ? ' off' : ''}">
      <div class="gpu-use-name">
        <span class="vendor-chip ${g.vendor}">${VENDOR_CHIP[g.vendor] || 'GPU'}</span>
        <div class="row-text"><span>${escapeHtml(shortName(g.name))}</span><small class="hint">${escapeHtml(gpuSubtitle(Object.assign({}, g, { tunable: true })))} · ${escapeHtml(gpuUseNote(g))}</small></div>
      </div>
      <label class="switch" title="${g.ignored ? 'Show this card in GPU Clocksmith' : 'Hide this card and leave it alone'}"><input type="checkbox" data-key="${escapeHtml(g.key)}" ${g.ignored ? '' : 'checked'} aria-label="Show ${escapeHtml(g.name)}"><span class="track"><span class="thumb"></span></span></label>
    </div>`).join('');
  list.querySelectorAll('input[data-key]').forEach(i => i.addEventListener('change', () =>
    send({ type: 'ignoreGpu', key: i.dataset.key, value: !i.checked })));
}

function openGpuMenu() {
  if (!state || state.gpus.length === 0) return;
  $('#gpuMenu').hidden = false;
  $('#gpuCurrent').setAttribute('aria-expanded', 'true');
  const sel = $('#gpuMenu .gpu-opt[aria-selected="true"]') || $('#gpuMenu .gpu-opt');
  if (sel) sel.focus();
}
function closeGpuMenu() {
  $('#gpuMenu').hidden = true;
  $('#gpuCurrent').setAttribute('aria-expanded', 'false');
}
$('#gpuCurrent').addEventListener('click', e => {
  e.stopPropagation();
  if ($('#gpuMenu').hidden) openGpuMenu(); else closeGpuMenu();
});
document.addEventListener('click', e => { if (!e.target.closest('.gpu-switch')) closeGpuMenu(); });
$('#gpuMenu').addEventListener('keydown', e => {
  const opts = $$('#gpuMenu .gpu-opt');
  const i = opts.indexOf(document.activeElement);
  if (e.key === 'ArrowDown') { e.preventDefault(); (opts[i + 1] || opts[0]).focus(); }
  else if (e.key === 'ArrowUp') { e.preventDefault(); (opts[i - 1] || opts[opts.length - 1]).focus(); }
  else if (e.key === 'Escape') { closeGpuMenu(); $('#gpuCurrent').focus(); }
});

// ---------- Modals ----------

function openModal(id) {
  $$('.modal').forEach(m => { m.hidden = m.id !== id; });
}
function closeModal(id) {
  $('#' + id).hidden = true;
  if (id === 'importModal') send({ type: 'abImportCancel' });
}
$$('.modal [data-close]').forEach(b => b.addEventListener('click', () => closeModal(b.closest('.modal').id)));
$$('.modal').forEach(m => m.addEventListener('pointerdown', e => { if (e.target === m) closeModal(m.id); }));

// ---------- Clock curve editor ----------
// The resulting clock for every point of the card's stock curve:
//   clock = stock + offset, never above the maximum and never below the hold-at-least clock.
// Offset and the max/min clocks are what NVIDIA's public interface can set; raising the curve and
// capping it is the classic undervolt (the cap is reached at a lower voltage).

const VF = { w: 760, h: 340, l: 56, r: 20, t: 16, b: 34 };
let vfDrag = null; // 'offset' | 'cap' | 'floor'

function vfRange() {
  const l = state.limits;
  const lo = Math.max(0, Math.floor((l.clockMin || 210) / 100) * 100);
  const hi = Math.ceil(((l.clockMax || 3000) + Math.max(0, l.coreMax || 0)) / 100) * 100;
  return { lo, hi, stockLo: l.clockMin || 210, stockHi: l.clockMax || 3000 };
}

function openCurve() {
  if (!state || !state.gpu.tunable || !pending) return;
  openModal('curveModal');
  vfTab = ppReady() || (state.vf && state.vf.status !== 'unavailable') ? 'points' : 'simple';
  renderVfTabs();
}
$('#openCurve').addEventListener('click', openCurve);
$('#boostLockBtn').addEventListener('click', e => {
  e.stopPropagation();
  if (!state) return;
  if (state.clockLock != null) { send({ type: 'boostLock' }); return; } // release
  const pop = $('#boostPop');
  if (!pop.hidden) { pop.hidden = true; return; }
  const peak = state.boostPeak || (state.limits && state.limits.boostClock) || 2500;
  $('#boostMhz').value = peak;
  $('#boostMhz').min = state.limits ? state.limits.clockMin : 210;
  $('#boostMhz').max = state.limits ? Math.max(state.limits.clockMax, peak) : 4000;
  const viaPoint = state.vf && state.vf.status === 'ready' && state.vf.canLock;
  $('#boostHint').textContent = `Peak with your applied settings: ${peak} MHz` + (state.applied.tune.maxClock ? ` (capped at ${state.applied.tune.maxClock} MHz)` : '') + '. '
    + (viaPoint ? 'GPU Clocksmith holds the lowest curve point that reaches this clock, so the card stays at that voltage and clock (like Afterburner\'s L key). Power and temperature limits can still pull it down.'
                : 'Uses the driver\'s clock lock. Power and temperature limits can still pull it down.');
  pop.hidden = false;
  $('#boostMhz').focus();
});
$('#boostPop').addEventListener('click', e => e.stopPropagation());
document.addEventListener('click', () => { $('#boostPop').hidden = true; });
$('#boostCancel').addEventListener('click', () => { $('#boostPop').hidden = true; });
$('#boostGo').addEventListener('click', () => {
  const v = Math.round(Number($('#boostMhz').value));
  if (!v) return;
  $('#boostPop').hidden = true;
  send({ type: 'boostLock', mhz: v });
});
$('#boostMhz').addEventListener('keydown', e => { if (e.key === 'Enter') $('#boostGo').click(); if (e.key === 'Escape') $('#boostPop').hidden = true; });

document.addEventListener('keydown', e => {
  if (listeningHotkey) return;
  if ((e.ctrlKey || e.metaKey) && !e.altKey && e.key.toLowerCase() === 'f') { e.preventDefault(); openCurve(); }
  else if (e.key === 'Escape') {
    const open = $$('.modal').find(m => !m.hidden);
    if (open) closeModal(open.id);
  }
});

function tunedClock(x) {
  let y = x + pending.core;
  if (pending.maxClock) y = Math.min(y, pending.maxClock);
  if (pending.minClock) y = Math.max(y, pending.minClock);
  return y;
}

function renderVf() {
  if (!state || !state.limits || !pending) return;
  const l = state.limits, R = vfRange();
  const svg = $('#vfSvg');
  svg.classList.toggle('no-lock', !l.canLock);
  svg.innerHTML = '';
  const X = v => VF.l + (v - R.stockLo) / (R.stockHi - R.stockLo) * (VF.w - VF.l - VF.r);
  const Y = v => VF.t + (1 - (v - R.lo) / (R.hi - R.lo)) * (VF.h - VF.t - VF.b);

  const stepY = (R.hi - R.lo) > 2000 ? 500 : 250;
  for (let v = Math.ceil(R.lo / stepY) * stepY; v <= R.hi; v += stepY) {
    svgEl('line', { class: 'grid-line', x1: VF.l, x2: VF.w - VF.r, y1: Y(v), y2: Y(v) }, svg);
    svgEl('text', { class: 'axis-label', x: VF.l - 8, y: Y(v) + 4, 'text-anchor': 'end' }, svg).textContent = v;
  }
  const stepX = (R.stockHi - R.stockLo) > 2000 ? 500 : 250;
  for (let v = Math.ceil(R.stockLo / stepX) * stepX; v <= R.stockHi; v += stepX) {
    svgEl('line', { class: 'grid-line', x1: X(v), x2: X(v), y1: VF.t, y2: VF.h - VF.b }, svg);
    svgEl('text', { class: 'axis-label', x: X(v), y: VF.h - 12, 'text-anchor': 'middle' }, svg).textContent = v;
  }
  svgEl('text', { class: 'legend', x: VF.w - VF.r, y: VF.h - 0, 'text-anchor': 'end' }, svg).textContent = 'Stock clock at each voltage step (MHz) →';
  svgEl('text', { class: 'legend', x: VF.l, y: VF.t - 4 }, svg).textContent = 'Clock after tuning (MHz)';

  // Stock (dashed) and tuned curves.
  svgEl('line', { class: 'stock', x1: X(R.stockLo), y1: Y(R.stockLo), x2: X(R.stockHi), y2: Y(R.stockHi) }, svg);
  const pts = [];
  const N = 120;
  for (let i = 0; i <= N; i++) {
    const x = R.stockLo + (R.stockHi - R.stockLo) * i / N;
    pts.push([X(x), Y(clamp(tunedClock(x), R.lo, R.hi))]);
  }
  const d = pts.map((p, i) => (i ? 'L' : 'M') + p[0].toFixed(1) + ' ' + p[1].toFixed(1)).join(' ');
  svgEl('path', { class: 'area', d: d + ` L${X(R.stockHi)} ${Y(R.lo)} L${X(R.stockLo)} ${Y(R.lo)} Z` }, svg);
  svgEl('path', { class: 'line', d }, svg);
  svgEl('path', { class: 'hit', d, 'data-drag': 'offset' }, svg);

  // Live core clock.
  const now = metricValue('coreClock');
  if (now != null) {
    svgEl('line', { class: 'now-line', x1: VF.l, x2: VF.w - VF.r, y1: Y(clamp(now, R.lo, R.hi)), y2: Y(clamp(now, R.lo, R.hi)) }, svg);
    svgEl('text', { class: 'now-label', x: VF.l + 6, y: Y(clamp(now, R.lo, R.hi)) - 6 }, svg).textContent = `Now ${fmt(now)} MHz`;
  }


  if (l.canLock) {
    const capV = pending.maxClock || Math.min(R.hi, R.stockHi + pending.core);
    svgEl('line', { class: 'cap-line', x1: VF.l, x2: VF.w - VF.r, y1: Y(capV), y2: Y(capV), 'data-drag': 'cap', style: pending.maxClock ? '' : 'opacity:.25' }, svg);
    svgEl('line', { class: 'hit', x1: VF.l, x2: VF.w - VF.r, y1: Y(capV), y2: Y(capV), 'data-drag': 'cap' }, svg);
    const cg = svgEl('rect', { class: 'grip cap-grip' + (vfDrag === 'cap' ? ' drag' : ''), x: VF.w - VF.r - 22, y: Y(capV) - 6, width: 22, height: 12, rx: 4, 'data-drag': 'cap' }, svg);
    cg.appendChild(document.createElementNS(SVGNS, 'title')).textContent = 'Drag to set the maximum clock';
    if (pending.minClock) {
      svgEl('line', { class: 'cap-line', x1: VF.l, x2: VF.w - VF.r, y1: Y(pending.minClock), y2: Y(pending.minClock) }, svg);
      svgEl('line', { class: 'hit', x1: VF.l, x2: VF.w - VF.r, y1: Y(pending.minClock), y2: Y(pending.minClock), 'data-drag': 'floor' }, svg);
      svgEl('rect', { class: 'grip cap-grip' + (vfDrag === 'floor' ? ' drag' : ''), x: VF.l, y: Y(pending.minClock) - 6, width: 22, height: 12, rx: 4, 'data-drag': 'floor' }, svg);
    }
  }

  // Offset grip: on the sloped part of the curve (below any cap), drawn last so it is always on top.
  let gx = l.boostClock && l.boostClock < R.stockHi ? l.boostClock : (R.stockLo + R.stockHi) / 2;
  if (pending.maxClock) gx = Math.min(gx, pending.maxClock - pending.core - 200);
  if (pending.minClock) gx = Math.max(gx, pending.minClock - pending.core + 200);
  gx = clamp(gx, R.stockLo + 50, R.stockHi - 50);
  const og = svgEl('circle', { class: 'grip' + (vfDrag === 'offset' ? ' drag' : ''), cx: X(gx), cy: Y(clamp(tunedClock(gx), R.lo, R.hi)), r: 8, 'data-drag': 'offset' }, svg);
  og.appendChild(document.createElementNS(SVGNS, 'title')).textContent = 'Drag to shift the whole curve';

  // Inputs
  const off = $('#vfOffset');
  off.min = l.coreMin; off.max = l.coreMax;
  if (document.activeElement !== off) off.value = pending.core;
  $('#vfOffset').disabled = !l.canCore || curveActive();
  [['#vfCapOn', '#vfCap', 'maxClock'], ['#vfFloorOn', '#vfFloor', 'minClock']].forEach(([chk, num, key]) => {
    $(chk).checked = !!pending[key];
    $(chk).disabled = !l.canLock;
    const n = $(num);
    n.min = R.stockLo; n.max = R.hi;
    n.disabled = !l.canLock || !pending[key];
    if (document.activeElement !== n) n.value = pending[key] || (key === 'maxClock' ? Math.round(Math.min(R.hi, (l.boostClock || R.stockHi) + pending.core)) : R.stockLo);
  });
  $('#vfLockNote').hidden = !!l.canLock;
  $('#memRange').hidden = !l.canMemLock;
  [['#memCapOn', '#memCap', 'memMaxClock', l.memClockMax], ['#memFloorOn', '#memFloor', 'memMinClock', l.memClockMin]].forEach(([chk, num, key, def]) => {
    $(chk).checked = !!pending[key];
    const n = $(num);
    n.min = l.memClockMin; n.max = l.memClockMax;
    n.disabled = !pending[key];
    if (document.activeElement !== n) n.value = pending[key] || def;
  });
  $('#memRangeHint').textContent = `Locks the memory clock range (NVML), ${l.memClockMin}–${l.memClockMax} MHz on this card. Keeps memory from dropping in light loads, or caps it.`;
  $('.uv-helper').hidden = !l.canLock;

  // Plain-language result
  const top = Math.round(tunedClock(R.stockHi));
  let text = `At full boost the core reaches <b>${top} MHz</b>`;
  if (pending.maxClock && pending.core > 0 && pending.maxClock - pending.core >= R.stockLo) {
    text += `, using the voltage the card normally needs for <b>${pending.maxClock - pending.core} MHz</b>: an undervolt.`;
  } else if (pending.core) {
    text += ` (${signed(pending.core)} MHz on every step of the curve).`;
  } else {
    text += ' (stock curve).';
  }
  if (pending.minClock) text += ` It never drops below <b>${pending.minClock} MHz</b>, even at idle.`;
  $('#vfReadout').innerHTML = text;
  if (!$('#uvRun').value) {
    $('#uvRun').value = pending.maxClock || Math.round((l.boostClock || 2600) / 15) * 15;
    $('#uvAt').value = pending.maxClock ? pending.maxClock - pending.core : Math.round(((l.boostClock || 2600) - 150) / 15) * 15;
  }
}

function vfChanged() {
  renderVf();
  renderPending();
}

function vfFromEvent(e) {
  const R = vfRange();
  const svg = $('#vfSvg');
  const pt = svg.createSVGPoint();
  pt.x = e.clientX; pt.y = e.clientY;
  const p = pt.matrixTransform(svg.getScreenCTM().inverse());
  const x = R.stockLo + (p.x - VF.l) / (VF.w - VF.l - VF.r) * (R.stockHi - R.stockLo);
  const y = R.lo + (1 - (p.y - VF.t) / (VF.h - VF.t - VF.b)) * (R.hi - R.lo);
  return { x: clamp(x, R.stockLo, R.stockHi), y: clamp(y, R.lo, R.hi) };
}

const vfSvg = $('#vfSvg');
let vfStart = null;
vfSvg.addEventListener('pointerdown', e => {
  const kind = e.target.dataset && e.target.dataset.drag;
  if (!kind || !pending) return;
  vfDrag = kind;
  const p = vfFromEvent(e);
  vfStart = { y: p.y, core: pending.core, x: p.x };
  vfSvg.setPointerCapture(e.pointerId);
  if (kind === 'cap' && !pending.maxClock) pending.maxClock = Math.round(p.y / 15) * 15;
  vfChanged();
});
vfSvg.addEventListener('pointermove', e => {
  if (!vfDrag) return;
  const l = state.limits, R = vfRange();
  const p = vfFromEvent(e);
  const tip = $('#vfTip');
  const box = vfSvg.getBoundingClientRect();
  tip.hidden = false;
  tip.style.left = (e.clientX - box.left) + 'px';
  tip.style.top = (e.clientY - box.top) + 'px';
  if (vfDrag === 'offset') {
    pending.core = clamp(Math.round((vfStart.core + (p.y - vfStart.y)) / 5) * 5, l.coreMin, l.coreMax);
    tip.textContent = `Offset ${signed(pending.core)} MHz`;
  } else if (vfDrag === 'cap') {
    pending.maxClock = clamp(Math.round(p.y / 15) * 15, Math.max(R.stockLo, pending.minClock || 0), R.hi);
    tip.textContent = `Max ${pending.maxClock} MHz`;
  } else if (vfDrag === 'floor') {
    pending.minClock = clamp(Math.round(p.y / 15) * 15, R.stockLo, pending.maxClock || R.hi);
    tip.textContent = `At least ${pending.minClock} MHz`;
  }
  vfChanged();
});
function vfEnd() {
  if (!vfDrag) return;
  vfDrag = null;
  $('#vfTip').hidden = true;
  vfChanged();
}
vfSvg.addEventListener('pointerup', vfEnd);
vfSvg.addEventListener('pointercancel', vfEnd);

$('#vfOffset').addEventListener('change', e => {
  const l = state.limits;
  pending.core = clamp(Math.round(Number(e.target.value) || 0), l.coreMin, l.coreMax);
  vfChanged();
});
[['#vfCapOn', '#vfCap', 'maxClock'], ['#vfFloorOn', '#vfFloor', 'minClock']].forEach(([chk, num, key]) => {
  $(chk).addEventListener('change', e => {
    pending[key] = e.target.checked ? Math.round(Number($(num).value) || 0) : 0;
    vfChanged();
  });
  $(num).addEventListener('change', e => {
    if (!$(chk).checked) return;
    const R = vfRange();
    pending[key] = clamp(Math.round(Number(e.target.value) || 0), R.stockLo, R.hi);
    if (pending.maxClock && pending.minClock > pending.maxClock) pending.minClock = pending.maxClock;
    vfChanged();
  });
});
[['#memCapOn', '#memCap', 'memMaxClock'], ['#memFloorOn', '#memFloor', 'memMinClock']].forEach(([chk, num, key]) => {
  $(chk).addEventListener('change', e => {
    pending[key] = e.target.checked ? Math.round(Number($(num).value) || 0) : 0;
    vfChanged();
  });
  $(num).addEventListener('change', e => {
    if (!$(chk).checked || !state.limits) return;
    pending[key] = clamp(Math.round(Number(e.target.value) || 0), state.limits.memClockMin, state.limits.memClockMax);
    if (pending.memMaxClock && pending.memMinClock > pending.memMaxClock) pending.memMinClock = pending.memMaxClock;
    vfChanged();
  });
});

$('#uvSet').addEventListener('click', () => {
  const l = state.limits;
  const run = Math.round(Number($('#uvRun').value) || 0), at = Math.round(Number($('#uvAt').value) || 0);
  if (!run || !at) return;
  const off = run - at;
  if (off < l.coreMin || off > l.coreMax) {
    toast(`That needs a ${signed(off)} MHz offset; this card allows ${l.coreMin} to +${l.coreMax}.`, 'error');
    return;
  }
  pending.core = off;
  pending.maxClock = run;
  vfChanged();
});
$('#vfReset').addEventListener('click', () => {
  ppSnapshot();
  pending.core = 0; pending.maxClock = 0; pending.minClock = 0; pending.curve = null; pending.memMaxClock = 0; pending.memMinClock = 0;
  ppSel.clear();
  vfChanged();
  renderPP();
});

// ---------- MSI Afterburner import ----------

$('#importBtn').addEventListener('click', () => {
  $('#importSub').textContent = 'Looking for Afterburner…';
  $('#importBody').innerHTML = '';
  $('#importConfirm').disabled = true;
  openModal('importModal');
  send({ type: 'abImport' });
});
$('#importChoose').addEventListener('click', () => send({ type: 'abImportFile' }));
$('#importConfirm').addEventListener('click', () => {
  const now = $('#impApplyNow'), start = $('#impStartup');
  send({ type: 'abImportConfirm', applyNow: !!(now && now.checked), applyAtStartup: !!(start && start.checked) });
  syncNext = true;
  $('#importModal').hidden = true;
});

function renderImportMissing(reason) {
  $('#importSub').textContent = 'Afterburner profile not found';
  $('#importBody').innerHTML = `<div class="import-missing">${escapeHtml(reason)}</div>`;
  $('#importConfirm').disabled = true;
  if ($('#importModal').hidden) openModal('importModal');
}

function renderImportPreview(m) {
  $('#importSub').textContent = `For ${m.gpu}. Nothing changes until you press Import.`;
  const row = (label, st, emptyText) => `<div class="import-row${st ? '' : ' empty'}"><b>${label}</b><span>${st ? escapeHtml(profileSummary(st)) : emptyText}</span></div>`;
  let html = `<p class="import-file">${escapeHtml(m.file)}</p><div class="import-list">`;
  html += row('Startup', m.startup, 'Not set in Afterburner');
  m.profiles.forEach((p, i) => {
    const existing = state.profiles[i];
    html += row('Profile ' + (i + 1), p, existing ? 'Empty in Afterburner: your GPU Clocksmith profile stays' : 'Empty in Afterburner');
  });
  html += row('Fan curve', null, '');
  html += '</div>';
  if (m.fanCurve) {
    html = html.replace('<div class="import-row empty"><b>Fan curve</b><span></span></div>',
      `<div class="import-row"><b>Fan curve</b><span>${m.fanCurve.length} points: ${m.fanCurve.map(p => p.temp + '°→' + p.speed + '%').join(', ')}</span></div>`);
  } else {
    html = html.replace('<div class="import-row empty"><b>Fan curve</b><span></span></div>',
      '<div class="import-row empty"><b>Fan curve</b><span>Not found: your current curve is kept</span></div>');
  }
  if (m.notes && m.notes.length) html += `<ul class="import-notes">${m.notes.map(n => `<li>${escapeHtml(n)}</li>`).join('')}</ul>`;
  html += `<p class="hint">Numbers are copied exactly as Afterburner saved them. The first time a memory offset is applied, GPU Clocksmith checks it against NVIDIA's own P-state offset (the value Afterburner writes) and corrects its units if the driver counts differently.</p>`;
  if (m.startup) {
    html += `<div class="import-opts">
      <label class="check"><input type="checkbox" id="impApplyNow" checked><span class="box"></span>Apply Afterburner's startup settings now</label>
      <label class="check"><input type="checkbox" id="impStartup" checked><span class="box"></span>Apply them every time GPU Clocksmith starts</label>
    </div>`;
  }
  $('#importBody').innerHTML = html;
  $('#importConfirm').disabled = !!m.empty;
  if (m.empty) $('#importSub').textContent = 'This Afterburner file has no saved settings.';
  if ($('#importModal').hidden) openModal('importModal');
}



// ---------- Sensors page ----------

let sensorGroups = [];
let sensorKeysSig = '';

$('#hwToggle').addEventListener('change', e => send({ type: 'hardwareSensors', value: e.target.checked }));
$('#pawnBtn').addEventListener('click', () => send({ type: 'openPawnIo' }));
$('#sensorSearch').addEventListener('input', () => renderSensors(true));

function renderSensors(force) {
  const q = $('#sensorSearch').value.trim().toLowerCase();
  const box = $('#sensorGroups');
  const groups = sensorGroups.map(g => ({ name: g.name, items: g.items.filter(i => !q || i.name.toLowerCase().includes(q) || g.name.toLowerCase().includes(q)) }))
                             .filter(g => g.items.length);
  const sig = q + '|' + groups.map(g => g.name + ':' + g.items.map(i => i.key).join(',')).join(';');
  const total = sensorGroups.reduce((n, g) => n + g.items.length, 0);
  $('#sensorCount').textContent = total ? `${total} readings` : '';
  if (force || sig !== sensorKeysSig) {
    sensorKeysSig = sig;
    if (!groups.length) { box.innerHTML = '<div class="charts-empty">' + (total ? 'No sensors match your search.' : 'Waiting for the first readings…') + '</div>'; return; }
    const open = new Set($$('#sensorGroups details[open]').map(d => d.dataset.group));
    box.innerHTML = groups.map((g, gi) => `
      <details class="sensor-group" data-group="${escapeHtml(g.name)}" ${open.has(g.name) || q || gi < 3 ? 'open' : ''}>
        <summary>${escapeHtml(g.name)}<span class="hint">${g.items.length}</span></summary>
        <div class="sensor-row sensor-head"><span>Reading</span><span class="val">Now</span><span>Overlay</span><span>Graph</span><span>Add to tray</span></div>
        ${g.items.map(i => `
          <div class="sensor-row" data-key="${escapeHtml(i.key)}">
            <span>${escapeHtml(i.name)}</span>
            <span class="val"><b>–</b><i>${escapeHtml(i.unit)}</i></span>
            <label class="check"><input type="checkbox" data-kind="osd"><span class="box"></span>Show</label>
            <label class="check"><input type="checkbox" data-kind="graph"><span class="box"></span>Graph</label>
            <label class="check" title="Show this reading as its own icon in the notification area"><input type="checkbox" data-kind="tray"><span class="box"></span>Tray</label>
          </div>`).join('')}
      </details>`).join('');
    box.querySelectorAll('.sensor-row[data-key] input').forEach(inp => inp.addEventListener('change', e => {
      const key = e.target.closest('.sensor-row').dataset.key;
      if (e.target.dataset.kind === 'tray') {
        const keys = (state.trayItems || []).filter(k => k !== key);
        if (e.target.checked) keys.push(key);
        if (keys.length > 12) { e.target.checked = false; toast('Up to 12 readings can be in the tray', 'error'); return; }
        send({ type: 'trayItems', keys });
      } else if (e.target.dataset.kind === 'osd') {
        const o = osd();
        o.items = e.target.checked ? [...o.items.filter(k => k !== key), key] : o.items.filter(k => k !== key);
        sendOsd(o);
      } else {
        const keys = (state.graphs || []).filter(k => k !== key);
        if (e.target.checked) keys.push(key);
        send({ type: 'graphs', keys });
      }
    }));
  }
  // Values and ticks
  const items = new Map();
  sensorGroups.forEach(g => g.items.forEach(i => items.set(i.key, i)));
  box.querySelectorAll('.sensor-row[data-key]').forEach(row => {
    const i = items.get(row.dataset.key);
    if (!i) return;
    row.querySelector('.val b').textContent = fmt(i.value, i.decimals || 0);
    row.querySelector('[data-kind="osd"]').checked = state.osd.items.includes(i.key);
    row.querySelector('[data-kind="graph"]').checked = (state.graphs || []).includes(i.key);
    row.querySelector('[data-kind="tray"]').checked = (state.trayItems || []).includes(i.key);
  });
}

function renderSensorMessage(m) {
  sensorGroups = m.groups || [];
  sensorGroups.forEach(g => g.items.forEach(i => { if (i.key.startsWith('hw:')) sensorMeta.set(i.key, i); }));
  if (state && state.hardwareSensors) $('#hwStatus').textContent = sensorStatusText(m.status);
  renderSensors(false);
}

function sensorStatusText(status) {
  let t = status || '';
  if (state && state.legacySensorsRemoved > 0)
    t += ` ${state.legacySensorsRemoved} HWiNFO reading${state.legacySensorsRemoved > 1 ? 's were' : ' was'} removed from your overlay or graphs (system sensors replaced HWiNFO): tick the matching readings below.`;
  return t;
}

// ---------- Case fans ----------

let caseState = null;
let caseSig = '';
const cfTimers = new Map();
const CF = { w: 760, h: 230, l: 36, r: 24, t: 10, b: 24, tMin: 20, tMax: 100 };

$('#cfPawnBtn').addEventListener('click', () => send({ type: 'openPawnIo' }));
$$('#cfOverride button').forEach(b => b.addEventListener('click', () => send({ type: 'caseOverride', value: b.dataset.mode })));
$('#cfQuiet').addEventListener('input', e => { $('#cfQuietVal').textContent = e.target.value + ' %'; setFill(e.target); });
$('#cfQuiet').addEventListener('change', e => send({ type: 'caseQuiet', percent: Number(e.target.value) }));
$('#cfLimit').addEventListener('input', e => { $('#cfLimitVal').textContent = e.target.value + ' °C'; setFill(e.target); });
$('#cfLimit').addEventListener('change', e => send({ type: 'caseQuiet', limit: Number(e.target.value) }));

/** Sends a channel change after a short pause, so dragging a slider sends one message. */
function cfSend(id, change, wait = 0) {
  const ch = caseState && caseState.channels.find(c => c.id === id);
  if (ch) Object.assign(ch, change);
  clearTimeout(cfTimers.get(id));
  cfTimers.set(id, setTimeout(() => send(Object.assign({ type: 'caseFan', id }, change)), wait));
}

function cfSourceName(key) {
  if (key === 'cpu') return 'CPU temperature';
  if (key === 'gpu') return 'GPU temperature';
  if (key === 'max') return 'Hotter of CPU and GPU';
  const s = caseState && caseState.sources.find(x => x.key === key);
  return s ? `${s.name} (${s.group})` : 'Sensor not reading';
}

function renderCaseFans(force) {
  const cs = caseState;
  if (!cs) return;
  $('#cfPawn').hidden = !cs.available || !!cs.pawnIo;
  $('#cfOff').hidden = !!cs.available;
  $$('#cfOverride button').forEach(b => b.setAttribute('aria-checked', String(b.dataset.mode === cs.override)));
  if (document.activeElement !== $('#cfQuiet')) { $('#cfQuiet').value = cs.quietPercent; $('#cfQuietVal').textContent = cs.quietPercent + ' %'; setFill($('#cfQuiet')); }
  if (document.activeElement !== $('#cfLimit')) { $('#cfLimit').value = cs.quietLimit; $('#cfLimitVal').textContent = cs.quietLimit + ' °C'; setFill($('#cfLimit')); }
  $('#cfModeHint').textContent = cs.override === 'full' ? 'Every case fan runs at full speed.'
    : cs.override === 'quiet' ? (cs.quietSuspended ? `Quiet mode is paused: the CPU or GPU reached ${cs.quietLimit} °C, so each fan follows its own setting.` : `Every case fan runs at ${cs.quietPercent} %.`)
    : 'Each fan follows its own setting below.';
  $('#cfStatus').textContent = cs.status || '';

  const box = $('#cfChannels');
  const sig = cs.channels.map(c => c.id + ':' + c.mode + ':' + c.source).join('|') + '|' + cs.sources.length + '|' + cs.override;
  if (force || sig !== caseSig) {
    caseSig = sig;
    if (!cs.channels.length) {
      box.innerHTML = `<div class="charts-empty">${!cs.available ? 'System sensors are off.' : !cs.pawnIo ? 'No fan headers can be reached without the PawnIO driver.' : 'No controllable fan headers were found. Some boards only allow fan control in the BIOS.'}</div>`;
      return;
    }
    const opts = c => ['cpu', 'gpu', 'max'].concat(cs.sources.map(s => s.key)).concat(cs.sources.some(s => s.key === c.source) || ['cpu', 'gpu', 'max'].includes(c.source) ? [] : [c.source])
      .map(k => `<option value="${escapeHtml(k)}" ${k === c.source ? 'selected' : ''}>${escapeHtml(cfSourceName(k))}</option>`).join('');
    box.innerHTML = cs.channels.map(c => `
      <div class="card cf-card" data-id="${escapeHtml(c.id)}">
        <div class="card-head">
          <div class="row-text"><span class="card-title">${escapeHtml(c.name)}</span><small class="hint">${escapeHtml(c.device)}</small></div>
          <div class="cf-live"><b class="cf-pct">–</b><i>%</i><b class="cf-rpm">–</b><i>RPM</i></div>
        </div>
        <div class="segmented wide cf-mode" role="radiogroup" aria-label="Fan mode">
          <button role="radio" data-mode="auto" aria-checked="${c.mode === 'auto'}">Auto</button>
          <button role="radio" data-mode="fixed" aria-checked="${c.mode === 'fixed'}">Fixed</button>
          <button role="radio" data-mode="curve" aria-checked="${c.mode === 'curve'}">Curve</button>
        </div>
        <small class="hint cf-auto" ${c.mode === 'auto' ? '' : 'hidden'}>The motherboard's own fan control (as set in the BIOS).</small>
        <div class="setting tight cf-fixed" ${c.mode === 'fixed' ? '' : 'hidden'}>
          <div class="row-text"><span>Speed</span></div>
          <div class="inline-slider"><input type="range" class="slider cf-fixed-in" min="${Math.round(c.min)}" max="${Math.round(c.max)}" step="1" value="${c.fixed}"><span class="value cf-fixed-val">${c.fixed} %</span></div>
        </div>
        <div class="cf-curve" ${c.mode === 'curve' ? '' : 'hidden'}>
          <div class="setting tight">
            <div class="row-text"><span>Follows</span></div>
            <select class="cf-source">${opts(c)}</select>
          </div>
          <svg class="curve cf-svg" viewBox="0 0 ${CF.w} ${CF.h}"></svg>
          <div class="curve-foot">
            <div class="inline-slider"><span class="hint">Hysteresis</span><input type="range" class="slider cf-hyst" min="0" max="10" step="1" value="${c.hysteresis}"><span class="value cf-hyst-val">${c.hysteresis} °C</span></div>
            <div class="actions"><button class="ghost-btn small cf-default">Default curve</button></div>
          </div>
          <small class="hint">Drag points to set speed by temperature. Double-click empty space to add a point, double-click a point to remove it.</small>
        </div>
        <div class="cf-foot"><button class="ghost-btn small cf-all">Use this setting for every case fan</button></div>
      </div>`).join('');
    box.querySelectorAll('.cf-card').forEach(card => wireCaseCard(card));
  }
  cs.channels.forEach(c => {
    const card = box.querySelector(`.cf-card[data-id="${CSS.escape(c.id)}"]`);
    if (!card) return;
    card.querySelector('.cf-pct').textContent = fmt(c.percent, 0);
    card.querySelector('.cf-rpm').textContent = fmt(c.rpm, 0);
    card.querySelectorAll('.slider').forEach(setFill);
    if (c.mode === 'curve') drawCaseCurve(card, c);
  });
}

function wireCaseCard(card) {
  const id = card.dataset.id;
  const ch = () => caseState.channels.find(c => c.id === id);
  card.querySelectorAll('.cf-mode button').forEach(b => b.addEventListener('click', () => {
    cfSend(id, { mode: b.dataset.mode });
    caseSig = ''; renderCaseFans(true);
  }));
  const fx = card.querySelector('.cf-fixed-in');
  fx.addEventListener('input', () => { card.querySelector('.cf-fixed-val').textContent = fx.value + ' %'; setFill(fx); cfSend(id, { fixed: Number(fx.value) }, 250); });
  const hy = card.querySelector('.cf-hyst');
  hy.addEventListener('input', () => { card.querySelector('.cf-hyst-val').textContent = hy.value + ' °C'; setFill(hy); cfSend(id, { hysteresis: Number(hy.value) }, 250); });
  card.querySelector('.cf-source').addEventListener('change', e => cfSend(id, { source: e.target.value }));
  card.querySelector('.cf-default').addEventListener('click', () => {
    cfSend(id, { curve: [[30, 30], [50, 40], [60, 50], [70, 65], [80, 85], [90, 100]].map(([temp, speed]) => ({ temp, speed })) });
    drawCaseCurve(card, ch());
  });
  card.querySelector('.cf-all').addEventListener('click', () => { send({ type: 'caseFanAll', id }); toast('Every case fan now uses this setting', 'ok'); });

  // Curve editing: drag, double-click to add or remove.
  const svg = card.querySelector('.cf-svg');
  const X = t => CF.l + (t - CF.tMin) / (CF.tMax - CF.tMin) * (CF.w - CF.l - CF.r);
  const Y = v => CF.t + (1 - v / 100) * (CF.h - CF.t - CF.b);
  const toPt = e => {
    const r = svg.getBoundingClientRect();
    const x = (e.clientX - r.left) / r.width * CF.w, y = (e.clientY - r.top) / r.height * CF.h;
    return { temp: Math.round(clamp(CF.tMin + (x - CF.l) / (CF.w - CF.l - CF.r) * (CF.tMax - CF.tMin), 0, 100)), speed: Math.round(clamp((1 - (y - CF.t) / (CF.h - CF.t - CF.b)) * 100, 0, 100)) };
  };
  let drag = -1;
  svg.addEventListener('mousedown', e => {
    const c = ch(); if (!c) return;
    const p = toPt(e);
    drag = c.curve.findIndex(q => Math.abs(X(q.temp) - X(p.temp)) < 10 && Math.abs(Y(q.speed) - Y(p.speed)) < 10);
  });
  window.addEventListener('mousemove', e => {
    if (drag < 0) return;
    const c = ch(); if (!c) { drag = -1; return; }
    const p = toPt(e), pts = c.curve.map(q => ({ temp: q.temp, speed: q.speed }));
    const lo = drag > 0 ? pts[drag - 1].temp + 1 : 0, hi = drag < pts.length - 1 ? pts[drag + 1].temp - 1 : 100;
    pts[drag] = { temp: clamp(p.temp, lo, hi), speed: p.speed };
    for (let i = 1; i < pts.length; i++) if (pts[i].speed < pts[i - 1].speed) { if (i > drag) pts[i].speed = pts[i - 1].speed; else pts[i - 1].speed = pts[i].speed; }
    c.curve = pts;
    drawCaseCurve(card, c);
  });
  window.addEventListener('mouseup', () => { if (drag >= 0) { drag = -1; const c = ch(); if (c) cfSend(id, { curve: c.curve }); } });
  svg.addEventListener('dblclick', e => {
    const c = ch(); if (!c) return;
    const p = toPt(e);
    const hit = c.curve.findIndex(q => Math.abs(X(q.temp) - X(p.temp)) < 10 && Math.abs(Y(q.speed) - Y(p.speed)) < 10);
    let pts = c.curve.slice();
    if (hit >= 0) { if (pts.length > 2) pts.splice(hit, 1); }
    else if (pts.length < 12 && !pts.some(q => q.temp === p.temp)) pts = pts.concat([p]).sort((a, b) => a.temp - b.temp);
    cfSend(id, { curve: pts });
    drawCaseCurve(card, ch());
  });
}

function drawCaseCurve(card, c) {
  const svg = card.querySelector('.cf-svg');
  if (!svg || !c) return;
  svg.innerHTML = '';
  const X = t => CF.l + (t - CF.tMin) / (CF.tMax - CF.tMin) * (CF.w - CF.l - CF.r);
  const Y = v => CF.t + (1 - v / 100) * (CF.h - CF.t - CF.b);
  for (let v = 0; v <= 100; v += 25) {
    svgEl('line', { x1: CF.l, x2: CF.w - CF.r, y1: Y(v), y2: Y(v), class: 'grid-line' }, svg);
    svgEl('text', { x: CF.l - 6, y: Y(v) + 4, 'text-anchor': 'end', class: 'axis-label' }, svg).textContent = v + '%';
  }
  for (let t = 20; t <= 100; t += 20) svgEl('text', { x: X(t), y: CF.h - 6, 'text-anchor': 'middle', class: 'axis-label' }, svg).textContent = t + '°';
  const pts = c.curve.map(p => [X(clamp(p.temp, CF.tMin, CF.tMax)), Y(p.speed)]);
  const d = `M${CF.l} ${pts[0][1]} L` + pts.map(p => p.join(' ')).join(' L') + ` L${CF.w - CF.r} ${pts[pts.length - 1][1]}`;
  svgEl('path', { d: d + ` L${CF.w - CF.r} ${Y(0)} L${CF.l} ${Y(0)} Z`, class: 'area' }, svg);
  svgEl('path', { d, class: 'line' }, svg);
  const temp = c.source === 'gpu' ? metricValue('gpuTemp') : c.source === 'cpu' ? metricValue('cpuTemp') : c.source === 'max' ? Math.max(metricValue('cpuTemp') ?? -1, metricValue('gpuTemp') ?? -1) : metricValue(c.source);
  if (temp != null && temp >= 0) {
    const xx = X(clamp(temp, CF.tMin, CF.tMax));
    svgEl('line', { x1: xx, x2: xx, y1: CF.t, y2: Y(0), class: 'now-line' }, svg);
  }
  pts.forEach(p => svgEl('circle', { cx: p[0], cy: p[1], r: 6, class: 'pt' }, svg));
}

// ---------- Per-point voltage/frequency curve ----------

const PP = { w: 760, h: 360, l: 58, r: 20, t: 18, b: 38 };
const ppSel = new Set();
let ppAnchor = null;
let ppDrag = null;
let ppView = null;      // { lo, hi } in mV when zoomed
let ppBand = null;      // box selection in progress
let ppPan = null;
const ppUndo = [], ppRedo = [];

function ppSnapshot() {
  if (!pending) return;
  ppUndo.push(JSON.stringify({ curve: pending.curve, core: pending.core }));
  if (ppUndo.length > 100) ppUndo.shift();
  ppRedo.length = 0;
}
function ppRestore(from, to) {
  if (!from.length) return;
  to.push(JSON.stringify({ curve: pending.curve, core: pending.core }));
  const x = JSON.parse(from.pop());
  pending.curve = x.curve;
  pending.core = x.core;
  ppChanged();
}
let vfTab = 'points';

$$('#vfTabs button').forEach(b => b.addEventListener('click', () => { vfTab = b.dataset.tab; renderVfTabs(); }));

function renderVfTabs() {
  $$('#vfTabs button').forEach(b => b.setAttribute('aria-selected', String(b.dataset.tab === vfTab)));
  $('#vfSub').textContent = vfTab === 'points'
    ? 'Each point is the clock the GPU runs at one voltage, like Afterburner\'s Ctrl+F editor. Drag points up or down; raise a point and flatten everything above it to undervolt.'
    : 'Shift every clock with one offset, and cap or hold the clock. Capping a raised curve also undervolts: the card reaches the cap at a lower voltage.';
  $('#panePoints').hidden = vfTab !== 'points';
  $('#paneSimple').hidden = vfTab !== 'simple';
  if (vfTab === 'points') renderPP(); else renderVf();
}

function ppReady() { return !!(state && state.vf && state.vf.status === 'ready' && state.vf.points && state.vf.points.length); }

function ppDelta(mv) {
  if (!pending.curve) return pending.core;
  let best = null;
  for (const d of pending.curve) if (!best || Math.abs(d.mv - mv) < Math.abs(best.mv - mv)) best = d;
  return best && Math.abs(best.mv - mv) <= 6 ? best.mhz : 0;
}

function ppPoints() {
  return state.vf.points.map(p => ({ mv: p.mv, stock: p.stock, delta: ppDelta(p.mv) }));
}

function ppEnsureCurve() {
  pending.curveOn = true; // editing a point means using the curve
  if (pending.curve) return;
  // The core offset is kept, so switching the curve off again goes back to it.
  pending.curve = state.vf.points.map(p => ({ mv: p.mv, mhz: pending.core }));
}

function ppSet(mv, mhz) {
  ppEnsureCurve();
  const l = state.limits;
  const v = clamp(Math.round(mhz), l.coreMin, l.coreMax);
  let d = null;
  for (const x of pending.curve) if (Math.abs(x.mv - mv) <= 6 && (!d || Math.abs(x.mv - mv) < Math.abs(d.mv - mv))) d = x;
  if (d) d.mhz = v; else pending.curve.push({ mv, mhz: v });
}

function ppChanged() { renderPP(); renderPending(); }

function ppScales(allPts) {
  const pts = ppView ? allPts.filter(p => p.mv >= ppView.lo && p.mv <= ppView.hi) : allPts;
  const mvLo = ppView ? ppView.lo : Math.min(...pts.map(p => p.mv)), mvHi = ppView ? ppView.hi : Math.max(...pts.map(p => p.mv));
  const fs = pts.flatMap(p => [p.stock, p.stock + p.delta]);
  const lo = Math.max(0, Math.floor((Math.min(...fs) - 100) / 250) * 250), hi = Math.ceil((Math.max(...fs) + 100) / 250) * 250;
  const X = mv => PP.l + (mv - mvLo) / ((mvHi - mvLo) || 1) * (PP.w - PP.l - PP.r);
  const Y = f => PP.t + (1 - (f - lo) / ((hi - lo) || 1)) * (PP.h - PP.t - PP.b);
  const fromY = y => lo + (1 - (y - PP.t) / (PP.h - PP.t - PP.b)) * (hi - lo);
  return { mvLo, mvHi, lo, hi, X, Y, fromY };
}

function renderPP() {
  if (!state || !pending) return;
  const status = $('#ppStatus'), editor = $('#ppEditor');
  const vf = state.vf;
  let msg = null, action = null;
  if (!vf) msg = 'Per-point editing needs an NVIDIA card whose driver offers the voltage/frequency curve.';
  else if (vf.status === 'unavailable') msg = vf.reason || 'This card or driver doesn\'t offer the curve.';
  else if (vf.status === 'needsTest') { msg = 'Before the first edit on this card and driver, GPU Clocksmith runs a two-second self-test: it lowers one curve point by 15 MHz (lower is always safe), checks the driver stored exactly that, learns its units, then puts the original back.'; action = 'Run self-test'; }
  else if (vf.status === 'failed') { msg = 'Editing is off: ' + (vf.reason || 'the self-test failed.') + ' Nothing was left changed.'; action = 'Run self-test again'; }
  status.hidden = !msg;
  status.classList.toggle('bad', !!vf && vf.status === 'failed');
  const statusHtml = msg ? `<div><b>${vf && vf.status === 'needsTest' ? 'One-time self-test' : 'Per-point editing unavailable'}</b><p>${escapeHtml(msg)}</p></div>` +
    (action ? `<button class="primary-btn" id="ppTest">${action}</button>` : '') : '';
  // This runs on every reading while the editor is open: rebuilding (and re-binding) each time redrew the
  // box every second and piled click handlers onto the button.
  if (status._html !== statusHtml) {
    setHtml(status, statusHtml);
    const btn = status.querySelector('#ppTest');
    if (btn) btn.addEventListener('click', () => { btn.disabled = true; btn.textContent = 'Testing…'; send({ type: 'vfSelfTest' }); });
  }
  editor.hidden = !ppReady();
  if (!ppReady()) return;

  const allPts = ppPoints();
  const S = ppScales(allPts);
  const pts = allPts.filter(p => p.mv >= S.mvLo - 0.5 && p.mv <= S.mvHi + 0.5);
  const svg = $('#ppSvg');
  svg.innerHTML = '';
  $('#ppUndo').disabled = !ppUndo.length;
  $('#ppRedo').disabled = !ppRedo.length;
  for (let f = S.lo; f <= S.hi; f += 250) {
    svgEl('line', { class: 'grid-line', x1: PP.l, x2: PP.w - PP.r, y1: S.Y(f), y2: S.Y(f) }, svg);
    svgEl('text', { class: 'axis-label', x: PP.l - 8, y: S.Y(f) + 4, 'text-anchor': 'end' }, svg).textContent = f;
  }
  const step = (S.mvHi - S.mvLo) > 400 ? 100 : 50;
  for (let v = Math.ceil(S.mvLo / step) * step; v <= S.mvHi; v += step) {
    svgEl('line', { class: 'grid-line', x1: S.X(v), x2: S.X(v), y1: PP.t, y2: PP.h - PP.b }, svg);
    svgEl('text', { class: 'axis-label', x: S.X(v), y: PP.h - 14, 'text-anchor': 'middle' }, svg).textContent = v;
  }
  svgEl('text', { class: 'legend', x: PP.w - PP.r, y: PP.h - 1, 'text-anchor': 'end' }, svg).textContent = 'Voltage (mV) →';
  svgEl('text', { class: 'legend', x: PP.l, y: PP.t - 5 }, svg).textContent = 'Clock (MHz)';

  const path = f => pts.map((p, i) => (i ? 'L' : 'M') + S.X(p.mv).toFixed(1) + ' ' + S.Y(f(p)).toFixed(1)).join(' ');
  svgEl('path', { class: 'stock', d: path(p => p.stock) }, svg);
  const eff = path(p => p.stock + p.delta);
  svgEl('path', { class: 'area', d: eff + ` L${S.X(S.mvHi)} ${S.Y(S.lo)} L${S.X(S.mvLo)} ${S.Y(S.lo)} Z` }, svg);
  svgEl('path', { class: 'line', d: eff }, svg);

  if (state.clockLock != null && state.clockLock >= S.lo && state.clockLock <= S.hi) {
    svgEl('line', { class: 'clock-lock', x1: PP.l, x2: PP.w - PP.r, y1: S.Y(state.clockLock), y2: S.Y(state.clockLock) }, svg);
    svgEl('text', { class: 'lock-label', x: PP.w - PP.r - 4, y: S.Y(state.clockLock) - 6, 'text-anchor': 'end' }, svg).textContent = `Clock locked ${state.clockLock} MHz`;
  }
  if (ppBand) {
    const x = Math.min(ppBand.x0, ppBand.x1), y = Math.min(ppBand.y0, ppBand.y1);
    svgEl('rect', { class: 'band', x, y, width: Math.abs(ppBand.x1 - ppBand.x0), height: Math.abs(ppBand.y1 - ppBand.y0) }, svg);
  }
  if (vf.lockedMv) {
    svgEl('line', { class: 'lock-line', x1: S.X(vf.lockedMv), x2: S.X(vf.lockedMv), y1: PP.t, y2: PP.h - PP.b }, svg);
    svgEl('text', { class: 'lock-label', x: S.X(vf.lockedMv) + 5, y: PP.t + 12 }, svg).textContent = `Locked ${vf.lockedMv} mV`;
  }
  const vNow = metricValue('gpuVoltage'), fNow = metricValue('coreClock');
  if (vNow != null && fNow != null && vNow >= S.mvLo - 30 && vNow <= S.mvHi + 30) {
    svgEl('circle', { class: 'now-dot', cx: S.X(clamp(vNow, S.mvLo, S.mvHi)), cy: S.Y(clamp(fNow, S.lo, S.hi)), r: 5 }, svg);
    const nx = S.X(clamp(vNow, S.mvLo, S.mvHi)), right = nx > PP.w - 190;
    svgEl('text', { class: 'now-label', x: right ? nx - 8 : nx + 8, y: S.Y(clamp(fNow, S.lo, S.hi)) - 8, 'text-anchor': right ? 'end' : 'start' }, svg).textContent = `Now ${fmt(vNow)} mV · ${fmt(fNow)} MHz`;
  }

  pts.forEach(p => {
    const c = svgEl('circle', { class: 'pt' + (ppSel.has(p.mv) ? ' sel' : '') + (p.delta ? ' changed' : ''), cx: S.X(p.mv), cy: S.Y(p.stock + p.delta), r: ppSel.has(p.mv) ? 5.5 : 4.2 }, svg);
    c.dataset.mv = p.mv;
  });

  // Selection info, tools and readout
  const sel = pts.filter(p => ppSel.has(p.mv));
  $('#ppSel').textContent = sel.length === 0
    ? 'Click a point to select it. Shift-click or drag a box to select many. Alt-drag an end of a selection to tilt it (the curve keeps its shape); Ctrl-drag moves the whole curve.'
    : sel.length === 1
      ? `${sel[0].mv} mV · stock ${sel[0].stock} MHz → ${sel[0].stock + sel[0].delta} MHz (${signed(sel[0].delta)})`
      : `${sel.length} points selected (${sel[0].mv}–${sel[sel.length - 1].mv} mV)`;
  $('#ppFlatten').disabled = sel.length === 0;
  $('#ppStraighten').disabled = sel.length < 3;
  if (ppLineMode && sel.length >= 2 && !ppDrag)
    $('#ppSel').textContent += ' · Tilt: drag either end to change the angle, the shape stays';
  const lockBtn = $('#ppLock');
  lockBtn.hidden = !vf.canLock;
  lockBtn.textContent = vf.lockedMv ? 'Unlock voltage' : 'Lock voltage';
  lockBtn.disabled = !vf.lockedMv && sel.length !== 1;

  const ck = $('#ppClockLock');
  ck.hidden = !(state.limits && state.limits.canLock);
  ck.textContent = state.clockLock != null ? 'Unlock clock' : 'Lock clock';
  ck.disabled = state.clockLock == null && sel.length !== 1;

  const peak = Math.max(...allPts.map(p => p.stock + p.delta));
  const reach = allPts.find(p => p.stock + p.delta >= peak - 1);
  const stockReach = allPts.find(p => p.stock >= peak);
  let text = `Peak <b>${peak} MHz</b>, reached at <b>${reach.mv} mV</b>`;
  if (stockReach && stockReach.mv > reach.mv) text += `. Stock needs ${stockReach.mv} mV for that clock: an undervolt of <b>${stockReach.mv - reach.mv} mV</b>.`;
  else if (!stockReach) text += '. That is above anything the stock curve reaches.';
  else text += '.';
  if (!curveActive()) text += pending.curve && pending.curve.length
    ? ` The V/F curve is switched off: only the core offset (${signed(pending.core)} MHz) applies. Editing a point switches it on.`
    : ` No custom curve: the core offset (${signed(pending.core)} MHz) shifts every point.`;
  $('#ppReadout').innerHTML = text;
}

function ppPointFromEvent(e) {
  const svg = $('#ppSvg');
  const pt = svg.createSVGPoint();
  pt.x = e.clientX; pt.y = e.clientY;
  return pt.matrixTransform(svg.getScreenCTM().inverse());
}

function ppTip(e, text) {
  const tip = $('#ppTip');
  const box = $('#ppSvg').getBoundingClientRect();
  tip.hidden = !text;
  if (!text) return;
  tip.textContent = text;
  tip.style.left = (e.clientX - box.left) + 'px';
  tip.style.top = (e.clientY - box.top) + 'px';
}

const ppSvg = $('#ppSvg');
ppSvg.addEventListener('pointerdown', e => {
  if (!ppReady()) return;
  const mvAttr = e.target.dataset && e.target.dataset.mv;
  if (e.button === 2) { ppPan = { x: ppPointFromEvent(e).x, view: ppView || { lo: ppScales(ppPoints()).mvLo, hi: ppScales(ppPoints()).mvHi } }; ppSvg.setPointerCapture(e.pointerId); return; }
  if (!mvAttr) {
    const p = ppPointFromEvent(e);
    ppBand = { x0: p.x, y0: p.y, x1: p.x, y1: p.y, add: e.shiftKey };
    ppSvg.setPointerCapture(e.pointerId);
    return;
  }
  ppSnapshot();
  const mv = Number(mvAttr);
  const pts = ppPoints();
  if (e.shiftKey && ppAnchor != null) {
    const a = Math.min(ppAnchor, mv), b = Math.max(ppAnchor, mv);
    ppSel.clear();
    pts.filter(p => p.mv >= a && p.mv <= b).forEach(p => ppSel.add(p.mv));
  } else if (!ppSel.has(mv)) {
    ppSel.clear(); ppSel.add(mv); ppAnchor = mv;
  }
  const S = ppScales(pts);
  ppDrag = { all: e.ctrlKey || e.metaKey, startF: S.fromY(ppPointFromEvent(e).y), base: new Map(pts.map(p => [p.mv, p.delta])), S };
  // Tilt tool: the far end of the selection stays put, the grabbed point moves, and every selected
  // point in between moves in proportion to its distance from the fixed end. The curve keeps its
  // shape; only its angle changes.
  if ((ppLineMode || e.altKey) && !ppDrag.all && ppSel.size >= 2) {
    const sel = pts.filter(p => ppSel.has(p.mv));
    const first = sel[0], last = sel[sel.length - 1];
    const pivot = Math.abs(mv - first.mv) >= Math.abs(mv - last.mv) ? first : last;
    if (pivot.mv !== mv) ppDrag.tilt = { pivot: pivot.mv, grab: mv };
  }
  ppSvg.setPointerCapture(e.pointerId);
  ppSvg.focus();
  renderPP();
});
ppSvg.addEventListener('pointermove', e => {
  if (!ppReady()) return;
  if (ppPan) {
    const S = ppScales(ppPoints());
    const p = ppPointFromEvent(e);
    const mvPerPx = (ppPan.view.hi - ppPan.view.lo) / (PP.w - PP.l - PP.r);
    const shift = (ppPan.x - p.x) * mvPerPx;
    const all = ppPoints(), min = all[0].mv, max = all[all.length - 1].mv, w = ppPan.view.hi - ppPan.view.lo;
    const lo = clamp(ppPan.view.lo + shift, min, max - w);
    ppView = { lo, hi: lo + w };
    renderPP();
    return;
  }
  if (ppBand) {
    const p = ppPointFromEvent(e);
    ppBand.x1 = p.x; ppBand.y1 = p.y;
    renderPP();
    return;
  }
  if (!ppDrag) {
    const mvAttr = e.target.dataset && e.target.dataset.mv;
    if (mvAttr) {
      const p = ppPoints().find(x => x.mv === Number(mvAttr));
      if (p) ppTip(e, `${p.mv} mV · ${p.stock + p.delta} MHz (${signed(p.delta)})`);
    } else ppTip(e, null);
    return;
  }
  const dy = Math.round((ppDrag.S.fromY(ppPointFromEvent(e).y) - ppDrag.startF) / 5) * 5;
  if (ppDrag.tilt) {
    const T = ppDrag.tilt, n = ppTilt(T.pivot, T.grab, dy, ppDrag.base);
    ppTip(e, `Tilt ${n} points: ${signed(0)} MHz at ${T.pivot} mV → ${signed(dy)} MHz at ${T.grab} mV`);
    ppChanged();
    return;
  }
  const targets = ppDrag.all ? [...ppDrag.base.keys()] : [...ppSel];
  targets.forEach(mv => ppSet(mv, ppDrag.base.get(mv) + dy));
  ppTip(e, (ppDrag.all ? 'Whole curve ' : targets.length > 1 ? `${targets.length} points ` : '') + `${signed(dy)} MHz`);
  ppChanged();
});
function ppEnd() {
  if (ppPan) { ppPan = null; return; }
  if (ppBand) {
    const b = ppBand;
    ppBand = null;
    const moved = Math.abs(b.x1 - b.x0) > 4 || Math.abs(b.y1 - b.y0) > 4;
    if (!b.add) ppSel.clear();
    if (moved) {
      const S = ppScales(ppPoints());
      const x0 = Math.min(b.x0, b.x1), x1 = Math.max(b.x0, b.x1), y0 = Math.min(b.y0, b.y1), y1 = Math.max(b.y0, b.y1);
      ppPoints().forEach(p => {
        const x = S.X(p.mv), y = S.Y(p.stock + p.delta);
        if (x >= x0 && x <= x1 && y >= y0 && y <= y1) ppSel.add(p.mv);
      });
      const s = [...ppSel].sort((a, c) => a - c);
      ppAnchor = s.length ? s[0] : null;
    } else ppAnchor = null;
    renderPP();
    return;
  }
  if (!ppDrag) return;
  ppDrag = null; ppTip(null, null); ppChanged();
}
ppSvg.addEventListener('contextmenu', e => e.preventDefault());
ppSvg.addEventListener('wheel', e => {
  if (!ppReady()) return;
  e.preventDefault();
  const all = ppPoints(), min = all[0].mv, max = all[all.length - 1].mv;
  const S = ppScales(all);
  const p = ppPointFromEvent(e);
  const at = S.mvLo + (p.x - PP.l) / (PP.w - PP.l - PP.r) * (S.mvHi - S.mvLo);
  const w = clamp((S.mvHi - S.mvLo) * (e.deltaY > 0 ? 1.25 : 0.8), 40, max - min);
  if (w >= max - min - 0.5) { ppView = null; renderPP(); return; }
  const f = (at - S.mvLo) / (S.mvHi - S.mvLo);
  const lo = clamp(at - w * f, min, max - w);
  ppView = { lo, hi: lo + w };
  renderPP();
}, { passive: false });
ppSvg.addEventListener('dblclick', e => { if (!(e.target.dataset && e.target.dataset.mv)) { ppView = null; renderPP(); } });
ppSvg.addEventListener('pointerup', ppEnd);
ppSvg.addEventListener('pointercancel', ppEnd);
ppSvg.addEventListener('pointerleave', () => { if (!ppDrag) ppTip(null, null); });

function ppNudge(mhz) {
  if (!ppSel.size) return;
  ppSnapshot();
  const pts = ppPoints();
  pts.filter(p => ppSel.has(p.mv)).forEach(p => ppSet(p.mv, p.delta + mhz));
  ppChanged();
}

let ppLineMode = false;

/**
 * Puts every selected point on the straight line through (mv1, f1) and (mv2, f2), in real clock (stock +
 * offset), rounded to the driver's 5 MHz steps. Returns how many points moved.
 */
function ppLine(mv1, f1, mv2, f2) {
  if (mv1 === mv2) return 0;
  const pts = ppPoints().filter(p => ppSel.has(p.mv));
  pts.forEach(p => {
    const f = f1 + (p.mv - mv1) * (f2 - f1) / (mv2 - mv1);
    ppSet(p.mv, Math.round((f - p.stock) / 5) * 5);
  });
  return pts.length;
}

/**
 * Adds a ramp to the selection: nothing at `pivotMv`, `dy` at `grabMv`, and in proportion in between
 * (on top of each point's offset when the drag started), so the curve's own shape is kept.
 */
function ppTilt(pivotMv, grabMv, dy, base) {
  const pts = ppPoints().filter(p => ppSel.has(p.mv));
  pts.forEach(p => {
    const t = (p.mv - pivotMv) / (grabMv - pivotMv);
    ppSet(p.mv, base.get(p.mv) + Math.round(dy * t / 5) * 5);
  });
  return pts.length;
}

function ppStraighten() {
  const sel = ppPoints().filter(p => ppSel.has(p.mv));
  if (sel.length < 3) return;
  ppSnapshot();
  const a = sel[0], b = sel[sel.length - 1];
  ppLine(a.mv, a.stock + a.delta, b.mv, b.stock + b.delta);
  ppChanged();
}

function ppSetLineMode(on) {
  ppLineMode = on;
  $('#ppLineMode').setAttribute('aria-pressed', String(on));
  $('#ppLineMode').classList.toggle('on', on);
  renderPP();
}

function ppFlatten() {
  const pts = ppPoints();
  const sel = pts.filter(p => ppSel.has(p.mv));
  if (!sel.length) return;
  ppSnapshot();
  const top = sel[sel.length - 1];
  const target = top.stock + top.delta;
  pts.filter(p => p.mv > top.mv).forEach(p => ppSet(p.mv, target - p.stock));
  ppChanged();
}

$('#ppFlatten').addEventListener('click', ppFlatten);
$('#ppStraighten').addEventListener('click', ppStraighten);
$('#ppLineMode').addEventListener('click', () => ppSetLineMode(!ppLineMode));
$('#ppShiftBtn').addEventListener('click', () => {
  const by = Math.round(Number($('#ppShift').value) || 0);
  if (!by || !ppReady()) return;
  ppSnapshot();
  const pts = ppPoints();
  (ppSel.size ? pts.filter(p => ppSel.has(p.mv)) : pts).forEach(p => ppSet(p.mv, p.delta + by));
  ppChanged();
});
$('#ppUndo').addEventListener('click', () => ppRestore(ppUndo, ppRedo));
$('#ppRedo').addEventListener('click', () => ppRestore(ppRedo, ppUndo));
$('#ppClockLock').addEventListener('click', () => {
  if (state.clockLock != null) { send({ type: 'clockLock', mhz: null }); return; }
  const p = ppPoints().find(x => ppSel.has(x.mv));
  if (p && ppSel.size === 1) send({ type: 'clockLock', mhz: p.stock + p.delta });
});
$('#ppCeilingBtn').addEventListener('click', () => {
  const mv = Number($('#ppCeiling').value);
  if (!mv || !ppReady()) return;
  const below = ppPoints().filter(p => p.mv <= mv);
  if (!below.length) { toast('That is below the lowest point of the curve.', 'error'); return; }
  ppSel.clear(); ppSel.add(below[below.length - 1].mv); ppAnchor = below[below.length - 1].mv;
  ppFlatten();
  toast(`Voltage ceiling ${below[below.length - 1].mv} mV: nothing above it is used now.`);
});
$('#ppLock').addEventListener('click', () => {
  if (!state.vf) return;
  if (state.vf.lockedMv) send({ type: 'vfLock', mv: null });
  else if (ppSel.size === 1) send({ type: 'vfLock', mv: [...ppSel][0] });
});

document.addEventListener('keydown', e => {
  if ($('#curveModal').hidden || vfTab !== 'points' || !ppReady()) return;
  if (['INPUT', 'SELECT', 'TEXTAREA'].includes(document.activeElement.tagName)) return;
  if (e.key === 'ArrowUp' || e.key === 'ArrowDown') { e.preventDefault(); ppNudge((e.key === 'ArrowUp' ? 1 : -1) * (e.shiftKey ? 15 : 5)); }
  else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'a') { e.preventDefault(); ppPoints().forEach(p => ppSel.add(p.mv)); renderPP(); }
  else if (!e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'f') { e.preventDefault(); ppFlatten(); }
  else if (!e.ctrlKey && !e.altKey && e.key.toLowerCase() === 't') { e.preventDefault(); ppSetLineMode(!ppLineMode); }
  else if (!e.ctrlKey && !e.altKey && e.key.toLowerCase() === 's') { e.preventDefault(); ppStraighten(); }
  else if (!e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'l') { e.preventDefault(); $('#ppLock').click(); }
  else if (!e.ctrlKey && !e.altKey && e.key.toLowerCase() === 'k') { e.preventDefault(); $('#ppClockLock').click(); }
  else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z') { e.preventDefault(); ppRestore(ppUndo, ppRedo); }
  else if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'y') { e.preventDefault(); ppRestore(ppRedo, ppUndo); }
  else if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
    e.preventDefault();
    const pts = ppPoints();
    const sorted = [...ppSel].sort((a, b) => a - b);
    let i = sorted.length ? pts.findIndex(p => p.mv === (e.key === 'ArrowLeft' ? sorted[0] : sorted[sorted.length - 1])) : -1;
    i = clamp(i + (e.key === 'ArrowLeft' ? -1 : 1), 0, pts.length - 1);
    if (!e.shiftKey) ppSel.clear();
    ppSel.add(pts[i].mv);
    if (!e.shiftKey) ppAnchor = pts[i].mv;
    renderPP();
  }
});

// ---------- Voltage/frequency curve diagnostic (read-only) ----------

$('#probeBtn').addEventListener('click', () => {
  $('#probeBtn').disabled = true;
  $('#probeBtn').lastChild.textContent = ' Reading…';
  const box = $('#probeResult');
  box.hidden = false;
  box.innerHTML = '<div class="hint">Reading the curve. Nothing on the GPU is changed.</div>';
  send({ type: 'runProbe' });
});

function renderProbe(m) {
  $('#probeBtn').disabled = false;
  $('#probeBtn').lastChild.textContent = ' Run diagnostic';
  const box = $('#probeResult');
  box.hidden = false;
  const check = (ok, label) => `<span class="${ok ? 'ok' : 'bad'}">${ok ? '✓' : '✗'} ${label}</span>`;
  let html = '';
  if (m.error) html += `<div class="probe-gpu"><span class="bad">${escapeHtml(m.error)}</span></div>`;
  (m.gpus || []).forEach(g => {
    const ready = g.maskOk && g.curveOk && g.tableOk;
    html += `<div class="probe-gpu"><b>${escapeHtml(g.name)}</b>
      <span class="${ready ? 'ok' : 'bad'}">${escapeHtml(g.verdict)}</span>
      <div class="probe-checks">${check(g.maskOk, 'point list')}${check(g.curveOk, 'curve')}${check(g.tableOk, 'per-point offsets')}${check(g.voltageOk, 'live voltage' + (g.voltageMv ? ` ${g.voltageMv} mV` : ''))}</div></div>`;
  });
  if (m.reportPath) {
    html += `<div class="probe-foot"><span>${escapeHtml(m.reportPath)}</span><button class="ghost-btn small" id="probeOpen">Open report</button></div>`;
  }
  box.innerHTML = html;
  const open = $('#probeOpen');
  if (open) open.addEventListener('click', () => send({ type: 'openProbe', path: m.reportPath }));
}

// ---------- Rendering from the host ----------

function render(s) {
  // Edits on screen survive a state update; otherwise follow what the host applied
  // (e.g. a profile loaded with a hotkey).
  const hadEdits = isDirty();
  state = s;
  if (!pending || syncNext || !hadEdits) {
    pending = fromApplied(s.applied);
    syncNext = false;
  }

  const g = s.gpu;
  document.documentElement.dataset.vendor = g.vendor || 'other';
  $('#gpuName').textContent = g.available ? g.name : 'No GPU found';
  $('#gpuSub').textContent = g.available
    ? ([g.driver && 'Driver ' + g.driver, g.vbios && 'VBIOS ' + g.vbios, g.pcie].filter(Boolean).join(' · ')
       || (VENDOR_NAMES[g.vendor] || 'GPU') + (g.integrated ? ' · integrated graphics' : ''))
    : (g.error || 'No graphics adapter was found.');
  $('#brandSub').textContent = 'GPU tuner & overlay';
  $('#monitorOnlyBar').hidden = !g.available || g.tunable;
  $('#monitorOnlyText').textContent = g.available && !g.tunable
    ? `${g.name} is shown for monitoring: load, memory, clocks and temperature where its driver reports them. Clock, power and fan control are available for NVIDIA cards.`
    : '';
  $('#openCurve').disabled = !g.tunable;
  $('#hwToggle').checked = !!s.hardwareSensors;
  if (!s.hardwareSensors) $('#hwStatus').textContent = 'Off. Turn on to read CPU and motherboard temperatures, GPU hot spot, memory junction, VRM, fans and drives.';
  else if (s.hwStatus) $('#hwStatus').textContent = sensorStatusText(s.hwStatus);
  $('#pawnRow').hidden = !s.hardwareSensors || !!s.pawnIo;
  if (s.caseFans) { caseState = s.caseFans; if (currentPage === 'casefans') renderCaseFans(false); }
  document.body.classList.toggle('monitor-only', g.available && !g.tunable);
  $('#fanMonitorOnly').textContent = g.available && !g.tunable ? `Fan control isn't available for ${g.name}. It's available for NVIDIA cards.` : '';
  $('#importBtn').disabled = !g.tunable;
  renderGpuSwitch(s);
  renderGpuList(s);
  const det = s.details || {};
  $('#detailsCard').hidden = !Object.keys(det).length;
  $('#detailsGrid').innerHTML = Object.entries(det).map(([k, v]) => `<div><span>${escapeHtml(k)}</span><b>${escapeHtml(v)}</b></div>`).join('');

  const err = $('#errorBar');
  err.hidden = !s.error;
  $('#errorText').textContent = s.error || '';

  if (ppSel.size && !(s.vf && s.vf.points && s.vf.points.some(p => ppSel.has(p.mv)))) ppSel.clear();
  renderPending();
  renderProfiles();
  if (currentPage === 'sensors') renderSensors(true);
  renderOsd();
  renderSettings(s);
  renderVerify(s.verify, g.tunable);
  renderMemory(s);
  renderPerf(s);
}

// ---------- Applied-settings check (left bar) ----------

const VSTATE = { ok: 'Verified', mismatch: 'Differs', failed: 'Refused', sent: 'Sent' };
let lastVerify = null;

function renderVerify(v, tunable) {
  lastVerify = v || null;
  const box = $('#verifyBox');
  box.hidden = !tunable || !v;
  if (box.hidden) { closeVerify(); return; }
  box.dataset.status = v.status;
  let text, time = v.at || '';
  if (v.status === 'idle') text = 'Nothing applied yet';
  else if (v.status === 'checking') text = 'Checking settings…';
  else if (v.status === 'ok') text = v.unreadable ? `Settings verified · ${v.unreadable} sent` : 'Settings verified';
  else text = `${v.problems} setting${v.problems === 1 ? '' : 's'} not applied`;
  $('#verifyText').textContent = text;
  $('#verifyTime').textContent = time;
  $('#verifyPill').title = v.status === 'idle'
    ? 'Apply settings and GPU Clocksmith reads them back from the driver to confirm they took effect.'
    : 'Read back from the driver' + (v.at ? ' at ' + v.at : '') + '. Click for details.';
  $('#verifyPopSub').textContent = v.at ? 'Read back at ' + v.at : '';
  const items = v.items || [];
  $('#verifyList').innerHTML = items.length ? items.map(i => {
    const detail = i.state === 'ok' ? escapeHtml(i.actual)
      : i.state === 'sent' ? escapeHtml(i.expected) + (i.note ? ' · ' + escapeHtml(i.note) : '')
      : `Set ${escapeHtml(i.expected)}, driver has ${escapeHtml(i.actual)}` + (i.note ? ' · ' + escapeHtml(i.note) : '');
    return `<div class="verify-item" data-state="${escapeHtml(i.state)}" data-key="${escapeHtml(i.key)}">
      <span class="vi-icon"></span><span class="vi-name">${escapeHtml(i.name)}</span><span class="vi-state">${VSTATE[i.state] || ''}</span>
      <span class="vi-detail">${detail}</span></div>`;
  }).join('') : '<p class="hint">Apply settings to check them.</p>';
  $('#verifyReapply').hidden = v.status !== 'problem';
}

function openVerify() {
  $('#verifyPop').hidden = false;
  $('#verifyPill').setAttribute('aria-expanded', 'true');
}
function closeVerify() {
  $('#verifyPop').hidden = true;
  $('#verifyPill').setAttribute('aria-expanded', 'false');
}
$('#verifyPill').addEventListener('click', e => {
  e.stopPropagation();
  if ($('#verifyPop').hidden) openVerify(); else closeVerify();
});
$('#verifyPop').addEventListener('click', e => e.stopPropagation());
document.addEventListener('click', closeVerify);
document.addEventListener('keydown', e => { if (e.key === 'Escape') closeVerify(); });
$('#verifyCheck').addEventListener('click', () => {
  $('#verifyBox').dataset.status = 'checking';
  $('#verifyText').textContent = 'Checking settings…';
  send({ type: 'verifyNow' });
});
$('#verifyReapply').addEventListener('click', () => { send({ type: 'reapply' }); closeVerify(); });
$('#verifyInterval').addEventListener('change', e => send({ type: 'verifySettings', intervalSec: Number(e.target.value) }));
$('#setAutoReapply').addEventListener('change', e => send({ type: 'verifySettings', autoReapply: e.target.checked }));

function renderSample(m) {
  lastSample = m;
  history.push({ t: m.t, values: m.values });
  while (history.length > HISTORY_MAX) history.shift();
  const v = m.values;

  setText($('#tTemp'), fmt(v.gpuTemp));
  setText($('#tLoad'), fmt(v.gpuUsage));
  setText($('#tCore'), fmt(v.coreClock));
  setText($('#tPower'), fmt(v.power));
  setText($('#tVolt'), v.gpuVoltage != null ? fmt(v.gpuVoltage) : '–');
  setTitle($('#tileVolt'), v.gpuVoltage == null ? 'Core voltage: not reported. Turn on system sensors on the Sensors page for a reading.'
    : 'Core voltage from ' + (m.voltageSource === 'estimate' ? 'the V/F curve and live clock (estimate)' : (m.voltageSource || 'the driver')));
  setText($('#tVolt').parentElement.querySelector('i'), m.voltageSource === 'estimate' ? 'mV est.' : 'mV');
  {
    const r = (m.fanRpms || []).filter(x => x != null);
    setText($('#tRpm'), r.length ? r.map(x => fmt(x)).join(' / ') : (v.fanRpm != null ? fmt(v.fanRpm) : '–'));
    setText($('#tRpmLabel'), r.length > 1 ? `Fans (${r.length})` : 'Fan');
    $('#tRpm').classList.toggle('multi', r.length > 1);
    setTitle($('#tileRpm'), r.length ? `Fan RPM from ${m.fanRpmSource}` : 'Fan RPM: not reported. Turn on system sensors on the Sensors page to read every fan.');
  }
  setText($('#navTemp'), v.gpuTemp != null ? fmt(v.gpuTemp) + ' °C' : '–');
  setText($('#navLoad'), v.gpuUsage != null ? fmt(v.gpuUsage) + ' %' : '–');
  setText($('#navFps'), v.fps != null ? fmt(v.fps) : '–');

  const limit = $('#limitTag');
  const reasons = m.limits || [];
  setText(limit, 'Limit: ' + (reasons.length ? reasons.join(', ') : 'none'));
  limit.classList.toggle('hot', reasons.some(r => r === 'Power' || r === 'Thermal'));

  const volt = v.gpuVoltage != null ? ` · ${fmt(v.gpuVoltage)} mV${m.voltageSource === 'estimate' ? ' (est.)' : ''}` : '';
  setText($('#coreNow'), m.coreOffset != null ? `Now ${signed(m.coreOffset)} · ${fmt(v.coreClock)} MHz${volt}` : '');
  setTitle($('#coreNow'), m.voltageSource ? `Voltage from ${m.voltageSource === 'estimate' ? 'the V/F curve and live clock (estimate: the driver and system sensors gave no reading)' : m.voltageSource}` : '');
  renderCurveLive();
  setText($('#memNow'), m.memOffset != null ? `Now ${signed(m.memOffset)} · ${fmt(v.memClock)} MHz` : '');
  setText($('#powerNow'), m.powerLimitW != null ? `${fmt(m.powerLimitW)} W limit · drawing ${fmt(v.power)} W` : '');
  setText($('#tempNow'), v.gpuTemp != null ? `GPU at ${fmt(v.gpuTemp)} °C` + (m.tempLimit != null ? ` · target ${m.tempLimit} °C` : '') : '');
  const rpms = (m.fanRpms || []).filter(r => r != null);
  setText($('#fanNow'), v.fan != null
    ? `${fmt(v.fan)}% now` + (m.fanStopped ? ' · stopped (fan stop)' : m.fanCommanded != null ? ` · set ${m.fanCommanded}%` : '') + (rpms.length ? ` · ${rpms.map(r => fmt(r)).join(' / ')} RPM` : '')
    : '–');
  setTitle($('#fanNow'), rpms.length ? `RPM from ${m.fanRpmSource}` : 'No fan RPM reported. Turn on system sensors on the Sensors page to read every fan.');

  if ($('#page-fan').classList.contains('active') && dragPoint < 0) drawCurve();
  if (pending && currentPage === 'tune' && F().mode === 'curve') drawMiniCurve();
  renderCharts(false);
  renderOsdStatus();
  if (currentPage === 'osd') renderTrackOptions();
  if (!$('#curveModal').hidden && vfTab === 'points' && !ppDrag) renderPP();
  if ($('#page-osd').classList.contains('active')) renderPreview();
}

function renderHistory(items) {
  history.length = 0;
  items.slice(-HISTORY_MAX).forEach(x => history.push(x));
  renderCharts(true);
}

// ---------- Memory tab: VRAM stability test (WebGPU compute) ----------

const MT_SHADER = `
struct P { base: u32, words: u32, seed: u32, flip: u32 };
@group(0) @binding(0) var<storage, read_write> buf: array<u32>;
@group(0) @binding(1) var<storage, read_write> err: array<atomic<u32>, 4>;
@group(0) @binding(2) var<uniform> p: P;
fn pat(i: u32) -> u32 {
  var x = (i + p.base) ^ p.seed;
  x = x * 0x9E3779B1u; x = x ^ (x >> 16u);
  x = x * 0x85EBCA6Bu; x = x ^ (x >> 13u);
  return x ^ p.flip;
}
@compute @workgroup_size(256)
fn fill(@builtin(global_invocation_id) g: vec3u, @builtin(num_workgroups) n: vec3u) {
  let stride = n.x * 256u;
  for (var i = g.x; i < p.words; i = i + stride) { buf[i] = pat(i); }
}
@compute @workgroup_size(256)
fn check(@builtin(global_invocation_id) g: vec3u, @builtin(num_workgroups) n: vec3u) {
  let stride = n.x * 256u;
  for (var i = g.x; i < p.words; i = i + stride) {
    let v = buf[i];
    let e = pat(i);
    if (v != e) {
      let c = atomicAdd(&err[0], 1u);
      if (c == 0u) { atomicStore(&err[1], i + p.base); atomicStore(&err[2], e); atomicStore(&err[3], v); }
    }
  }
}`;
const MT_GROUPS = 2048;

/** One WebGPU session: device, buffers filling the chosen share of free VRAM, and the two pipelines. */
class VramTester {
  static available() { return !!navigator.gpu; }

  async open(fraction, onLost) {
    const adapter = await navigator.gpu.requestAdapter({ powerPreference: 'high-performance' });
    if (!adapter) throw new Error('WebGPU found no GPU adapter.');
    let info = adapter.info;
    if (!info && adapter.requestAdapterInfo) { try { info = await adapter.requestAdapterInfo(); } catch { info = null; } }
    this.adapterName = info ? [info.vendor, info.description || info.device || info.architecture].filter(Boolean).join(' ') : 'GPU';
    const lim = adapter.limits;
    this.device = await adapter.requestDevice({
      requiredLimits: { maxBufferSize: lim.maxBufferSize, maxStorageBufferBindingSize: lim.maxStorageBufferBindingSize }
    });
    this.lost = false;
    this.device.lost.then(i => { this.lost = true; if (onLost) onLost(i); });
    const d = this.device;
    const mod = d.createShaderModule({ code: MT_SHADER });
    const layout = d.createBindGroupLayout({ entries: [
      { binding: 0, visibility: GPUShaderStage.COMPUTE, buffer: { type: 'storage' } },
      { binding: 1, visibility: GPUShaderStage.COMPUTE, buffer: { type: 'storage' } },
      { binding: 2, visibility: GPUShaderStage.COMPUTE, buffer: { type: 'uniform' } }] });
    const pl = d.createPipelineLayout({ bindGroupLayouts: [layout] });
    this.fillPipe = d.createComputePipeline({ layout: pl, compute: { module: mod, entryPoint: 'fill' } });
    this.checkPipe = d.createComputePipeline({ layout: pl, compute: { module: mod, entryPoint: 'check' } });
    this.err = d.createBuffer({ size: 16, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC | GPUBufferUsage.COPY_DST });
    this.read = d.createBuffer({ size: 16, usage: GPUBufferUsage.MAP_READ | GPUBufferUsage.COPY_DST });

    // How much to test: free VRAM (from the driver) minus headroom, as chunks the driver will bind.
    const total = lastSample && lastSample.vramTotal ? lastSample.vramTotal : 8192;
    const used = lastSample && lastSample.values && lastSample.values.vram != null ? lastSample.values.vram : total * 0.2;
    const targetMb = Math.max(256, (total - used - 768) * fraction);
    const chunkBytes = Math.min(lim.maxStorageBufferBindingSize, lim.maxBufferSize, 1024 * 1024 * 1024) & ~0xFFFF;
    this.chunks = [];
    let bytes = 0, base = 0;
    while (bytes / 1048576 < targetMb) {
      const size = Math.min(chunkBytes, Math.ceil((targetMb * 1048576 - bytes) / 65536) * 65536);
      if (size < 1048576) break;
      d.pushErrorScope('out-of-memory');
      const buffer = d.createBuffer({ size, usage: GPUBufferUsage.STORAGE });
      const uni = d.createBuffer({ size: 16, usage: GPUBufferUsage.UNIFORM | GPUBufferUsage.COPY_DST });
      const oom = await d.popErrorScope();
      if (oom) { buffer.destroy(); uni.destroy(); break; }
      const words = size / 4;
      const group = d.createBindGroup({ layout, entries: [
        { binding: 0, resource: { buffer } }, { binding: 1, resource: { buffer: this.err } }, { binding: 2, resource: { buffer: uni } }] });
      this.chunks.push({ buffer, uni, group, words, base });
      bytes += size; base += words;
    }
    if (!this.chunks.length) throw new Error('Not enough free video memory to test. Close games and other GPU apps and try again.');
    this.testedMb = Math.round(bytes / 1048576);
    this.errors = 0;
    this.first = null;
  }

  /** One pass: write a fresh pattern everywhere, then read it all back twice. Returns GB/s. */
  async pass(n) {
    const d = this.device;
    const seed = (Math.random() * 0xFFFFFFFF) >>> 0, flip = n % 2 ? 0xFFFFFFFF : 0;
    for (const c of this.chunks) d.queue.writeBuffer(c.uni, 0, new Uint32Array([c.base >>> 0, c.words, seed, flip]));
    const t0 = performance.now();
    const enc = d.createCommandEncoder();
    const run = (pipe) => {
      for (const c of this.chunks) {
        const p = enc.beginComputePass();
        p.setPipeline(pipe); p.setBindGroup(0, c.group); p.dispatchWorkgroups(MT_GROUPS); p.end();
      }
    };
    run(this.fillPipe); run(this.checkPipe); run(this.checkPipe);
    enc.copyBufferToBuffer(this.err, 0, this.read, 0, 16);
    d.queue.submit([enc.finish()]);
    await this.read.mapAsync(GPUMapMode.READ);
    const r = new Uint32Array(this.read.getMappedRange().slice(0));
    this.read.unmap();
    const ms = performance.now() - t0;
    this.errors = r[0];
    if (r[0] && !this.first) this.first = { word: r[1], expected: r[2], got: r[3] };
    return (this.testedMb * 1048576 * 3) / (ms / 1000) / 1e9;
  }

  close() {
    try { for (const c of this.chunks || []) { c.buffer.destroy(); c.uni.destroy(); } } catch { /* already gone */ }
    try { this.device && this.device.destroy(); } catch { /* already gone */ }
    this.chunks = [];
  }
}

/** Browser preview only: a pretend 4080 SUPER whose memory starts failing above +1500 MHz. */
class FakeVramTester {
  async open() { this.adapterName = 'NVIDIA GeForce RTX 4080 SUPER (simulated)'; this.testedMb = 13800; this.errors = 0; this.first = null; this.lost = false; }
  async pass() {
    await new Promise(r => setTimeout(r, 120));
    const off = mt.offsetNow;
    if (off > 1500) this.errors += Math.round(Math.random() * 40) + 1;
    const edc = off > 1250 ? (off - 1250) * 0.18 : 0;
    return 736 * (1 + off / 11500) - edc + (Math.random() - 0.5) * 3;
  }
  close() {}
}

const mt = { running: false, stop: false, mode: 'current', bws: [], steps: [], offsetNow: 0, keepOffset: null, changed: false };
let mtOffsetResolve = null;

function mtSet(kind, text, sub) {
  const pill = $('#mtPill');
  pill.classList.remove('is-pass', 'is-fail', 'is-run', 'is-wait');
  if (kind) pill.classList.add('is-' + kind);
  $('#mtPillText').textContent = { pass: 'PASS', fail: 'FAIL', run: 'Testing…', wait: 'Stopped' }[kind] || 'Not tested';
  const v = $('#mtVerdict');
  v.classList.remove('pass', 'fail');
  if (kind === 'pass' || kind === 'fail') v.classList.add(kind);
  $('#mtVerdictText').textContent = text;
  $('#mtVerdictSub').textContent = sub || '';
}

function mtChart() {
  const svg = $('#mtChart');
  svg.innerHTML = '';
  const pts = mt.bws;
  if (!pts.length) { $('#mtChartHint').textContent = ''; return; }
  const W = 400, H = 140, lo = Math.min(...pts.map(p => p.bw)) * 0.97, hi = Math.max(...pts.map(p => p.bw)) * 1.02;
  const X = i => pts.length < 2 ? W / 2 : 8 + i * (W - 16) / (pts.length - 1), Y = v => H - 14 - (v - lo) / (hi - lo || 1) * (H - 28);
  [0.25, 0.5, 0.75].forEach(f => svgEl('line', { class: 'grid-line', x1: 0, x2: W, y1: H * f, y2: H * f }, svg));
  svgEl('polyline', { class: 'bw-line', points: pts.map((p, i) => `${X(i)},${Y(p.bw)}`).join(' ') }, svg);
  pts.forEach((p, i) => svgEl('circle', { class: 'bw-dot' + (p.bad ? ' bad' : ''), cx: X(i), cy: Y(p.bw), r: p.bad ? 3.5 : 2.2 }, svg));
  $('#mtChartHint').textContent = `${pts.length} passes · ${fmt(lo / 0.97)}–${fmt(hi / 1.02)} GB/s`;
}

function mtRenderSteps() {
  const box = $('#mtSteps');
  box.hidden = !mt.steps.length;
  box.innerHTML = mt.steps.map(s => `<div class="mt-step"><b>${signed(s.offset)} MHz</b>
    <span class="hint">${s.bw ? fmt(s.bw) + ' GB/s' : ''}${s.errors ? ` · ${s.errors} errors` : ''}${s.note ? ' · ' + escapeHtml(s.note) : ''}</span>
    <span class="mt-chip ${s.state}">${{ pass: 'PASS', fail: 'FAIL', warn: 'SLOWER', run: 'TESTING' }[s.state]}</span></div>`).join('');
}

function renderMemory(s) {
  if (!s) return;
  const a = s.applied && s.applied.tune;
  if (!mt.running) $('#mtOffset').textContent = a ? signed(a.memOffset) : '–';
  const l = s.limits || {};
  const from = $('#mtFrom'), to = $('#mtTo');
  from.min = to.min = l.memMin != null ? l.memMin : -1000;
  from.max = to.max = l.memMax != null ? l.memMax : 3000;
  if (!mt.running && document.activeElement !== from && !from.dataset.touched) from.value = a ? a.memOffset : 0;
  if (!mt.running && document.activeElement !== to && !to.dataset.touched) to.value = l.memMax != null ? Math.min(l.memMax, (a ? a.memOffset : 0) + 1000) : 2000;
  $('#mtStart').disabled = mt.running || !s.gpu.tunable && $('#mtMode [aria-checked="true"]').dataset.mode === 'search';
  const list = s.memTests || [];
  $('#mtHistory').innerHTML = list.length ? list.map(r => `<div class="mt-row">
      <span class="mt-chip ${r.passed ? 'pass' : 'fail'}">${r.passed ? 'PASS' : 'FAIL'}</span>
      <b>${signed(r.memOffset)} MHz</b>
      <span class="hint">${escapeHtml(r.at)} · ${Math.round(r.seconds / 60 * 10) / 10} min · ${fmt(r.testedMb / 1024)} GB · ${fmt(r.bandwidthGBs)} GB/s${r.errors ? ` · ${r.errors} errors` : ''}${r.note ? ' · ' + escapeHtml(r.note) : ''}</span>
      <span class="hint">${escapeHtml(r.gpu)}</span></div>`).join('') : '<p class="hint">No tests yet.</p>';
}

$$('#mtMode button').forEach(b => b.addEventListener('click', () => {
  if (mt.running) return;
  $$('#mtMode button').forEach(x => x.setAttribute('aria-checked', String(x === b)));
  mt.mode = b.dataset.mode;
  $('#mtSearch').hidden = mt.mode !== 'search';
  $('#mtDuration').closest('.setting').hidden = mt.mode === 'search';
  if (state) renderMemory(state);
}));
['#mtFrom', '#mtTo'].forEach(id => $(id).addEventListener('input', e => { e.target.dataset.touched = '1'; }));

function mtSetOffset(mhz) {
  return new Promise(resolve => {
    mtOffsetResolve = resolve;
    send({ type: 'memTestOffset', mhz });
    setTimeout(() => { if (mtOffsetResolve === resolve) { mtOffsetResolve = null; resolve({ ok: false, error: 'no answer from GPU Clocksmith' }); } }, 8000);
  });
}

/** Runs passes for `seconds`; returns { bw (median), errors, lost, passes, slowed }. */
async function mtRun(tester, seconds, progress) {
  const t0 = performance.now(), start = tester.errors, bws = [];
  let n = 0;
  while (!mt.stop && !tester.lost && (performance.now() - t0) / 1000 < seconds) {
    let bw;
    try { bw = await tester.pass(n++); }
    catch (e) { if (tester.lost) break; throw e; }
    bws.push(bw);
    const errs = tester.errors - start;
    mt.bws.push({ bw, bad: errs > 0 });
    if (mt.bws.length > 400) mt.bws.shift();
    $('#mtBw').textContent = fmt(bw);
    $('#mtErrors').textContent = fmt(tester.errors);
    progress((performance.now() - t0) / 1000 / seconds, n, errs);
    mtChart();
  }
  const sorted = [...bws].sort((a, b) => a - b);
  const median = sorted.length ? sorted[Math.floor(sorted.length / 2)] : 0;
  // GDDR6X hides marginal errors by retrying: bandwidth that sinks during a run is the early warning.
  const early = bws.slice(0, 3).sort((a, b) => a - b)[1] || bws[0] || 0;
  const late = bws.slice(-3).sort((a, b) => a - b)[1] || 0;
  return { bw: median, errors: tester.errors - start, lost: tester.lost, passes: n, slowed: bws.length >= 6 && late < early * 0.92 };
}

function mtProgressBar(frac, text) {
  $('#mtProgress').style.width = Math.round(Math.min(1, frac) * 100) + '%';
  $('#mtProgressText').textContent = text;
}

async function mtStart() {
  if (mt.running || !state) return;
  const live = window.chrome && window.chrome.webview;
  if (!VramTester.available() && live) {
    mtSet('fail', 'WebGPU unavailable', 'This copy of WebView2 has no WebGPU, so the GPU can\'t be tested from GPU Clocksmith. Update the Microsoft Edge WebView2 Runtime and try again.');
    return;
  }
  const tester = VramTester.available() && live ? new VramTester() : new FakeVramTester();
  Object.assign(mt, { running: true, stop: false, bws: [], steps: [], keepOffset: null, changed: false });
  $('#mtStart').disabled = true; $('#mtStop').disabled = false; $('#mtKeep').hidden = true;
  mtRenderSteps(); mtChart();
  const base = state.applied.tune.memOffset;
  mt.offsetNow = base;
  send({ type: 'memTestStart' });
  mtSet('run', 'Allocating video memory…', '');
  try {
    await tester.open(Number($('#mtAmount').value), () => { /* handled by tester.lost */ });
    $('#mtAdapter').textContent = 'Testing on ' + tester.adapterName;
    const gpuName = (state.gpu.name || '').toLowerCase().replace(/nvidia|geforce/g, '').trim();
    if (gpuName && !tester.adapterName.toLowerCase().includes(gpuName.split(' ').pop()))
      $('#mtAdapter').textContent += ` (not ${state.gpu.name}: Windows picked this GPU for WebGPU)`;
    $('#mtTested').textContent = fmt(tester.testedMb / 1024);

    if (mt.mode === 'current') {
      const secs = Number($('#mtDuration').value);
      $('#mtOffset').textContent = signed(base);
      mtSet('run', 'Testing ' + signed(base) + ' MHz', '');
      const r = await mtRun(tester, secs, (f, n, e) => mtProgressBar(f, `Pass ${n} · ${Math.round(f * secs)} of ${secs} s${e ? ` · ${e} errors` : ''}`));
      mtFinishCurrent(tester, r, base, secs);
    } else {
      await mtSearch(tester, base);
    }
  } catch (e) {
    mtSet('fail', 'Test couldn\'t run', String(e && e.message || e));
  } finally {
    tester.close();
    mt.running = false;
    $('#mtStart').disabled = false; $('#mtStop').disabled = true;
    // Always put the saved settings back; "Apply" on a search result then sets the offset it found.
    send({ type: 'memTestEnd', changed: mt.changed });
  }
}

function mtFinishCurrent(tester, r, offset, secs) {
  mtProgressBar(1, `${r.passes} passes`);
  let passed = !r.lost && r.errors === 0 && !mt.stop;
  let note = null;
  if (r.lost) { passed = false; mtSet('fail', 'FAIL', `The driver reset during the test at ${signed(offset)} MHz. Lower the memory offset.`); note = 'driver reset'; }
  else if (r.errors) {
    mtSet('fail', 'FAIL', `${fmt(r.errors)} memory errors at ${signed(offset)} MHz. Lower the memory offset and test again.`);
    note = tester.first ? `first at word ${tester.first.word}` : null;
  }
  else if (mt.stop) { mtSet('wait', 'Stopped', `No errors in ${r.passes} passes before you stopped it.`); return; }
  else if (r.slowed) { mtSet('pass', 'PASS', `No errors in ${r.passes} passes, but bandwidth fell during the run: the memory may be retrying transfers. Try 50 MHz lower and compare.`); note = 'bandwidth fell'; }
  else mtSet('pass', 'PASS', `No errors in ${r.passes} passes over ${fmt(tester.testedMb / 1024)} GB at ${signed(offset)} MHz.`);
  send({ type: 'memTestSave', memOffset: offset, memClock: metricValue('memClock'), seconds: secs, testedMb: tester.testedMb, errors: r.errors, bandwidth: r.bw, passed, note });
}

async function mtSearch(tester, base) {
  const from = Number($('#mtFrom').value), to = Number($('#mtTo').value), step = Number($('#mtStep').value), secs = Number($('#mtStepTime').value);
  const l = state.limits;
  const offsets = [];
  for (let o = from; o <= Math.min(to, l.memMax); o += step) offsets.push(o);
  if (!offsets.length) throw new Error('"Stop at" is below "Start at".');
  let best = null, lastGood = null, slower = 0;
  for (let i = 0; i < offsets.length && !mt.stop; i++) {
    const o = offsets[i];
    const res = await mtSetOffset(o);
    mt.changed = true;
    if (!res.ok) throw new Error(`Couldn't set ${signed(o)} MHz: ${res.error}`);
    mt.offsetNow = o;
    $('#mtOffset').textContent = signed(o);
    const row = { offset: o, state: 'run' };
    mt.steps.push(row); mtRenderSteps();
    mtSet('run', `Testing ${signed(o)} MHz`, `Step ${i + 1} of ${offsets.length}`);
    await new Promise(r => setTimeout(r, 1500)); // let the memory clock settle
    const r = await mtRun(tester, secs, (f, n, e) => mtProgressBar((i + f) / offsets.length, `Step ${i + 1} of ${offsets.length} · ${signed(o)} MHz · pass ${n}${e ? ` · ${e} errors` : ''}`));
    row.bw = r.bw; row.errors = r.errors;
    if (r.lost || r.errors) {
      row.state = 'fail'; row.note = r.lost ? 'driver reset' : null;
      mtRenderSteps();
      break;
    }
    if (mt.stop) { row.state = 'run'; row.note = 'stopped'; mtRenderSteps(); break; }
    if (best && r.bw < best.bw * 0.995) { row.state = 'warn'; row.note = `slower than ${signed(best.offset)} MHz`; slower++; }
    else { row.state = 'pass'; slower = 0; }
    lastGood = row;
    if (!best || r.bw > best.bw) best = row;
    mtRenderSteps();
    if (slower >= 2) break;
  }
  mtProgressBar(1, '');
  const failed = mt.steps.find(s => s.state === 'fail');
  if (!lastGood) {
    mtSet('fail', 'FAIL', `${signed(from)} MHz already failed. Start lower.`);
    send({ type: 'memTestSave', memOffset: from, seconds: secs, testedMb: tester.testedMb, errors: failed ? failed.errors || 0 : 0, bandwidth: failed ? failed.bw || 0 : 0, passed: false, note: 'search: first step failed' });
    return;
  }
  // Recommend the fastest error-free step: past it the memory spends time retrying.
  const pick = best;
  const why = failed ? `errors from ${signed(failed.offset)} MHz` : slower >= 2 ? 'bandwidth fell after it' : 'end of range';
  mtSet('pass', 'PASS', `Fastest error-free offset: ${signed(pick.offset)} MHz (${fmt(pick.bw)} GB/s; ${why}). Test it for 30 minutes on its own before relying on it.`);
  send({ type: 'memTestSave', memOffset: pick.offset, seconds: secs, testedMb: tester.testedMb, errors: 0, bandwidth: pick.bw, passed: true, note: `search ${signed(from)}…${signed(mt.steps[mt.steps.length - 1].offset)}: ${why}` });
  mt.keepOffset = pick.offset;
  $('#mtKeepText').textContent = `Your saved ${signed(base)} MHz is back. Apply ${signed(pick.offset)} MHz as your memory offset?`;
  $('#mtKeepBtn').textContent = `Apply ${signed(pick.offset)} MHz`;
  $('#mtKeep').hidden = false;
}

$('#mtStart').addEventListener('click', mtStart);
$('#mtStop').addEventListener('click', () => { mt.stop = true; $('#mtStop').disabled = true; });
$('#mtKeepBtn').addEventListener('click', () => {
  if (mt.keepOffset == null) return;
  send({ type: 'memTestEnd', keep: mt.keepOffset });
  $('#mtKeep').hidden = true;
  mt.keepOffset = null;
});
$('#mtClear').addEventListener('click', () => send({ type: 'memTestClear' }));

// ---------- Performance recording and Benchmark compare ----------
// Everything here is behind state.perfEnabled: with it off, renderPerf only hides the controls and
// nothing else in this section runs.

const CMP_METRICS = [
  ['fps', 'Average FPS', 'FPS', 'higher'], ['low1', '1% low FPS', 'FPS', 'higher'], ['low01', '0.1% low FPS', 'FPS', 'higher'],
  ['frametime', 'Frame time', 'ms', 'lower'], ['fpsPerWatt', 'Frames per watt', 'FPS/W', 'higher'],
  ['coreClock', 'Core clock', 'MHz', 'higher'], ['memClock', 'Memory clock', 'MHz', 'higher'], ['gpuVoltage', 'Core voltage', 'mV', 'lower'],
  ['power', 'Power draw', 'W', 'lower'], ['gpuTemp', 'GPU temperature', '°C', 'lower'], ['gpuUsage', 'GPU load', '%', null],
  ['fan', 'Fan speed', '%', 'lower'], ['fanRpm', 'Fan speed', 'RPM', 'lower'], ['vram', 'VRAM used', 'MB', null], ['memLoad', 'Memory controller load', '%', null],
  ['cpu', 'CPU usage', '%', null], ['cpuClock', 'CPU clock', 'MHz', null], ['ram', 'RAM used', 'MB', null]
];
const CMP_CHARTS = [['fps', 'FPS'], ['frametime', 'Frame time (ms)'], ['coreClock', 'Core clock (MHz)'], ['power', 'Power (W)'], ['gpuTemp', 'GPU temperature (°C)'], ['gpuVoltage', 'Core voltage (mV)'], ['memClock', 'Memory clock (MHz)'], ['fan', 'Fan (%)']];

let perfTimer = null, cmpData = null, cmpViewed = false;

function fmtDur(sec) {
  sec = Math.max(0, Math.round(sec));
  const m = Math.floor(sec / 60), s = sec % 60;
  return m >= 60 ? `${Math.floor(m / 60)}:${String(m % 60).padStart(2, '0')}:${String(s).padStart(2, '0')}` : `${m}:${String(s).padStart(2, '0')}`;
}

function renderPerf(s) {
  const on = !!s.perfEnabled;
  $('#perfBox').hidden = !on;
  $('#navCompare').hidden = !on;
  $('#setPerf').checked = on;
  if (!on) {
    if (perfTimer) { clearInterval(perfTimer); perfTimer = null; }
    if (currentPage === 'compare') showPage('tune');
    return;
  }
  const p = s.perf || {};
  const rec = !!p.recording;
  $('#perfBox').classList.toggle('rec', rec);
  $('#perfPlay').disabled = rec || !s.gpu.available;
  $('#perfStop').disabled = !rec;
  const next = p.a ? 'B' : 'A';
  $('#perfRunA').className = 'perf-run' + (rec && next === 'A' ? ' now' : p.a ? ' have' : '');
  $('#perfRunB').className = 'perf-run' + (rec && next === 'B' ? ' now' : p.b ? ' have' : '');
  $('#perfRunA').title = p.a ? `Run A: ${p.a.start}, ${fmtDur(p.a.seconds)}${p.a.game ? ' · ' + p.a.game : ''}` : 'Run A: not recorded yet';
  $('#perfRunB').title = p.b ? `Run B: ${p.b.start}, ${fmtDur(p.b.seconds)}${p.b.game ? ' · ' + p.b.game : ''}` : 'Run B: not recorded yet';
  $('#perfHint').textContent = rec ? `Recording run ${next}…`
    : !p.a ? 'Press play when your benchmark starts, stop when it ends. That is run A.'
    : !p.b ? 'Change your GPU settings, then record the same benchmark as run B.'
    : 'Both runs ready. Open Benchmark compare. Recording again replaces B.';
  const tick = () => { $('#perfTime').textContent = rec ? '● ' + fmtDur((Date.now() - p.startedAt) / 1000) : ''; };
  tick();
  if (perfTimer) { clearInterval(perfTimer); perfTimer = null; }
  if (rec) perfTimer = setInterval(tick, 1000);
  if (currentPage === 'compare') renderCompareShell(s);
}

$('#perfPlay').addEventListener('click', () => send({ type: 'perfToggle' }));
$('#perfStop').addEventListener('click', () => send({ type: 'perfToggle' }));
$('#setPerf').addEventListener('change', e => send({ type: 'perfEnabled', value: e.target.checked }));
$('#cmpDelete').addEventListener('click', () => { cmpViewed = false; cmpData = null; send({ type: 'perfDiscard' }); });

function onPageChangeForCompare(from, to) {
  if (!state || !state.perfEnabled) return;
  if (to === 'compare') { cmpData = null; renderCompareShell(state); if (state.perf && state.perf.a && state.perf.b) send({ type: 'perfCompare' }); }
  // Leaving after the comparison was shown: delete both runs.
  if (from === 'compare' && to !== 'compare' && cmpViewed) { cmpViewed = false; cmpData = null; send({ type: 'perfDiscard' }); }
}

function renderCompareShell(s) {
  const p = s.perf || {};
  const ready = p.a && p.b && !p.recording;
  $('#cmpEmpty').hidden = !!(ready && cmpData);
  $('#cmpBody').hidden = !(ready && cmpData);
  $('#cmpEmptyText').textContent = p.recording ? 'Recording… stop it first.'
    : !p.a ? 'No recordings yet. Press play under "Performance recording" in the sidebar (or Ctrl+Alt+R) when your benchmark starts, and stop when it ends.'
    : !p.b ? 'Run A is saved. Change your GPU settings, run the same benchmark and record it as run B.'
    : 'Loading…';
}

function cmpRunCard(r, tag, other) {
  const keys = [...new Set([...Object.keys(r.settings || {}), ...Object.keys(other.settings || {})])];
  return `<h3><span class="cmp-tag ${tag.toLowerCase()}">${tag}</span>${escapeHtml(r.start)}</h3>
    <span class="hint">${fmtDur(r.seconds)} · ${r.samples} samples${r.game ? ' · ' + escapeHtml(r.game) : ''} · ${escapeHtml(r.gpu)}</span>
    <div class="cmp-set">${keys.map(k => {
      const v = (r.settings || {})[k], o = (other.settings || {})[k];
      return `<span>${escapeHtml(k)}</span><b class="${v !== o ? 'diff' : ''}">${escapeHtml(v == null ? '–' : v)}</b>`;
    }).join('')}</div>`;
}

function renderCompare(m) {
  if (!m.a || !m.b) { cmpData = null; renderCompareShell(state); return; }
  cmpData = m;
  cmpViewed = true;
  renderCompareShell(state);
  $('#cmpA').innerHTML = cmpRunCard(m.a, 'A', m.b);
  $('#cmpB').innerHTML = cmpRunCard(m.b, 'B', m.a);
  const rows = CMP_METRICS.filter(([k]) => m.a.stats[k] || m.b.stats[k]);
  const dec = v => v == null ? '–' : Math.abs(v) >= 100 ? fmt(v) : (Math.round(v * 10) / 10).toString();
  let html = '<div class="head name">Metric</div><div class="head">A</div><div class="head">B</div><div class="head">Change</div><div class="head">B min / max</div>';
  rows.forEach(([k, name, unit, better]) => {
    const a = m.a.stats[k], b = m.b.stats[k];
    const av = a ? a.avg : null, bv = b ? b.avg : null;
    let delta = '–', cls = '';
    if (av != null && bv != null && av !== 0) {
      const pct = (bv - av) / Math.abs(av) * 100;
      delta = (pct > 0 ? '+' : '') + (Math.round(pct * 10) / 10) + ' %';
      if (better && Math.abs(pct) >= 0.5) cls = (better === 'higher') === (pct > 0) ? 'better' : 'worse';
    }
    html += `<div class="name">${escapeHtml(name)} <span class="hint">${unit}</span></div><div>${dec(av)}</div><div>${dec(bv)}</div>
      <div class="cmp-delta ${cls}">${delta}</div><div class="sub">${b ? dec(b.min) + ' / ' + dec(b.max) : '–'}</div>`;
  });
  // FPS percentiles from every sample (lowest 1% of samples), useful when the game reports no 1% low.
  if (m.a.stats.fps && m.b.stats.fps) {
    const a = m.a.stats.fps.p1, b = m.b.stats.fps.p1, pct = a ? (b - a) / a * 100 : 0;
    html += `<div class="name">Lowest 1% of FPS samples <span class="hint">FPS</span></div><div>${dec(a)}</div><div>${dec(b)}</div>
      <div class="cmp-delta ${Math.abs(pct) >= 0.5 ? (pct > 0 ? 'better' : 'worse') : ''}">${a ? (pct > 0 ? '+' : '') + Math.round(pct * 10) / 10 + ' %' : '–'}</div><div class="sub"></div>`;
  }
  $('#cmpTable').innerHTML = html;

  $('#cmpCharts').innerHTML = CMP_CHARTS.filter(([k]) => m.a.series[k] || m.b.series[k]).map(([k, title]) =>
    `<div class="card cmp-chart"><div class="card-head"><span class="card-title">${title}</span>
      <span class="cmp-legend"><span><i style="background:rgba(170,180,190,.75)"></i>A</span><span><i style="background:var(--accent)"></i>B</span></span></div>
      <svg viewBox="0 0 400 150" preserveAspectRatio="none" data-key="${k}"></svg></div>`).join('');
  $$('#cmpCharts svg').forEach(svg => {
    const k = svg.dataset.key;
    const runs = [[m.a, 'la'], [m.b, 'lb']].map(([r, cls]) => ({ cls, t: r.t, v: r.series[k] || [], dur: r.t.length ? r.t[r.t.length - 1] : 1 }));
    const vals = runs.flatMap(r => r.v.filter(x => x != null));
    if (!vals.length) return;
    let lo = Math.min(...vals), hi = Math.max(...vals);
    const title = svg.parentElement.querySelector('.card-title');
    title.textContent += ` · ${fmt(lo)}–${fmt(hi)}`;
    const pad = (hi - lo) * 0.08 || 1; lo -= pad; hi += pad;
    const dur = Math.max(...runs.map(r => r.dur)) || 1;
    [0.25, 0.5, 0.75].forEach(f => svgEl('line', { class: 'gl', x1: 0, x2: 400, y1: 150 * f, y2: 150 * f }, svg));
    runs.forEach(r => {
      const pts = [];
      r.v.forEach((x, i) => { if (x != null) pts.push(`${(r.t[i] / dur * 400).toFixed(1)},${(150 - (x - lo) / (hi - lo) * 150).toFixed(1)}`); });
      if (pts.length) svgEl('polyline', { class: r.cls, points: pts.join(' ') }, svg);
    });
  });
}

host.addEventListener('message', e => {
  const m = e.data;
  if (m.type === 'state') render(m);
  else if (m.type === 'sample') renderSample(m);
  else if (m.type === 'history') renderHistory(m.items);
  else if (m.type === 'notice') toast(m.text, m.kind);
  else if (m.type === 'importPreview') renderImportPreview(m);
  else if (m.type === 'importMissing') renderImportMissing(m.reason);
  else if (m.type === 'probeResult') renderProbe(m);
  else if (m.type === 'sensors') renderSensorMessage(m);
  else if (m.type === 'caseFans') { caseState = m.state; if (state) state.caseFans = m.state; if (currentPage === 'casefans') renderCaseFans(false); }
  else if (m.type === 'openCurve') openCurve();
  else if (m.type === 'showPage') showPage(m.page);       // embedded: the native sidebar switched page ('none' = a native page)
  else if (m.type === 'syncNext') syncNext = true;       // embedded: GPU switched or settings imported natively
  else if (m.type === 'perfCompare') { if (state && state.perfEnabled && currentPage === 'compare') renderCompare(m); }
  else if (m.type === 'memTestOffsetDone') { if (mtOffsetResolve) { const r = mtOffsetResolve; mtOffsetResolve = null; r(m); } }
  else if (m.type === 'verify') { if (state && m.gpu === state.gpu.key) { state.verify = m.verify; renderVerify(m.verify, state.gpu.tunable); } }
});

send({ type: 'ready' });

// Deep link to a page, e.g. index.html#osd
if (location.hash.length > 1 && $(`.nav-item[data-page="${location.hash.slice(1)}"]`)) showPage(location.hash.slice(1));

// ---------- Browser preview ----------

function createMockHost() {
  const listeners = [];
  const emit = data => listeners.forEach(fn => fn({ data: JSON.parse(JSON.stringify(data)) }));
  const metrics = [
    ['fps', 'Frame rate', 'FPS', 'FPS'], ['frametime', 'Frame time', 'Frame time', 'ms'], ['low1', '1% low frame rate', '1% low', 'FPS'],
    ['gpuTemp', 'GPU temperature', 'GPU temp', '°C'], ['gpuUsage', 'GPU usage', 'GPU load', '%'], ['coreClock', 'Core clock', 'Core', 'MHz'],
    ['memClock', 'Memory clock', 'Memory', 'MHz'], ['power', 'Power draw', 'Power', 'W'], ['powerPct', 'Power (% of default)', 'Power', '%'],
    ['fan', 'Fan speed', 'Fan', '%'], ['vram', 'VRAM used', 'VRAM', 'MB'], ['memLoad', 'Memory controller load', 'Mem load', '%'],
    ['video', 'Video engine load', 'Video', '%'], ['cpu', 'CPU usage', 'CPU', '%'], ['ram', 'RAM used', 'RAM', 'MB'],
    ['low01', '0.1% low frame rate', '0.1% low', 'FPS'], ['fpsPerWatt', 'Frames per watt', 'FPS/W', 'FPS/W'], ['gpuVoltage', 'Core voltage', 'Voltage', 'mV'],
    ['fanRpm', 'Fan speed (RPM)', 'Fan', 'RPM'], ['cpuClock', 'CPU clock', 'CPU clock', 'MHz'], ['cpuTemp', 'CPU temperature', 'CPU temp', '°C'], ['cpuMaxCore', 'Busiest CPU core', 'CPU core', '%']
  ].map(([key, name, shortName, unit]) => ({ key, name, shortName, unit }));
  const curve = DEFAULT_CURVE.map(([temp, speed]) => ({ temp, speed }));
  const tuneDefault = { coreOffset: 0, memOffset: 0, powerPct: 100, tempLimit: 83, maxClock: 0, minClock: 0 };
  const detected = [
    { key: '10DE-2702-51601462-0', name: 'NVIDIA GeForce RTX 4080 SUPER', vendor: 'nvidia', integrated: false, vramMb: null, tunable: true },
    { key: '8086-56A0-10208086-0', name: 'Intel(R) Arc(TM) A770 Graphics', vendor: 'intel', integrated: false, vramMb: 16288, tunable: false },
    { key: '1002-164E-D0001458-0', name: 'AMD Radeon(TM) Graphics', vendor: 'amd', integrated: true, vramMb: 512, tunable: false }
  ];
  // Same rules as the app: tunable cards start on, monitor-only cards start off; the switcher lists the cards that are on.
  const ignored = new Set(detected.filter(g => !g.tunable).map(g => g.key));
  const switchable = () => detected.filter(g => !ignored.has(g.key));
  const allGpusState = () => { const sw = switchable(); return detected.map(g => Object.assign({}, g, { ignored: ignored.has(g.key), inSwitcher: sw.includes(g) })); };
  const gpus = switchable();
  const nvLimits = { canCore: true, coreMin: -1000, coreMax: 1000, canMem: true, memMin: -1000, memMax: 3000, canPower: true, powerMinPct: 63, powerMaxPct: 112, powerDefaultW: 320, powerMinW: 200, powerMaxW: 357, canTemp: true, tempMin: 65, tempMax: 90, tempDefault: 83, canLock: true, clockMin: 210, clockMax: 3105, boostClock: 2550, canMemLock: true, memClockMin: 405, memClockMax: 11501, canFan: true, fanCount: 2, fanMin: 30, fanMax: 100 };
  const nvApplied = { tune: { coreOffset: 150, memOffset: 1000, powerPct: 110, tempLimit: 83, maxClock: 0, minClock: 0, memMaxClock: 0, memMinClock: 0 }, fanMode: 'curve', fanFixed: 55, fanCurve: curve, fanHysteresis: 3, fanSync: true, fanExtra: [] };
  const details = { 'CUDA cores': '10,240', 'Memory bus': '256-bit', 'PCIe (max)': 'Gen 4 x16', 'Rated boost clock': '2550 MHz', 'Highest curve clock': '3105 MHz', 'Memory clock (max)': '11501 MHz', 'Power limit range': '200–357 W (default 320 W)', 'Slowdown temperature': '87 °C', 'Shutdown temperature': '92 °C', 'Memory temperature limit': '95 °C', 'Fans': '2 (manual range 30–100%)', 'VBIOS': '95.03.45.40.A7' };
  const accents = { nvidia: '#76B900', amd: '#E8262E', intel: '#2B8CFF' };
  // A plausible RTX 40-series curve: 0.70–1.10 V, stock clock rising to ~2.85 GHz.
  const vfPoints = [];
  for (let i = 0; i < 65; i++) {
    const mv = Math.round(700 + i * 6.25);
    const stock = Math.round((780 + 2070 * Math.pow((mv - 690) / 420, 0.72)) / 15) * 15;
    vfPoints.push({ mv, stock: Math.min(stock, 2880), delta: 0 });
  }
  const vfState = () => ({ status: mockVfStatus, reason: mockVfStatus === 'needsTest' ? 'A one-time self-test is needed.' : '', points: vfPoints.map(p => ({ mv: p.mv, stock: p.stock, delta: deltaAt(p.mv) })), canLock: true, lockedMv: mockLock, canVoltageBoost: true, voltageBoost: s.applied.tune.voltageBoost || 0 });
  let mockVfStatus = 'needsTest', mockLock = null;
  const deltaAt = mv => {
    const c = s.applied.tune.curveDeltas;
    if (!c) return s.applied.tune.coreOffset;
    const d = c.reduce((a, b) => Math.abs(b.mv - mv) < Math.abs(a.mv - mv) ? b : a);
    return Math.abs(d.mv - mv) <= 6 ? d.mhz : 0;
  };
  const gpuState = g => g.tunable
    ? { available: true, tunable: true, error: null, key: g.key, vendor: g.vendor, name: g.name, integrated: g.integrated, driver: '566.36', vbios: '95.03.45.40.A7', pcie: 'PCIe 4.0 x16' }
    : { available: true, tunable: false, error: null, key: g.key, vendor: g.vendor, name: g.name, integrated: g.integrated, driver: null, vbios: null, pcie: null };
  const s = {
    type: 'state', version: '1.7.1', admin: true, verifyIntervalSec: 30, autoReapply: false, accent: accents.nvidia, gpus, allGpus: allGpusState(),
    details, clockLock: null, fanCount: 2, syncSimilar: true, similarCount: 0, reapplyOnResume: true, crashGuard: true, startupDelaySec: 10,
    gpu: gpuState(gpus[0]),
    limits: nvLimits,
    defaults: Object.assign({}, tuneDefault),
    applied: nvApplied,
    activeProfile: 1,
    profiles: [
      { name: 'Gaming', state: { tune: { coreOffset: 150, memOffset: 1000, powerPct: 110, tempLimit: 83 }, fanMode: 'curve', fanFixed: 55, fanCurve: curve, fanHysteresis: 3 } },
      { name: 'Quiet', state: { tune: { coreOffset: 0, memOffset: 0, powerPct: 80, tempLimit: 75 }, fanMode: 'auto', fanFixed: 40, fanCurve: curve, fanHysteresis: 3 } },
      null, null, null
    ],
    applyAtStartup: true, startupProfile: 0, boostPeak: 3030, boostLockMv: null, perfEnabled: true, perf: { recording: false, startedAt: 0, samples: 0, a: null, b: null },
    graphs: ['fps', 'frametime', 'low1', 'gpuTemp', 'gpuUsage', 'coreClock', 'gpuVoltage', 'memClock', 'power', 'fan', 'vram', 'cpu', 'cpuClock', 'ram', 'hw:/gpu-nvidia/0/temperature/2'],
    hardwareSensors: true, hwStatus: '214 readings from 18 devices.', pawnIo: true, legacySensorsRemoved: 0, trayItems: ['cpuTemp', 'gpuTemp'],
    metricNames: [{ key: 'hw:/gpu-nvidia/0/temperature/2', name: 'GPU Hot Spot', shortName: 'GPU Hot Spot', unit: '°C' }],
    caseFans: null,
    osd: { enabled: true, items: ['fps', 'frametime', 'low1', 'gpuTemp', 'gpuUsage', 'coreClock', 'memClock', 'power', 'vram', 'cpu'], corner: 'tl', offsetX: 16, offsetY: 16, scale: 1, opacity: 0.6, accent: 'auto', mode: 'pinned', locked: false, floatX: 60, floatY: 60, track: '', graph: true, onlyInGames: true, hideFromCapture: false, compatibleWindow: false, exclude: ['chrome', 'msedge', 'firefox', 'discord'] },
    frameCapture: { running: true, error: null },
    hotkeys: { nextGpu: { mods: 3, key: 71, text: 'Ctrl + Alt + G' }, osd: { mods: 3, key: 79, text: 'Ctrl + Alt + O' }, profile1: { mods: 3, key: 49, text: 'Ctrl + Alt + 1' }, profile2: { mods: 3, key: 50, text: 'Ctrl + Alt + 2' }, profile3: { mods: 3, key: 51, text: 'Ctrl + Alt + 3' }, profile4: { mods: 3, key: 52, text: 'Ctrl + Alt + 4' }, profile5: { mods: 3, key: 53, text: 'Ctrl + Alt + 5' }, reset: { mods: 0, key: 0, text: '' } },
    hotkeyFailures: [], metrics, pollMs: 1000, vf: null, logEnabled: false, logFolder: 'C:\\Users\\you\\Documents\\GPU Clocksmith Logs', logFile: null,
    startWithWindows: true, startMinimized: false, closeToTray: true, error: null
  };
  // ?nooffsets simulates a driver where NVML can't reach the core/memory offsets.
  const mockFlags = new URLSearchParams(location.search);
  if (mockFlags.has('nooffsets')) {
    Object.assign(nvLimits, { canCore: false, coreReason: "The driver didn't report a core clock offset (NVML VF offset: Not Supported; NVML clock offsets: Not Supported). NVAPI P-states: the driver marks this offset read-only.", canMem: false, memReason: "The driver didn't report a memory clock offset (NVML VF offset: Not Supported; NVML clock offsets: Not Supported)." });
  } else Object.assign(nvLimits, { coreVia: 'NVML', memVia: 'NVML' });
  const mockVerify = () => {
    if (!s.gpu.tunable) return null;
    const a = s.applied, t = a.tune, l = nvLimits, items = [];
    const sg = v => (v > 0 ? '+' : '') + v + ' MHz';
    const curveOn = t.curveDeltas && t.curveDeltas.length && t.curveEnabled !== false;
    if (l.canCore) items.push({ key: 'core', name: 'Core clock offset', expected: sg(curveOn ? 0 : t.coreOffset), actual: sg(curveOn ? 0 : t.coreOffset), state: 'ok' });
    if (l.canMem) items.push({ key: 'mem', name: 'Memory clock offset', expected: sg(t.memOffset), actual: sg(t.memOffset), state: 'ok' });
    { const w = (t.powerW || Math.round(3.2 * t.powerPct)) + ' W'; items.push({ key: 'power', name: 'Power limit', expected: w, actual: w, state: 'ok' }); }
    items.push({ key: 'temp', name: 'Temperature limit', expected: t.tempLimit + ' °C', actual: t.tempLimit + ' °C', state: 'ok' });
    if (mockVfStatus === 'ready' && curveOn) items.push({ key: 'curve', name: 'V/F curve', expected: curveOn ? t.curveDeltas.length + ' custom points' : 'stock (no per-point offsets)', actual: 'all 74 points match', state: 'ok' });
    if (t.maxClock || t.minClock) items.push({ key: 'clockRange', name: 'Core clock range', expected: `${t.minClock || l.clockMin}–${t.maxClock || l.clockMax} MHz`, actual: 'set', state: 'sent', note: 'The driver has no way to read a clock range back.' });
    for (let i = 0; i < 2; i++) {
      const auto = a.fanMode === 'auto';
      items.push({ key: 'fan' + i, name: 'Fan ' + (i + 1), expected: auto ? "card's own curve" : '48 %', actual: auto ? "card's own curve" : (mockFlags.has('drift') && i === 1 ? '62 %' : '48 %'), state: auto ? 'ok' : (mockFlags.has('drift') && i === 1 ? 'mismatch' : 'ok') });
    }
    const problems = items.filter(i => i.state === 'mismatch' || i.state === 'failed').length;
    const now = new Date();
    return { status: problems ? 'problem' : 'ok', at: now.toTimeString().slice(0, 8), problems, verified: items.filter(i => i.state === 'ok').length, unreadable: items.filter(i => i.state === 'sent').length, items };
  };
  s.verify = mockVerify();
  // Case fans: a motherboard with four headers and a fan hub, as LibreHardwareMonitor reports them.
  const cfCurve = () => [[30, 30], [50, 40], [60, 50], [70, 65], [80, 85], [90, 100]].map(([temp, speed]) => ({ temp, speed }));
  const cfChan = (id, name, device, mode, fixed, rpmAt100) => ({ id, name, device, percent: null, rpm: null, min: 0, max: 100, commanded: null, mode, fixed, curve: cfCurve(), hysteresis: 3, source: 'cpu', rpmAt100 });
  const board = 'MSI MAG X670E TOMAHAWK WIFI (MS-7E12) · Nuvoton NCT6687D';
  s.caseFans = {
    available: true, pawnIo: true, pawnIoVersion: '2.2.0', status: '214 readings from 18 devices.', override: 'normal', quietPercent: 35, quietLimit: 80, quietSuspended: false,
    channels: [cfChan('/lpc/nct6687d/0/control/0', 'CPU Fan', board, 'curve', 50, 1900), cfChan('/lpc/nct6687d/0/control/1', 'Pump Fan', board, 'fixed', 80, 2800),
               cfChan('/lpc/nct6687d/0/control/2', 'System Fan #1', board, 'curve', 50, 1500), cfChan('/lpc/nct6687d/0/control/3', 'System Fan #2', board, 'auto', 50, 1500)],
    sources: [{ key: 'hw:/amdcpu/0/temperature/2', name: 'Core (Tctl/Tdie)', group: 'CPU: AMD Ryzen 7 7800X3D' }, { key: 'hw:/gpu-nvidia/0/temperature/2', name: 'GPU Hot Spot', group: 'GPU: NVIDIA GeForce RTX 4080 SUPER' }, { key: 'hw:/lpc/nct6687d/0/temperature/2', name: 'VRM MOS', group: 'Motherboard: ' + board }]
  };
  const caseTick = () => {
    const cf = s.caseFans, cpuT = 66;
    cf.channels.forEach(c => {
      let pct = cf.override === 'full' ? 100 : cf.override === 'quiet' ? cf.quietPercent
        : c.mode === 'fixed' ? c.fixed : c.mode === 'curve' ? (() => { const p = c.curve; if (cpuT <= p[0].temp) return p[0].speed; for (let i = 1; i < p.length; i++) if (cpuT <= p[i].temp) return p[i - 1].speed + (p[i].speed - p[i - 1].speed) * (cpuT - p[i - 1].temp) / (p[i].temp - p[i - 1].temp); return p[p.length - 1].speed; })() : 42;
      c.commanded = c.mode === 'auto' && cf.override === 'normal' ? null : Math.round(pct);
      c.percent = Math.round(pct);
      c.rpm = Math.round(c.rpmAt100 * pct / 100 + Math.random() * 12);
    });
    return { type: 'caseFans', state: cf };
  };
  // Benchmark compare: two pretend runs, B with +150 core and +1000 memory.
  const mockPerfRuns = { a: null, b: null };
  const mockRun = (tuned, secs) => {
    const n = 300, t = [], series = { fps: [], low1: [], frametime: [], coreClock: [], power: [], gpuTemp: [], gpuVoltage: [], memClock: [], fan: [], gpuUsage: [] };
    for (let i = 0; i < n; i++) {
      const scene = 1 + 0.12 * Math.sin(i / 23) + (i > 180 && i < 220 ? -0.18 : 0);
      const fps = (tuned ? 121 : 113) * scene + (Math.random() - 0.5) * 4;
      t.push(i * 0.5);
      series.fps.push(fps); series.low1.push(fps * 0.78); series.frametime.push(1000 / fps);
      series.coreClock.push((tuned ? 2955 : 2805) + (Math.random() - 0.5) * 30); series.power.push((tuned ? 318 : 301) + (Math.random() - 0.5) * 12);
      series.gpuTemp.push(Math.min(tuned ? 68 : 66, 52 + i * 0.08)); series.gpuVoltage.push((tuned ? 1045 : 1050) + (Math.random() - 0.5) * 10);
      series.memClock.push(tuned ? 12001 : 11501); series.fan.push(Math.min(55, 35 + i * 0.07)); series.gpuUsage.push(97 + Math.random() * 2);
    }
    const stats = {};
    for (const [k, v] of Object.entries(series)) { const o = [...v].sort((x, y) => x - y); stats[k] = { avg: v.reduce((x, y) => x + y, 0) / v.length, min: o[0], max: o[o.length - 1], p1: o[Math.floor(o.length * 0.01)], p99: o[Math.floor(o.length * 0.99)], n: v.length }; }
    return { start: new Date().toTimeString().slice(0, 8), seconds: secs, gpu: 'NVIDIA GeForce RTX 4080 SUPER', game: 'Cyberpunk2077.exe', samples: n, t, series, stats,
      settings: { 'Core clock': tuned ? '+150 MHz' : '0 MHz', 'Memory clock': tuned ? '+1000 MHz' : '0 MHz', 'Power limit': tuned ? '357 W' : '320 W', 'Temperature limit': '83 °C', 'Fans': "card's own curve" } };
  };
  let t0 = Date.now(), tick = 0;
  const sample = () => {
    tick++;
    const a = s.applied.tune, load = s.gpu.tunable ? 92 + Math.random() * 7 : 12 + Math.random() * 6;
    const temp = 61 + Math.sin(tick / 20) * 4 + Math.random();
    const fps = 138 + Math.sin(tick / 7) * 9 + Math.random() * 4;
    let fan = 0;
    if (s.applied.fanMode === 'fixed') fan = s.applied.fanFixed;
    else {
      const c = s.applied.fanCurve; fan = c[c.length - 1].speed;
      for (let i = 1; i < c.length; i++) if (temp <= c[i].temp) { fan = c[i - 1].speed + (c[i].speed - c[i - 1].speed) * (temp - c[i - 1].temp) / (c[i].temp - c[i - 1].temp); break; }
      if (temp <= c[0].temp) fan = c[0].speed;
    }
    const power = 300 * a.powerPct / 100 * (0.9 + Math.random() * 0.08);
    return {
      type: 'sample', t: t0 + tick * 1000,
      values: s.gpu.tunable
        ? { 'hw:/gpu-nvidia/0/temperature/2': temp + 11.5, cpuTemp: 62 + Math.random() * 6, low01: fps * 0.7, fpsPerWatt: fps / power, gpuVoltage: mockLock || Math.min(1100, 1040 + Math.random() * 15), fanRpm: fan * 30, cpuClock: 4850 + Math.random() * 100, cpuMaxCore: 70 + Math.random() * 20, fps, frametime: 1000 / fps, low1: fps * 0.82, gpuTemp: temp, gpuUsage: load, coreClock: Math.min(a.maxClock || 9999, 2700 + a.coreOffset * 0.9 + Math.random() * 30), memClock: 11501 + a.memOffset / 2, power, powerPct: power / 3.2, fan, vram: 9100 + Math.random() * 200, memLoad: 40 + Math.random() * 8, video: 0, cpu: 30 + Math.random() * 15, ram: 17800 + Math.random() * 100 }
        : { fps, frametime: 1000 / fps, low1: fps * 0.82, gpuTemp: s.gpu.vendor === 'intel' ? 48 + Math.random() : null, gpuUsage: load, coreClock: s.gpu.vendor === 'intel' ? 2400 : null, memClock: null, power: null, powerPct: s.gpu.vendor === 'intel' ? 21 : null, fan: null, vram: 1200 + Math.random() * 40, memLoad: null, video: 0, cpu: 30 + Math.random() * 15, ram: 17800 + Math.random() * 100 },
      limits: power > 330 ? ['Power'] : [], pstate: 0, coreOffset: a.coreOffset, memOffset: a.memOffset, tempLimit: a.tempLimit,
      powerLimitW: a.powerW || 3.2 * a.powerPct, vramTotal: 16376, ramTotal: 32704, fanTarget: fan, fanCommanded: s.applied.fanMode === 'auto' ? null : Math.round(fan), voltageSource: 'NVAPI', fanRpmSource: 'system sensors', fanRpms: [fan * 30, fan * 30 + 12, fan * 29.5],
      game: { name: 'Cyberpunk2077', fps },
      apps: ['Cyberpunk2077', 'obs64']
    };
  };
  const toState = st => ({ fanSync: st.fanSync, fanExtra: st.fanExtra, tune: { coreOffset: st.core, curveEnabled: st.curveOn !== false, powerW: st.powerW || 0, memOffset: st.mem, powerPct: st.power, tempLimit: st.temp, maxClock: st.maxClock, minClock: st.minClock, memMaxClock: st.memMaxClock, memMinClock: st.memMinClock, curveDeltas: st.curve, voltageBoost: st.voltageBoost }, fanMode: st.fanMode, fanFixed: st.fanFixed, fanCurve: st.fanCurve, fanHysteresis: st.hysteresis, fanStop: !!st.fanStop, fanStopBelow: st.fanStopBelow == null ? 30 : st.fanStopBelow });
  let sensorsOpen = false;
  const sensorsMsg = () => {
    const v = sample().values;
    const builtin = metrics.map(m => ({ key: m.key, name: m.name, shortName: m.shortName, unit: m.unit, decimals: m.key === 'frametime' ? 1 : 0, value: v[m.key] ?? null }));
    const hw = (name, items) => ({ name: 'Hardware · ' + name, items: items.map(([id, n, u, val, d]) => ({ key: 'hw:' + id, name: n, shortName: n.slice(0, 16), unit: u, decimals: d || 0, value: val })) });
    return { type: 'sensors', status: s.hwStatus, groups: [
      { name: 'Frame rate', items: builtin.filter(m => ['fps', 'frametime', 'low1', 'low01', 'fpsPerWatt'].includes(m.key)) },
      { name: 'GPU', items: builtin.filter(m => !['fps', 'frametime', 'low1', 'low01', 'fpsPerWatt', 'cpu', 'ram', 'cpuClock', 'cpuMaxCore', 'cpuTemp'].includes(m.key)) },
      { name: 'CPU and system', items: builtin.filter(m => ['cpu', 'ram', 'cpuClock', 'cpuMaxCore', 'cpuTemp'].includes(m.key)) },
      hw('CPU: AMD Ryzen 7 7800X3D', [['/amdcpu/0/temperature/2', 'Core (Tctl/Tdie)', '°C', 71.4, 1], ['/amdcpu/0/temperature/3', 'CCD1 (Tdie)', '°C', 68.9, 1], ['/amdcpu/0/voltage/0', 'Core (SVI2 TFN)', 'V', 1.112, 3], ['/amdcpu/0/power/0', 'Package', 'W', 74.2, 1]]),
      hw('GPU: NVIDIA GeForce RTX 4080 SUPER', [['/gpu-nvidia/0/temperature/2', 'GPU Hot Spot', '°C', 74.5, 1], ['/gpu-nvidia/0/temperature/3', 'GPU Memory Junction', '°C', 70, 1], ['/gpu-nvidia/0/power/0', 'GPU Package', 'W', 302.1, 1]]),
      hw('Motherboard: MSI MAG X670E TOMAHAWK WIFI (MS-7E12) · Nuvoton NCT6687D', [['/lpc/nct6687d/0/temperature/1', 'System', '°C', 38, 1], ['/lpc/nct6687d/0/temperature/2', 'VRM MOS', '°C', 52, 1], ['/lpc/nct6687d/0/fan/0', 'CPU Fan', 'RPM', 1180, 0], ['/lpc/nct6687d/0/fan/2', 'System Fan #1', 'RPM', 820, 0]])
    ] };
  };
  setInterval(() => { emit(sample()); if (sensorsOpen) emit(sensorsMsg()); emit(caseTick()); }, 1000);
  return {
    addEventListener: (_, fn) => listeners.push(fn),
    postMessage(msg) {
      switch (msg.type) {
        case 'ready': {
          s.vf = vfState();
          emit(s);
          const items = [];
          for (let i = 0; i < 120; i++) items.push(sample());
          emit({ type: 'history', items: items.map(x => ({ t: x.t, values: x.values })) });
          return;
        }
        case 'ignoreGpu': {
          if (msg.value) ignored.add(msg.key); else ignored.delete(msg.key);
          s.gpus = switchable(); s.allGpus = allGpusState();
          const name = detected.find(x => x.key === msg.key).name;
          if (!s.gpus.some(x => x.key === s.gpu.key) && s.gpus.length) { this.postMessage({ type: 'gpu', key: s.gpus[0].key }); }
          emit(s); emit({ type: 'notice', text: msg.value ? `${name} is hidden and left alone` : `${name} is now in the GPU switcher`, kind: 'ok' });
          return;
        }
        case 'gpu': {
          const g = s.gpus.find(x => x.key === msg.key); if (!g) return;
          s.gpu = gpuState(g); s.accent = accents[g.vendor]; s.details = g.tunable ? details : null; s.fanCount = g.tunable ? 2 : 0;
          s.limits = g.tunable ? nvLimits : null;
          s.vf = g.tunable ? vfState() : null;
          s.defaults = g.tunable ? Object.assign({}, tuneDefault) : null;
          s.applied = g.tunable ? nvApplied : { tune: Object.assign({}, tuneDefault), fanMode: 'auto', fanFixed: 50, fanCurve: curve, fanHysteresis: 3, fanSync: true, fanExtra: [] };
          s.activeProfile = g.tunable ? 1 : 0;
          s.verify = mockVerify();
          emit(s); emit({ type: 'history', items: [] }); emit({ type: 'notice', text: 'Now showing ' + g.name, kind: 'ok' });
          return;
        }
        case 'abImport':
          setTimeout(() => emit({
            type: 'importPreview', file: 'C:\\Program Files (x86)\\MSI Afterburner\\Profiles\\VEN_10DE&DEV_2702&SUBSYS_51601462&REV_A1&BUS_1&DEV_0&FN_0.cfg',
            gpu: s.gpu.name, empty: false,
            startup: { tune: { coreOffset: 180, memOffset: 1200, powerPct: 110, tempLimit: 83, maxClock: 0, minClock: 0 }, fanMode: 'curve', fanFixed: 50, fanCurve: curve, fanHysteresis: 3 },
            profiles: [{ tune: { coreOffset: 180, memOffset: 1200, powerPct: 110, tempLimit: 83 }, fanMode: 'curve', fanFixed: 50, fanCurve: curve, fanHysteresis: 3 }, { tune: { coreOffset: 0, memOffset: 0, powerPct: 75, tempLimit: 75 }, fanMode: 'auto', fanFixed: 50, fanCurve: curve, fanHysteresis: 3 }, null, null, null],
            fanCurve: curve,
            notes: ["Afterburner's per-point voltage/frequency curve can't be copied exactly. Its overall offset was kept; use the Clock curve editor (Ctrl+F) to set a maximum clock if you had flattened the curve."]
          }), 300);
          return;
        case 'abImportCancel': case 'abImportFile': case 'openProbe': return;
        case 'boostLock':
          if (s.clockLock != null && msg.mhz == null) { s.clockLock = null; s.boostLockMv = null; emit({ type: 'notice', text: 'Boost lock released', kind: 'ok' }); break; }
          s.clockLock = Math.min(msg.mhz || s.boostPeak, s.boostPeak); s.boostLockMv = 1050;
          emit({ type: 'notice', text: `Boost locked: 1050 mV point, ${s.clockLock} MHz`, kind: 'ok' }); break;
        case 'clockLock': s.clockLock = msg.mhz; break;
        case 'crashGuard': s.crashGuard = msg.value; break;
        case 'reapplyOnResume': s.reapplyOnResume = msg.value; break;
        case 'syncSimilar': s.syncSimilar = msg.value; break;
        case 'startupDelay': s.startupDelaySec = msg.value; break;
        case 'sensorsPage': sensorsOpen = msg.open; if (sensorsOpen) emit(sensorsMsg()); return;
        case 'graphs': s.graphs = msg.keys; break;
        case 'hardwareSensors': s.hardwareSensors = msg.value; s.caseFans.available = msg.value; break;
        case 'trayItems': s.trayItems = msg.keys; break;
        case 'openPawnIo': return;
        case 'caseFansPage': if (msg.open) emit(caseTick()); return;
        case 'caseOverride': s.caseFans.override = msg.value; emit({ type: 'notice', text: msg.value === 'full' ? 'Case fans: full speed' : msg.value === 'quiet' ? `Case fans: quiet (${s.caseFans.quietPercent} %)` : 'Case fans: back to their own settings', kind: 'ok' }); break;
        case 'caseQuiet': if (msg.percent != null) s.caseFans.quietPercent = msg.percent; if (msg.limit != null) s.caseFans.quietLimit = msg.limit; break;
        case 'caseFan': { const c = s.caseFans.channels.find(x => x.id === msg.id); if (c) Object.assign(c, Object.fromEntries(Object.entries(msg).filter(([k]) => k !== 'type' && k !== 'id'))); break; }
        case 'caseFanAll': { const c = s.caseFans.channels.find(x => x.id === msg.id); s.caseFans.channels.forEach(x => { if (x !== c) Object.assign(x, { mode: c.mode, fixed: c.fixed, curve: c.curve.slice(), hysteresis: c.hysteresis, source: c.source }); }); break; }
        case 'vfSelfTest': mockVfStatus = 'ready'; s.vf = vfState(); emit({ type: 'notice', text: 'Self-test passed: per-point curve editing is on for this card', kind: 'ok' }); break;
        case 'vfLock': mockLock = msg.mv; s.vf = vfState(); emit({ type: 'notice', text: msg.mv ? `Locked at ${msg.mv} mV` : 'Voltage lock released', kind: 'ok' }); break;
        case 'runProbe':
          setTimeout(() => emit({ type: 'probeResult', reportPath: 'C:\\Users\\you\\AppData\\Roaming\\GPU Clocksmith\\curve-diagnostic_preview.txt', error: null,
            gpus: [{ name: 'NVIDIA GeForce RTX 4080 SUPER', maskOk: true, curveOk: true, tableOk: true, voltageOk: true, points: 74, minMv: 700, maxMv: 1100, minMhz: 645, maxMhz: 3105, voltageMv: 1045,
              verdict: 'Curve readable: 74 points, 700–1100 mV, 645–3105 MHz. (simulated in the browser preview)' }] }), 700);
          return;
        case 'abImportConfirm': emit({ type: 'notice', text: 'Imported from Afterburner: 2 profiles and startup settings', kind: 'ok' }); break;
        case 'apply': s.applied = toState(msg); s.activeProfile = 0; s.vf = vfState(); s.verify = mockVerify(); emit(s); emit({ type: 'notice', text: 'Settings applied to the GPU', kind: 'ok' }); return;
        case 'reset': s.applied = { tune: Object.assign({}, tuneDefault), fanMode: 'auto', fanFixed: s.applied.fanFixed, fanCurve: s.applied.fanCurve, fanHysteresis: s.applied.fanHysteresis, fanSync: true, fanExtra: [] }; s.activeProfile = 0; s.clockLock = null; break;
        case 'loadProfile': { const p = s.profiles[msg.slot - 1]; if (!p) return; s.applied = JSON.parse(JSON.stringify(p.state)); s.activeProfile = msg.slot; emit({ type: 'notice', text: `Profile ${msg.slot} applied`, kind: 'ok' }); break; }
        case 'saveProfile': s.profiles[msg.slot - 1] = { name: msg.name || '', state: toState(msg), sections: msg.sections.length === 6 ? null : msg.sections }; emit({ type: 'notice', text: `Saved to profile ${msg.slot}`, kind: 'ok' }); break;
        case 'clearProfile': s.profiles[msg.slot - 1] = null; break;
        case 'applyAtStartup': s.applyAtStartup = msg.value; break;
        case 'startupProfile': s.startupProfile = msg.value; break;
        case 'osd': s.osd = msg.value; break;
        case 'hotkey': s.hotkeys[msg.id] = { mods: msg.mods, key: msg.key, text: msg.text }; break;
        case 'logging': s.logEnabled = msg.value; s.logFile = msg.value ? s.logFolder + '\\GPU Clocksmith_preview.csv' : null; break;
        case 'pollMs': s.pollMs = msg.value; break;
        case 'startWithWindows': s.startWithWindows = msg.value; break;
        case 'startMinimized': s.startMinimized = msg.value; break;
        case 'closeToTray': s.closeToTray = msg.value; break;
        case 'dismissError': s.error = null; break;
        case 'memTestStart': return;
        case 'perfEnabled': s.perfEnabled = msg.value; if (!msg.value) s.perf.recording = false; break;
        case 'perfToggle':
          if (s.perf.recording) {
            const secs = Math.max(2, Math.round((Date.now() - s.perf.startedAt) / 1000));
            const info = { start: new Date().toTimeString().slice(0, 5), seconds: secs, game: 'Cyberpunk2077.exe', samples: secs };
            if (!s.perf.a) s.perf.a = info; else s.perf.b = info;
            s.perf.recording = false;
            mockPerfRuns[s.perf.b === info ? 'b' : 'a'] = mockRun(s.perf.b === info, secs);
            emit({ type: 'notice', text: s.perf.b === info ? 'Run B saved. Open Benchmark compare to see the difference.' : 'Run A saved. Change your settings and record run B.', kind: 'ok' });
          } else { s.perf.recording = true; s.perf.startedAt = Date.now(); emit({ type: 'notice', text: s.perf.a ? 'Recording run B (the comparison run)' : 'Recording run A (the baseline)', kind: 'ok' }); }
          break;
        case 'perfCompare': setTimeout(() => emit({ type: 'perfCompare', a: mockPerfRuns.a, b: mockPerfRuns.b }), 100); return;
        case 'perfDiscard': s.perf.a = null; s.perf.b = null; mockPerfRuns.a = mockPerfRuns.b = null; break;
        case 'memTestOffset': setTimeout(() => emit({ type: 'memTestOffsetDone', ok: true, mhz: msg.mhz, readBack: msg.mhz }), 150); return;
        case 'memTestSave': (s.memTests = s.memTests || []).unshift({ at: new Date().toTimeString().slice(0, 5), gpu: s.gpu.name, memOffset: msg.memOffset, memClock: msg.memClock || 0, seconds: msg.seconds, testedMb: msg.testedMb, errors: msg.errors, bandwidthGBs: Math.round(msg.bandwidth * 10) / 10, passed: msg.passed, note: msg.note }); break;
        case 'memTestClear': s.memTests = []; break;
        case 'memTestEnd': if (msg.keep != null) { s.applied.tune.memOffset = msg.keep; emit({ type: 'notice', text: 'Settings applied to the GPU', kind: 'ok' }); } break;
        case 'verifyNow': setTimeout(() => emit({ type: 'verify', gpu: s.gpu.key, verify: (s.verify = mockVerify()) }), 400); return;
        case 'verifySettings': if ('intervalSec' in msg) s.verifyIntervalSec = msg.intervalSec; if ('autoReapply' in msg) s.autoReapply = msg.autoReapply; break;
        case 'reapply': emit({ type: 'notice', text: 'Settings applied to the GPU', kind: 'ok' }); break;
        default: return;
      }
      if (s.gpu.tunable) s.vf = vfState();
      s.verify = mockVerify();
      emit(s);
    }
  };
}
