/* DCM 1.0.3 War Statistics: the map (average of the wars, or one war replayed). Uses app.js's helpers at call time. */
'use strict';
window.MapView = (() => {
  const ms = { view: 'avg', step: 0, playing: false, timer: null, layers: { land: true, bases: true, blue: true, red: true, battles: true, sinkings: false, placed: false } };
  let ctxData = null; // {st, map, replay, canvas, base, W, H, proj}

  function css(name) { return getComputedStyle(document.documentElement).getPropertyValue(name).trim(); }
  function mix(a, b, t) {
    const pa = parse(a), pb = parse(b);
    return `rgb(${Math.round(pa[0] + (pb[0] - pa[0]) * t)},${Math.round(pa[1] + (pb[1] - pa[1]) * t)},${Math.round(pa[2] + (pb[2] - pa[2]) * t)})`;
  }
  function parse(c) {
    if (c.startsWith('#')) { const v = c.length === 4 ? c.slice(1).split('').map(x => x + x).join('') : c.slice(1); return [0, 2, 4].map(i => parseInt(v.slice(i, i + 2), 16)); }
    const m = c.match(/[\d.]+/g) || [0, 0, 0]; return m.slice(0, 3).map(Number);
  }

  function setup(st, width) {
    const [latMin, latMax, lonMin, lonMax] = st.bounds, mid = (latMin + latMax) / 2 * Math.PI / 180;
    const sx = width / (lonMax - lonMin), sy = sx / Math.max(0.35, Math.cos(mid)), H = Math.round((latMax - latMin) * sy);
    const lon = v => { while (v < lonMin) v += 360; while (v > lonMax + 1e-6 && v - 360 >= lonMin) v -= 360; return v; };
    return { W: width, H, sx, sy, x: l => (lon(l) - lonMin) * sx, y: la => (latMax - la) * sy, lonMin, latMax };
  }

  // The fixed ground: sea, land, the land cells as held at the start.
  function drawBase(st, proj, dpr) {
    const c = document.createElement('canvas'); c.width = proj.W * dpr; c.height = proj.H * dpr;
    const g = c.getContext('2d'); g.scale(dpr, dpr);
    g.fillStyle = css('--sea'); g.fillRect(0, 0, proj.W, proj.H);
    if (st.land.length > 1) {
      const [latMax, lonMin, step, cols, rows] = st.land[0].split(',').map(Number);
      g.fillStyle = css('--land');
      for (let r = 0; r < rows && r + 1 < st.land.length; r++) {
        const runs = st.land[r + 1].split(' ').map(Number); let col = 0, land = false;
        for (const run of runs) {
          if (land && run > 0) g.fillRect((lonMin + col * step - proj.lonMin) * proj.sx, (proj.latMax - (latMax - r * step)) * proj.sy, run * step * proj.sx + .5, step * proj.sy + .5);
          col += run; land = !land;
        }
      }
    }
    return c;
  }

  function cellSize(proj) { return Math.max(1.5, 0.19 * proj.sx); }

  function draw() {
    const d = ctxData; if (!d) return;
    const { st, map, replay, canvas, proj } = d, dpr = devicePixelRatio || 1, g = canvas.getContext('2d');
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.drawImage(d.base, 0, 0, proj.W, proj.H);
    const blue = css('--blue'), red = css('--red'), midc = css('--mid'), ink = css('--ink'), surface = css('--surface'), blueland = css('--blueland'), redland = css('--redland');
    const day = ms.view === 'avg' ? ms.step * INDEX.map_step : ms.step * replay.step, cs = cellSize(proj);
    // Land control.
    if (ms.layers.land) {
      const owner = d.ownerNow;
      if (ms.view === 'avg') {
        // the start, then the cells that changed in some war: blue's share
        if (!d.startLayer) {
          const c = document.createElement('canvas'); c.width = proj.W * dpr; c.height = proj.H * dpr; const gg = c.getContext('2d'); gg.scale(dpr, dpr);
          for (const cell of st.cells) { if (cell[2] > 1) continue; gg.fillStyle = cell[2] === 0 ? blueland : redland; gg.fillRect(proj.x(cell[1] / 100) - cs / 2, proj.y(cell[0] / 100) - cs / 2, cs, cs); }
          d.startLayer = c;
        }
        g.drawImage(d.startLayer, 0, 0, proj.W, proj.H);
        const si = Math.min(ms.step, map.alive.length - 1);
        map.cells.forEach((ci, k) => {
          let ch = map.cells_blue[k][si]; if (ch === '-' || ch == null) return;
          const v = ch === 'a' ? 1 : Number(ch) / 10, cell = st.cells[ci];
          g.fillStyle = v >= .5 ? mix(midc, blue, (v - .5) * 2) : mix(midc, red, (.5 - v) * 2);
          g.fillRect(proj.x(cell[1] / 100) - cs / 2, proj.y(cell[0] / 100) - cs / 2, cs, cs);
        });
      } else {
        owner.fill(-1);
        for (const c of replay.cells) { if (c[0] > day) break; owner[c[1]] = c[2]; }
        st.cells.forEach((cell, i) => {
          const o = owner[i] >= 0 ? owner[i] : cell[2]; if (o > 1) return;
          g.fillStyle = owner[i] >= 0 && owner[i] !== cell[2] ? (o === 0 ? blue : red) : (o === 0 ? blueland : redland);
          g.fillRect(proj.x(cell[1] / 100) - cs / 2, proj.y(cell[0] / 100) - cs / 2, cs, cs);
        });
      }
    }
    const bin = INDEX.bin, bw = bin * proj.sx, bh = bin * proj.sy;
    if (ms.view === 'avg') {
      const period = Math.min(Math.floor(day / INDEX.density_days), map.run_days_in_period.length - 1), rd = map.run_days_in_period[period] || 0;
      // Ships at sea: the mean number in each two-degree box.
      for (const [sideIx, on, col] of [[0, ms.layers.blue, blue], [1, ms.layers.red, red]]) {
        if (!on || !rd) continue;
        g.fillStyle = col;
        for (const e of map.density) {
          if (e[0] !== period || e[1] !== sideIx) continue;
          const v = e[4] / rd; if (v < 0.02) continue;
          g.globalAlpha = Math.min(.8, .12 + .5 * Math.sqrt(v / 6));
          g.fillRect(proj.x(e[3] * bin), proj.y(e[2] * bin + bin), bw - 1, bh - 1);
        }
        g.globalAlpha = 1;
      }
      if (ms.layers.battles && rd) {
        g.strokeStyle = ink; g.lineWidth = 1.2;
        for (const e of map.battles) {
          if (e[0] !== period) continue;
          const perWar = e[3] / (rd / INDEX.density_days), r = Math.min(bh / 2, 1.5 + 3.2 * Math.sqrt(perWar));
          g.beginPath(); g.arc(proj.x(e[2] * bin) + bw / 2, proj.y(e[1] * bin + bin) + bh / 2, r, 0, 6.3); g.stroke();
        }
      }
      if (ms.layers.sinkings) {
        g.fillStyle = css('--c4');
        for (const e of map.sinkings) { const r = Math.min(bh / 2.2, 1 + 1.6 * Math.sqrt(e[3] / map.runs)); g.fillRect(proj.x(e[2] * bin) + bw / 2 - r, proj.y(e[1] * bin + bin) + bh / 2 - r, 2 * r, 2 * r); }
      }
      if (ms.layers.placed) {
        g.strokeStyle = css('--c1'); g.lineWidth = 1.6;
        for (const e of map.placed) { const r = Math.min(bh / 2, 1.5 + 2.4 * Math.sqrt(e[2] / map.runs)); g.beginPath(); g.moveTo(proj.x(e[1] * bin) + bw / 2, proj.y(e[0] * bin + bin) + bh / 2 - r); g.lineTo(proj.x(e[1] * bin) + bw / 2 + r, proj.y(e[0] * bin + bin) + bh / 2 + r); g.lineTo(proj.x(e[1] * bin) + bw / 2 - r, proj.y(e[0] * bin + bin) + bh / 2 + r); g.closePath(); g.stroke(); }
      }
    } else {
      // One war: the groups where they are, the last four days' battles.
      const frame = replay.frames[Math.min(ms.step, replay.frames.length - 1)];
      if (ms.layers.battles) {
        g.strokeStyle = ink; g.lineWidth = 1.6;
        for (const b of replay.battles) {
          if (b[0] > day || b[0] < day - 4) continue;
          const x = proj.x(b[2]), y = proj.y(b[1]), r = 4 + Math.min(6, (b[5] + b[6]) * .8);
          g.beginPath(); g.moveTo(x - r, y - r); g.lineTo(x + r, y + r); g.moveTo(x + r, y - r); g.lineTo(x - r, y + r); g.stroke();
        }
      }
      if (frame) for (const grp of frame[1]) {
        const [side, kind, , ships, atSea, la, lo, mine] = grp;
        if ((side === 0 && !ms.layers.blue) || (side === 1 && !ms.layers.red)) continue;
        if (replay.kinds[kind].endsWith('convoy')) continue;
        const x = proj.x(lo), y = proj.y(la), r = 2 + Math.sqrt(ships) * 1.1;
        g.beginPath(); g.arc(x, y, r, 0, 6.3);
        g.fillStyle = side === 0 ? blue : red; g.strokeStyle = surface; g.lineWidth = 1;
        if (atSea) { g.fill(); g.stroke(); } else { g.globalAlpha = .45; g.fill(); g.globalAlpha = 1; }
        if (mine) { g.strokeStyle = ink; g.lineWidth = 1.5; g.beginPath(); g.arc(x, y, r + 2.5, 0, 6.3); g.stroke(); }
      }
    }
    // Bases.
    if (ms.layers.bases) {
      const changed = new Map();
      if (ms.view === 'avg') { const si = Math.min(ms.step, map.alive.length - 1); for (const b of map.bases) if (b[si + 1] != null) changed.set(b[0], b[si + 1] / 100); }
      else for (const b of replay.bases) { if (b[0] > day) break; if (b[1] >= 0) changed.set(b[1], b[2] === 0 ? 1 : 0); }
      st.bases.forEach((b, i) => {
        if (b[6] > 1) return;
        const v = changed.has(i) ? changed.get(i) : (b[6] === 0 ? 1 : 0), x = proj.x(b[4]), y = proj.y(b[3]), r = b[2] === 'AirBase' ? 2.6 : 3.6;
        g.fillStyle = v >= .5 ? mix(midc, blue, (v - .5) * 2) : mix(midc, red, (.5 - v) * 2);
        g.strokeStyle = ink; g.lineWidth = changed.has(i) && Math.abs(v - (b[6] === 0 ? 1 : 0)) > .05 ? 1.8 : .7;
        g.beginPath(); g.rect(x - r, y - r, 2 * r, 2 * r); g.fill(); g.stroke();
      });
    }
    d.caption.textContent = ms.view === 'avg'
      ? `Day ${day}: ${map.alive[Math.min(ms.step, map.alive.length - 1)]} of ${map.runs} wars still going. Ship boxes and battle rings are for days ${Math.floor(day / INDEX.density_days) * INDEX.density_days}–${Math.floor(day / INDEX.density_days) * INDEX.density_days + INDEX.density_days}.`
      : (() => { const w = replay.will.find(x => x[0] >= day) || replay.will[replay.will.length - 1]; return `Seed ${replay.seed}, day ${day} of ${fmt(replay.days, 0)}: war will Blue ${fmt(w[1], 0)}, Red ${fmt(w[2], 0)}.${day >= Math.floor(replay.days) ? ` ${replay.victor ? SIDE[replay.victor] + ' wins by ' + String(replay.ended_by).toLowerCase() : 'Undecided at the cap'}.` : ''}`; })();
  }

  function maxStep() { const d = ctxData; return ms.view === 'avg' ? Math.max(0, d.map.alive.filter(a => a > 0).length - 1) : d.replay.frames.length - 1; }
  function stop() { ms.playing = false; clearInterval(ms.timer); }

  async function render() {
    stop();
    const st = await load(`static_${state.c}.json`);
    let map, replay;
    try { [map, replay] = await Promise.all([load(`map_${key()}.json`), load(`replay_${key()}.json`)]); }
    catch (e) { return [panel(settingName(), 'No wars of this setting are finished yet.')]; }
    const width = Math.max(300, Math.min(1180, $('#main').clientWidth - 34)), proj = setup(st, width), dpr = devicePixelRatio || 1;
    const canvas = h('canvas', { width: proj.W * dpr, height: proj.H * dpr, style: `width:${proj.W}px;height:${proj.H}px`, role: 'img', 'aria-label': 'Map of the theatre' });
    const caption = h('p', { class: 'note', style: 'margin:6px 0 0' });
    ctxData = { st, map, replay, canvas, proj, caption, base: drawBase(st, proj, dpr), ownerNow: new Int8Array(st.cells.length) };
    ms.step = Math.min(ms.step, maxStep());
    const slider = h('input', { type: 'range', id: 'map-day', min: 0, max: maxStep(), value: ms.step, step: 1, 'aria-label': 'Day', oninput: e => { ms.step = Number(e.target.value); draw(); } });
    const play = h('button', { class: 'btn', type: 'button', text: 'Play', onclick: () => {
      if (ms.playing) { stop(); play.textContent = 'Play'; return; }
      ms.playing = true; play.textContent = 'Pause';
      if (ms.step >= maxStep()) ms.step = 0;
      ms.timer = setInterval(() => { if (!document.body.contains(canvas) || ms.step >= maxStep()) { stop(); play.textContent = 'Play'; return; } ms.step++; slider.value = ms.step; draw(); }, ms.view === 'avg' ? 700 : 160);
    } });
    const layer = (id, label) => h('label', {}, h('input', { type: 'checkbox', id: 'layer-' + id, checked: ms.layers[id], onchange: e => { ms.layers[id] = e.target.checked; draw(); } }), label);
    const views = seg([['avg', 'Average of the wars'], ['one', `One war (seed ${replay.seed})`]], ms.view, v => { ms.view = v; ms.step = 0; set({}); });
    canvas.addEventListener('pointermove', e => {
      const r = canvas.getBoundingClientRect(), px = (e.clientX - r.left) * proj.W / r.width, py = (e.clientY - r.top) * proj.H / r.height;
      const lat = proj.latMax - py / proj.sy, lonRaw = proj.lonMin + px / proj.sx, lon = lonRaw > 180 ? lonRaw - 360 : lonRaw;
      const rows = [h('div', { class: 'k', text: `${Math.abs(lat).toFixed(1)}° ${lat >= 0 ? 'N' : 'S'}, ${Math.abs(lon).toFixed(1)}° ${lon >= 0 ? 'E' : 'W'}` })];
      let best = null, bd = 12;
      st.bases.forEach(b => { const dd = Math.hypot(proj.x(b[4]) - px, proj.y(b[3]) - py); if (dd < bd) { bd = dd; best = b; } });
      if (best) rows.push(h('b', { text: `${best[1]} (${best[2] === 'AirBase' ? 'airfield' : 'port'}), ${pretty(best[5])}` }));
      if (ms.view === 'avg') {
        const day = ms.step * INDEX.map_step, period = Math.min(Math.floor(day / INDEX.density_days), map.run_days_in_period.length - 1), rd = map.run_days_in_period[period] || 0;
        const la = Math.floor(lat / INDEX.bin), norm = v => { let x = v * INDEX.bin; while (x < proj.lonMin) x += 360; return x; };
        const inBin = (eLa, eLo) => eLa === la && Math.abs(norm(eLo) - Math.floor(lonRaw / INDEX.bin) * INDEX.bin) < 1e-6;
        for (const [sideIx, name, col] of [[0, 'Blue ships at sea', 'var(--blue)'], [1, 'Red ships at sea', 'var(--red)']]) {
          const e2 = map.density.find(x => x[0] === period && x[1] === sideIx && inBin(x[2], x[3]));
          if (e2 && rd) rows.push(tip.row(col, name + ' (mean)', fmt(e2[4] / rd, 2)));
        }
        const b = map.battles.find(x => x[0] === period && inBin(x[1], x[2]));
        if (b && rd) rows.push(tip.row(null, 'battles a war in these 30 days', fmt(b[3] / (rd / INDEX.density_days), 2)), tip.row(null, 'won / drawn / lost by you', `${b[4]} / ${b[5]} / ${b[6]}`));
      }
      tip.show(e, rows);
    });
    canvas.addEventListener('pointerleave', tip.hide);
    const p = player();
    const node = panel('The theatre over time', `${settingName()}. "Average of the wars": land cells and bases are coloured by the share of the wars still going in which Blue holds them (grey is half and half); boxes are the mean number of ships at sea in each two-degree box; rings are battles. "One war" replays the war of the lowest seed: one dot a naval group, sized by its ships, faint when in port${state.m === 'career' ? ', ringed when it is in your own command' : ''}; crosses are the last four days' battles.`,
      h('div', { class: 'mapctl' }, views, play, slider),
      h('div', { class: 'mapctl' }, layer('land', 'Land control'), layer('bases', 'Bases'), layer('blue', 'Blue ships'), layer('red', 'Red ships'), layer('battles', 'Battles'),
        ms.view === 'avg' ? layer('sinkings', 'Merchant sinkings (whole war)') : null, ms.view === 'avg' ? layer('placed', 'Game master arrivals (whole war)') : null),
      legend([{ color: 'var(--blue)', label: 'Blue', box: true }, { color: 'var(--mid)', label: 'contested', box: true }, { color: 'var(--red)', label: 'Red', box: true },
        { color: 'var(--c4)', label: 'merchants sunk', box: true }, { color: 'var(--c1)', label: 'game master arrivals (triangles)' }]),
      h('div', { class: 'mapwrap scroll' }, canvas), caption);
    // Sea control by region over time: the table twin of the ship boxes.
    const regs = {}; for (const r of map.region_ships) (regs[r[0]] = regs[r[0]] || {})[r[1]] = r.slice(2);
    const stepsShown = map.alive.map((a, i) => i).filter(i => map.alive[i] > 0 && i % 3 === 0);
    const regNames = Object.keys(regs).sort(), val = (r, side, i) => (regs[r][side] || [])[i] ?? 0;
    const tableNode = panel('Who holds each sea', `Mean warships in each sea region (in port or at sea), Blue / Red, every ${3 * INDEX.map_step} days. The colour is the side with more ships there, stronger the more one-sided. The table twin of the map.`,
      heatTable({ head: 'Sea region', rows: regNames.map(pretty), cols: stepsShown.map(i => 'day ' + i * INDEX.map_step), kind: 'div',
        cell: (r, c) => { const b = val(regNames[r], 'blue', stepsShown[c]), rd = val(regNames[r], 'red', stepsShown[c]); if (b + rd < 0.05) return null;
          return { v: (b - rd) / (b + rd), text: `${fmt(b, 1)} / ${fmt(rd, 1)}`, tip: [['Blue ships', fmt(b, 2)], ['Red ships', fmt(rd, 2)], ['Blue share', pct(b / (b + rd))]] }; } }));
    requestAnimationFrame(draw);
    return [node, tableNode];
  }
  return { render };
})();
