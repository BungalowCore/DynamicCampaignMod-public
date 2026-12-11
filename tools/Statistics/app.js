/* DCM 1.0.3 War Statistics: the page's code. Data beside the page: index.json, runs.json, series_*.json, cell_*.json, map_*.json,
   replay_*.json, static_*.json (made by StatisticsAggregateTests in the mod's test project). */
'use strict';

// ---------- small DOM helpers ----------
const $ = (q, el = document) => el.querySelector(q);
function h(tag, attrs, ...kids) {
  const e = document.createElement(tag);
  for (const k in attrs || {}) {
    const v = attrs[k];
    if (v == null || v === false) continue;
    if (k === 'text') e.textContent = v;
    else if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'class') e.className = v;
    else e.setAttribute(k, v === true ? '' : v);
  }
  for (const kid of kids.flat()) if (kid != null) e.append(kid.nodeType ? kid : document.createTextNode(String(kid)));
  return e;
}
const NS = 'http://www.w3.org/2000/svg';
function s(tag, attrs, ...kids) {
  const e = document.createElementNS(NS, tag);
  for (const k in attrs || {}) if (attrs[k] != null) { if (k === 'text') e.textContent = attrs[k]; else e.setAttribute(k, attrs[k]); }
  for (const kid of kids.flat()) if (kid != null) e.append(kid);
  return e;
}
const tipEl = $('#tip');
const tip = {
  show(evt, nodes) {
    tipEl.replaceChildren(...nodes);
    tipEl.hidden = false;
    const r = tipEl.getBoundingClientRect(), pad = 14;
    let x = evt.clientX + pad, y = evt.clientY + pad;
    if (x + r.width > innerWidth - 8) x = evt.clientX - r.width - pad;
    if (y + r.height > innerHeight - 8) y = evt.clientY - r.height - pad;
    tipEl.style.left = Math.max(4, x) + 'px';
    tipEl.style.top = Math.max(4, y) + 'px';
  },
  hide() { tipEl.hidden = true; },
  row(color, label, value) {
    return h('div', { class: 'row' }, h('span', { class: 'k' }, color ? h('i', { style: `background:${color}` }) : null, label), h('b', { text: value }));
  },
};

// ---------- numbers ----------
const fmt = (v, d) => {
  if (v == null || Number.isNaN(v)) return '–';
  const a = Math.abs(v);
  if (d != null) return v.toLocaleString('en-US', { minimumFractionDigits: d, maximumFractionDigits: d });
  if (a >= 100000) return (v / 1000).toLocaleString('en-US', { maximumFractionDigits: 0 }) + 'K';
  if (a >= 100 || Number.isInteger(v)) return v.toLocaleString('en-US', { maximumFractionDigits: 0 });
  if (a >= 10) return v.toLocaleString('en-US', { maximumFractionDigits: 1 });
  return v.toLocaleString('en-US', { maximumFractionDigits: 2 });
};
const pct = (v, d = 0) => v == null || Number.isNaN(v) ? '–' : (100 * v).toFixed(d) + ' %';
const sum = a => a.reduce((x, y) => x + y, 0);
const mean = a => a.length ? sum(a) / a.length : NaN;
function sd(a) { if (a.length < 2) return NaN; const m = mean(a); return Math.sqrt(sum(a.map(v => (v - m) ** 2)) / (a.length - 1)); }
function quant(a, p) {
  if (!a.length) return NaN;
  const b = [...a].sort((x, y) => x - y), i = (b.length - 1) * p, lo = Math.floor(i), hi = Math.ceil(i);
  return b[lo] + (b[hi] - b[lo]) * (i - lo);
}
const median = a => quant(a, 0.5);
function wilson(k, n, z = 1.96) {
  if (!n) return [NaN, NaN];
  const p = k / n, d = 1 + z * z / n, c = p + z * z / (2 * n), w = z * Math.sqrt(p * (1 - p) / n + z * z / (4 * n * n));
  return [Math.max(0, (c - w) / d), Math.min(1, (c + w) / d)];
}
const T975 = [0, 12.71, 4.303, 3.182, 2.776, 2.571, 2.447, 2.365, 2.306, 2.262, 2.228, 2.201, 2.179, 2.16, 2.145, 2.131, 2.12, 2.11, 2.101, 2.093, 2.086, 2.08, 2.074, 2.069, 2.064, 2.06, 2.056, 2.052, 2.048, 2.045, 2.042];
const tcrit = df => df < 1 ? NaN : df <= 30 ? T975[df] : df <= 60 ? 2.0 : df <= 120 ? 1.98 : 1.96;
function meanCI(a) { const m = mean(a), e = tcrit(a.length - 1) * sd(a) / Math.sqrt(a.length); return [m, m - e, m + e]; }
// Regularised incomplete beta (continued fraction), for the F distribution's upper tail.
function lgamma(x) {
  const c = [76.18009172947146, -86.50532032941677, 24.01409824083091, -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5];
  let y = x, t = x + 5.5; t -= (x + 0.5) * Math.log(t);
  let ser = 1.000000000190015; for (let j = 0; j < 6; j++) ser += c[j] / ++y;
  return -t + Math.log(2.5066282746310005 * ser / x);
}
function betacf(a, b, x) {
  let qab = a + b, qap = a + 1, qam = a - 1, c = 1, d = 1 - qab * x / qap;
  if (Math.abs(d) < 1e-30) d = 1e-30; d = 1 / d; let hh = d;
  for (let m = 1; m <= 200; m++) {
    const m2 = 2 * m; let aa = m * (b - m) * x / ((qam + m2) * (a + m2));
    d = 1 + aa * d; if (Math.abs(d) < 1e-30) d = 1e-30; c = 1 + aa / c; if (Math.abs(c) < 1e-30) c = 1e-30; d = 1 / d; hh *= d * c;
    aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
    d = 1 + aa * d; if (Math.abs(d) < 1e-30) d = 1e-30; c = 1 + aa / c; if (Math.abs(c) < 1e-30) c = 1e-30; d = 1 / d;
    const del = d * c; hh *= del; if (Math.abs(del - 1) < 3e-7) break;
  }
  return hh;
}
function ibeta(a, b, x) {
  if (x <= 0) return 0; if (x >= 1) return 1;
  const bt = Math.exp(lgamma(a + b) - lgamma(a) - lgamma(b) + a * Math.log(x) + b * Math.log(1 - x));
  return x < (a + 1) / (a + b + 2) ? bt * betacf(a, b, x) / a : 1 - bt * betacf(b, a, 1 - x) / b;
}
const fTail = (F, d1, d2) => !(F > 0) || d1 < 1 || d2 < 1 ? NaN : ibeta(d2 / 2, d1 / 2, d2 / (d2 + d1 * F));

// ---------- names ----------
const MODES = { buy: 'Theatre Commander', career: 'Career' };
const DIFFS = ['Easy', 'Normal', 'Hard'];
const FORCES = ['balanced', 'player_best', 'enemy_best'];
const SIDE = { blue: 'Blue', red: 'Red' };
const sideColor = side => side === 'blue' ? 'var(--blue)' : 'var(--red)';
const other = side => side === 'blue' ? 'red' : 'blue';
const LEVEL_COLORS = ['var(--c1)', 'var(--c2)', 'var(--c3)', 'var(--c4)'];
const NATION_COLORS = ['var(--c1)', 'var(--c2)', 'var(--c4)', 'var(--c5)', 'var(--c6)', 'var(--c3)'];
// Theatre Commander has one setting, the benchmark player (theatre mode always wins, with some tweaks; the natural and
// always-lose runs dropped for it); Career keeps its three.
// (The same day, for Career too: the player's own command always wins, the rest of the side fights as the game resolves it, promotion
// faster.) So each mode has the one setting; the first run's three battle settings are no longer in the page.
const forcesOf = m => ['benchmark'];
const fitForce = (m, f) => 'benchmark';
function forceName(f, player) {
  if (f === 'benchmark') return 'Benchmark player';
  if (f === 'balanced') return 'Natural battles';
  const side = f === 'player_best' ? player : other(player);
  return `${SIDE[side]} always wins`;
}
const pretty = id => (id || '(open ocean)').replace(/_/g, ' ').replace(/\b[a-z]/g, c => c.toUpperCase()).replace(/\bOf\b/g, 'of');
const shortCampaign = name => name.replace(/^DCM /, '');
const prettyKind = k => String(k).replace(/([a-z])([A-Z])/g, '$1 $2').replace(/_/g, ' ').toLowerCase();

// ---------- data ----------
let INDEX, RUNS = [], CAMP = {};
const cache = new Map();
// Two sets of the same 240 wars: the rebalance trial (the latest runs), its data files in
// the folder "trial", and 1.0.3 as it is, its data files beside the page as before. Every data file is read from the chosen set's place.
const SETS = { trial: 'Rebalance trial (latest)', base: '1.0.3 as it is' };
function load(file) {
  const path = (state.set === 'trial' ? 'trial/' : '') + file;
  if (!cache.has(path)) cache.set(path, fetch(path).then(r => { if (!r.ok) throw new Error(path + ': ' + r.status); return r.json(); }).catch(e => { cache.delete(path); throw e; }));
  return cache.get(path);
}
const state = { set: 'trial', c: null, m: 'buy', d: 'Normal', f: 'benchmark', cmp: 'none', tab: 'overview', metric: 'ships', endpoint: 'win', scope: 'all', region: null };
try { Object.assign(state, JSON.parse(localStorage.getItem('dcm-stats') || '{}')); } catch (e) { /* no storage */ }
if (!SETS[state.set]) state.set = 'trial';
state.f = fitForce(state.m, state.f);
if (state.cmp === 'force') state.cmp = 'none';
function save() { try { localStorage.setItem('dcm-stats', JSON.stringify(state)); } catch (e) { /* no storage */ } }
const key = (c = state.c, m = state.m, d = state.d, f = state.f) => `${c}__${m}__${d}__${f}`;
const runsOf = (c, m, d, f) => RUNS.filter(r => r.campaign === c && r.mode === m && r.difficulty === d && r.force === f);
const sel = () => runsOf(state.c, state.m, state.d, state.f);
const player = () => CAMP[state.c].player;
const enemy = () => other(player());
const has = k => INDEX.cells[k] > 0;
// The settings a comparison lays side by side: the levels of the chosen dimension, the others as selected.
function levels() {
  const p = player();
  if (state.cmp === 'difficulty') return DIFFS.map(d => ({ label: d, c: state.c, m: state.m, d, f: state.f }));
  if (state.cmp === 'mode') return Object.keys(MODES).map(m => ({ label: MODES[m], c: state.c, m, d: state.d, f: fitForce(m, state.f) }));
  return [{ label: 'Selected setting', c: state.c, m: state.m, d: state.d, f: state.f }];
}
async function seriesOf(l, name) {
  const g = await load(`series_${l.c}__${l.m}.json`);
  const cell = g.cells[`${l.d}|${l.f}`];
  return { step: g.step, runs: cell && cell.metrics[name] ? cell.metrics[name].filter(Boolean) : [], names: cell ? Object.keys(cell.metrics) : [] };
}

