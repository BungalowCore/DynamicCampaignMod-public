// The globe editor's mockup: the page around the globe (globe.js). It reads a real campaign (the old editor's generated data) and
// the game's heightmap; the front brush really paints; nothing is saved.
'use strict';
(() => {
  const $ = id => document.getElementById(id);
  const esc = s => String(s == null ? '' : s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
  const map = $('map'), over = $('over'), ctx = over.getContext('2d');
  const RAD = Globe.RAD, view = Globe.view;
  const P = [0, 0, 0], Q = [0, 0, 0];

  let D = null, C = null;                      // the data file, its campaign
  let cells = null, owner = null, startOwner = null, sectorIndex = null, sectorSize = null;
  let bases = new Map(), forces = new Map(), nodes = new Map(), corps = new Map();
  let hits = [];                               // what is drawn, for the pointer: { x, y, r, kind, ref, name, more }
  let tool = null, selected = null, hovered = null, brushSide = 1, brushSize = 3, sideTab = 0, forceTab = 'sea';
  const undo = [];
  const layers = { graticule: true, borders: true, grid: true, sides: true, front: true, sectors: true, names: true,
                   bases: true, atSea: true, land: true, rail: true, patrols: true, opening: true, supply: true };
  const LAYERS = [['MAP', ['graticule', 'Graticule'], ['borders', 'Country borders'], ['grid', 'Hex grid'], ['sides', 'Land sides'], ['front', 'Front line'], ['sectors', 'Sea sectors'], ['names', 'Names']],
                  ['FORCES', ['bases', 'Bases'], ['atSea', 'Forces at sea'], ['land', 'Land units'], ['rail', 'Railways'], ['patrols', 'Patrol routes'], ['opening', 'Opening moves'], ['supply', 'Supply']]];

  // ---- The rail's tools ----
  const TOOLS = [
    ['CAMPAIGN'],
    ['setup', 'Setup', 'Name, date, sides and nations, rules', '<path d="M4 7h9M17 7h3M4 12h3M11 12h9M4 17h11M19 17h1"/><circle cx="15" cy="7" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="17" r="2"/>'],
    ['texts', 'Briefings and texts', 'The opening briefing, the messages', '<path d="M7 3h8l4 4v14H7zM15 3v4h4M10 12h6M10 16h6"/>'],
    ['SEA'],
    ['sectors', 'Sea sectors and fleets', 'Draw the sectors, give them to fleets', '<path d="M3 6l6-2 6 3 6-2v13l-6 2-6-3-6 2zM9 4v13M15 7v13"/>'],
    ['patrols', 'Patrol routes', 'Where each group patrols', '<path d="M6 16c1-7 5-3 7-7s3-3 5-3"/><circle cx="5" cy="18" r="2"/><circle cx="19" cy="6" r="2"/>'],
    ['supply', 'Supply', 'Depots, and who feeds whom', '<path d="M4 8l8-4 8 4v8l-8 4-8-4zM4 8l8 4 8-4M12 12v8"/>'],
    ['FORCES'],
    ['bases', 'Bases', 'Ports and airfields', '<circle cx="12" cy="5" r="2"/><path d="M12 7v13M8 11h8M5 14c0 4 3 6 7 6s7-2 7-6"/>'],
    ['forces', 'Naval and air forces', 'Task forces, submarines, squadrons', '<path d="M3 16h18l-2.500 4h-13zM7 16v-4h10v4M10 12V8h4v4M12 8V5"/>'],
    ['land', 'Land units', 'Corps and divisions', '<rect x="4" y="7" width="16" height="10"/><path d="M4 7l16 10M20 7 4 17"/>'],
    ['LAND'],
    ['front', 'Front line', 'Paint whose ground it is', '<path d="M12 3c-3 3 3 5 0 9s3 5 0 9M5 7l3 2-3 2M19 13l-3 2 3 2"/>'],
    ['rail', 'Railways', 'Stations and track', '<path d="M8 3v18M16 3v18M8 7h8M8 12h8M8 17h8"/>'],
    ['WAR'],
    ['opening', 'Opening moves', 'Landings under way, ground already taken', '<path d="M4 19c1-8 6-12 14-12M14 4l4 3-3 4"/>'],
  ];

  function buildRail() {
    const rail = $('rail');
    rail.innerHTML = TOOLS.map((t, i) => t.length === 1 ? (i ? '<hr>' : '') + `<small>${t[0]}</small>`
      : `<button data-tool="${t[0]}" aria-label="${esc(t[1])}" data-tip="${esc(t[1])}" data-more="${esc(t[2])}"><svg viewBox="0 0 24 24">${t[3]}</svg></button>`).join('') + '<div class="gap"></div>';
    rail.onclick = e => {
      const b = e.target.closest('button');
      if (b)
        setTool(tool === b.dataset.tool ? null : b.dataset.tool);
    };
    rail.onmousemove = e => {
      const b = e.target.closest('button');
      if (!b)
        return hideTip();
      const box = b.getBoundingClientRect();
      showTip(60, box.top + 4, b.dataset.tip, b.dataset.more);
    };
    rail.onmouseleave = hideTip;
  }

  function showTip(x, y, text, more) {
    const tip = $('tip');
    tip.innerHTML = esc(text) + (more ? `<small>${esc(more)}</small>` : '');
    tip.style.display = 'block';
    tip.style.left = Math.min(x, innerWidth - tip.offsetWidth - 8) + 'px';
    tip.style.top = y + 'px';
  }
  function hideTip() { $('tip').style.display = 'none'; }
  function say(text) { $('where').innerHTML = `<b>${esc(text)}</b>`; }

  // ---- Reading the campaign ----
  const cont = lon => { const b = C.bounds, mid = (b.lonMin + b.lonMax) / 2; return mid + ((((lon - mid + 180) % 360) + 360) % 360) - 180; };
  const sideNo = id => id === C.sides[0].id ? 1 : id === C.sides[1].id ? 2 : 0;
  const sideColour = n => n === 1 ? '#277dcd' : n === 2 ? '#d35b55' : '#949aa1';

  function picture(uri) {
    return new Promise((done, fail) => {
      const image = new Image();
      image.onload = () => {
        const c = document.createElement('canvas');
        c.width = image.width;
        c.height = image.height;
        const g = c.getContext('2d', { willReadFrequently: true });
        g.drawImage(image, 0, 0);
        done(g.getImageData(0, 0, c.width, c.height));
      };
      image.onerror = fail;
      image.src = uri;
    });
  }

  async function loaded(data) {
    D = data;
    C = data.campaign;
    document.title = C.name.replace(/^DCM /, '') + ' · Campaign Editor (mockup)';
    for (const b of C.bases) bases.set(b.id, b);
    for (const f of C.forces) forces.set(f.name, f);
    for (const n of (C.landWar && C.landWar.rail && C.landWar.rail.nodes) || []) nodes.set(n.id, n);
    for (const c of (C.landWar && C.landWar.corps) || []) corps.set(c.id, Object.assign({ divisions: [] }, c));
    for (const d of (C.landWar && C.landWar.divisions) || []) if (corps.has(d.corps)) corps.get(d.corps).divisions.push(d);
    for (const c of corps.values()) {
      const placed = c.divisions.filter(d => d.at);
      if (placed.length)
        c.at = [placed.reduce((s, d) => s + d.at[0], 0) / placed.length, placed.reduce((s, d) => s + cont(d.at[1]), 0) / placed.length];
    }

    if (D.cells) {
      const image = await picture(D.cells.picture), n = image.width * image.height, index = new Int32Array(n);
      for (let i = 0; i < n; i++)
        index[i] = image.data[i * 4] << 16 | image.data[i * 4 + 1] << 8 | image.data[i * 4 + 2];
      cells = { w: image.width, h: image.height, scale: D.cells.pixelsPerDegree, index, origin: D.cells.origin };
      owner = Uint8Array.from(D.cells.owner, sideNo);
      startOwner = owner.slice();
    }
    if (D.sectors) {
      const image = await picture(D.sectors.picture);
      sectorSize = [image.width, image.height, D.sectors.pixelsPerDegree];
      sectorIndex = new Uint8Array(image.width * image.height);
      for (let i = 0; i < sectorIndex.length; i++)
        sectorIndex[i] = image.data[i * 4 + 2];
    }
    Globe.setTheatre(C.bounds, cells);
    if (cells)
      Globe.setOwners(owner, null);
    view.lat = C.view.lat;
    view.lon = C.view.lon;
    view.ppd = Math.max(Globe.smallest(), C.view.pixelsPerDegree * 0.62);
    stats();
    buildLayers();
    redraw();

    const raw = await (await fetch('game/lowres.raw')).arrayBuffer();
    Globe.setHeightmap(new Int16Array(raw));
    $('loading').remove();
    redraw();
  }

  function stats() {
    const start = new Date(C.start);
    $('title').textContent = C.name.replace(/^DCM /, '');
    $('sDate').textContent = start.toISOString().slice(0, 10);
    $('sSides').textContent = C.sides.map(s => s.aiOnly ? 'AI' : 'playable').join(' · ');
    const depots = C.bases.filter(b => b.depot).length;
    $('sBases').textContent = C.bases.length;
    $('sBases2').textContent = `${depots} depots · ${C.bases.filter(b => b.captured).length} taken`;
    $('sForces').textContent = C.forces.length;
    $('sForces2').textContent = `${C.forces.filter(f => f.at).length} at sea · ${(C.patrols || []).length} patrols`;
    const divisions = (C.landWar && C.landWar.divisions) || [];
    $('sLand').textContent = divisions.length;
    $('sLand2').textContent = `${corps.size} corps and armies`;
    $('sFleets').textContent = (C.fleets || []).length;
    $('sFleets2').textContent = `${D.sectors ? D.sectors.names.length : 0} sea sectors`;
    const found = problems();
    $('sCheck').textContent = found.length ? `${found.length} to look at` : 'Ready to play';
    $('sCheck').className = found.length ? 'bad' : 'ok';
  }

  // What the page can tell by itself. The finished editor asks the game instead: its loader refuses or warns, in its own words.
  function problems() {
    const out = [];
    const add = (stop, text, more, at) => out.push({ stop, text, more, at });
    for (const f of C.forces)
      if (!bases.has(f.base))
        add(true, `${f.name} starts at a base that does not exist`, f.base);
    for (const p of C.patrols || [])
      if (!forces.has(p.force))
        add(true, `A patrol route names no force`, p.force, p.points[0]);
    for (const i of C.invasions || []) {
      const landing = forces.get(i.landing), target = bases.get(i.target);
      if (!landing || !target || landing.side === target.side)
        add(true, `The landing by ${i.landing} has no enemy base to take`, i.target);
    }
    if (D.sectors && C.fleets)
      for (const side of C.sides) {
        const fleets = C.fleets.filter(f => f.side === side.id);
        if (fleets.length)
          for (const s of D.sectors.names) {
            const n = fleets.filter(f => f.regions.includes(s.id)).length;
            if (n !== 1)
              add(true, `${s.name}: ${n ? 'in ' + n + ' fleets' : 'in no fleet'} of ${side.name}`, 'Every sector belongs to exactly one fleet a side', [s.lat, s.lon]);
          }
      }
    if (cells) {
      let behind = 0, first = null;
      for (const d of C.landWar.divisions) {
        const px = d.at ? Globe.cellPixel(d.at[0], cont(d.at[1])) : -1, cell = px >= 0 ? cells.index[px] : 0;
        if (cell > 0 && owner[cell - 1] && owner[cell - 1] !== sideNo(d.side)) { behind++; first = first || d.at; }
      }
      if (behind)
        add(false, `${behind} land unit${behind > 1 ? 's stand' : ' stands'} on the enemy's ground`, 'Move them, or paint the front around them', first);
    }
    return out;
  }

  // ---- Drawing on the globe ----
  function gc(a, b, t) {      // a point along the great circle between two places
    const v = p => { const f = p[0] * RAD, l = p[1] * RAD; return [Math.cos(f) * Math.cos(l), Math.cos(f) * Math.sin(l), Math.sin(f)]; };
    const A = v(a), B = v(b), w = Math.acos(Math.max(-1, Math.min(1, A[0] * B[0] + A[1] * B[1] + A[2] * B[2])));
    if (w < 1e-9)
      return a;
    const sa = Math.sin((1 - t) * w) / Math.sin(w), sb = Math.sin(t * w) / Math.sin(w);
    const x = sa * A[0] + sb * B[0], y = sa * A[1] + sb * B[1], z = sa * A[2] + sb * B[2];
    return [Math.atan2(z, Math.hypot(x, y)) / RAD, Math.atan2(y, x) / RAD];
  }

  // A line through places ([lat, lon, lat, lon, ...]), cut where it goes round the back of the globe. Long legs follow the great circle.
  function trace(flat, long) {
    let pen = false;
    const to = (lat, lon) => {
      Globe.project(lat, lon, P);
      if (P[2] <= 0.02) { pen = false; return; }
      if (pen) ctx.lineTo(P[0], P[1]); else ctx.moveTo(P[0], P[1]);
      pen = true;
    };
    for (let i = 0; i < flat.length; i += 2) {
      if (long && i > 0) {
        const a = [flat[i - 2], flat[i - 1]], b = [flat[i], flat[i + 1]];
        const steps = Math.ceil(Math.hypot(a[0] - b[0], (a[1] - b[1]) * Math.cos(a[0] * RAD)) / 2);
        for (let s = 1; s < steps; s++) { const m = gc(a, b, s / steps); to(m[0], m[1]); }
      }
      to(flat[i], flat[i + 1]);
    }
  }

  const taken = new Set();
  function free(x, y, w) {     // labels keep off each other: a coarse grid of taken places
    const keys = [];
    for (let gx = Math.floor(x / 40); gx <= Math.floor((x + w) / 40); gx++)
      keys.push(gx + ':' + Math.floor(y / 15));
    if (keys.some(k => taken.has(k)))
      return false;
    keys.forEach(k => taken.add(k));
    return true;
  }
  function label(text, x, y, colour, size, halo, centred, always) {
    ctx.font = `${size}px Roboto, "Segoe UI", Arial, sans-serif`;
    const w = ctx.measureText(text).width, left = centred ? x - w / 2 : x;
    if (!always && !free(left, y, w))
      return;
    ctx.lineJoin = 'round';
    ctx.lineWidth = 3;
    ctx.strokeStyle = halo;
    ctx.strokeText(text, left, y);
    ctx.fillStyle = colour;
    ctx.fillText(text, left, y);
  }

  const ANCHOR = new Path2D('M10 6.200V16.500M6.800 8.800H13.200M3.800 11.200C3.800 14.600 6.600 16.500 10 16.500S16.200 14.600 16.200 11.200M3.800 11.200l-1 1.600M3.800 11.200l1.700 1M16.200 11.200l1 1.600M16.200 11.200l-1.700 1');
  const RING = new Path2D('M11.700 4.500A1.700 1.700 0 1 1 8.300 4.500A1.700 1.700 0 1 1 11.700 4.500');
  const PLANE = new Path2D('M10 2.200 11.300 7.200 17.600 11.600V13.100L11.300 11.700 10.900 15.500 13.100 17.100V18.100L10 17.300 6.900 18.100V17.100L9.100 15.500 8.700 11.700 2.400 13.100V11.600L8.700 7.200Z');

  // A base's tile, as the campaign map draws it: ours a light tile with blue glyphs, theirs red with white ones.
  function baseTile(x, y, size, side, glyphs, depot) {
    const w = size * glyphs.length, left = Math.round(x - w / 2), top = Math.round(y - size / 2);
    ctx.fillStyle = side === 2 ? '#c82828' : side === 1 ? '#dee7f0' : '#8a9097';
    ctx.strokeStyle = 'rgba(20,26,32,.85)';
    ctx.lineWidth = 1;
    ctx.fillRect(left, top, w, size);
    ctx.strokeRect(left + 0.5, top + 0.5, w - 1, size - 1);
    glyphs.forEach((glyph, i) => {
      ctx.save();
      ctx.translate(left + i * size + size * 0.1, top + size * 0.1);
      ctx.scale(size * 0.8 / 20, size * 0.8 / 20);
      const ink = side === 2 ? '#ffffff' : side === 1 ? '#2f5f88' : '#22262a';
      if (glyph === 'port') {
        ctx.strokeStyle = ink;
        ctx.lineWidth = 1.9;
        ctx.lineCap = 'round';
        ctx.stroke(ANCHOR);
        ctx.stroke(RING);
      } else {
        ctx.fillStyle = ink;
        ctx.fill(PLANE);
      }
      ctx.restore();
    });
    if (depot) {
      ctx.fillStyle = '#d5a876';
      ctx.fillRect(left + w - 4, top - 3, 7, 7);
      ctx.strokeStyle = '#1e1f22';
      ctx.strokeRect(left + w - 3.500, top - 2.500, 6, 6);
    }
  }

  // A land unit's counter: ours a rectangle, theirs a diamond (APP-6), with the arm's mark.
  function counter(x, y, side, type, big, cut) {
    const w = big ? 31 : 24, h = big ? 19 : 15, d = big ? 14 : 11;
    ctx.lineWidth = 1.4;
    ctx.strokeStyle = '#000';
    ctx.fillStyle = side === 1 ? '#80e0ff' : '#ff8080';
    ctx.beginPath();
    if (side === 1) ctx.rect(Math.round(x - w / 2) + 0.5, Math.round(y - h / 2) + 0.5, w, h);
    else { ctx.moveTo(x, y - d); ctx.lineTo(x + d, y); ctx.lineTo(x, y + d); ctx.lineTo(x - d, y); ctx.closePath(); }
    if (big) {
      ctx.save();
      ctx.translate(2.200, -2.200);
      ctx.fill();
      ctx.stroke();
      ctx.restore();
    }
    ctx.fill();
    ctx.stroke();
    ctx.lineWidth = 1.1;
    const a = side === 1 ? w / 2 - 1 : d * 0.5, b = side === 1 ? h / 2 - 1 : d * 0.5;
    ctx.beginPath();
    if (type !== 'armour') { ctx.moveTo(x - a, y - b); ctx.lineTo(x + a, y + b); ctx.moveTo(x + a, y - b); ctx.lineTo(x - a, y + b); }
    if (type === 'armour' || type === 'mechanised') ctx.ellipse(x, y, a * 0.62, b * 0.5, 0, 0, 7);
    if (type === 'airborne') { ctx.moveTo(x - 4, y + b - 1); ctx.quadraticCurveTo(x - 2, y + b - 5, x, y + b - 1); ctx.quadraticCurveTo(x + 2, y + b - 5, x + 4, y + b - 1); }
    if (type === 'marines') { ctx.moveTo(x, y - b + 1); ctx.lineTo(x, y + b - 1); }
    ctx.stroke();
  }

  let asked = false;
  function redraw() {
    if (asked)
      return;
    asked = true;
    requestAnimationFrame(() => { asked = false; paint(); });
  }

  function paint() {
    Globe.show.graticule = +layers.graticule;
    Globe.show.grid = +layers.grid;
    Globe.show.sides = +layers.sides;
    Globe.show.front = +layers.front;
    Globe.draw();
    const [w, h] = Globe.size(), dpr = devicePixelRatio || 1, ppd = view.ppd;
    if (over.width !== Math.round(w * dpr) || over.height !== Math.round(h * dpr)) {
      over.width = Math.round(w * dpr);
      over.height = Math.round(h * dpr);
    }
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    ctx.textBaseline = 'middle';
    taken.clear();
    hits = [];
    if (!C)
      return;
    const seen = () => P[2] > 0.05 && P[0] > -40 && P[1] > -40 && P[0] < w + 40 && P[1] < h + 40;
    const chosen = (kind, ref) => selected && selected.kind === kind && selected.ref === ref;

    if (layers.borders && ppd > 5) {
      ctx.strokeStyle = 'rgba(34,36,40,.8)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      for (const line of D.borders) trace(line);
      ctx.stroke();
    }

    if (layers.sectors && D.sectors) {
      ctx.strokeStyle = tool === 'sectors' ? 'rgba(230,238,245,.8)' : 'rgba(230,238,245,.47)';
      ctx.lineWidth = tool === 'sectors' ? 1.4 : 1;
      ctx.setLineDash([6, 4]);
      ctx.beginPath();
      for (const line of D.sectors.lines) trace(line);
      ctx.stroke();
      ctx.setLineDash([]);
    }

    if (layers.supply) {
      const feed = (from, to, wide, side) => {
        if (!from || !to || from === to)
          return;
        ctx.strokeStyle = side === 1 ? 'rgba(95,138,191,.8)' : 'rgba(191,84,84,.75)';
        ctx.lineWidth = wide;
        ctx.setLineDash([5, 4]);
        ctx.beginPath();
        trace([from.lat, cont(from.lon), to.lat, cont(to.lon)], true);
        ctx.stroke();
      };
      for (const b of C.bases) feed(bases.get(b.supplyFrom), b, 1.2, sideNo(b.side));
      for (const f of C.fleets || []) feed(bases.get(f.depot), bases.get(f.base), 2, sideNo(f.side));
      ctx.setLineDash([]);
    }

    if (layers.rail && ppd > 7 && C.landWar && C.landWar.rail) {
      ctx.beginPath();
      for (const [a, b] of C.landWar.rail.links) {
        const A = nodes.get(a), B = nodes.get(b);
        if (A && B) trace([A.lat, cont(A.lon), B.lat, cont(B.lon)], true);
      }
      ctx.strokeStyle = 'rgba(200,194,180,.78)';
      ctx.lineWidth = 1;
      ctx.stroke();
      ctx.strokeStyle = 'rgba(200,194,180,.59)';
      ctx.lineWidth = 4;
      ctx.setLineDash([1, 9]);
      ctx.stroke();
      ctx.setLineDash([]);
      if (ppd > 16)
        for (const n of nodes.values()) {
          Globe.project(n.lat, cont(n.lon), P);
          if (!seen()) continue;
          ctx.fillStyle = '#e8e4da';
          ctx.strokeStyle = 'rgba(20,26,32,.86)';
          ctx.lineWidth = 1.5;
          ctx.beginPath();
          if (n.kind === 'depot') ctx.rect(P[0] - 3, P[1] - 3, 6, 6); else ctx.arc(P[0], P[1], 2.750, 0, 7);
          ctx.stroke();
          ctx.fill();
          if (tool === 'rail') {
            hits.push({ x: P[0], y: P[1], r: 8, kind: 'node', ref: n, name: n.name, more: `${n.kind} · ${n.country}` });
            if (ppd > 30) label(n.name, P[0] + 7, P[1], '#e8e4da', 11, '#1c2530');
          }
        }
    }

    if (layers.patrols)
      for (const p of C.patrols || []) {
        const f = forces.get(p.force), side = f ? sideNo(f.side) : 0, lit = chosen('patrol', p) || tool === 'patrols';
        const flat = [];
        for (const q of p.points) flat.push(q[0], cont(q[1]));
        if (p.points.length > 2) flat.push(flat[0], flat[1]);
        ctx.strokeStyle = sideColour(side);
        ctx.globalAlpha = chosen('patrol', p) ? 1 : lit ? 0.85 : 0.5;
        ctx.lineWidth = chosen('patrol', p) ? 2.2 : 1.3;
        ctx.setLineDash([3, 4]);
        ctx.beginPath();
        trace(flat, true);
        ctx.stroke();
        ctx.setLineDash([]);
        if (lit)
          for (let i = 0; i < p.points.length; i++) {
            Globe.project(flat[i * 2], flat[i * 2 + 1], P);
            if (!seen()) continue;
            ctx.fillStyle = sideColour(side);
            ctx.beginPath();
            ctx.arc(P[0], P[1], 3, 0, 7);
            ctx.fill();
            hits.push({ x: P[0], y: P[1], r: 8, kind: 'patrol', ref: p, name: p.force, more: `Patrol route · ${p.points.length} points` });
          }
        ctx.globalAlpha = 1;
      }

    if (layers.opening)
      for (const i of C.invasions || []) {
        const f = forces.get(i.landing), t = bases.get(i.target);
        if (!f || !f.at || !t) continue;
        const side = sideNo(f.side), flat = [f.at[0], cont(f.at[1]), t.lat, cont(t.lon)];
        ctx.strokeStyle = side === 1 ? '#80e0ff' : '#ff8080';
        ctx.lineWidth = 2.4;
        ctx.beginPath();
        trace(flat, true);
        ctx.stroke();
        Globe.project(t.lat, cont(t.lon), P);
        const near = gc([flat[0], flat[1]], [flat[2], flat[3]], 0.94);
        Globe.project(near[0], near[1], Q);
        if (P[2] > 0.05 && Q[2] > 0.05) {
          const a = Math.atan2(P[1] - Q[1], P[0] - Q[0]), tipX = P[0] - 13 * Math.cos(a), tipY = P[1] - 13 * Math.sin(a);
          ctx.fillStyle = ctx.strokeStyle;
          ctx.beginPath();
          ctx.moveTo(tipX, tipY);
          ctx.lineTo(tipX - 11 * Math.cos(a - 0.42), tipY - 11 * Math.sin(a - 0.42));
          ctx.lineTo(tipX - 11 * Math.cos(a + 0.42), tipY - 11 * Math.sin(a + 0.42));
          ctx.fill();
          const half = gc([flat[0], flat[1]], [flat[2], flat[3]], 0.5);
          Globe.project(half[0], half[1], Q);
          if (ppd > 9) label(`LANDING · ${i.sailHours} h`, Q[0], Q[1] - 12, '#ffd0d0', 10.500, '#1c2530', true, true);
        }
      }

    if (layers.land && C.landWar && ppd > 11) {
      const divisions = ppd >= 26;
      if (divisions)
        for (const d of C.landWar.divisions) {
          if (!d.at) continue;
          Globe.project(d.at[0], cont(d.at[1]), P);
          if (!seen()) continue;
          counter(P[0], P[1], sideNo(d.side), d.type, false);
          hits.push({ x: P[0], y: P[1], r: 11, kind: 'division', ref: d, name: d.name, more: `${d.type}${d.brigade ? ' brigade' : ' division'} · ${corps.has(d.corps) ? corps.get(d.corps).name : d.corps}` });
        }
      else
        for (const c of corps.values()) {
          if (!c.at) continue;
          Globe.project(c.at[0], c.at[1], P);
          if (!seen()) continue;
          counter(P[0], P[1], sideNo(c.side), 'infantry', true);
          hits.push({ x: P[0], y: P[1], r: 14, kind: 'corps', ref: c, name: c.name, more: `${c.divisions.length} divisions and brigades · ${c.nation}` });
        }
    }

    if (layers.bases) {
      const order = { minor: 0, major: 1, key: 2 };
      const list = C.bases.slice().sort((a, b) => (order[a.weight] || 0) - (order[b.weight] || 0));
      const labels = [];
      for (const b of list) {
        Globe.project(b.lat, cont(b.lon), P);
        if (!seen()) continue;
        const weight = b.weight || 'minor';
        if (ppd < 9 && weight !== 'key' || ppd < 15 && weight === 'minor') continue;
        const size = weight === 'minor' ? 16 : 21, side = sideNo(b.side);
        let glyphs = [b.kind === 'AirBase' ? 'field' : 'port'], x = P[0], y = P[1];
        if (b.kind === 'AirBase' && b.port && bases.has(b.port)) {       // an airfield beside its port shares the port's tile
          const port = bases.get(b.port);
          Globe.project(port.lat, cont(port.lon), Q);
          if (Math.hypot(Q[0] - x, Q[1] - y) < 18) continue;
        } else if (b.kind !== 'AirBase') {
          const fields = C.bases.filter(a => a.port === b.id && a.kind === 'AirBase');
          if (fields.some(a => { Globe.project(a.lat, cont(a.lon), Q); return Math.hypot(Q[0] - x, Q[1] - y) < 18; }))
            glyphs = ['port', 'field'];
        }
        baseTile(x, y, size, side, glyphs, b.depot);
        if (chosen('base', b) || hovered && hovered.ref === b) {
          ctx.strokeStyle = '#f0a030';
          ctx.lineWidth = 2;
          ctx.strokeRect(x - size * glyphs.length / 2 - 3, y - size / 2 - 3, size * glyphs.length + 6, size + 6);
        }
        hits.push({ x, y, r: size * 0.7, kind: 'base', ref: b, name: b.name, more: `${b.kind === 'AirBase' ? 'Airfield' : b.kind === 'NavalBase' ? 'Naval base' : 'Port'} · ${b.nation}${b.depot ? ' · depot' : ''}${b.captured ? ' · taken at the start' : ''}` });
        if (layers.names && (weight === 'key' && ppd > 6 || weight === 'major' && ppd > 13 || ppd > 28))
          labels.push([b.name, x + size * glyphs.length / 2 + 4, y, side === 2 ? '#f1d9d6' : '#d6e4f1', weight === 'minor' ? 11 : 12]);
      }
      for (const l of labels.reverse()) label(l[0], l[1], l[2], l[3], l[4], '#1c2530');
    }

    if (layers.atSea)
      for (const f of C.forces) {
        if (!f.at) continue;
        Globe.project(f.at[0], cont(f.at[1]), P);
        if (!seen()) continue;
        const side = sideNo(f.side), lit = chosen('force', f) || hovered && hovered.ref === f;
        ctx.strokeStyle = lit ? '#f0a030' : side === 1 ? '#4a9ae6' : '#ee6a64';
        ctx.fillStyle = side === 1 ? 'rgba(39,125,205,.22)' : 'rgba(211,91,85,.22)';
        ctx.lineWidth = 1.7;
        ctx.beginPath();
        if (side === 1) ctx.arc(P[0], P[1], 7, 0, 7);
        else { ctx.moveTo(P[0], P[1] - 8); ctx.lineTo(P[0] + 8, P[1]); ctx.lineTo(P[0], P[1] + 8); ctx.lineTo(P[0] - 8, P[1]); ctx.closePath(); }
        ctx.fill();
        ctx.stroke();
        ctx.fillStyle = ctx.strokeStyle;
        ctx.beginPath();
        ctx.arc(P[0], P[1], 1.600, 0, 7);
        ctx.fill();
        hits.push({ x: P[0], y: P[1], r: 10, kind: 'force', ref: f, name: f.name, more: `At sea · ${f.units.length} class${f.units.length > 1 ? 'es' : ''} · from ${bases.has(f.base) ? bases.get(f.base).name : f.base}` });
        if (layers.names && ppd > 22) label(f.name, P[0] + 11, P[1], side === 1 ? '#b9d4ee' : '#eec4c0', 11, '#1c2530');
      }

    if (layers.sectors && layers.names && D.sectors && ppd > 3.500 && ppd < 40)
      for (const s of D.sectors.names) {
        Globe.project(s.lat, s.lon, P);
        if (!seen()) continue;
        ctx.save();
        ctx.letterSpacing = '1.5px';
        label(s.name.toUpperCase(), P[0], P[1], 'rgba(221,231,240,.72)', ppd > 12 ? 13 : 11, 'rgba(20,28,38,.8)', true);
        ctx.restore();
      }

    edgeFigures(ppd);
  }

  // The latitude and longitude figures along the theatre's edge.
  function edgeFigures(ppd) {
    const b = C.bounds;
    const figure = (lat, lon, outLat, outLon, text) => {
      Globe.project(lat, lon, P);
      Globe.project(lat + outLat, lon + outLon, Q);
      if (P[2] < 0.15) return;
      const dx = Q[0] - P[0], dy = Q[1] - P[1], n = Math.hypot(dx, dy) || 1;
      label(text, P[0] + dx / n * 15, P[1] + dy / n * 12, '#9ea4ab', 11, '#141619', true, true);
    };
    const east = lon => { const l = ((lon + 540) % 360) - 180; return Math.abs(l) === 180 ? '180°' : Math.abs(l) + '°' + (l < 0 ? 'W' : l > 0 ? 'E' : ''); };
    // (One every 10°, every 30° along an edge where ten degrees are under 60 px: the northern edge of a high theatre.)
    const step = ppd < 6 ? 30 : 10;
    for (let lat = Math.ceil(b.latMin / step) * step; lat <= b.latMax; lat += step) {
      if (lat - b.latMin < 2 || b.latMax - lat < 2) continue;
      const text = Math.abs(lat) + '°' + (lat < 0 ? 'S' : lat > 0 ? 'N' : '');
      figure(lat, b.lonMin, 0, -1, text);
      figure(lat, b.lonMax, 0, 1, text);
    }
    for (const [edge, out] of [[b.latMin, -1], [b.latMax, 1]]) {
      const along = ppd * Math.cos(edge * RAD) < 6 ? 30 : 10;
      for (let lon = Math.ceil(b.lonMin / along) * along; lon <= b.lonMax; lon += along)
        if (lon - b.lonMin >= 2 && b.lonMax - lon >= 2)
          figure(edge, lon, out, 0, east(lon));
    }
  }

  // ---- The pointer ----
  function place(e) {
    const box = map.getBoundingClientRect(), g = Globe.unproject(e.clientX - box.left, e.clientY - box.top);
    return g ? { lat: g.lat, lon: cont(g.lon), x: e.clientX - box.left, y: e.clientY - box.top } : null;
  }
  const dms = (v, pos, neg, pad) => Math.abs(v).toFixed(2).padStart(pad, '0') + '°' + (v < 0 ? neg : pos);
  function cellAt(g) {
    const px = cells ? Globe.cellPixel(g.lat, g.lon) : -1;
    return px >= 0 ? cells.index[px] : 0;
  }

  function describe(g) {
    if (!g)
      return 'Space';
    let east = ((g.lon + 540) % 360) - 180;
    const parts = [`<b>${dms(g.lat, 'N', 'S', 5)} ${dms(east, 'E', 'W', 6)}</b>`];
    const b = C.bounds;
    if (g.lat < b.latMin || g.lat > b.latMax || g.lon < b.lonMin || g.lon > b.lonMax)
      return parts[0] + ' · outside the theatre';
    const cell = cellAt(g);
    if (cell > 0) {
      const o = owner[cell - 1];
      parts.push(`${esc(D.cells.countries[D.cells.country[cell - 1]])}`, `hex ${D.cells.ids[cell - 1]}`, o ? `held by <b style="color:${o === 1 ? '#80e0ff' : '#ff8080'}">${esc(C.sides[o - 1].name)}</b>` : 'no side');
    } else if (sectorIndex) {
      const x = Math.floor((g.lon - b.lonMin) * sectorSize[2]), y = Math.floor((Globe.mercator(b.latMax) - Globe.mercator(g.lat)) * sectorSize[2]);
      const s = x >= 0 && y >= 0 && x < sectorSize[0] && y < sectorSize[1] ? sectorIndex[y * sectorSize[0] + x] : 0;
      if (s > 0) {
        const sector = D.sectors.names[s - 1], fleets = (C.fleets || []).filter(f => f.regions.includes(sector.id));
        parts.push(esc(sector.name), fleets.map(f => `<span style="color:${sideColour(sideNo(f.side))}">${esc(f.name)}</span>`).join(' · '));
      }
    }
    return parts.filter(Boolean).join(' · ');
  }

  let drag = null, painting = null;
  map.addEventListener('contextmenu', e => e.preventDefault());
  map.addEventListener('mousedown', e => {
    const g = place(e);
    if (tool === 'front' && e.button === 0 && g && cells) {
      painting = { cells: [], old: [], last: g };
      stroke(g);
      return;
    }
    drag = { g, x: e.clientX, y: e.clientY, moved: false };
  });
  addEventListener('mouseup', e => {
    if (painting) {
      if (painting.cells.length) { undo.push(painting); $('undo').disabled = false; stats(); if (tool === 'check') openPanel(); }
      painting = null;
      return;
    }
    if (drag && !drag.moved && e.target === map)
      select(hovered);
    drag = null;
    map.style.cursor = '';
  });
  map.addEventListener('mousemove', e => {
    const g = place(e);
    if (painting) {
      // (A fast drag still paints an unbroken stroke: the brush is laid every half radius between two pointer places.)
      const last = painting.last;
      if (g && last) {
        const steps = Math.ceil(Math.hypot(g.lat - last.lat, (g.lon - last.lon) * Math.cos(g.lat * RAD)) * 111.2 / (brushSize * 6.25));
        for (let s = 1; s < steps; s++)
          stroke({ lat: last.lat + (g.lat - last.lat) * s / steps, lon: last.lon + (g.lon - last.lon) * s / steps });
      }
      if (g) { stroke(g); painting.last = g; }
      return;
    }
    if (drag) {
      if (Math.hypot(e.clientX - drag.x, e.clientY - drag.y) > 3) drag.moved = true;
      if (drag.moved && drag.g) {
        const box = map.getBoundingClientRect();
        Globe.bring(drag.g, e.clientX - box.left, e.clientY - box.top);
        map.style.cursor = 'grabbing';
        hideTip();
        redraw();
      }
      return;
    }
    let best = null, bestD = 1e9;
    if (g)
      for (const h of hits) {
        const d = Math.hypot(h.x - g.x, h.y - g.y);
        if (d < h.r && d < bestD) { best = h; bestD = d; }
      }
    const changed = (best && best.ref) !== (hovered && hovered.ref);
    hovered = best;
    if (best) showTip(e.clientX + 14, e.clientY + 12, best.name, best.more); else hideTip();
    map.style.cursor = best ? 'pointer' : tool === 'front' ? 'crosshair' : '';
    $('where').innerHTML = describe(g);
    const cell = g && view.ppd > 9 ? cellAt(g) : 0;
    let again = changed;
    if (tool === 'front' && g) {
      Globe.brush.lat = g.lat;
      Globe.brush.lon = g.lon;
      Globe.brush.km = brushSize * 12.5;
      again = true;
    } else
      Globe.setHover(cell);
    if (again || cell !== map._cell) redraw();
    map._cell = cell;
  });
  map.addEventListener('mouseleave', () => { hideTip(); Globe.brush.km = tool === 'front' ? Globe.brush.km : 0; });
  map.addEventListener('wheel', e => {
    e.preventDefault();
    const box = map.getBoundingClientRect();
    Globe.zoom(Math.exp(-e.deltaY * 0.0015), e.clientX - box.left, e.clientY - box.top);
    redraw();
  }, { passive: false });

  // The front brush: every hex whose centre is inside the ring changes hands.
  function stroke(g) {
    const km = brushSize * 12.5, centres = D.cells.centres, cosLat = Math.cos(g.lat * RAD);
    const value = brushSide;
    let any = false;
    for (let i = 0; i < owner.length; i++) {
      const dLat = (centres[i * 2] - g.lat) * 111.2, dLon = (centres[i * 2 + 1] - g.lon) * 111.2 * cosLat;
      if (dLat * dLat + dLon * dLon > km * km)
        continue;
      const to = value === 0 ? startOwner[i] : value;
      if (owner[i] === to || !startOwner[i] && value !== 0 && !owner[i] && D.cells.owner[i] === '' && false)
        continue;
      painting.cells.push(i);
      painting.old.push(owner[i]);
      owner[i] = to;
      any = true;
    }
    Globe.brush.lat = g.lat;
    Globe.brush.lon = g.lon;
    Globe.brush.km = km;
    if (any) {
      const reach = km / 111.2 + 0.4, b = C.bounds, top = Globe.mercator(b.latMax), s = cells.scale;
      Globe.setOwners(owner, { x0: Math.floor((g.lon - reach / cosLat - b.lonMin) * s), x1: Math.ceil((g.lon + reach / cosLat - b.lonMin) * s),
                               y0: Math.floor((top - Globe.mercator(Math.min(89, g.lat + reach))) * s), y1: Math.ceil((top - Globe.mercator(g.lat - reach)) * s) });
    }
    redraw();
  }
  addEventListener('keydown', e => {
    if (e.ctrlKey && e.key === 'z' && undo.length) {
      const step = undo.pop();
      for (let i = step.cells.length - 1; i >= 0; i--) owner[step.cells[i]] = step.old[i];
      Globe.setOwners(owner, null);
      $('undo').disabled = !undo.length;
      stats();
      redraw();
    }
    if (e.key === 'Escape') setTool(null);
  });
  $('undo').onclick = () => dispatchEvent(new KeyboardEvent('keydown', { ctrlKey: true, key: 'z' }));

  let flight = 0;
  function fly(lat, lon, ppd) {
    const from = { lat: view.lat, lon: view.lon, ppd: view.ppd }, id = ++flight, t0 = performance.now();
    let dLon = ((lon - from.lon + 540) % 360) - 180;
    ppd = Math.max(Globe.smallest(), ppd || view.ppd);
    const step = now => {
      if (id !== flight) return;
      const t = Math.min(1, (now - t0) / 450), k = t * t * (3 - 2 * t);
      view.lat = from.lat + (lat - from.lat) * k;
      view.lon = from.lon + dLon * k;
      view.ppd = from.ppd * Math.pow(ppd / from.ppd, k);
      paint();
      if (t < 1) requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  }

  function select(hit) {
    selected = hit ? { kind: hit.kind, ref: hit.ref } : null;
    if (hit) {
      const home = { base: 'bases', force: 'forces', division: 'land', corps: 'land', patrol: 'patrols', node: 'rail' }[hit.kind];
      if (tool !== home) return setTool(home);
    }
    openPanel();
    redraw();
  }

  // ---- The panels ----
  function setTool(id) {
    tool = id;
    for (const b of $('rail').querySelectorAll('button')) b.classList.toggle('on', b.dataset.tool === id);
    Globe.brush.km = 0;
    Globe.setHover(0);
    openPanel();
    redraw();
  }
  $('panelClose').onclick = () => setTool(null);
  $('checkStat').onclick = () => setTool(tool === 'check' ? null : 'check');

  const field = (name, html) => `<div class="field"><label>${name}</label>${html}</div>`;
  const text = v => `<input type="text" value="${esc(v)}">`;
  const pick = (options, value) => `<select>${options.map(o => `<option${o === value ? ' selected' : ''}>${esc(o)}</option>`).join('')}</select>`;
  const tick = (name, on) => `<div class="check${on ? ' on' : ''}" data-tick><i></i>${name}</div>`;
  const sideName = id => (C.sides.find(s => s.id === id) || {}).name || id;
  const dot = side => `<span class="dot ${sideNo(side) === 1 ? 'blue' : 'redc'}"></span>`;

  const PANELS = {
    setup: () => ['Campaign setup', `
      <h4>The campaign</h4>
      ${field('Name', text(C.name.replace(/^DCM /, '')))}
      ${field('Starts', `<input type="datetime-local" value="${C.start.slice(0, 16)}">`)}
      ${field('Difficulty stars', pick(['1', '2', '3', '4', '5'], String(C.stars || 3)))}
      ${field('Weather', pick(['atlantic', 'pacific'], C.weather || 'atlantic'))}
      <textarea rows="5">${esc(C.description || '')}</textarea>
      <div class="two" style="margin-top:6px">${tick('Fog of war', C.fogOfWar !== false)}${tick('Enemy airlifts', !!C.enemyAirlifts)}</div>
      <h4>The theatre</h4>
      <div class="note">North ${C.bounds.latMax}° · South ${C.bounds.latMin}° · West ${C.bounds.lonMin}° · East ${C.bounds.lonMax}°</div>
      <button class="btn" data-mock>DRAW THE THEATRE ON THE GLOBE</button>
      ${C.sides.map((s, i) => `
        <h4>Side ${i + 1}</h4>
        <div class="card ${i ? 'redb' : 'blueb'}">
          ${field('Name', text(s.name))}
          ${field('Played by', pick(['The player', 'The AI only'], s.aiOnly ? 'The AI only' : 'The player'))}
          ${field('Starting points', `<input type="number" value="${s.startingPoints || 0}">`)}
          ${field('Headquarters', text(s.hq || ''))}
          ${field('Newspaper', text(s.newspaper || ''))}
          <div class="chips" style="margin-top:6px">${s.nations.map(n => `<span class="chip">${esc(n.replace(/_/g, ' '))}</span>`).join('')}<span class="chip add" data-mock>+ nation</span></div>
        </div>`).join('')}
      <h4>Ranks, yards and prices</h4>
      <div class="note">Ranks by renown, which yards build what, what each class costs: one table each, filled from the game's own unit list.</div>
      <button class="btn" data-mock>OPEN THE TABLES</button>`],

    texts: () => {
      const opening = (C.story && C.story.opening) || {};
      return ['Briefings and texts', `
        <div class="tabs">${C.sides.map((s, i) => `<button class="${i === sideTab ? 'on' : ''}" data-side="${i}">${esc(s.name.split(/[ /]/)[0])}</button>`).join('')}</div>
        ${['situation', 'enemy', 'intent'].map(part => `<h4>Opening briefing · ${part}</h4><textarea rows="6">${esc(((opening[C.sides[sideTab].id] || {})[part] || []).join('\n\n'))}</textarea>`).join('')}
        <h4>Messages and guide texts</h4>
        <div class="note">Each has a standard text; write one here only where this campaign should say something of its own.</div>
        ${Object.keys(C.texts || {}).map(k => `<div class="row" data-mock><span class="name">${esc(k)}</span><small>${esc(String(C.texts[k]).slice(0, 26))}…</small></div>`).join('')}`];
    },

    sectors: () => {
      const side = C.sides[sideTab], fleets = (C.fleets || []).filter(f => f.side === side.id);
      const named = id => (D.sectors.names.find(s => s.id === id) || { name: id }).name;
      return ['Sea sectors and fleets', `
        <div class="note">A sector is an area you draw on the sea; the game fills the water between them. Each side gives every sector to one of its fleets.</div>
        <div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-mock>Draw a sector</div><div class="tile" data-mock>Reshape a sector</div></div>
        <h4>Sectors · ${D.sectors.names.length}</h4>
        ${D.sectors.names.map(s => `<div class="row" data-fly="${s.lat},${s.lon},9"><span class="name">${esc(s.name)}</span><small>${esc((fleets.find(f => f.regions.includes(s.id)) || { name: 'no fleet' }).name)}</small></div>`).join('')}
        <h4>Fleets</h4>
        <div class="tabs">${C.sides.map((s, i) => `<button class="${i === sideTab ? 'on' : ''}" data-side="${i}">${esc(s.name.split(/[ /]/)[0])}</button>`).join('')}</div>
        ${fleets.map(f => `<div class="card ${sideTab ? 'redb' : 'blueb'}"><b>${esc(f.name)}</b>
          <small>Base ${esc((bases.get(f.base) || {}).name || f.base)} · depot ${esc((bases.get(f.depot) || {}).name || f.depot)}</small>
          <div class="chips" style="margin-top:5px">${f.regions.map(r => `<span class="chip">${esc(named(r))}</span>`).join('')}<span class="chip add" data-mock>+ sector</span></div></div>`).join('')}
        <button class="btn" data-mock>NEW FLEET</button>`];
    },

    patrols: () => ['Patrol routes', `
      <div class="note">Click a force, then click the sea to lay its route; it sails the points in a loop. Drag a point to move it.</div>
      <div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-mock>New route</div><div class="tile" data-mock>Delete route</div></div>
      <h4>Routes · ${(C.patrols || []).length}</h4>
      ${(C.patrols || []).map((p, i) => `<div class="row${selected && selected.ref === p ? ' sel' : ''}" data-patrol="${i}">${dot((forces.get(p.force) || {}).side)}<span class="name">${esc(p.force)}</span><small>${p.points.length} points${p.hold ? ' · bastion' : ''}</small></div>`).join('')}`],

    supply: () => ['Supply', `
      <div class="note">You choose the depots and who feeds whom. The convoy lanes themselves are routed by the game, round the land, and shown here as it will sail them.</div>
      ${C.bases.filter(b => b.depot).map(d => {
        const fed = C.bases.filter(b => b.supplyFrom === d.id), fleets = (C.fleets || []).filter(f => f.depot === d.id);
        return `<div class="card ${sideNo(d.side) === 1 ? 'blueb' : 'redb'}" data-base="${d.id}"><b>${esc(d.name)}</b><small>${d.convoys || 0} convoys · production ${d.production || 0}</small>
          <div class="chips" style="margin-top:5px">${fleets.map(f => `<span class="chip">${esc(f.name)}</span>`).join('')}${fed.map(b => `<span class="chip">${esc(b.name)}</span>`).join('')}<span class="chip add" data-mock>+ feeds</span></div></div>`;
      }).join('')}
      <button class="btn" data-mock>MAKE A BASE A DEPOT</button>`],

    bases: () => {
      const b = selected && selected.kind === 'base' ? selected.ref : null;
      const here = b ? C.forces.filter(f => f.base === b.id) : [];
      const side = b && C.sides.find(s => s.id === b.side);
      return ['Bases', (b ? `
        <h4>${esc(b.kind === 'AirBase' ? 'Airfield' : b.kind === 'NavalBase' ? 'Naval base' : 'Port')}</h4>
        ${field('Name', text(b.name))}
        ${field('Side', pick(C.sides.map(s => s.name), side.name))}
        ${field('Nation', pick(side.nations, b.nation))}
        ${field('Weight', pick(['key', 'major', 'minor'], b.weight || 'minor'))}
        ${field('Income', `<input type="number" value="${b.income || 0}">`)}
        ${b.kind === 'AirBase' ? field('Port', pick(C.bases.filter(p => p.kind !== 'AirBase' && p.side === b.side).map(p => p.name), (bases.get(b.port) || {}).name)) : field('Supplied from', pick(['the nearest depot'].concat(C.bases.filter(p => p.depot && p.side === b.side).map(p => p.name)), (bases.get(b.supplyFrom) || {}).name || 'the nearest depot'))}
        <div class="two" style="margin:6px 0">${tick('Depot', !!b.depot)}${tick('Homeland', !!b.homeland)}${tick('Taken at the start', !!b.captured)}${tick('Shipyard', !!b.shipyard)}</div>
        <h4>Forces here · ${here.length}</h4>
        ${here.map(f => `<div class="row" data-force="${esc(f.name)}"><span class="name">${esc(f.name)}</span><small>${f.type === 'Air' ? 'squadron' : f.units.length + ' classes'}</small></div>`).join('') || '<div class="note">None.</div>'}
        <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px"><div class="tile" data-mock>New force here</div><div class="tile" data-mock>Delete base</div></div>
        <h4>All bases</h4>` : `
        <div class="note">Drag a base to move it. New bases take their side and nation from the ground under them.</div>
        <div class="tiles"><div class="tile" data-mock>New port</div><div class="tile" data-mock>New airfield</div><div class="tile" data-mock>New naval base</div></div>
        <h4>All bases · ${C.bases.length}</h4>`) +
        `<input class="search" type="text" placeholder="Search" data-search>` +
        C.bases.map(x => `<div class="row${x === b ? ' sel' : ''}" data-base="${x.id}">${dot(x.side)}<span class="name">${esc(x.name)}</span><small>${x.kind === 'AirBase' ? 'airfield' : x.depot ? 'depot' : x.weight || ''}</small></div>`).join('')];
    },

    forces: () => {
      const f = selected && selected.kind === 'force' ? selected.ref : null;
      const list = C.forces.filter(x => forceTab === 'sea' ? x.at : forceTab === 'air' ? x.type === 'Air' : x.type === 'Surface' && !x.at);
      const unit = u => { const m = /^(\S+)(?: x(\d+))?(?: named (.*))?$/.exec(u) || [0, u]; return `<div class="row" data-mock><span class="name">${esc(m[1])}</span><small>${m[2] ? '× ' + m[2] : ''}${m[3] ? ' ' + esc(m[3].split(';')[0]) + (m[3].includes(';') ? '…' : '') : ''}</small></div>`; };
      return ['Naval and air forces', (f ? `
        <h4>${f.type === 'Air' ? 'Squadron' : f.at ? 'Group at sea' : 'Group in port'}</h4>
        ${field('Name', text(f.name))}
        ${field('Base', pick(C.bases.filter(b => b.side === f.side && (f.type === 'Air') === (b.kind === 'AirBase')).map(b => b.name), (bases.get(f.base) || {}).name))}
        ${field('Starts', pick(['In port', 'At sea'], f.at ? 'At sea' : 'In port'))}
        <h4>Ships and aircraft</h4>
        ${f.units.map(unit).join('')}
        <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px"><div class="tile" data-mock>Add from the game's list</div><div class="tile" data-mock>Delete force</div></div>
        <h4>All forces</h4>` : `<div class="note">Drag a group onto a port to dock it, onto the sea to start it there. Ships and aircraft come from the game's own list, with the mods you run.</div>`) +
        `<div class="tabs"><button class="${forceTab === 'sea' ? 'on' : ''}" data-forces="sea">At sea</button><button class="${forceTab === 'port' ? 'on' : ''}" data-forces="port">In port</button><button class="${forceTab === 'air' ? 'on' : ''}" data-forces="air">Air</button></div>` +
        list.map(x => `<div class="row${x === f ? ' sel' : ''}" data-force="${esc(x.name)}">${dot(x.side)}<span class="name">${esc(x.name)}</span><small>${esc((bases.get(x.base) || {}).name || x.base)}</small></div>`).join('')];
    },

    land: () => {
      const d = selected && selected.kind === 'division' ? selected.ref : null, c = selected && selected.kind === 'corps' ? selected.ref : d ? corps.get(d.corps) : null;
      const templates = (C.divisionTemplates || []).filter(t => !d || t.nation === d.nation).map(t => t.type);
      return ['Land units', (d ? `
        <h4>${d.brigade ? 'Brigade' : 'Division'}</h4>
        ${field('Name', text(d.name))}
        ${field('Type', pick([...new Set(templates)], d.type))}
        ${field('Strength', `<input type="number" value="${d.strength || 100}">`)}
        ${field('Corps', pick([...corps.values()].filter(x => x.side === d.side).map(x => x.name), c ? c.name : ''))}
        <div class="tiles" style="grid-template-columns:1fr 1fr;margin:6px 0"><div class="tile" data-mock>Move with the mouse</div><div class="tile" data-mock>Delete</div></div>` : c ? `
        <h4>${esc(c.echelon === 'army' ? 'Army' : 'Corps')}</h4>
        ${field('Name', text(c.name))}
        ${field('Under', text(c.parent || ''))}` : `
        <div class="note">Zoom in to see the divisions; further out the map shows their corps. Units snap to a hex of their own side's ground.</div>
        <div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-mock>New division</div><div class="tile" data-mock>New corps</div></div>`) +
        (c ? `<h4>${esc(c.name)} · ${c.divisions.length}</h4>` + c.divisions.map(x => `<div class="row${x === d ? ' sel' : ''}" data-division="${esc(x.name)}">${dot(x.side)}<span class="name">${esc(x.name)}</span><small>${x.type}</small></div>`).join('') + '<h4>All corps and armies</h4>' : `<h4>Corps and armies · ${corps.size}</h4>`) +
        [...corps.values()].map(x => `<div class="row${x === c ? ' sel' : ''}" data-corps="${esc(x.id)}">${dot(x.side)}<span class="name">${esc(x.name)}</span><small>${x.divisions.length}</small></div>`).join('')];
    },

    front: () => ['Front line', `
      <div class="note">Paint whose ground it is; the front is the line between the two colours. Hold the left button and drag. The right button turns the globe.</div>
      <h4>Brush</h4>
      <div class="tiles"><div class="tile${brushSide === 1 ? ' on' : ''}" data-brush="1">${esc(C.sides[0].name.split(/[ /]/)[0])}</div><div class="tile${brushSide === 2 ? ' on' : ''}" data-brush="2">${esc(C.sides[1].name.split(/[ /]/)[0])}</div><div class="tile${brushSide === 0 ? ' on' : ''}" data-brush="0">As at the start</div></div>
      <h4>Size · <span id="brushLabel">${brushSize}</span> hexes across</h4>
      <input type="range" min="1" max="25" value="${brushSize}" id="brushSize">
      <h4>After a stroke</h4>
      ${tick('Units behind the new line fall back to it', true)}
      ${tick('Units come up to man an empty stretch', true)}
      <h4>Whole countries</h4>
      <div class="note">Click a country on the globe with one of these to hand it over in one go.</div>
      <div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-mock>Give a country</div><div class="tile" data-mock>Make it neutral</div></div>`],

    rail: () => {
      const n = selected && selected.kind === 'node' ? selected.ref : null;
      return ['Railways', (n ? `
        <h4>Station</h4>
        ${field('Name', text(n.name))}
        ${field('Kind', pick(['city', 'port', 'depot', 'station'], n.kind))}
        ${field('Country', text(n.country || ''))}` : `
        <div class="note">Track follows the hexes; one enemy hex on it cuts the line. Click station to station to lay track.</div>`) + `
        <div class="tiles"><div class="tile" data-mock>Lay track</div><div class="tile" data-mock>Lift track</div><div class="tile" data-mock>Sea crossing</div></div>
        <h4>Stations · ${nodes.size}</h4>` +
        [...nodes.values()].map(x => `<div class="row${x === n ? ' sel' : ''}" data-node="${esc(x.id)}"><span class="name">${esc(x.name)}</span><small>${esc(x.kind)} · ${esc(x.country || '')}</small></div>`).join('')];
    },

    opening: () => ['Opening moves', `
      <div class="note">How the war stands when the player takes command: landings already at sea, ground already taken, what the enemy may try next.</div>
      <h4>Landings under way · ${(C.invasions || []).length}</h4>
      ${(C.invasions || []).map(i => { const f = forces.get(i.landing) || {}, t = bases.get(i.target) || {}; return `<div class="card ${sideNo(f.side) === 1 ? 'blueb' : 'redb'}" data-fly="${f.at ? f.at[0] + ',' + cont(f.at[1]) + ',22' : ''}"><b>${esc(i.landing)} → ${esc(t.name || i.target)}</b><small>Escort ${esc(i.escort)} · lands in ${i.sailHours} h</small></div>`; }).join('')}
      <button class="btn" data-mock>NEW LANDING</button>
      <h4>Bases taken before the start · ${C.bases.filter(b => b.captured).length}</h4>
      <div class="chips">${C.bases.filter(b => b.captured).map(b => `<span class="chip" data-base="${b.id}" style="cursor:pointer;border-color:${sideColour(sideNo(b.side))}">${esc(b.name)}</span>`).join('')}<span class="chip add" data-mock>+ base</span></div>
      <h4>What the enemy may try · ${(C.enemyLandings || []).length + (C.enemyDistractions || []).length}</h4>
      ${(C.enemyLandings || []).map(l => `<div class="row" data-base="${esc(l.target)}">${dot(l.side)}<span class="name">Landing at ${esc(l.name || l.target)}</span><small>${l.opening ? 'opening' : 'later'}</small></div>`).join('')}
      ${(C.enemyDistractions || []).map(l => `<div class="row" data-mock>${dot(l.side)}<span class="name">${esc(l.kind || 'feint')} · ${esc(l.name || l.target || '')}</span><small>${l.weekly ? 'weekly' : ''}</small></div>`).join('')}`],

    check: () => {
      const found = problems();
      return ['Check', `
        <div class="note">In the finished editor this list comes from the game itself: the same loader that starts a campaign, in its own words. A red mark stops the campaign from loading; a sand mark is a warning.</div>
        ${found.length ? found.map((p, i) => `<div class="problem${p.stop ? ' stop' : ''}" data-problem="${i}"><i></i><div>${esc(p.text)}<small>${esc(p.more || '')}</small></div></div>`).join('') : '<div class="card" style="border-left:3px solid var(--green)"><b>Nothing found.</b><small>The game would load this campaign.</small></div>'}
        <h4>On saving</h4>
        <div class="note">The land map and the sea sectors are rebuilt by the game when they no longer match what you drew.</div>`];
    },
  };

  function openPanel() {
    const panel = $('panel');
    if (!tool || !PANELS[tool]) { panel.classList.remove('open'); return; }
    const scroll = $('panelBody').scrollTop, same = panel.dataset.tool === tool;
    const [title, html] = PANELS[tool]();
    panel.dataset.tool = tool;
    $('panelTitle').textContent = title;
    $('panelBody').innerHTML = html;
    $('panelBody').scrollTop = same && !(selected && panel.dataset.shown !== String(selected.ref && (selected.ref.id || selected.ref.name))) ? scroll : 0;
    panel.dataset.shown = selected ? String(selected.ref.id || selected.ref.name) : '';
    panel.classList.add('open');
    const size = $('brushSize');
    if (size) size.oninput = () => { brushSize = +size.value; $('brushLabel').textContent = brushSize; };
  }

  $('panelBody').addEventListener('click', e => {
    const t = e.target.closest('[data-mock],[data-tick],[data-side],[data-base],[data-force],[data-division],[data-corps],[data-node],[data-patrol],[data-fly],[data-brush],[data-forces],[data-problem]');
    if (!t)
      return;
    const d = t.dataset;
    const go = (kind, ref, lat, lon, ppd) => { selected = { kind, ref }; if (lat != null) fly(lat, cont(lon), Math.max(view.ppd, ppd)); openPanel(); redraw(); };
    if ('mock' in d) return say('Shown for the design: this button does nothing in the mockup.');
    if ('tick' in d) return t.classList.toggle('on');
    if (d.side) { sideTab = +d.side; return openPanel(); }
    if (d.forces) { forceTab = d.forces; return openPanel(); }
    if (d.brush) { brushSide = +d.brush; return openPanel(); }
    if (d.base && bases.has(d.base)) { const b = bases.get(d.base); tool = 'bases'; setTool('bases'); return go('base', b, b.lat, b.lon, 30); }
    if (d.force) { const f = forces.get(d.force), at = f.at || (bases.has(f.base) ? [bases.get(f.base).lat, bases.get(f.base).lon] : null); if (tool !== 'forces') setTool('forces'); return go('force', f, at && at[0], at && at[1], 24); }
    if (d.division) { const x = C.landWar.divisions.find(v => v.name === d.division); return go('division', x, x.at && x.at[0], x.at && x.at[1], 40); }
    if (d.corps) { const c = corps.get(d.corps); return go('corps', c, c.at && c.at[0], c.at && c.at[1], 18); }
    if (d.node) { const n = nodes.get(d.node); return go('node', n, n.lat, n.lon, 34); }
    if (d.patrol) { const p = C.patrols[+d.patrol]; return go('patrol', p, p.points[0][0], p.points[0][1], 14); }
    if (d.problem) { const p = problems()[+d.problem]; if (p && p.at) fly(p.at[0], cont(p.at[1]), Math.max(view.ppd, 30)); return; }
    if (d.fly) { const [lat, lon, ppd] = d.fly.split(',').map(Number); if (!isNaN(lat)) fly(lat, lon, Math.max(view.ppd, ppd)); }
  });
  $('panelBody').addEventListener('input', e => {
    if (!('search' in e.target.dataset))
      return;
    const q = e.target.value.toLowerCase();
    for (const row of $('panelBody').querySelectorAll('.row[data-base]'))
      row.style.display = row.textContent.toLowerCase().includes(q) ? '' : 'none';
  });

  function buildLayers() {
    $('layersBody').innerHTML = LAYERS.map(g => `<div><h4>${g[0]}</h4>${g.slice(1).map(l => `<div class="check${layers[l[0]] ? ' on' : ''}" data-layer="${l[0]}"><i></i>${l[1]}</div>`).join('')}</div>`).join('');
  }
  $('layersBody').onclick = e => {
    const t = e.target.closest('[data-layer]');
    if (!t) return;
    layers[t.dataset.layer] = !layers[t.dataset.layer];
    t.classList.toggle('on');
    redraw();
  };
  const toggle = (button, win) => { const open = $(win).classList.toggle('open'); $(button).classList.toggle('on', open); };
  $('layersButton').onclick = () => toggle('layersButton', 'layers');
  $('layersClose').onclick = () => toggle('layersButton', 'layers');
  $('notesButton').onclick = () => say('Notes: pins on the globe, for yourself or for whoever you share the campaign with. Not in the mockup.');
  $('guideButton').onclick = () => say('Guide: how to make a campaign, step by step. Not in the mockup.');
  $('who').onclick = () => {
    $('campaignsBody').innerHTML = '<h4>Open</h4>' + (window.DCM_CAMPAIGNS || []).map(c => `<div class="row${c.id === D.id ? ' sel' : ''}" data-open="${c.id}"><span class="name">${esc(c.name.replace(/^DCM /, ''))}</span><small>${c.id === D.id ? 'open' : 'shipped'}</small></div>`).join('')
      + '<h4>Yours</h4><div class="note">Campaigns you make are kept apart from the mod\'s own, so a mod update never touches them.</div><div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-new>New, on an empty map</div><div class="tile" data-new>New, from a copy</div></div>';
    $('campaigns').classList.toggle('open');
  };
  $('campaignsClose').onclick = () => $('campaigns').classList.remove('open');
  $('campaignsBody').onclick = e => {
    const t = e.target.closest('[data-open],[data-new]');
    if (t && t.dataset.open) location.search = '?c=' + t.dataset.open;
    else if (t) say('New campaign: draw the theatre on the globe, name the two sides. Not in the mockup.');
  };

  // ---- Start ----
  function script(src) {
    return new Promise((done, fail) => {
      const s = document.createElement('script');
      s.src = src;
      s.onload = done;
      s.onerror = fail;
      document.head.appendChild(s);
    });
  }
  window.DCM_LOADED = data => loaded(data).catch(e => { $('loading').textContent = String(e); console.error(e); });
  buildRail();
  Globe.init(map);
  Globe.resize();
  addEventListener('resize', () => { Globe.resize(); redraw(); });
  const id = new URLSearchParams(location.search).get('c') || 'atlantic_1972_hold_the_gap';
  script('data/index.js').then(() => script('data/' + id + '.js')).catch(() => { $('loading').textContent = 'No data for ' + id + ': run tools/EditorExport first.'; });
})();