// ---------- charts ----------
function chartBox(title, sub) {
  const box = h('div', { class: 'chart' });
  if (title) box.append(h('h3', { text: title }));
  if (sub) box.append(h('p', { text: sub }));
  return box;
}
function legend(items) {
  return h('div', { class: 'legend' }, items.map(i => h('span', {}, h('i', { class: i.box ? 'box' : '', style: `background:${i.color}` }), i.label)));
}
function tableView(head, rows) {
  return h('details', { class: 'tv' }, h('summary', { text: 'Table' }), h('div', { class: 'scroll' },
    h('table', {}, h('thead', {}, h('tr', {}, head.map(c => h('th', { text: c })))), h('tbody', {}, rows.map(r => h('tr', {}, r.map(c => h('td', { text: c }))))))));
}
function niceTicks(lo, hi, n = 5) {
  if (!(hi > lo)) hi = lo + 1;
  const raw = (hi - lo) / n, p = 10 ** Math.floor(Math.log10(raw)), f = raw / p, step = (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
  const t = []; for (let v = Math.ceil(lo / step) * step; v <= hi + 1e-9; v += step) t.push(Math.round(v * 1e6) / 1e6);
  return t;
}
// Quantile bands over runs, a point a step: {mid, q25, q75, q10, q90, n}, as long as at least `minN` wars are still going.
function fan(runArrays, minN) {
  const len = Math.max(0, ...runArrays.map(r => r.length)), out = { mid: [], q25: [], q75: [], q10: [], q90: [], n: [] };
  const need = minN ?? Math.min(3, runArrays.length);
  for (let i = 0; i < len; i++) {
    const v = runArrays.map(r => r[i]).filter(x => x != null);
    if (v.length < need) break;
    out.mid.push(median(v)); out.q25.push(quant(v, .25)); out.q75.push(quant(v, .75)); out.q10.push(quant(v, .1)); out.q90.push(quant(v, .9)); out.n.push(v.length);
  }
  return out;
}
// A line chart of fans. cfg: {title, sub, step, series: [{label, color, fan, dash}], yFmt, zero, refs: [{y, label}], height, xMax}
function lineChart(cfg) {
  const box = chartBox(cfg.title, cfg.sub);
  const series = cfg.series.filter(x => x.fan.mid.length);
  if (!series.length) { box.append(h('p', { text: 'No runs for this setting yet.' })); return box; }
  if (series.length > 1) box.append(legend(series.map(x => ({ color: x.color, label: x.label }))));
  const W = Math.max(280, cfg.width || 420), H = cfg.height || 200, m = { l: 44, r: 12, t: 8, b: 24 };
  const len = Math.max(...series.map(x => x.fan.mid.length)), xMax = cfg.xMax || Math.max(1, (len - 1) * cfg.step);
  let lo = Infinity, hi = -Infinity;
  for (const x of series) for (let i = 0; i < x.fan.mid.length; i++) { lo = Math.min(lo, cfg.bands === false ? x.fan.mid[i] : x.fan.q10[i]); hi = Math.max(hi, cfg.bands === false ? x.fan.mid[i] : x.fan.q90[i]); }
  for (const r of cfg.refs || []) { lo = Math.min(lo, r.y); hi = Math.max(hi, r.y); }
  if (cfg.zero !== false) lo = Math.min(0, lo);
  if (cfg.yMax != null) hi = cfg.yMax;
  const ticks = niceTicks(lo, hi); lo = Math.min(lo, ticks[0]); hi = Math.max(hi, ticks[ticks.length - 1]);
  const X = d => m.l + (W - m.l - m.r) * d / xMax, Y = v => H - m.b - (H - m.t - m.b) * (v - lo) / (hi - lo || 1);
  const svg = s('svg', { viewBox: `0 0 ${W} ${H}`, width: '100%', role: 'img', 'aria-label': cfg.title || 'chart' });
  for (const t of ticks) svg.append(s('line', { x1: m.l, x2: W - m.r, y1: Y(t), y2: Y(t), stroke: 'var(--grid)' }), s('text', { x: m.l - 6, y: Y(t) + 3.5, 'text-anchor': 'end', text: (cfg.yFmt || fmt)(t) }));
  for (const d of niceTicks(0, xMax, 6)) svg.append(s('text', { x: X(d), y: H - 7, 'text-anchor': 'middle', text: d }));
  svg.append(s('text', { x: W - m.r, y: H - 7, 'text-anchor': 'end', text: 'day' }));
  svg.append(s('line', { x1: m.l, x2: W - m.r, y1: Y(lo), y2: Y(lo), stroke: 'var(--axis)' }));
  for (const r of cfg.refs || []) svg.append(s('line', { x1: m.l, x2: W - m.r, y1: Y(r.y), y2: Y(r.y), stroke: 'var(--muted)', 'stroke-width': 1 }), s('text', { x: W - m.r, y: Y(r.y) - 4, 'text-anchor': 'end', text: r.label }));
  const path = (a) => a.map((v, i) => `${i ? 'L' : 'M'}${X(i * cfg.step).toFixed(1)},${Y(v).toFixed(1)}`).join('');
  const band = (a, b) => path(b) + [...a].map((v, i) => [i, v]).reverse().map(([i, v]) => `L${X(i * cfg.step).toFixed(1)},${Y(v).toFixed(1)}`).join('') + 'Z';
  for (const x of series) {
    if (cfg.bands !== false) {
      svg.append(s('path', { d: band(x.fan.q10, x.fan.q90), fill: x.color, opacity: .08 }));
      svg.append(s('path', { d: band(x.fan.q25, x.fan.q75), fill: x.color, opacity: .16 }));
    }
    svg.append(s('path', { d: path(x.fan.mid), fill: 'none', stroke: x.color, 'stroke-width': 2, 'stroke-linejoin': 'round', 'stroke-linecap': 'round', 'stroke-dasharray': x.dash }));
  }
  const cross = s('line', { y1: m.t, y2: H - m.b, stroke: 'var(--muted)', visibility: 'hidden' });
  svg.append(cross);
  const hit = s('rect', { x: m.l, y: m.t, width: W - m.l - m.r, height: H - m.t - m.b, fill: 'transparent', tabindex: 0 });
  hit.addEventListener('pointermove', e => {
    const r = svg.getBoundingClientRect(), px = (e.clientX - r.left) * W / r.width;
    const i = Math.max(0, Math.min(len - 1, Math.round((px - m.l) / (W - m.l - m.r) * xMax / cfg.step)));
    cross.setAttribute('x1', X(i * cfg.step)); cross.setAttribute('x2', X(i * cfg.step)); cross.setAttribute('visibility', 'visible');
    tip.show(e, [h('div', { class: 'k', text: `Day ${i * cfg.step}` }), ...series.filter(x => i < x.fan.mid.length).map(x =>
      tip.row(x.color, x.label, `${(cfg.yFmt || fmt)(x.fan.mid[i])}${cfg.bands === false ? '' : `  (${(cfg.yFmt || fmt)(x.fan.q25[i])}–${(cfg.yFmt || fmt)(x.fan.q75[i])})`} · n ${x.fan.n[i]}`))]);
  });
  hit.addEventListener('pointerleave', () => { cross.setAttribute('visibility', 'hidden'); tip.hide(); });
  svg.append(hit);
  box.append(svg);
  const days = []; for (let d = 0; d <= (len - 1) * cfg.step; d += 30) days.push(d);
  box.append(tableView(['Day', ...series.flatMap(x => [x.label + ' median', 'IQR', 'n'])], days.map(d => {
    const i = d / cfg.step;
    return [d, ...series.flatMap(x => i < x.fan.mid.length ? [(cfg.yFmt || fmt)(x.fan.mid[i]), `${(cfg.yFmt || fmt)(x.fan.q25[i])}–${(cfg.yFmt || fmt)(x.fan.q75[i])}`, x.fan.n[i]] : ['–', '–', 0])];
  })));
  return box;
}
// Horizontal bars. rows: [{label, value, color, note, tip}]
function barChart(cfg) {
  const box = chartBox(cfg.title, cfg.sub), rows = cfg.rows;
  if (!rows.length) { box.append(h('p', { text: 'Nothing to show for this setting.' })); return box; }
  const W = Math.max(280, cfg.width || 420), rh = 22, labW = Math.min(170, W * .4), valW = 70, H = rows.length * rh + 4;
  const max = Math.max(...rows.map(r => r.value), cfg.max || 0, 1e-9), bw = W - labW - valW;
  const svg = s('svg', { viewBox: `0 0 ${W} ${H}`, width: '100%', role: 'img', 'aria-label': cfg.title || 'bars' });
  rows.forEach((r, i) => {
    const y = i * rh + 3, w = Math.max(0, bw * r.value / max);
    const g = s('g', { tabindex: 0 });
    g.append(s('text', { x: labW - 8, y: y + 12, 'text-anchor': 'end', class: 'lab', text: r.label.length > 26 ? r.label.slice(0, 25) + '…' : r.label }));
    g.append(s('rect', { x: labW, y: y + 2, width: bw, height: 14, fill: 'transparent' }));
    g.append(s('path', { d: `M${labW},${y + 2}h${Math.max(0, w - 4)}a4,4 0 0 1 4,4v6a4,4 0 0 1 -4,4h${-Math.max(0, w - 4)}z`, fill: r.color || 'var(--accent)' }));
    g.append(s('text', { x: labW + w + 6, y: y + 12, class: 'lab', text: (cfg.fmt || fmt)(r.value) + (r.note ? '  ' + r.note : '') }));
    const show = e => tip.show(e, [h('div', { class: 'k', text: r.label }), h('b', { text: (cfg.fmt || fmt)(r.value) + (cfg.unit ? ' ' + cfg.unit : '') }), r.tip ? h('div', { class: 'k', text: r.tip }) : null].filter(Boolean));
    g.addEventListener('pointermove', show); g.addEventListener('pointerleave', tip.hide);
    svg.append(g);
  });
  box.append(svg);
  box.append(tableView([cfg.head || 'Item', cfg.unit || 'Value', 'Note'], rows.map(r => [r.label, (cfg.fmt || fmt)(r.value), r.tip || r.note || ''])));
  return box;
}
// Rows of one whole split into parts (shares). rows: [{label, parts: [{label, value, color}], note}]
function shareBars(cfg) {
  const box = chartBox(cfg.title, cfg.sub);
  if (!cfg.rows.length) { box.append(h('p', { text: 'Nothing to show for this setting.' })); return box; }
  box.append(legend(cfg.legend.map(l => ({ ...l, box: true }))));
  const W = Math.max(280, cfg.width || 420), rh = 26, labW = Math.min(170, W * .36), valW = 86, bw = W - labW - valW, H = cfg.rows.length * rh + 4;
  const svg = s('svg', { viewBox: `0 0 ${W} ${H}`, width: '100%', role: 'img', 'aria-label': cfg.title || 'shares' });
  cfg.rows.forEach((r, i) => {
    const y = i * rh + 3, total = sum(r.parts.map(p => p.value)) || 1;
    svg.append(s('text', { x: labW - 8, y: y + 14, 'text-anchor': 'end', class: 'lab', text: r.label.length > 24 ? r.label.slice(0, 23) + '…' : r.label }));
    let x = labW;
    for (const p of r.parts) {
      const w = bw * p.value / total;
      if (w <= 0) continue;
      const rect = s('rect', { x: x + 1, y: y + 2, width: Math.max(0.5, w - 2), height: 18, rx: 3, fill: p.color, tabindex: 0 });
      const show = e => tip.show(e, [h('div', { class: 'k', text: `${r.label} · ${p.label}` }), h('b', { text: `${pct(p.value / total)} (${(cfg.fmt || fmt)(p.value)}${cfg.unit ? ' ' + cfg.unit : ''})` })]);
      rect.addEventListener('pointermove', show); rect.addEventListener('pointerleave', tip.hide);
      svg.append(rect);
      if (w > 34) svg.append(s('text', { x: x + 6, y: y + 15, fill: '#fff', style: 'fill:#fff;pointer-events:none', text: pct(p.value / total) }));
      x += w;
    }
    svg.append(s('text', { x: labW + bw + 6, y: y + 15, class: 'lab', text: r.note || '' }));
  });
  box.append(svg);
  box.append(tableView([cfg.head || 'Row', ...cfg.legend.map(l => l.label), 'Total'], cfg.rows.map(r => {
    const total = sum(r.parts.map(p => p.value)) || 1;
    return [r.label, ...cfg.legend.map(l => { const p = r.parts.find(q => q.label === l.label); return p ? `${pct(p.value / total)} (${(cfg.fmt || fmt)(p.value)})` : '–'; }), (cfg.fmt || fmt)(total)];
  })));
  return box;
}
// One dot a war, by group, with the median and the quartiles. groups: [{label, color, values}]
function stripChart(cfg) {
  const box = chartBox(cfg.title, cfg.sub), groups = cfg.groups.filter(g => g.values.length);
  if (!groups.length) { box.append(h('p', { text: 'No runs for this setting yet.' })); return box; }
  const W = Math.max(280, cfg.width || 420), rh = 30, labW = Math.min(190, W * .4), m = { r: 14, b: 22 }, H = groups.length * rh + m.b + 6;
  let lo = Math.min(...groups.flatMap(g => g.values)), hi = Math.max(...groups.flatMap(g => g.values));
  if (cfg.zero !== false) lo = Math.min(lo, 0);
  const ticks = niceTicks(lo, hi, 5); lo = Math.min(lo, ticks[0]); hi = Math.max(hi, ticks[ticks.length - 1]);
  const X = v => labW + (W - labW - m.r) * (v - lo) / (hi - lo || 1);
  const svg = s('svg', { viewBox: `0 0 ${W} ${H}`, width: '100%', role: 'img', 'aria-label': cfg.title || 'distribution' });
  for (const t of ticks) svg.append(s('line', { x1: X(t), x2: X(t), y1: 2, y2: H - m.b, stroke: 'var(--grid)' }), s('text', { x: X(t), y: H - 7, 'text-anchor': 'middle', text: (cfg.fmt || fmt)(t) }));
  groups.forEach((g, i) => {
    const y = i * rh + rh / 2 + 2, v = g.values, q1 = quant(v, .25), q3 = quant(v, .75), md = median(v);
    svg.append(s('text', { x: labW - 8, y: y + 4, 'text-anchor': 'end', class: 'lab', text: g.label.length > 30 ? g.label.slice(0, 29) + '…' : g.label }));
    svg.append(s('rect', { x: X(q1), y: y - 7, width: Math.max(1, X(q3) - X(q1)), height: 14, rx: 3, fill: g.color, opacity: .16 }));
    v.forEach((val, j) => svg.append(s('circle', { cx: X(val), cy: y + ((j * 7919) % 9 - 4), r: 3, fill: g.color, stroke: 'var(--surface)', 'stroke-width': 1 })));
    if (cfg.mean && v.length > 1) {
      const [mn, lo2, hi2] = meanCI(v);
      svg.append(s('line', { x1: X(Math.max(lo, lo2)), x2: X(Math.min(hi, hi2)), y1: y, y2: y, stroke: 'var(--ink)', 'stroke-width': 2 }));
      svg.append(s('path', { d: `M${X(mn)},${y - 6}l5,6l-5,6l-5,-6z`, fill: 'var(--ink)', stroke: 'var(--surface)', 'stroke-width': 1 }));
    } else svg.append(s('line', { x1: X(md), x2: X(md), y1: y - 10, y2: y + 10, stroke: 'var(--ink)', 'stroke-width': 2 }));
    const hit = s('rect', { x: labW, y: y - rh / 2, width: W - labW - m.r, height: rh, fill: 'transparent', tabindex: 0 });
    hit.addEventListener('pointermove', e => tip.show(e, [h('div', { class: 'k', text: g.label }), tip.row(null, 'median', (cfg.fmt || fmt)(md)), tip.row(null, 'quartiles', `${(cfg.fmt || fmt)(q1)}–${(cfg.fmt || fmt)(q3)}`),
      tip.row(null, 'min–max', `${(cfg.fmt || fmt)(Math.min(...v))}–${(cfg.fmt || fmt)(Math.max(...v))}`), tip.row(null, 'mean ± sd', `${(cfg.fmt || fmt)(mean(v))} ± ${(cfg.fmt || fmt)(sd(v))}`), tip.row(null, 'wars', v.length)]));
    hit.addEventListener('pointerleave', tip.hide);
    svg.append(hit);
  });
  box.append(svg);
  box.append(tableView(['Group', 'n', 'Median', 'Quartiles', 'Min–max', 'Mean', 'SD'], groups.map(g => [g.label, g.values.length, (cfg.fmt || fmt)(median(g.values)), `${(cfg.fmt || fmt)(quant(g.values, .25))}–${(cfg.fmt || fmt)(quant(g.values, .75))}`,
    `${(cfg.fmt || fmt)(Math.min(...g.values))}–${(cfg.fmt || fmt)(Math.max(...g.values))}`, (cfg.fmt || fmt)(mean(g.values)), (cfg.fmt || fmt)(sd(g.values))])));
  return box;
}
// Kaplan-Meier: the share of wars still undecided by day, the wars cut at the cap censored. groups: [{label, color, runs}]
function kmChart(cfg) {
  const box = chartBox(cfg.title, cfg.sub), groups = cfg.groups.filter(g => g.runs.length);
  if (!groups.length) { box.append(h('p', { text: 'No runs for this setting yet.' })); return box; }
  if (groups.length > 1) box.append(legend(groups.map(g => ({ color: g.color, label: `${g.label} (n ${g.runs.length})` }))));
  const W = Math.max(280, cfg.width || 420), H = 200, m = { l: 40, r: 12, t: 8, b: 24 }, xMax = Math.max(60, ...groups.flatMap(g => g.runs.map(r => r.days_run))) * 1.03;
  const X = d => m.l + (W - m.l - m.r) * d / xMax, Y = v => H - m.b - (H - m.t - m.b) * v;
  const svg = s('svg', { viewBox: `0 0 ${W} ${H}`, width: '100%', role: 'img', 'aria-label': cfg.title });
  for (const t of [0, .25, .5, .75, 1]) svg.append(s('line', { x1: m.l, x2: W - m.r, y1: Y(t), y2: Y(t), stroke: t ? 'var(--grid)' : 'var(--axis)' }), s('text', { x: m.l - 6, y: Y(t) + 3.5, 'text-anchor': 'end', text: pct(t) }));
  for (const d of niceTicks(0, xMax, 6)) svg.append(s('text', { x: X(d), y: H - 7, 'text-anchor': 'middle', text: d }));
  svg.append(s('text', { x: W - m.r, y: H - 7, 'text-anchor': 'end', text: 'day' }));
  const rows = [];
  for (const g of groups) {
    const ev = [...g.runs].sort((a, b) => a.days_run - b.days_run);
    let S = 1, at = ev.length, d = `M${X(0)},${Y(1)}`, med = null;
    for (const r of ev) {
      if (r.decided) { d += `H${X(r.days_run).toFixed(1)}`; S *= 1 - 1 / at; d += `V${Y(S).toFixed(1)}`; if (med == null && S <= .5) med = r.days_run; }
      else { d += `H${X(r.days_run).toFixed(1)}`; svg.append(s('line', { x1: X(r.days_run), x2: X(r.days_run), y1: Y(S) - 4, y2: Y(S) + 4, stroke: g.color })); }
      at--;
    }
    svg.append(s('path', { d, fill: 'none', stroke: g.color, 'stroke-width': 2 }));
    const dec = ev.filter(r => r.decided).length;
    rows.push([g.label, ev.length, dec, ev.length - dec, med == null ? 'not reached' : fmt(med, 0)]);
  }
  box.append(svg);
  box.append(tableView(['Group', 'Wars', 'Decided', 'Cut at the cap (censored)', 'Median day of the end'], rows));
  return box;
}

// A heat table. cfg: {rows: [label], cols: [label], cell: (r, c) => ({v, text, tip}) or null, kind: 'seq' | 'div', max}
// 'seq': one hue, stronger with v from 0 to max. 'div': v from -1 (red) to +1 (blue), grey at 0.
function heatTable(cfg) {
  const box = chartBox(cfg.title, cfg.sub);
  const body = cfg.rows.map((rl, r) => h('tr', {}, h('td', { text: rl }), cfg.cols.map((cl, c) => {
    const x = cfg.cell(r, c), td = h('td', { style: 'text-align:center;border:2px solid var(--surface);border-radius:4px' });
    if (!x) { td.textContent = '·'; return td; }
    const t = cfg.kind === 'div' ? Math.min(1, Math.abs(x.v)) : Math.min(1, x.v / (cfg.max || 1));
    const col = cfg.kind === 'div' ? (x.v >= 0 ? 'var(--blue)' : 'var(--red)') : 'var(--accent)';
    td.style.background = `color-mix(in srgb, ${col} ${Math.round(t * (cfg.kind === 'div' ? 70 : 85))}%, ${cfg.kind === 'div' ? 'var(--mid)' : 'var(--surface)'})`;
    td.style.color = t > .6 ? 'var(--surface)' : 'var(--ink)';
    if (cfg.kind === 'div' && t > .6) td.style.color = '#fff';
    td.textContent = x.text;
    if (x.tip) { td.addEventListener('pointermove', e => tip.show(e, [h('div', { class: 'k', text: `${rl} · ${cl}` }), ...x.tip.map(([k, v]) => tip.row(null, k, v))])); td.addEventListener('pointerleave', tip.hide); }
    return td;
  })));
  box.append(h('div', { class: 'scroll' }, h('table', {}, h('thead', {}, h('tr', {}, h('th', { text: cfg.head || '' }), cfg.cols.map(c => h('th', { style: 'text-align:center', text: c })))), h('tbody', {}, body))));
  return box;
}

// ---------- the page ----------
const TABS = [['overview', 'Outcomes'], ['progress', 'Progression'], ['battles', 'Battles'], ['operations', 'Operations'],['game-master', 'Game master'], ['fronts', 'Fronts'], ['map', 'Map'], ['effects', 'Factors'], ['method', 'Method & runs']];
function seg(options, value, onpick) {
  return h('div', { class: 'seg', role: 'group' }, options.map(([v, label]) => h('button', { type: 'button', 'aria-pressed': String(v === value), text: label, onclick: () => onpick(v) })));
}
function renderFilters() {
  const p = player();
  $('#filters').replaceChildren(
    h('div', { class: 'f' }, h('span', { text: 'Runs' }), seg(Object.entries(SETS), state.set, pickSet)),
    h('label', { class: 'f' }, h('span', { text: 'Campaign' }), h('select', { id: 'f-campaign', onchange: e => set({ c: e.target.value }) },
      INDEX.campaigns.map(c => h('option', { value: c.id, selected: c.id === state.c, text: `${shortCampaign(c.name)} (you: ${SIDE[c.player]})` })))),
    h('div', { class: 'f' }, h('span', { text: 'Mode' }), seg(Object.entries(MODES), state.m, m => set({ m }))),
    h('div', { class: 'f' }, h('span', { text: 'Difficulty' }), seg(DIFFS.map(d => [d, d]), state.d, d => set({ d }))),
    h('label', { class: 'f' }, h('span', { text: 'Compare across' }), h('select', { id: 'f-compare', onchange: e => set({ cmp: e.target.value }) },
      [['none', 'Nothing (both sides)'], ['difficulty', 'Difficulty'], ['mode', 'Mode']].map(([v, t]) => h('option', { value: v, selected: v === state.cmp, text: t })))));
  $('#tabs').replaceChildren(...TABS.map(([id, label]) => h('a', { href: '#' + id, 'aria-current': id === state.tab ? 'page' : null, text: label })));
}
function set(patch) { Object.assign(state, patch); state.f = fitForce(state.m, state.f); if (state.cmp === 'force') state.cmp = 'none'; save(); render(); }
let renderToken = 0;
async function render() {
  renderFilters();
  const main = $('#main'), token = ++renderToken;
  main.classList.add('dim');
  try {
    const nodes = await VIEWS[state.tab]();
    if (token !== renderToken) return;
    main.replaceChildren(...nodes);
  } catch (e) {
    if (token !== renderToken) return;
    main.replaceChildren(h('div', { class: 'panel' }, h('h2', { text: 'This part could not be loaded' }), h('p', { class: 'note', text: String(e.message || e) + '. The runs for this setting may not be finished yet.' })));
  }
  main.classList.remove('dim');
}
const panel = (title, note, ...kids) => h('section', { class: 'panel' }, h('h2', { text: title }), note ? h('p', { class: 'note', text: note }) : null, ...kids);
const tile = (value, label, extra) => h('div', { class: 'tile' }, h('b', { text: value }), h('span', { text: label }), extra ? h('i', { text: extra }) : null);
const settingName = (l = state) => `${shortCampaign(CAMP[l.c].name)} · ${MODES[l.m]} · ${l.d} · ${forceName(l.f, CAMP[l.c].player)}`;
const chartWidth = (cols = 2) => Math.min(1200, $('#main').clientWidth - 34) / (innerWidth < 760 ? 1 : cols) - (cols > 1 ? 12 : 0);

const VIEWS = {};

// The trial against 1.0.3 as it is, one row a campaign and mode (window.COMPARE, findings.js: figures from the two sets' run files). Each
// cell is "before → after"; the row of the selected campaign and mode is marked, and a row selects its setting.
function comparePanel() {
  const C = window.COMPARE, pair = (v, f = x => x) => [h('span', { style: 'color:var(--muted)', text: f(v[0]) + ' → ' }), h('b', { style: 'font-weight:600', text: f(v[1]) })];
  const body = C.rows.map(r => {
    const c = CAMP[r.c], on = r.c === state.c && r.m === state.m;
    const tr = h('tr', { style: 'cursor:pointer' + (on ? ';background:var(--wash)' : ''), tabindex: 0 },
      h('td', { text: `${shortCampaign(c.name)} · ${MODES[r.m]}` }),
      h('td', {}, pair(r.won)), h('td', {}, pair(r.days)), h('td', {}, pair(r.battles, x => x.toFixed(1))),
      h('td', {}, pair(r.subs, x => x.toFixed(1))), h('td', {}, pair(r.surface, x => x.toFixed(1))),
      h('td', {}, pair(r.front.day30), h('span', { style: 'color:var(--muted)', text: ` of ${r.front.total}` })));
    const pick = () => set({ c: r.c, m: r.m });
    tr.addEventListener('click', pick); tr.addEventListener('keydown', ev => { if (ev.key === 'Enter') pick(); });
    return tr;
  });
  return panel('Before and after the rebalance trial',
    'Each cell reads 1.0.3 as it is → the trial, over the 30 wars of that campaign and mode (three difficulties, ten wars each). The "Runs" switch above shows either set in every chart of the page.',
    h('div', { class: 'scroll' }, h('table', {},
      h('thead', {}, h('tr', {}, ['Campaign · mode', 'Wars you won (of 30)', 'Median days', 'Ship-on-ship battles a day', 'Enemy submarine groups arriving a day',
        'Enemy surface groups arriving a day', 'Blue\'s cells on the main land front, day 30'].map((t, i) => h('th', { style: i ? 'white-space:normal;min-width:86px;max-width:150px;vertical-align:bottom' : 'vertical-align:bottom', text: t })))),
      h('tbody', {}, body))),
    h('p', { class: 'note', style: 'margin:10px 0 0', text: C.note }));
}

// ----- Outcomes -----
VIEWS.overview = async () => {
  const out = [], runs = sel(), p = player(), e = enemy();
  const trial = state.set === 'trial', findings = trial ? window.FINDINGS_TRIAL : window.FINDINGS;
  if (window.COMPARE) out.push(comparePanel());
  if (findings && findings.length)
    out.push(panel(trial ? 'What the trial changed' : 'What the wars say',
      trial ? 'The same 240 wars run again with the trial\'s rule changes, against the runs on 1.0.3 as it is. The changes exist on the statistics branch only; none is in the game.'
        : 'The main findings over the runs on 1.0.3 as it is. Every figure is from the charts below; the tabs hold the detail.',
      h('ul', { class: 'findings' }, findings.map(f => h('li', {}, h('b', { text: f[0] + ' ' }), f[1])))));
  // The grid of all settings.
  const head1 = h('tr', {}, h('th', {}), Object.keys(MODES).map(m => h('th', { colspan: 3, text: MODES[m] })));
  const head2 = h('tr', {}, h('th', { text: 'Campaign (who you play)' }), Object.keys(MODES).flatMap(() => DIFFS.map(d => h('th', { text: d }))));
  const body = [];
  for (const c of INDEX.campaigns) {
    const tr = h('tr', {}, h('td', { text: `${shortCampaign(c.name)} (${SIDE[c.player]})` }));
    for (const m of Object.keys(MODES)) for (const d of DIFFS) for (const f of forcesOf(m)) {
      const rs = runsOf(c.id, m, d, f), n = rs.length, w = rs.filter(r => r.victor === c.player).length, bw = rs.filter(r => r.victor === 'blue').length, rw = rs.filter(r => r.victor === 'red').length;
      const td = h('td', { class: c.id === state.c && m === state.m && d === state.d && f === state.f ? 'sel' : '', tabindex: 0 });
      if (n) {
        const share = (bw - rw) / n, col = share >= 0 ? 'var(--blue)' : 'var(--red)';
        td.style.background = `color-mix(in srgb, ${col} ${Math.round(Math.abs(share) * 70)}%, var(--mid))`;
        td.style.color = Math.abs(share) > .55 ? '#fff' : 'var(--ink)';
        td.append(`${w}/${n}`, h('small', { text: `${fmt(median(rs.map(r => r.days_run)), 0)} d` }));
        const show = ev => { const ci = wilson(w, n); tip.show(ev, [h('div', { class: 'k', text: settingName({ c: c.id, m, d, f }) }), tip.row(null, 'you win', `${w} of ${n} (${pct(w / n)})`), tip.row(null, '95 % interval', `${pct(ci[0])}–${pct(ci[1])}`),
          tip.row('var(--blue)', 'Blue wins', bw), tip.row('var(--red)', 'Red wins', rw), tip.row(null, 'undecided at day 300', n - bw - rw), tip.row(null, 'median length', fmt(median(rs.map(r => r.days_run)), 0) + ' days')]); };
        td.addEventListener('pointermove', show); td.addEventListener('pointerleave', tip.hide);
      } else td.append('–');
      const pick = () => set({ c: c.id, m, d, f });
      td.addEventListener('click', pick); td.addEventListener('keydown', ev => { if (ev.key === 'Enter') pick(); });
      tr.append(td);
    }
    body.push(tr);
  }
  out.push(panel('Every setting at a glance', 'Wars won by the side you play, out of the wars run, and the median length in days, each mode played by its benchmark player. The colour is the side that won more often (blue or red), stronger the more one-sided. Select a cell to study that setting.',
    h('div', { class: 'scroll' }, h('table', { class: 'grid' }, h('thead', {}, head1, head2), h('tbody', {}, body))),
    legend([{ color: 'var(--blue)', label: 'Blue won more often', box: true }, { color: 'var(--mid)', label: 'even or undecided', box: true }, { color: 'var(--red)', label: 'Red won more often', box: true }])));
  if (!runs.length) { out.push(panel(settingName(), 'No wars of this setting are finished yet.')); return out; }
  // The selected setting's tiles.
  const n = runs.length, w = runs.filter(r => r.victor === p).length, l = runs.filter(r => r.victor === e).length, ci = wilson(w, n), days = runs.map(r => r.days_run);
  const ends = {}; for (const r of runs) { const k = r.decided ? `${SIDE[r.victor] || 'Nobody'} by ${String(r.ended_by).toLowerCase()}` : 'undecided at day 300'; ends[k] = (ends[k] || 0) + 1; }
  const offers = runs.filter(r => r.first_offer_day != null);
  out.push(panel(settingName(), `You play ${SIDE[p]} (${CAMP[state.c].sides[p]}). ${n} wars, the same ten seeds as every other setting.`,
    h('div', { class: 'tiles' },
      tile(`${w} / ${n}`, 'wars you won', `95 % interval ${pct(ci[0])}–${pct(ci[1])}`),
      tile(`${l} / ${n}`, 'wars the enemy won', `${n - w - l} undecided at day 300`),
      tile(fmt(median(days), 0), 'median days to the end', `quartiles ${fmt(quant(days, .25), 0)}–${fmt(quant(days, .75), 0)}, range ${fmt(Math.min(...days), 0)}–${fmt(Math.max(...days), 0)}`),
      tile(offers.length ? fmt(median(offers.map(r => r.first_offer_day)), 0) : '–', 'median day of the first peace offer', `${offers.length} of ${n} wars had one; all declined`),
      tile(fmt(median(runs.map(r => r.at[p + '.ships_lost'].end)), 0), 'your ships lost (median)', `enemy's ${fmt(median(runs.map(r => r.at[e + '.ships_lost'].end)), 0)}`),
      tile(pct(mean(runs.map(r => r.battles.n ? r.battles.won / r.battles.n : 0))), 'battles won by your side', `${fmt(mean(runs.map(r => r.battles.n)), 0)} battles a war`)),
    h('p', { class: 'note', style: 'margin-top:10px', text: 'How they ended: ' + Object.entries(ends).sort((a, b) => b[1] - a[1]).map(([k, v]) => `${k} ${v}`).join(' · ') })));
  // A war really played, beside the simulated ones of this campaign and mode.
  const ref = (window.REFERENCES || {})[`${state.c}__${state.m}`];
  if (ref) {
    const q3 = (fn, f2 = v => fmt(v, 1)) => { const v = runs.map(fn).filter(x => x != null && Number.isFinite(x)); return `${f2(median(v))}  (${f2(quant(v, .25))}–${f2(quant(v, .75))})`; };
    const start = median(runs.map(r => r.at[p + '.will'].d0));
    const rows = [
      ['Result', 'lost by collapse', `${l} of ${n} lost, ${w} won`],
      ['Days to the end', String(ref.days), q3(r => r.days_run, v => fmt(v, 0))],
      [`Days, scaled to a starting war will of ${ref.startWill}`, String(ref.days), q3(r => r.days_run * ref.startWill / start, v => fmt(v, 0))],
      ['Your war will lost a day', fmt((ref.startWill - ref.willEndOwn) / ref.days, 1), q3(r => (r.at[p + '.will'].d0 - r.at[p + '.will'].end) / r.days_run)],
      ['Enemy war will lost a day', fmt((ref.startWill - ref.willEndEnemy) / ref.days, 1), q3(r => (r.at[e + '.will'].d0 - r.at[e + '.will'].end) / r.days_run)],
      ['Enemy war will left at the end', pct(ref.willEndEnemy / ref.startWill), q3(r => r.at[e + '.will'].end / r.at[e + '.will'].d0, v => pct(v))],
      ['Battles a day', fmt(ref.battles / ref.days, 1), q3(r => r.battles.n / r.days_run)],
      ['Air strikes on bases a day', fmt(ref.strikes / ref.days, 1), q3(r => r.battles.strikes / r.days_run)],
      ['Battles won / lost by your side', `${pct(ref.won / ref.battles)} / ${pct(ref.lost / ref.battles)}`, `${pct(median(runs.map(r => r.battles.won / r.battles.n)))} / ${pct(median(runs.map(r => r.battles.lost / r.battles.n)))}`],
      ['Your side\'s ships lost a day', fmt(ref.shipsLost / ref.days, 1), q3(r => r.at[p + '.ships_lost'].end / r.days_run)],
      ['Enemy ships lost a day', fmt(ref.enemyShipsLost / ref.days, 1), q3(r => r.at[e + '.ships_lost'].end / r.days_run)],
      ['Your side\'s aircraft lost a day', fmt(ref.airLost / ref.days, 1), q3(r => r.at[p + '.air_lost'].end / r.days_run)],
      ['Enemy aircraft lost a day', fmt(ref.enemyAirLost / ref.days, 1), q3(r => r.at[e + '.air_lost'].end / r.days_run)],
      ['Battles of your own command a day', fmt(ref.mine / ref.days, 1), q3(r => r.battles.mine / r.days_run, v => fmt(v, 2))],
      ['Promotions', String(ref.promoted), q3(r => r.promotions, v => fmt(v, 0))],
    ];
    out.push(panel(ref.title, ref.note,
      h('div', { class: 'scroll' }, h('table', {}, h('thead', {}, h('tr', {}, ['', 'Played (1.0)', `Simulated 1.0.3, this setting: median (quartiles), ${n} wars`].map(c => h('th', { text: c })))),
        h('tbody', {}, rows.map(r => h('tr', {}, r.map(c => h('td', { text: c }))))))),
      h('p', { class: 'note', style: 'margin-top:10px', text: `In the played war his own command fought ${ref.mine} battles, sank ${ref.mineSunk} ships and lost ${ref.mineLost}. The simulated captain is the benchmark player: his own command's battles are the best of nine auto-resolves, the rest of his side fights as the game resolves it.` })));
  }
  const lv = levels(), cw = chartWidth(2);
  const km = kmChart({ title: 'Wars still undecided', sub: 'Kaplan–Meier estimate; a tick marks a war cut at the 300-day cap.', width: cw,
    groups: lv.map((x, i) => ({ label: x.label, color: lv.length > 1 ? LEVEL_COLORS[i] : 'var(--accent)', runs: runsOf(x.c, x.m, x.d, x.f) })) });
  const willSeries = [];
  if (lv.length === 1) for (const side of ['blue', 'red']) willSeries.push({ label: `${SIDE[side]} war will`, color: sideColor(side), fan: fan((await seriesOf(lv[0], side + '.will')).runs) });
  else for (const [i, x] of lv.entries()) willSeries.push({ label: x.label, color: LEVEL_COLORS[i], fan: fan((await seriesOf(x, p + '.will')).runs) });
  const step = (await seriesOf(lv[0], 'blue.will')).step;
  const will = lineChart({ title: lv.length === 1 ? 'War will' : `Your war will (${SIDE[p]})`, sub: 'Median, quartiles and 10–90 % of the wars still going. Talks at 25, collapse at 0.', step, series: willSeries, width: cw, refs: [{ y: 100, label: 'pressure 100' }] });
  out.push(panel('How long, and how the war will runs down', null, h('div', { class: 'cols wide' }, km, will)));
  // The war will by cause.
  const causes = [...new Set(runs.flatMap(r => ['blue', 'red'].flatMap(sd2 => Object.keys(r.will_by[sd2] || {}))))];
  const causeCharts = ['blue', 'red'].map(side => barChart({ title: `${SIDE[side]}: war will lost, by cause`, sub: 'Mean points lost in a war (gains shown as 0).', width: cw, unit: 'points', head: 'Cause',
    rows: causes.map(c => ({ label: c, value: Math.max(0, -mean(runs.map(r => (r.will_by[side] || {})[c] || 0))), color: sideColor(side), tip: `mean change ${fmt(mean(runs.map(r => (r.will_by[side] || {})[c] || 0)))}` })).sort((a, b) => b.value - a.value) }));
  out.push(panel('What wears the war will down', 'Weariness is the daily drain; the rest is what the enemy does to you.', h('div', { class: 'cols wide' }, causeCharts)));
  return out;
};

// ----- Progression -----
const METRICS = [['ships', 'Warships afloat'], ['ships_lost', 'Ships lost (running total)'], ['airframes', 'Aircraft at airfields'], ['air_lost', 'Aircraft lost (running total)'], ['subs', 'Submarines afloat'],
  ['capitals', 'Capital ships afloat'], ['ships_at_sea', 'Ships at sea'], ['groups', 'Naval groups'], ['bases', 'Bases held'], ['cells', 'Land cells held'], ['divs', 'Divisions'], ['divstr', 'Division strength'],
  ['lane_quality_mean', 'Supply lanes: mean quality'], ['lanes_under_50', 'Supply lane segments under 50 %'], ['merchants_sunk', 'Merchant ships sunk (running total)'], ['points', 'Points in hand']];
VIEWS.progress = async () => {
  const lv = levels(), cw = chartWidth(3), charts = [], p = player();
  for (const [id, label] of METRICS) {
    if (lv.length === 1) {
      const series = [];
      for (const side of ['blue', 'red']) { const d = await seriesOf(lv[0], `${side}.${id}`); series.push({ label: SIDE[side], color: sideColor(side), fan: fan(d.runs), step: d.step }); }
      charts.push(lineChart({ title: label, step: series[0].step, series, width: cw, height: 180 }));
    } else for (const side of ['blue', 'red']) {
      const series = [];
      for (const [i, x] of lv.entries()) { const d = await seriesOf(x, `${side}.${id}`); series.push({ label: x.label, color: LEVEL_COLORS[i], fan: fan(d.runs), step: d.step }); }
      charts.push(lineChart({ title: `${label} · ${SIDE[side]}${side === p ? ' (you)' : ''}`, step: series[0].step, series, width: cw, height: 180 }));
    }
  }
  // The side you play: points, deliveries, rank.
  const own = [];
  for (const [id, label] of [['player.earned', 'Points earned (running total)'], ['player.spent', 'Points spent (running total)'], ['player.ships_delivered', 'Ships delivered to you (running total)'],
    ['player.aircraft_delivered', 'Aircraft delivered to you (running total)'], ['player.rank', 'Your rank (0 lowest, 4 theatre)'], [`${p}.renown`, 'Renown']]) {
    const series = [];
    for (const [i, x] of lv.entries()) { const d = await seriesOf(x, id.replace(/^(blue|red)\./, CAMP[x.c].player + '.')); series.push({ label: lv.length === 1 ? label : x.label, color: lv.length === 1 ? sideColor(p) : LEVEL_COLORS[i], fan: fan(d.runs), step: d.step }); }
    own.push(lineChart({ title: label, step: series[0].step, series, width: cw, height: 180 }));
  }
  return [panel('The war day by day', `${lv.length === 1 ? settingName() : 'Compared across ' + (state.cmp === 'force' ? 'battles' : state.cmp) + ', the other settings as selected'}. Each line is the median over the wars still going that day; the bands hold the middle half and the middle 80 %. A line ends when fewer than three wars are left.`,
    h('div', { class: 'cols' }, charts)),
    panel(`Your side's purse and career (${SIDE[p]})`, 'In Theatre Commander the points re-buy what was lost each day; in Career they are your own and deliveries come from the allied fleets\' replacements.', h('div', { class: 'cols' }, own))];
};

// ----- Battles -----
VIEWS.battles = async () => {
  const runs = sel(), p = player(), e = enemy(), cw = chartWidth(2), out = [];
  if (!runs.length) return [panel(settingName(), 'No wars of this setting are finished yet.')];
  const cell = await load(`cell_${key()}.json`), n = cell.runs, bd = INDEX.bucket_days;
  // by ten days: battles a war, split by result.
  const buckets = cell.battles_by_bucket.filter(b => cell.run_days_in_bucket[b[0]] >= bd * Math.min(3, n) * .99);
  const perWar = (b, i) => b[i] / (cell.run_days_in_bucket[b[0]] / bd);
  const mk = i => ({ mid: buckets.map(b => perWar(b, i)), q25: [], q75: [], q10: [], q90: [], n: buckets.map(b => Math.round(cell.run_days_in_bucket[b[0]] / bd)) });
  out.push(panel('Battles over time', `${settingName()}. Battles per war in each ${bd} days, by the result for the side you play (${SIDE[p]}). Air strikes on bases are counted apart, below.`,
    h('div', { class: 'cols wide' },
      lineChart({ title: 'Battles per war, each ten days', step: bd, bands: false, width: cw, series: [{ label: 'won', color: 'var(--c2)', fan: mk(2) }, { label: 'drawn', color: 'var(--muted)', fan: mk(3) }, { label: 'lost', color: 'var(--c3)', fan: mk(4) }] }),
      lineChart({ title: 'Ships lost in battle per war, each ten days', step: bd, bands: false, width: cw, series: [{ label: `${SIDE[p]} (you)`, color: sideColor(p), fan: mk(5) }, { label: SIDE[e], color: sideColor(e), fan: mk(6) }] }))));
  // by region
  const regions = Object.entries(cell.battles_by_region).slice(0, 16);
  out.push(panel('Where the battles are fought', 'By sea region: battles per war, and how they went for your side.',
    h('div', { class: 'cols wide' },
      barChart({ title: 'Battles per war', width: cw, head: 'Sea region', unit: 'battles a war', rows: regions.map(([r, v]) => ({ label: pretty(r), value: v[0] / n, tip: `won ${pct(v[1] / v[0])}, drawn ${pct(v[2] / v[0])}, lost ${pct(v[3] / v[0])}` })) }),
      shareBars({ title: 'Result for your side', width: cw, head: 'Sea region', unit: 'battles', legend: [{ label: 'won', color: 'var(--c2)' }, { label: 'drawn', color: 'var(--other)' }, { label: 'lost', color: 'var(--c3)' }],
        rows: regions.map(([r, v]) => ({ label: pretty(r), note: `${fmt(v[4] / n, 1)} : ${fmt(v[5] / n, 1)} ships`, parts: [{ label: 'won', value: v[1], color: 'var(--c2)' }, { label: 'drawn', value: v[2], color: 'var(--other)' }, { label: 'lost', value: v[3], color: 'var(--c3)' }] })) })),
    h('p', { class: 'note', text: 'The figures beside the bars are ships lost per war in that region: yours, then the enemy\'s.' })));
  // Region by month: where the fighting is, when.
  if (cell.battles_by_region_period) {
    const dd = INDEX.density_days, periods = cell.run_days_in_period.map((v, i) => i).filter(i => cell.run_days_in_period[i] >= dd * Math.min(3, n) * .99);
    const rp = {}; for (const r of cell.battles_by_region_period) (rp[r[0]] = rp[r[0]] || {})[r[1]] = r;
    const regs = regions.map(r => r[0]), per = (r, i) => rp[r] && rp[r][i] ? rp[r][i][2] / (cell.run_days_in_period[i] / dd) : 0;
    const max = Math.max(1e-9, ...regs.flatMap(r => periods.map(i => per(r, i))));
    out.push(panel('Where and when', `Battles per war in each sea region, in each ${dd} days. Darker is more fighting; hover for how they went.`,
      heatTable({ head: 'Sea region', rows: regs.map(pretty), cols: periods.map(i => `d ${i * dd}–${i * dd + dd}`), kind: 'seq', max,
        cell: (r, c) => { const x = rp[regs[r]] && rp[regs[r]][periods[c]]; if (!x) return null; const v = per(regs[r], periods[c]);
          return { v, text: fmt(v, v < 10 ? 1 : 0), tip: [['battles a war', fmt(v, 2)], ['won / drawn / lost by you', `${pct(x[3] / x[2])} / ${pct(x[4] / x[2])} / ${pct(x[5] / x[2])}`], ['ships lost, yours : enemy\'s', `${fmt(x[6] / (cell.run_days_in_period[periods[c]] / dd), 1)} : ${fmt(x[7] / (cell.run_days_in_period[periods[c]] / dd), 1)}`]] }; } })));
  }
  // by kind + per-war distributions
  const kinds = Object.entries(cell.battles_by_kind).sort((a, b) => b[1][0] - a[1][0]);
  const lv = levels();
  const grp = fn => lv.map((x, i) => ({ label: x.label, color: lv.length > 1 ? LEVEL_COLORS[i] : 'var(--accent)', values: runsOf(x.c, x.m, x.d, x.f).map(fn).filter(v => v != null && Number.isFinite(v)) }));
  out.push(panel('Kinds of fight, and the exchange', 'One dot is one war. Compare across a setting with the selector above.',
    h('div', { class: 'cols wide' },
      barChart({ title: 'Fights per war by kind', width: cw, head: 'Kind', unit: 'a war', rows: kinds.map(([k, v]) => ({ label: prettyKind(k), value: v[0] / n, tip: `ships lost per war: yours ${fmt(v[4] / n, 1)}, enemy's ${fmt(v[5] / n, 1)}; aircraft: ${fmt(v[6] / n, 1)}, ${fmt(v[7] / n, 1)}` })) }),
      stripChart({ title: 'Share of battles your side won', width: cw, fmt: v => pct(v), groups: grp(r => r.battles.n ? r.battles.won / r.battles.n : null) }),
      stripChart({ title: `Your ships lost in the war (${SIDE[p]})`, width: cw, groups: grp(r => r.at[r.player + '.ships_lost'].end) }),
      stripChart({ title: `Enemy ships lost in the war (${SIDE[e]})`, width: cw, groups: grp(r => r.at[other(r.player) + '.ships_lost'].end) }),
      stripChart({ title: 'Exchange: enemy ships lost for each of yours', sub: 'Above 1 the enemy loses more ships than you.', width: cw, groups: grp(r => r.at[r.player + '.ships_lost'].end > 0 ? r.at[other(r.player) + '.ships_lost'].end / r.at[r.player + '.ships_lost'].end : null) }),
      stripChart({ title: 'Your merchant ships sunk on the lanes', width: cw, groups: grp(r => (r.merchants_sunk || {})[r.player] || 0) }))));
  return out;
};

// ----- Operations -----
// The vectors the data carries for orders and operations: 0 given, 1 accepted, 2 completed, 3 failed, 4 declined, 5 lapsed, 6 cancelled,
// 7 still open at the end, 8 side points, 9 promotion points, 10 days from accepted to done (summed), 11 handed down.
const ORDER_OUTCOMES = [['completed', 2, 'var(--c2)'], ['failed', 3, 'var(--c3)'], ['withdrawn', 6, 'var(--other)'], ['declined', 4, 'var(--c4)'], ['lapsed', 5, 'var(--c5)'], ['open at the end', 7, 'var(--c1)']];
const doneRate = v => v && v[2] + v[3] > 0 ? v[2] / (v[2] + v[3]) : null;
VIEWS.operations = async () => {
  const runs = sel().filter(r => r.ops), p = player(), cw = chartWidth(2), out = [], lv = levels();
  if (!runs.length) return [panel(settingName(), 'No wars of this setting are finished yet.')];
  const cell = await load(`cell_${key()}.json`), n = cell.runs;
  const tot = k => runs.reduce((a, r) => a.map((v, i) => v + (r.ops[k][i] || 0)), new Array(12).fill(0));
  const ord = tot('orders'), ops = tot('operations'), ciO = wilson(ord[2], ord[2] + ord[3]), ciP = wilson(ops[2], ops[2] + ops[3]);
  out.push(panel('Orders and operations', `${settingName()}. ${state.f === 'benchmark' ? 'The benchmark player answers every order and takes one operation of each staff board, of the kind the human commanders took (a fleet action, a land strike or an amphibious operation first)' : 'The scripted player answers every order and takes the first operation of each staff board'}; then his own ships and aircraft are sent to carry them out (the Method tab says how). "Carried out" is completed against failed, leaving aside those withdrawn at no fault.${state.f === 'balanced' ? '' : state.f === 'benchmark' ? ' Each order or phase under way is carried out once half its time has run (a strike order six hours after its strike), but for one in forty, which fails.' : ' In this forced setting the outcomes are forced as well.'}`,
    h('div', { class: 'tiles' },
      tile(fmt(ord[0] / runs.length, 1), 'orders on their own a war', `${fmt(ord[1] / runs.length, 1)} accepted, ${fmt(ord[4] / runs.length, 1)} declined`),
      tile(pct(doneRate(ord)), 'of them carried out', ord[2] + ord[3] ? `${ord[2]} of ${ord[2] + ord[3]}; 95 % interval ${pct(ciO[0])}–${pct(ciO[1])}` : 'none ended'),
      tile(fmt(ops[1] / runs.length, 1), 'operations taken a war', `${fmt(ops[0] / runs.length, 1)} offered`),
      tile(pct(doneRate(ops)), 'of the operations carried out', ops[2] + ops[3] ? `${ops[2]} of ${ops[2] + ops[3]}; 95 % interval ${pct(ciP[0])}–${pct(ciP[1])}` : 'none ended'),
      tile(fmt((ord[8] + ops[8]) / runs.length, 0), 'points they paid a war', `orders ${fmt(ord[8] / runs.length, 0)}, operations ${fmt(ops[8] / runs.length, 0)}`),
      tile(state.m === 'career' ? fmt((ord[9] + ops[9]) / runs.length, 0) : '–', 'promotion points from them a war', state.m === 'career' ? '+10 done, −10 failed, an operation ±25' : 'Career only'))));
  const rowsOf = (obj, prefix) => Object.entries(obj || {}).filter(([k]) => !prefix || k.startsWith(prefix)).map(([k, v]) => ({ label: prettyKind(prefix ? k.slice(prefix.length) : k), v }));
  const share = (title, rows, outcomes, head) => shareBars({ title, width: cw, head, unit: 'orders', legend: outcomes.map(([l, , c]) => ({ label: l, color: c })),
    rows: rows.map(r => ({ label: r.label, note: `${fmt(r.v[0] / n, 1)} a war`, parts: outcomes.map(([l, i, c]) => ({ label: l, value: r.v[i], color: c })) })) });
  const opOutcomes = ORDER_OUTCOMES.map(o => o[0] === 'declined' ? ['not taken', 4, 'var(--c4)'] : o);
  if (cell.orders_by_kind) {
    out.push(panel('How they end, by kind', 'Each bar is every order of that kind over the wars of this setting. For operations, "not taken" are the other offers of a board when one was chosen.',
      h('div', { class: 'cols wide' },
        share('Orders on their own', rowsOf(cell.orders_by_kind, 'lone|'), ORDER_OUTCOMES, 'Kind'),
        share('Operations, by template', rowsOf(cell.operations_by_template), opOutcomes, 'Template'),
        share('Phases of the operations taken', rowsOf(cell.orders_by_kind, 'phase|'), ORDER_OUTCOMES, 'Kind'),
        share('Orders accepted, by sea region', Object.entries(cell.orders_by_region || {}).slice(0, 14).map(([k, v]) => ({ label: pretty(k), v })), ORDER_OUTCOMES, 'Sea region'))));
    const timed = [...rowsOf(cell.orders_by_kind, 'lone|').map(r => ({ ...r, label: r.label })), ...rowsOf(cell.operations_by_template).map(r => ({ ...r, label: 'operation: ' + r.label }))].filter(r => r.v[2] > 0);
    const paid = [...rowsOf(cell.orders_by_kind, 'lone|'), ...rowsOf(cell.operations_by_template).map(r => ({ ...r, label: 'operation: ' + r.label }))].filter(r => r.v[8] > 0);
    out.push(panel('Time and pay', null, h('div', { class: 'cols wide' },
      barChart({ title: 'Days from accepted to done', sub: 'Mean over the completed ones.', width: cw, head: 'Kind', unit: 'days', fmt: v => fmt(v, 1), rows: timed.map(r => ({ label: r.label, value: r.v[10] / r.v[2], tip: `${r.v[2]} completed` })).sort((a, b) => b.value - a.value) }),
      barChart({ title: 'Points paid per war', width: cw, head: 'Kind', unit: 'points a war', rows: paid.map(r => ({ label: r.label, value: r.v[8] / n, tip: `${fmt(r.v[8] / Math.max(1, r.v[2]), 0)} a completed one` })).sort((a, b) => b.value - a.value) }))));
  }
  // Over time.
  const S = async (x, name) => { const d = await seriesOf(x, name); return { fan: fan(d.runs), step: d.step }; };
  const pair = async (title, a, b, la, lb) => {
    if (lv.length === 1) { const x = await S(lv[0], a), y = await S(lv[0], b); return lineChart({ title, step: x.step, width: cw, series: [{ label: la, color: 'var(--c2)', fan: x.fan }, { label: lb, color: 'var(--c3)', fan: y.fan }] }); }
    const series = []; let step = 3;
    for (const [i, x] of lv.entries()) { const d = await S(x, a); step = d.step; series.push({ label: x.label, color: LEVEL_COLORS[i], fan: d.fan }); }
    return lineChart({ title: `${title}: ${la}`, step, width: cw, series });
  };
  const single = async (title, name) => {
    const series = []; let step = 3;
    for (const [i, x] of lv.entries()) { const d = await S(x, name); step = d.step; series.push({ label: lv.length === 1 ? title : x.label, color: lv.length === 1 ? sideColor(p) : LEVEL_COLORS[i], fan: d.fan }); }
    return lineChart({ title, step, width: cw, series });
  };
  out.push(panel('Over the war', 'Running totals; medians and bands over the wars still going.', h('div', { class: 'cols wide' },
    await pair('Orders on their own', 'ops.orders_done', 'ops.orders_failed', 'completed', 'failed'),
    await pair('Operations', 'ops.operations_done', 'ops.operations_failed', 'completed', 'failed'),
    await single('Points paid by orders and operations', 'ops.order_points'),
    await single(state.m === 'career' ? 'Promotion points' : 'Groups under your direct control', state.m === 'career' ? 'ops.promotion_points' : 'ops.direct_groups'),
    await single('Strikes flown for orders (running total)', 'ops.strikes_flown'),
    await single(state.m === 'career' ? 'Your rank (0 lowest, 4 theatre)' : 'Fronts given air support (running total)', state.m === 'career' ? 'player.rank' : 'ops.fronts_supported'))));
  const grp = fn => lv.map((x, i) => ({ label: x.label, color: lv.length > 1 ? LEVEL_COLORS[i] : 'var(--accent)', values: runsOf(x.c, x.m, x.d, x.f).filter(r => r.ops).map(fn).filter(v => v != null && Number.isFinite(v)) }));
  out.push(panel('War by war', 'One dot is one war. Compare across a setting with the selector above.', h('div', { class: 'cols wide' },
    stripChart({ title: 'Share of orders carried out', width: cw, fmt: v => pct(v), groups: grp(r => doneRate(r.ops.orders)) }),
    stripChart({ title: 'Operations completed in the war', width: cw, groups: grp(r => r.ops.operations[2]) }),
    stripChart({ title: 'Operations failed in the war', width: cw, groups: grp(r => r.ops.operations[3]) }),
    stripChart({ title: 'Points paid by orders and operations', width: cw, groups: grp(r => r.ops.orders[8] + r.ops.operations[8]) }))));
  return out;
};

// ----- Game master -----
VIEWS['game-master'] = async () => {
  const runs = sel(), p = player(), e = enemy(), cw = chartWidth(2), out = [];
  if (!runs.length) return [panel(settingName(), 'No wars of this setting are finished yet.')];
  const cell = await load(`cell_${key()}.json`), n = cell.runs, l = { c: state.c, m: state.m, d: state.d, f: state.f };
  const S = async name => { const d = await seriesOf(l, name); return { fan: fan(d.runs), step: d.step, runs: d.runs }; };
  const eShips = await S(e + '.ships'), cap = await S('gm.ship_cap'), his = await S('gm.his_afloat'), placed = await S('gm.placed_ships'), left = await S('gm.left_ships'), lost = await S(e + '.ships_lost');
  const eAir = await S(e + '.airframes'), airCap = await S('gm.air_cap'), hisAir = await S('gm.his_land_aircraft'), eSubs = await S(e + '.subs');
  const subShare = eSubs.runs.map((r, i) => r.map((v, j) => { const t = eShips.runs[i] && eShips.runs[i][j]; return v == null || !t ? null : 100 * v / t; }));
  out.push(panel('The game master\'s fleet and its limits', `${settingName()}. The enemy (${SIDE[e]}) is run by the game master. Its ship limit follows your warships afloat; its airfield aircraft follow yours; submarines may be at most a quarter of its warships.`,
    h('div', { class: 'cols wide' },
      lineChart({ title: 'Warships: the enemy against its limit', step: eShips.step, width: cw, series: [{ label: `${SIDE[e]} afloat`, color: sideColor(e), fan: eShips.fan }, { label: 'its limit', color: 'var(--c4)', fan: cap.fan }, { label: `${SIDE[p]} afloat (counted)`, color: sideColor(p), fan: his.fan }] }),
      lineChart({ title: 'Ships brought in, taken off and lost (running totals)', step: placed.step, width: cw, series: [{ label: 'brought in', color: 'var(--c1)', fan: placed.fan }, { label: 'taken off unseen', color: 'var(--c2)', fan: left.fan }, { label: 'lost in battle', color: 'var(--c3)', fan: lost.fan }] }),
      lineChart({ title: 'Aircraft at airfields: the enemy against its limit', step: eAir.step, width: cw, series: [{ label: `${SIDE[e]} aircraft`, color: sideColor(e), fan: eAir.fan }, { label: 'its limit', color: 'var(--c4)', fan: airCap.fan }, { label: `${SIDE[p]} aircraft (counted)`, color: sideColor(p), fan: hisAir.fan }] }),
      lineChart({ title: 'Submarines as a share of the enemy\'s warships', step: eSubs.step, width: cw, yFmt: v => fmt(v, 0) + ' %', series: [{ label: 'submarine share', color: sideColor(e), fan: fan(subShare) }], refs: [{ y: 25, label: 'limit 25 %' }] }))));
  // Fleet share by navy.
  const nations = {}; for (const r of cell.placed) nations[r[1]] = (nations[r[1]] || 0) + r[3];
  const order = Object.keys(nations).sort((a, b) => nations[b] - nations[a]), top = order.slice(0, 6), col = nm => top.includes(nm) ? NATION_COLORS[top.indexOf(nm)] : 'var(--other)';
  const legendN = [...top.map(nm => ({ label: nm, color: col(nm) })), ...(order.length > 6 ?[{ label: 'Other', color: 'var(--other)' }] : [])];
  const byRegion = {}; for (const r of cell.placed) { const g = byRegion[r[0]] = byRegion[r[0]] || {}; const nm = top.includes(r[1]) ? r[1] : 'Other'; g[nm] = (g[nm] || 0) + r[3]; }
  const regionRows = Object.entries(byRegion).map(([r, g]) => ({ r, total: sum(Object.values(g)), g })).sort((a, b) => b.total - a.total);
  // The leading navy's share a region, with an interval over the wars.
  const ciRows = regionRows.map(row => {
    const lead = Object.entries(row.g).sort((a, b) => b[1] - a[1])[0][0];
    const shares = cell.placed_per_run.map(pr => { let t = 0, k = 0; for (const [kk, v] of Object.entries(pr.by)) { const [reg, nat] = kk.split('|'); if (reg === row.r) { t += v; if ((top.includes(nat) ? nat : 'Other') === lead) k += v; } } return t ? k / t : null; }).filter(v => v != null);
    const [mn, lo, hi] = meanCI(shares);
    return [pretty(row.r), fmt(row.total / n, 1), lead, pct(row.g[lead] / row.total), shares.length > 1 ? `${pct(Math.max(0, lo))}–${pct(Math.min(1, hi))}` : '–', shares.length];
  });
  const kindsBy = {}; for (const r of cell.placed) { const g = kindsBy[r[2]] = kindsBy[r[2]] || {}; const nm = top.includes(r[1]) ? r[1] : 'Other'; g[nm] = (g[nm] || 0) + r[3]; }
  out.push(panel('Whose navy the game master brings in', `Groups the game master placed, by the navy that leads the group, in each sea region and by the kind of group. ${fmt(sum(Object.values(nations)) / n, 0)} groups a war; ${pct(cell.mixed[1] ? cell.mixed[0] / cell.mixed[1] : 0)} of the surface groups that could be mixed carry ships of two navies.`,
    h('div', { class: 'cols wide' },
      shareBars({ title: 'By sea region', width: cw, head: 'Sea region', unit: 'groups', legend: legendN, rows: regionRows.map(row => ({ label: pretty(row.r), note: `${fmt(row.total / n, 1)} a war`, parts: legendN.map(x => ({ label: x.label, value: row.g[x.label] || 0, color: x.color })) })) }),
      shareBars({ title: 'By kind of group', width: cw, head: 'Kind', unit: 'groups', legend: legendN, rows: Object.entries(kindsBy).map(([k, g]) => ({ k, g, t: sum(Object.values(g)) })).sort((a, b) => b.t - a.t)
        .map(row => ({ label: prettyKind(row.k), note: `${fmt(row.t / n, 1)} a war`, parts: legendN.map(x => ({ label: x.label, value: row.g[x.label] || 0, color: x.color })) })) })),
    h('details', { class: 'tv', open: true }, h('summary', { text: 'The leading navy by region, with a 95 % interval over the wars' }), h('div', { class: 'scroll' }, h('table', {},
      h('thead', {}, h('tr', {}, ['Sea region', 'Groups a war', 'Leading navy', 'Its share (pooled)', '95 % interval of the wars\' shares', 'Wars with arrivals there'].map(c => h('th', { text: c })))),
      h('tbody', {}, ciRows.map(r => h('tr', {}, r.map(c => h('td', { text: c }))))))))));
  // Who is there: presence at sea by navy.
  const pres = {}; let navTot = {};
  for (const r of cell.presence) { if (r[0] !== e) continue; navTot[r[2]] = (navTot[r[2]] || 0) + r[4]; }
  const ptop = Object.keys(navTot).sort((a, b) => navTot[b] - navTot[a]).slice(0, 6), pcol = nm => ptop.includes(nm) ? NATION_COLORS[ptop.indexOf(nm)] : 'var(--other)';
  for (const r of cell.presence) { if (r[0] !== e) continue; const g = pres[r[1]] = pres[r[1]] || {}; const nm = ptop.includes(r[2]) ? r[2] : 'Other'; g[nm] = (g[nm] || 0) + r[4]; }
  const plegend = [...ptop.map(nm => ({ label: nm, color: pcol(nm) })), ...(Object.keys(navTot).length > 6 ?[{ label: 'Other', color: 'var(--other)' }] : [])];
  const presRows = Object.entries(pres).map(([r, g]) => ({ r, t: sum(Object.values(g)), g })).filter(x => x.t > 0).sort((a, b) => b.t - a.t);
  const purposes = Object.entries(cell.placed_by_purpose).sort((a, b) => b[1][0] - a[1][0]);
  out.push(panel('Who is at sea, and why groups arrive', 'Left: the enemy groups at sea on an average day, by the navy whose flag the group flies (the starting fleet included). Right: what each arrival was for.',
    h('div', { class: 'cols wide' },
      shareBars({ title: 'Enemy groups at sea on an average day', width: cw, head: 'Sea region', unit: 'group-days', legend: plegend, fmt: v => fmt(v / cell.run_days, 2),
        rows: presRows.map(row => ({ label: pretty(row.r), note: `${fmt(row.t / cell.run_days, 2)} groups`, parts: plegend.map(x => ({ label: x.label, value: row.g[x.label] || 0, color: x.color })) })) }),
      barChart({ title: 'Arrivals per war by purpose', width: cw, head: 'Purpose', unit: 'groups a war', rows: purposes.map(([k, v]) => ({ label: k, value: v[0] / n, tip: `${fmt(v[1] / n, 1)} ships a war` })) }),
      barChart({ title: 'How groups leave the map', sub: 'Groups the game master took off unseen, per war.', width: cw, head: 'Kind and place', unit: 'groups a war', rows: Object.entries(cell.left_by_kind).slice(0, 12).map(([k, v]) => ({ label: k, value: v[0] / n, tip: `${fmt(v[1] / n, 1)} ships a war` })) }),
      barChart({ title: 'Where arrivals are placed', width: cw, head: 'Way', unit: 'groups a war', rows: Object.entries(cell.placed_by_way).sort((a, b) => b[1][0] - a[1][0]).map(([k, v]) => ({ label: k, value: v[0] / n })) }))));
  return out;
};

// ----- Fronts -----
VIEWS.fronts = async () => {
  const runs = sel(), cw = chartWidth(3), out = [], lv = levels();
  if (!runs.length) return [panel(settingName(), 'No wars of this setting are finished yet.')];
  const first = await seriesOf(lv[0], 'blue.will'), fronts = [...new Set(first.names.filter(nm => nm.startsWith('front.') && nm.endsWith('.blue_share')).map(nm => nm.slice(6, -11)))];
  const shareCharts = [], divCharts = [], later = [];
  for (const f of fronts) {
    // A front that opens only during the war (a landing) has no line from day 0: named below, not charted.
    const whole = (await seriesOf(lv[0], `front.${f}.blue_share`)).runs;
    if (whole.filter(r => r[0] != null).length < Math.min(3, runs.length)) { later.push(`${pretty(f)} (in ${whole.length} of ${runs.length} wars)`); continue; }
    const series = [];
    if (lv.length === 1) { const d = await seriesOf(lv[0], `front.${f}.blue_share`); series.push({ label: 'Blue share of the front\'s cells', color: 'var(--blue)', fan: fan(d.runs) }); }
    else for (const [i, x] of lv.entries()) { const d = await seriesOf(x, `front.${f}.blue_share`); series.push({ label: x.label, color: LEVEL_COLORS[i], fan: fan(d.runs) }); }
    shareCharts.push(lineChart({ title: pretty(f), sub: 'Blue\'s share of the cells, %', step: first.step, series, width: cw, height: 170, yFmt: v => fmt(v, 0), refs: [{ y: 50, label: 'half' }], yMax: 100 }));
    if (lv.length === 1) {
      const ds = [];
      for (const side of ['blue', 'red']) { const d = await seriesOf(lv[0], `front.${f}.${side}_divstr`); ds.push({ label: SIDE[side], color: sideColor(side), fan: fan(d.runs) }); }
      divCharts.push(lineChart({ title: pretty(f), sub: 'Division strength on the front', step: first.step, series: ds, width: cw, height: 170 }));
    }
  }
  out.push(panel('The land fronts', `${lv.length === 1 ? settingName() : 'Compared across ' + (state.cmp === 'force' ? 'battles' : state.cmp)}. A front is listed once both sides hold ground on it. 100 % means blue holds every cell of the front, 0 % red does.`, h('div', { class: 'cols' }, shareCharts),
    later.length ? h('p', { class: 'note', style: 'margin-top:10px', text: 'Fronts opened only during the war, by a landing: ' + later.join(', ') + '. Their ground is on the Map tab.' }) : null));
  if (divCharts.length) out.push(panel('Strength on each front', 'The divisions\' summed strength, each side.', h('div', { class: 'cols' }, divCharts)));
  const ev = k => ['blue', 'red'].map(side => ({ label: SIDE[side], color: sideColor(side), values: runs.map(r => (r.events || {})[`${k}.${side}`] || 0) }));
  const cw2 = chartWidth(2);
  out.push(panel('What happened ashore, per war', 'One dot is one war.',
    h('div', { class: 'cols wide' },
      stripChart({ title: 'Divisions destroyed (the side that lost them)', width: cw2, groups: ev('division_destroyed') }),
      stripChart({ title: 'Key cities taken (the side that took them)', width: cw2, groups: ev('city') }),
      stripChart({ title: 'Bases taken (the side that took them)', width: cw2, groups: ev('base_taken') }),
      stripChart({ title: 'Fronts won outright', width: cw2, groups: ev('front_won') }),
      stripChart({ title: 'Landings: taken and thrown back', width: cw2, groups: [{ label: 'place taken', color: 'var(--c2)', values: runs.map(r => (r.events || {})['landing.ok'] || 0) }, { label: 'thrown back or failed', color: 'var(--c3)', values: runs.map(r => (r.events || {})['landing.failed'] || 0) }] }),
      stripChart({ title: 'Land cells that changed hands', width: cw2, groups: [{ label: 'changes a war', color: 'var(--accent)', values: runs.map(r => r.cells_changed || 0) }] }))));
  return out;
};

// ----- Factors -----
const ENDPOINTS = {
  win: ['You win the war (1) or not (0)', r => r.victor === r.player ? 1 : 0, v => pct(v)],
  days: ['Days to the end', r => r.days_run, v => fmt(v, 0)],
  ownlost: ['Your ships lost', r => r.at[r.player + '.ships_lost'].end, v => fmt(v, 0)],
  enemylost: ['Enemy ships lost', r => r.at[other(r.player) + '.ships_lost'].end, v => fmt(v, 0)],
  exchange: ['Exchange (log10 of enemy ships lost per ship of yours)', r => Math.log10((r.at[other(r.player) + '.ships_lost'].end + 1) / (r.at[r.player + '.ships_lost'].end + 1)), v => fmt(v, 2)],
  will60: ['Your war will on day 60', r => r.at[r.player + '.will'].d60 ?? null, v => fmt(v, 0)],
  ewill60: ['Enemy war will on day 60', r => r.at[other(r.player) + '.will'].d60 ?? null, v => fmt(v, 0)],
  battleswon: ['Share of battles your side won', r => r.battles.n ? r.battles.won / r.battles.n : null, v => pct(v)],
  placed: ['Ships the game master brought in', r => r.gm.placed_ships, v => fmt(v, 0)],
  ordersdone: ['Share of orders carried out', r => r.ops ? doneRate(r.ops.orders) : null, v => pct(v)],
  opsdone: ['Operations completed', r => r.ops ? r.ops.operations[2] : null, v => fmt(v, 1)],
  orderpoints: ['Points paid by orders and operations', r => r.ops ? r.ops.orders[8] + r.ops.operations[8] : null, v => fmt(v, 0)],
  mine: ['Battles of your own command a day (Career)', r => r.mode === 'career' ? r.battles.mine / r.days_run : null, v => fmt(v, 2)],
};
const FACTORS = [['campaign', 'Campaign', r => r.campaign, v => shortCampaign(CAMP[v].name)], ['mode', 'Mode', r => r.mode, v => MODES[v]], ['difficulty', 'Difficulty', r => r.difficulty, v => v],
  ['force', 'Battles', r => r.force, v => ({ balanced: 'Natural', player_best: 'You always win', enemy_best: 'Enemy always wins' })[v]]];
function anova(rows, factors) {
  // rows: [{y, f: [levels]}]. Main effects and two-way interactions by marginal means (exact for a balanced design).
  const N = rows.length, grand = mean(rows.map(r => r.y)), sst = sum(rows.map(r => (r.y - grand) ** 2)), table = [];
  const margin = idx => { const g = new Map(); for (const r of rows) { const k = idx.map(i => r.f[i]).join('|'); (g.get(k) || g.set(k, []).get(k)).push(r.y); } return g; };
  const main = factors.map((f, i) => { const g = margin([i]); return { ss: sum([...g.values()].map(v => v.length * (mean(v) - grand) ** 2)), df: g.size - 1, g }; });
  factors.forEach((f, i) => table.push({ name: f, ss: main[i].ss, df: main[i].df }));
  for (let i = 0; i < factors.length; i++) for (let j = i + 1; j < factors.length; j++) {
    const g = margin([i, j]), ssCells = sum([...g.values()].map(v => v.length * (mean(v) - grand) ** 2));
    table.push({ name: `${factors[i]} × ${factors[j]}`, ss: Math.max(0, ssCells - main[i].ss - main[j].ss), df: main[i].df * main[j].df });
  }
  const ssModel = sum(table.map(t => t.ss)), dfModel = sum(table.map(t => t.df)), sse = Math.max(0, sst - ssModel), dfe = N - 1 - dfModel, mse = sse / dfe;
  for (const t of table) { t.ms = t.df ? t.ss / t.df : NaN; t.F = t.ms / mse; t.p = fTail(t.F, t.df, dfe); t.eta = t.ss / sst; }
  table.push({ name: 'Residual (higher interactions and seed to seed)', ss: sse, df: dfe, ms: mse, eta: sse / sst });
  table.push({ name: 'Total', ss: sst, df: N - 1 });
  return table;
}
VIEWS.effects = async () => {
  const [label, fn, f1] = ENDPOINTS[state.endpoint] || ENDPOINTS.win, cw = chartWidth(2);
  const pool = RUNS.filter(r => state.scope === 'all' || r.campaign === state.c).map(r => ({ r, y: fn(r) })).filter(x => x.y != null && Number.isFinite(x.y));
  const factors = FACTORS.filter(f => f[0] !== 'force' && (state.scope === 'all' || f[0] !== 'campaign'));
  const ctl = h('div', { class: 'filters' },
    h('label', { class: 'f' }, h('span', { text: 'Outcome' }), h('select', { id: 'f-endpoint', onchange: e => set({ endpoint: e.target.value }) }, Object.entries(ENDPOINTS).map(([k, v]) => h('option', { value: k, selected: k === state.endpoint, text: v[0] })))),
    h('div', { class: 'f' }, h('span', { text: 'Wars included' }), seg([['all', 'All campaigns'], ['one', shortCampaign(CAMP[state.c].name) + ' only']], state.scope, v => set({ scope: v }))));
  const mains = factors.map(([id, name, get, show]) => {
    const lvls = [...new Set(pool.map(x => get(x.r)))];
    const order = id === 'difficulty' ? DIFFS : id === 'force' ? FORCES : lvls.sort();
    return stripChart({ title: name, sub: 'One dot a war; the diamond is the mean, its line the 95 % interval, the box the middle half.', width: cw, fmt: f1, zero: false, mean: true,
      groups: order.filter(v => lvls.includes(v)).map((v, i) => ({ label: show(v), color: LEVEL_COLORS[i % 4], values: pool.filter(x => get(x.r) === v).map(x => x.y) })) });
  });
  const meansTable = h('table', {}, h('thead', {}, h('tr', {}, ['Factor', 'Level', 'Wars', 'Mean', '95 % interval', 'SD'].map(c => h('th', { text: c })))),
    h('tbody', {}, factors.flatMap(([id, name, get, show]) => {
      const lvls = [...new Set(pool.map(x => get(x.r)))], order = id === 'difficulty' ? DIFFS : id === 'force' ? FORCES : lvls.sort();
      return order.filter(v => lvls.includes(v)).map(v => { const ys = pool.filter(x => get(x.r) === v).map(x => x.y), [mn, lo, hi] = meanCI(ys); return h('tr', {}, [name, show(v), ys.length, f1(mn), `${f1(lo)} to ${f1(hi)}`, f1(sd(ys))].map(c => h('td', { text: c }))); });
    })));
  const table = anova(pool.map(x => ({ y: x.y, f: factors.map(f => f[2](x.r)) })), factors.map(f => f[1]));
  const anovaTable = h('table', {}, h('thead', {}, h('tr', {}, ['Source', 'Sum of squares', 'df', 'Mean square', 'F', 'p', 'η² (share of the variance)'].map(c => h('th', { text: c })))),
    h('tbody', {}, table.map(t => h('tr', {}, [t.name, fmt(t.ss), t.df, t.ms == null ? '' : fmt(t.ms), t.F == null || Number.isNaN(t.F) ? '' : fmt(t.F, 2), t.p == null || Number.isNaN(t.p) ? '' : t.p < 0.0001 ? '< 0.0001' : t.p.toFixed(4), t.eta == null ? '' : pct(t.eta, 1)].map(c => h('td', { text: c }))))));
  // Difficulty x battles for the selected campaign and mode.
  const p = player();
  const inter = h('table', {}, h('thead', {}, h('tr', {}, h('th', { text: 'Difficulty' }), Object.keys(MODES).map(m => h('th', { text: MODES[m] })))),
    h('tbody', {}, DIFFS.map(d => h('tr', {}, h('td', { text: d }), Object.keys(MODES).map(m => { const ys = runsOf(state.c, m, d, 'benchmark').map(fn).filter(v => v != null && Number.isFinite(v)); return h('td', { text: ys.length ? `${f1(mean(ys))}  (n ${ys.length}, sd ${f1(sd(ys))})` : '–' }); })))));
  const counts = factors.map(f => new Set(pool.map(x => f[2](x.r))).size), cellsN = new Map();
  for (const x of pool) { const k = factors.map(f => f[2](x.r)).join('|'); cellsN.set(k, (cellsN.get(k) || 0) + 1); }
  const balanced = cellsN.size === counts.reduce((a, b) => a * b, 1) && new Set(cellsN.values()).size === 1;
  return [
    panel('Which setting moves the outcome', 'Pick an outcome; every war is one observation. The factors are the campaign, the mode (each with its benchmark player) and the difficulty. The same ten seeds are used in every setting, so settings are compared on common random numbers.', ctl),
    panel(`Main effects: ${label}`, null, h('div', { class: 'cols wide' }, mains), h('div', { class: 'scroll', style: 'margin-top:10px' }, meansTable)),
    panel('Analysis of variance', `${pool.length} wars. ${new Set(pool.map(x => x.y)).size < 2 ? 'Every war here has the same value of this outcome, so there is nothing to divide up: pick another outcome (days to the end, ships lost). ' : ''}Main effects and two-way interactions from the marginal means; ${balanced ? 'the design is balanced, so the decomposition is exact and order-free.' : 'the design is not balanced yet (runs missing), so read the sums of squares as approximate.'} For the win/lose outcome this is a linear probability model: use it for the size of the effects, not for exact p-values.`,
      h('div', { class: 'scroll' }, anovaTable)),
    panel(`Difficulty by mode: ${shortCampaign(CAMP[state.c].name)}`, `Mean of "${label}" in each of the six settings of the selected campaign.`, h('div', { class: 'scroll' }, inter)),
  ];
};

// ----- Method -----
VIEWS.method = async () => {
  const rows = [...RUNS].sort((a, b) => a.id < b.id ? -1 : 1);
  const t = h('table', {}, h('thead', {}, h('tr', {}, ['Campaign', 'Mode', 'Difficulty', 'Battles', 'Seed', 'Days', 'Winner', 'Ended by', 'First offer (day)', 'Battles', 'Won', 'Lost', 'Ships lost: you', 'enemy', 'GM ships brought in'].map(c => h('th', { text: c })))),
    h('tbody', {}, rows.map(r => h('tr', {}, [shortCampaign(CAMP[r.campaign].name), MODES[r.mode], r.difficulty, forceName(r.force, r.player), r.seed, fmt(r.days_run, 0), r.victor ? SIDE[r.victor] + (r.victor === r.player ? ' (you)' : '') : 'undecided', r.ended_by || '–',
      r.first_offer ? `${r.first_offer} (${fmt(r.first_offer_day, 0)})` : '–', r.battles.n, r.battles.won, r.battles.lost, r.at[r.player + '.ships_lost'].end, r.at[other(r.player) + '.ships_lost'].end, r.gm.placed_ships].map(c => h('td', { text: c }))))));
  const li = t2 => h('li', { text: t2 });
  return [
    panel('How the wars were run', null, h('ul', { style: 'margin:0;padding-left:18px;max-width:86ch;display:grid;gap:6px' },
      li(`Version: Dynamic Campaign Mod 1.0.3 (unreleased), branch test at 719e63ee, the mod's own simulation core run without the game. ${INDEX.runs} wars, generated ${INDEX.generated}.`),
      li('Design: 4 campaigns × 2 modes × 3 difficulties × 10 seeds, 240 wars, each mode played by its benchmark player. The seed sets the group draws and the land war\'s dice; the same ten seeds are used in every setting.'),
      li('Why a benchmark player: the first run of this study had three battle settings in each mode (natural battles, always winning, always losing). Played wars sent in by testers showed a human Theatre Commander at or beyond the always-win runs, and human Career captains winning nearly all their own battles while the rest of their side fought on as the game resolves it. So each mode now has one player modelled on them, and the first run\'s 720 wars are kept beside these, not in this page.'),
      li('The Theatre Commander benchmark is the first run\'s always-win player with five changes taken from the played wars. (1) Battles: the best of 9 auto-resolves, every second try fought with the window\'s "Fight to the end" (the humans won 90 % of their battles with next to none broken off). (2) Operations: of each staff board he takes a fleet action, a land strike or an amphibious operation before sea control or a convoy run, as they did. (3) Carrier strikes: a carrier group of his closes to 250 nm of each strike order\'s target and flies it off her deck when no field of his is in reach, again every 12 hours. (4) A strike order is done six hours after a strike has gone in, not at half its time, so the next is offered sooner. (5) One order in forty fails (theirs: 2 of 78). He is still slower than the humans were: see the findings.'),
      li('The Career benchmark: the same player for his own command only. Every battle his command is in is the best of 9; every other battle of his side is its commanders\', settled by the same auto-resolve the game runs for them, as it comes (always losing would be wrong: in the played wars the rest of the side won about 15 to 25 % of its battles, the first run\'s natural battles 16 to 41 %, always losing 5 to 16 %). His orders are carried out as the Theatre benchmark\'s. His promotion points count 1.5 times: by the game\'s own rules he was promoted on about day 20 and day 50 in the pilot wars, with the factor on days 9 to 23 and 17 to 37; the played captains were promoted on day 3 and on day 11.'),
      li('The game\'s rules as a new game starts them: new rules (war will), the campaign\'s own weather, commanders with traits, fog of war, the game master\'s ship and aircraft limits on. Time advances in 10-minute steps.'),
      li('The player is scripted, in both modes, and controls his ships himself: every task force is under his direct control ("Release bases": only the airfields and their squadrons are left to their commanders). Each hour a group that is worn out (fuel, weapons, damage: the side AI\'s own test) goes home; a group with an order carries it out; any other closes with the nearest enemy group his side knows of within 350 nm that is not far stronger, else hunts the waters where it is. A landing force without orders stays in port.'),
      li('Theatre Commander: the whole side is his, and each day his points re-buy the ships and aircraft lost. Career: the first task-force start of the campaign\'s first nation with its default pick; he joins every battle of another command his units can reach and takes every promotion at its default post, his command growing with it.'),
      li('Orders and operations: every order ships or aircraft can carry out is accepted (a SEAL insertion is declined where the post may; a captain cannot refuse), and the first operation of each staff board is taken. For each order or phase under way the nearest fit group of his goes: targets his side knows are chased, areas hunted or held, convoys escorted, lanes covered, a port invaded or a beach landed on by a group with the battalions (a second group covering it), a cable tapped by submarines. Strike orders are flown from his nearest field in reach with a strike loadout, again every 12 hours; an air-support order puts a strike squadron on the front. Every order and operation is recorded from offer to outcome, with its points, promotion points and war will.'),
      li('Battles: every contact is auto-resolved. A battle that is not the benchmark player\'s keeps its seeded result. One of his is fought 9 times with other seeds and the result best for him kept (enemy combat value destroyed less his own lost). It is the best the dice allow, not a guaranteed win: hopeless battles are still lost, and a third to a half end with the enemy breaking off.'),
      li('End: peace offers are recorded and declined, so each war runs until a side collapses or is overrun, capped at 300 days. Wars cut at the cap are censored in the survival curves.'),
      li('Charts: lines are medians over the wars still going on that day, bands the quartiles and the 10–90 % range; a line stops when fewer than three wars are left. Intervals on proportions are Wilson 95 %; on means, Student t 95 % over the wars.'),
      li('Limits: the benchmark players are still scripts (no refits, no purchases beyond replacing losses, no operations of their own planning, one group to an order), and they rest on six played wars; battles are the auto-resolve model, not played battles; a Career captain relieved with no post free waits for one and fights little meanwhile; ten wars a setting give wide intervals for a single setting, tight ones when pooled.'))),
    panel('Every war', `${rows.length} rows.`, h('div', { class: 'scroll', style: 'max-height:520px;overflow:auto' }, t)),
  ];
};

VIEWS.map = async () => window.MapView.render();

// ---------- start ----------
function route() { const id = location.hash.slice(1), was = state.tab; state.tab = TABS.some(t => t[0] === id) ? id : 'overview'; if (was !== state.tab) scrollTo(0, 0); render(); }
let resizeTimer; addEventListener('resize', () => { clearTimeout(resizeTimer); resizeTimer = setTimeout(render, 200); });
addEventListener('hashchange', route);
async function start() {
  try {
    [INDEX, RUNS] = await Promise.all([load('index.json'), load('runs.json')]);
  } catch (e) { $('#main').replaceChildren(h('div', { class: 'panel' }, h('h2', { text: 'The data files are missing' }), h('p', { class: 'note', text: String(e.message || e) }))); return; }
  CAMP = {};
  for (const c of INDEX.campaigns) CAMP[c.id] = c;
  if (!CAMP[state.c]) state.c = (INDEX.campaigns.find(c => c.id === 'east_asia_1985') || INDEX.campaigns[0]).id;
  const total = 240, settings = Object.keys(INDEX.cells).length, trial = state.set === 'trial';
  $('#eyebrow').textContent = trial ? 'Dynamic Campaign Mod · rebalance trial on 1.0.3 (statistics branch 0c6d0885, not in the game) · simulated wars'
    : 'Dynamic Campaign Mod · 1.0.3 (unreleased, test 719e63ee) · simulated wars';
  $('#lede').textContent = `${INDEX.runs} simulated wars${INDEX.runs < total ? ` of ${total} planned (the rest are still running)` : ''} over ${settings} settings: four campaigns, Theatre Commander and Career, three difficulties, each mode played by a benchmark player modelled on human commanders' saves. `
    + (trial ? 'Shown: the rebalance trial of 25 November, the same wars run with the trial\'s rule changes. ' : 'Shown: 1.0.3 as it is, before the trial. ')
    + 'Pick a setting below; every chart follows it.';
  route();
}
async function pickSet(s) { if (s === state.set) return; state.set = s; save(); await start(); }
start();
