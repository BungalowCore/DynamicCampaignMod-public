// What is drawn over the globe (a 2D canvas on top of globe.js's picture): borders, sectors, who supplies whom (the bases' supplyFrom,
// the fleets' depots), rail, patrols, landings, land
// units, bases, forces at sea, names and the theatre's figures, in the campaign map's own symbols and sizes. Each thing drawn is also
// put in the hit list (S.hits) for the pointer. Called only when something changed.

import { Globe } from './globe.js';
import { model } from './model.js';
import { land, sea } from './maps.js';
import * as L from './landwar.js';
import { weightOf, kindName, sectorPlaces } from './rules.js';
import { S, sideColour } from './state.js';
import { drawNotes } from './notes.js';
import { shapeOf } from './panels/sea.js';
import { openingMarks } from './panels/opening.js';
import { drawTheatre } from './theatre.js';
import { vocab } from './vocab.js';
import { runwayOf, bearing } from './panels/bases.js';
import { tablesWindow, orderWords, startSideOf } from './panels/tables.js';
import { linesOf, chosenLine } from './panels/traffic.js';
import { shapesShown, centreOf } from './panels/shapes.js';
import { frontsShown, placeName as mainlandName } from './panels/fronts.js';
import { orderPlace, orderNumber } from './rules.js';

const RAD = Globe.RAD;
const P = [0, 0, 0], Q = [0, 0, 0];
let ctx = null, over = null;

export function setCanvas(canvas) {
  over = canvas;
  ctx = canvas.getContext('2d');
}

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

// A line through places straight in latitude and longitude, a point every degree or so: a sector's area is a polygon on that grid
// (the sector fill tests its pixels against it), not along great circles.
function linear(flat) {
  const out = [];
  for (let i = 0; i < flat.length; i += 2) {
    if (i > 0) {
      const la = flat[i - 2], lo = flat[i - 1], steps = Math.ceil(Math.max(Math.abs(flat[i] - la), Math.abs(flat[i + 1] - lo)));
      for (let s = 1; s < steps; s++) out.push(la + (flat[i] - la) * s / steps, lo + (flat[i + 1] - lo) * s / steps);
    }
    out.push(flat[i], flat[i + 1]);
  }
  return out;
}

const taken = new Set();
// ((P2c part 2) The squares to drag drawn over everything (a traffic line's points, a Career start's and its order's), as exact boxes: no name
// is put on one.)
const boxes = [], tiles = [];      // ((P2c part 2) tiles: the bases' tiles, land counters and forces as drawn, which the part 2 names (clear) keep off too
const edge = { w: 0, h: 0 };       // (the globe's size on screen, for the part 2 names: whole inside it)
// ((P2c part 2) Where the windows over the globe stand, in its pixels, read once and kept until a resize or a window opening, closing or
// standing aside (app.js and the Tables window call forgetLayout): never read on every paint.)
let layout = null;
export function forgetLayout() { layout = null; }
function layoutNow() {
  if (layout) return layout;
  const mb = over.getBoundingClientRect(), t = document.getElementById('tables'), p = document.getElementById('panel');
  const of = el => { const r = el.getBoundingClientRect(); return { left: r.left - mb.left, right: r.right - mb.left, top: r.top - mb.top, bottom: r.bottom - mb.top }; };
  layout = { tables: t && t.classList.contains('open') && t.classList.contains('docked') ? of(t) : null, panel: p && p.classList.contains('open') ? of(p) : null };
  return layout;
}
// ((P2c part 2) clear: the rows 11 px above and below too, so a name in the row beside, which may still touch it, keeps off as well; and the
// name whole on the globe's screen (none runs off its right edge).)
function free(x, y, w, clear) {     // labels keep off each other: a coarse grid of taken places
  const on = b => x < b[2] && x + w > b[0] && y - 7 < b[3] && y + 7 > b[1];
  if (boxes.some(on) || clear && (tiles.some(on) || x < 2 || y < 8 || x + w > edge.w - 2 || y > edge.h - 8)) return false;
  const keys = [];
  for (let gx = Math.floor(x / 40); gx <= Math.floor((x + w) / 40); gx++)
    for (let gy = Math.floor((clear ? y - 11 : y) / 15); gy <= Math.floor((clear ? y + 11 : y) / 15); gy++)
      keys.push(gx + ':' + gy);
  if (keys.some(k => taken.has(k)))
    return false;
  keys.forEach(k => taken.add(k));
  return true;
}
// always: drawn whatever is there; 'keep': drawn whatever is there, and its place kept, so names drawn after it step aside.
function label(text, x, y, colour, size, halo, centred, always) {
  ctx.font = `${size}px Roboto, "Segoe UI", Arial, sans-serif`;
  const w = ctx.measureText(text).width, left = centred ? x - w / 2 : x;
  if (always === 'keep')
    for (let gx = Math.floor(left / 40); gx <= Math.floor((left + w) / 40); gx++) taken.add(gx + ':' + Math.floor(y / 15));
  else if ((!always || always === 'clear') && !free(left, y, w, always === 'clear'))
    return false;
  ctx.lineJoin = 'round';
  ctx.lineWidth = 3;
  ctx.strokeStyle = halo;
  ctx.strokeText(text, left, y);
  ctx.fillStyle = colour;
  ctx.fillText(text, left, y);
  return true;     // ((P2c review) drawn: a label with places to try takes the first free one)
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
function counter(x, y, side, type, big) {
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

// Where a base or a force is drawn: where it is, or where it is being dragged to.
function placeOf(kind, ref, lat, lon) {
  const m = S.moving;
  return m && m.ref === ref && m.lat != null ? [m.lat, m.lon] : [lat, lon];
}

export function paint() {
  const C = model.C, view = Globe.view;
  Globe.show.graticule = +S.layers.graticule;
  Globe.show.grid = +S.layers.grid;
  Globe.show.sides = +S.layers.sides;
  Globe.show.front = +S.layers.front;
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
  const hits = S.hits = [];
  // (No campaign open (the start screen): only a new campaign's theatre, being drawn or drawn.)
  if (!C) {
    drawTheatre(ctx, S.newForm && S.newForm.box);
    return;
  }
  // (The theatre's figures first: they keep their places, and the names drawn later step aside from them.)
  edgeFigures(ppd);
  const ix = model.index(), cont = model.cont, sideNo = model.tint, layers = S.layers, tool = S.tool;
  const seen = () => P[2] > 0.05 && P[0] > -40 && P[1] > -40 && P[0] < w + 40 && P[1] < h + 40;
  // ((P2c part 2) The squares drawn later over everything (a traffic line's points, a Career start's and its order's): their places kept now,
  // so no name drawn before them (a base's) lies under one.)
  const traffic = tool === 'traffic', starts = tool === 'tables' && tablesWindow.startsShown();
  // ((P2c part 3) Territories, or the Land tool's start areas: what is drawn of them, null in any other tool.)
  const shapes = shapesShown();
  // ((P2d part 3) The Fronts tool's drawing, and the Tables window's places on the globe (a country's supply places, a key city), or null.)
  const fronts = frontsShown(), tablePoints = tool === 'tables' ? tablesWindow.globePoints() : null;
  const clearing = traffic || starts || !!shapes || !!fronts || !!tablePoints;
  const handles = traffic ? trafficHandles() : starts ? startHandles() : shapes ? shapeHandles(shapes) : fronts ? frontHandles(fronts) : tablePoints ? tableHandles(tablePoints) : [];
  boxes.length = 0;
  tiles.length = 0;
  for (const [hx, hy] of handles) boxes.push([hx - 7, hy - 7, hx + 7, hy + 7]);
  // (The Tables window standing on the left of the globe, Traffic's window on the right: no name of theirs is put under them. Their places
  // read once, again only after a resize or a window opening, closing or standing aside: forgetLayout.) ((P2c part 3) Territories' and the
  // Land tool's window likewise.)
  if (clearing) {
    const L = layoutNow();
    if (starts && L.tables) boxes.push([-1e9, -1e9, L.tables.right, 1e9]);
    if ((traffic || shapes || fronts) && L.panel) boxes.push([L.panel.left, L.panel.top, 1e9, L.panel.bottom]);
  }
  edge.w = w; edge.h = h;
  const chosen = (kind, ref) => S.selected && S.selected.kind === kind && S.selected.ref === ref;
  const hoveredIs = ref => S.hovered && S.hovered.ref === ref;

  if (layers.borders && ppd > 5 && land.borders.length) {
    ctx.strokeStyle = 'rgba(34,36,40,.8)';
    ctx.lineWidth = 1;
    ctx.beginPath();
    for (const line of land.borders) trace(line);
    ctx.stroke();
  }

  if (layers.sectors && sea.lines.length) {
    ctx.strokeStyle = tool === 'sectors' ? 'rgba(230,238,245,.8)' : 'rgba(230,238,245,.47)';
    ctx.lineWidth = tool === 'sectors' ? 1.4 : 1;
    ctx.setLineDash([6, 4]);
    ctx.beginPath();
    for (const line of sea.lines) trace(line);
    ctx.stroke();
    ctx.setLineDash([]);
  }

  // The straits the game carves into the sea: a thin light line each, the chosen one orange.
  if (layers.sectors && (C.straits || []).length) {
    for (const s of C.straits) {
      const flat = [], m = chosen('strait', s) && S.moving && S.moving.kind === 'vertex' ? S.moving : null;
      (s.points || []).forEach((p, i) => { if (m && m.ref === '0:' + i) flat.push(m.lat, m.lon); else flat.push(p[0], cont(p[1])); });
      ctx.strokeStyle = chosen('strait', s) ? '#f0a030' : 'rgba(200,228,250,.85)';
      ctx.lineWidth = chosen('strait', s) ? 2 : 1.2;
      ctx.beginPath();
      trace(linear(flat));
      ctx.stroke();
    }
  }

  // In the sectors' window, the areas as drawn (the game fills the water from them): each sector's faint, the chosen one's orange,
  // and while reshaping, its points to drag. A new area or strait being clicked follows the pointer.
  if (tool === 'sectors') {
    const chosenSector = S.selected && S.selected.kind === 'sector' ? S.selected.ref : null;
    for (const r of (model.regions && model.regions.regions) || []) {
      const lit = r === chosenSector;
      ctx.strokeStyle = lit ? '#f0a030' : 'rgba(240,160,48,.38)';
      ctx.lineWidth = lit ? 1.8 : 1;
      ctx.beginPath();
      const m = lit && S.moving && S.moving.kind === 'vertex' ? S.moving : null;
      for (const [ai, a] of (r.areas || []).entries()) {
        if (!a || !a.length) continue;
        const flat = [];
        a.forEach((p, i) => { if (m && m.ref === ai + ':' + i) flat.push(m.lat, m.lon); else flat.push(p[0], cont(p[1])); });
        flat.push(flat[0], flat[1]);
        trace(linear(flat));
      }
      ctx.stroke();
    }
    const shape = shapeOf();
    if (shape) {
      const m = S.moving && S.moving.kind === 'vertex' ? S.moving : null;
      shape.lines.forEach((pts, a) => pts.forEach((p, i) => {
        const key = a + ':' + i, at = m && m.ref === key ? [m.lat, m.lon] : [p[0], cont(p[1])];
        Globe.project(at[0], at[1], P);
        if (!seen()) return;
        const lit = hoveredIs(key) || (m && m.ref === key);
        ctx.fillStyle = lit ? '#f0a030' : '#1c2530';
        ctx.strokeStyle = '#f0a030';
        ctx.lineWidth = 1.5;
        ctx.fillRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
        ctx.strokeRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
        hits.push({ x: P[0], y: P[1], r: 7, kind: 'vertex', ref: key, name: `${shape.name}: point ${i + 1}`, more: 'Drag it to move it; Delete takes it out' });
      }));
    }
    if (S.seaMode && S.seaMode !== 'reshape' && S.sketch.length) {
      const flat = [];
      for (const p of S.sketch) flat.push(p[0], cont(p[1]));
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 1.6;
      ctx.beginPath();
      trace(linear(flat));
      ctx.stroke();
      const last = S.sketch[S.sketch.length - 1];
      Globe.project(last[0], cont(last[1]), P);
      if (S.mouse && P[2] > 0.02) {
        ctx.setLineDash([5, 4]);
        ctx.beginPath();
        ctx.moveTo(P[0], P[1]);
        ctx.lineTo(S.mouse.x, S.mouse.y);
        ctx.stroke();
        ctx.setLineDash([]);
      }
      ctx.fillStyle = '#f0a030';
      for (const p of S.sketch) {
        Globe.project(p[0], cont(p[1]), P);
        if (P[2] > 0.02) { ctx.beginPath(); ctx.arc(P[0], P[1], 3, 0, 7); ctx.fill(); }
      }
    }
  }

  // Who supplies whom: the game's own sea lanes when the host has routed them for the campaign as it is now (thin dashes, round the
  // land), else a straight line from each base and fleet to its depot.
  const lanes = S.lanes.list && S.lanes.key === S.lanes.now ? S.lanes.list : null;
  if (layers.supply && lanes) {
    ctx.setLineDash([5, 4]);
    for (const lane of lanes) {
      const side = sideNo(lane.side);
      ctx.strokeStyle = side === 1 ? 'rgba(95,138,191,.8)' : 'rgba(191,84,84,.75)';
      ctx.lineWidth = lane.kind === 'feeder' ? 1.2 : 1.8;
      ctx.beginPath();
      const flat = lane.points || [];
      const run = [];
      for (let i = 0; i < flat.length; i += 2) run.push(flat[i], cont(flat[i + 1]));
      trace(run, true);
      ctx.stroke();
    }
    ctx.setLineDash([]);
  }
  if (layers.supply && !lanes) {
    const feed = (from, to, wide, side) => {
      if (!from || !to || from === to)
        return;
      ctx.strokeStyle = side === 1 ? 'rgba(95,138,191,.8)' : 'rgba(191,84,84,.75)';
      ctx.lineWidth = wide;
      ctx.setLineDash([5, 4]);
      ctx.beginPath();
      const a = placeOf('base', from, from.lat, from.lon), b = placeOf('base', to, to.lat, to.lon);
      trace([a[0], cont(a[1]), b[0], cont(b[1])], true);
      ctx.stroke();
    };
    for (const b of C.bases || []) feed(ix.bases.get(b.supplyFrom), b, 1.2, sideNo(b.side));
    for (const f of C.fleets || []) feed(ix.bases.get(f.depot), ix.bases.get(f.base), chosen('fleet', f) ? 3 : 2, sideNo(f.side));
    ctx.setLineDash([]);
  }

  // The railways: the track along the hexes as the game draws it (landwar.js's drawnLines), a link no land joins dashed end to end,
  // sea crossings dotted; the stations, and in the Railways window the waypoints and the key cities and ports with no station yet.
  const rail = C.landWar && C.landWar.rail, railTool = tool === 'rail';
  S.trackHits = [];
  if (layers.rail && rail && !land.none && (ppd > 7 || railTool)) {
    const drawn = L.drawnLines();
    ctx.beginPath();
    for (const line of drawn.lines) trace(line.flat);
    ctx.strokeStyle = 'rgba(200,194,180,.78)';
    ctx.lineWidth = 1;
    ctx.stroke();
    ctx.strokeStyle = 'rgba(200,194,180,.59)';
    ctx.lineWidth = 4;
    ctx.setLineDash([1, 9]);
    ctx.stroke();
    // (A ferry dotted, as the game draws it; a tunnel, bridge or causeway a fixed line.)
    ctx.lineWidth = 1.2;
    ctx.strokeStyle = 'rgba(200,194,180,.78)';
    for (const ferry of [false, true]) {
      ctx.setLineDash(ferry ? [3, 4] : []);
      ctx.beginPath();
      for (const c of rail.crossings || []) {
        if ((c.kind === 'ferry') !== ferry) continue;
        const A = ix.nodes.get(c.a), B = ix.nodes.get(c.b);
        if (A && B) { const a = L.nodePlace(A), b = L.nodePlace(B); trace([a[0], a[1], b[0], b[1]], true); }
      }
      ctx.stroke();
    }
    ctx.setLineDash([3, 4]);
    if (railTool && S.crossFrom && S.mouse && rail.nodes.includes(S.crossFrom)) {
      const a = L.nodePlace(S.crossFrom);
      Globe.project(a[0], a[1], P);
      if (P[2] > 0.02) {
        ctx.strokeStyle = '#f0a030';
        ctx.beginPath();
        ctx.moveTo(P[0], P[1]);
        ctx.lineTo(S.mouse.x, S.mouse.y);
        ctx.stroke();
      }
    }
    ctx.beginPath();
    for (const [A, B] of drawn.blocked) { const a = L.nodePlace(A), b = L.nodePlace(B); trace([a[0], a[1], b[0], b[1]], true); }
    ctx.strokeStyle = '#d5a876';
    ctx.stroke();
    ctx.setLineDash([]);
    if (railTool && S.landMode === 'erase')
      for (const segment of drawn.segments) {
        const f = segment.flat, s = segment.screen;
        for (let i = 0; i < f.length; i += 2) {
          Globe.project(f[i], f[i + 1], P);
          s[i] = P[2] > 0.02 ? P[0] : NaN;
          s[i + 1] = P[1];
        }
        S.trackHits.push({ segment, pts: s });
      }
    if (S.doomed && drawn.segments.includes(S.doomed)) {
      ctx.strokeStyle = '#c04a3c';
      ctx.lineWidth = 3;
      ctx.beginPath();
      trace(S.doomed.flat);
      ctx.stroke();
    }
    if (railTool && S.lineFrom && S.mouse && rail.nodes.includes(S.lineFrom)) {
      const a = L.nodePlace(S.lineFrom);
      Globe.project(a[0], a[1], P);
      if (P[2] > 0.02) {
        ctx.strokeStyle = '#f0a030';
        ctx.lineWidth = 1.5;
        ctx.setLineDash([5, 4]);
        ctx.beginPath();
        ctx.moveTo(P[0], P[1]);
        ctx.lineTo(S.mouse.x, S.mouse.y);
        ctx.stroke();
        ctx.setLineDash([]);
      }
    }
    if (ppd > 16 || railTool) {
      for (const n of ix.nodes.values()) {
        const lit = chosen('node', n) || S.lineFrom === n || S.crossFrom === n;
        if (n.bend && !railTool && !lit) continue;
        const at = L.nodePlace(n);
        Globe.project(at[0], at[1], P);
        if (!seen()) continue;
        // (A station a track reaches is sand, one no track reaches white, as the flat page told them apart; a waypoint is a speck.)
        ctx.fillStyle = n.bend ? 'rgba(200,194,180,.9)' : L.onTrack(n) ? '#d5a876' : '#e8e4da';
        ctx.strokeStyle = lit ? '#f0a030' : 'rgba(20,26,32,.86)';
        ctx.lineWidth = lit ? 2 : 1.5;
        ctx.beginPath();
        if (n.bend) ctx.arc(P[0], P[1], 2, 0, 7);
        else if (n.kind === 'depot') ctx.rect(P[0] - 3, P[1] - 3, 6, 6);
        else ctx.arc(P[0], P[1], 2.750, 0, 7);
        ctx.stroke();
        ctx.fill();
        if (railTool) {
          hits.push({ x: P[0], y: P[1], r: 8, kind: 'node', ref: n, name: n.bend ? 'Waypoint' : n.name, more: n.bend ? 'Shapes the line: no station' : `${L.tagsOf(n).join(', ') || 'no tags'} · ${n.country || ''}` });
          if (!n.bend && (ppd > 30 || lit)) label(n.name, P[0] + 7, P[1], '#e8e4da', 11, '#1c2530');
        }
      }
      if (railTool)
        for (const p of L.unlinkedPlaces()) {
          Globe.project(p.lat, p.lon, P);
          if (!seen()) continue;
          const lit = S.selected && S.selected.kind === 'place' && S.selected.ref.name === p.name;
          ctx.fillStyle = 'rgba(28,37,48,.9)';
          ctx.strokeStyle = lit ? '#f0a030' : p.tags.includes('station') ? '#d5a876' : '#e8e4da';
          ctx.lineWidth = lit ? 2 : 1.3;
          ctx.beginPath();
          ctx.arc(P[0], P[1], 3, 0, 7);
          ctx.fill();
          ctx.stroke();
          hits.push({ x: P[0], y: P[1], r: 8, kind: 'place', ref: p, name: p.name, more: `${p.tags.join(', ')} · no station yet` });
          if (ppd > 30 || lit) label(p.name, P[0] + 7, P[1], '#c8ced4', 11, '#1c2530');
        }
    }
  }

  // Patrol routes, sailed as a loop; in their window the chosen one's points are handles to drag (one being dragged drawn where it
  // goes), and a route being laid follows the pointer from its last point.
  if (layers.patrols || tool === 'patrols') {
    const m = S.moving && S.moving.kind === 'routePoint' ? S.moving : null;
    for (const p of C.patrols || []) {
      if (!p.points || !p.points.length) continue;
      const f = ix.forces.get(p.force), side = f ? sideNo(f.side) : 0, mine = chosen('patrol', p), lit = mine || tool === 'patrols';
      const flat = [];
      p.points.forEach((q, i) => { if (mine && m && m.ref === i) flat.push(m.lat, m.lon); else flat.push(q[0], cont(q[1])); });
      if (p.points.length > 2) flat.push(flat[0], flat[1]);
      ctx.strokeStyle = mine ? '#f0a030' : sideColour(side);
      ctx.globalAlpha = mine ? 1 : lit ? 0.85 : 0.5;
      ctx.lineWidth = mine ? 2.2 : 1.3;
      ctx.setLineDash([3, 4]);
      ctx.beginPath();
      trace(flat, true);
      ctx.stroke();
      ctx.setLineDash([]);
      if (lit)
        for (let i = 0; i < p.points.length; i++) {
          Globe.project(flat[i * 2], flat[i * 2 + 1], P);
          if (!seen()) continue;
          if (mine && tool === 'patrols') {
            const on = (S.hovered && S.hovered.kind === 'routePoint' && S.hovered.ref === i) || (m && m.ref === i);
            ctx.fillStyle = on ? '#f0a030' : '#1c2530';
            ctx.strokeStyle = '#f0a030';
            ctx.lineWidth = 1.5;
            ctx.fillRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
            ctx.strokeRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
            hits.push({ x: P[0], y: P[1], r: 7, kind: 'routePoint', ref: i, name: `${p.force}: point ${i + 1}`, more: 'Drag it to move it; Delete takes it out' });
          } else {
            ctx.fillStyle = sideColour(side);
            ctx.beginPath();
            ctx.arc(P[0], P[1], 3, 0, 7);
            ctx.fill();
            hits.push({ x: P[0], y: P[1], r: 8, kind: 'patrol', ref: p, name: p.force, more: `Patrol route · ${p.points.length} point${p.points.length === 1 ? '' : 's'}${p.hold ? ' · bastion' : ''}` });
          }
        }
      ctx.globalAlpha = 1;
    }
    const r = tool === 'patrols' && S.routeMode === 'points' && S.route;
    if (r && r.points.length) {
      const flat = [];
      for (const q of r.points) flat.push(q[0], cont(q[1]));
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 1.6;
      ctx.setLineDash([3, 4]);
      ctx.beginPath();
      trace(flat, true);
      ctx.stroke();
      const last = r.points[r.points.length - 1];
      Globe.project(last[0], cont(last[1]), P);
      if (S.mouse && P[2] > 0.02) { ctx.beginPath(); ctx.moveTo(P[0], P[1]); ctx.lineTo(S.mouse.x, S.mouse.y); ctx.stroke(); }
      ctx.setLineDash([]);
      ctx.fillStyle = '#f0a030';
      for (const q of r.points) {
        Globe.project(q[0], cont(q[1]), P);
        if (P[2] > 0.02) { ctx.beginPath(); ctx.arc(P[0], P[1], 3, 0, 7); ctx.fill(); }
      }
    }
  }

  // ((P2c part 2) Traffic's lines and the Career starts' rings under the bases; their squares and words over them, below.)
  if (traffic) trafficLines(hits, seen);
  if (starts) careerStarts(hits, seen, 'body');
  if (shapes) shapesBody(shapes, hits, seen);      // ((P2c part 3) the outlines under the bases; the chosen one's squares and name over all, below
  if (fronts) frontsBody(fronts, hits, seen);      // ((P2d part 3) likewise the fronts

  if (layers.opening)
    for (const i of C.invasions || []) {
      const f = ix.forces.get(i.landing), t = ix.bases.get(i.target);
      if (!f || !f.at || !t) continue;
      const fa = placeOf('force', f, f.at[0], f.at[1]), ta = placeOf('base', t, t.lat, t.lon);
      const side = sideNo(f.side), flat = [fa[0], cont(fa[1]), ta[0], cont(ta[1])];
      ctx.strokeStyle = chosen('invasion', i) ? '#f0a030' : side === 1 ? '#80e0ff' : '#ff8080';
      ctx.lineWidth = chosen('invasion', i) ? 3 : 2.4;
      ctx.beginPath();
      trace(flat, true);
      ctx.stroke();
      // ((P2c part 3) Kept clear by the names that step aside (Territories' and the Land tool's chosen shape, Traffic's, the Career
      // starts'): the arrow as small boxes along it, one every 8 px or so on screen.)
      if (clearing) {
        Globe.project(flat[0], flat[1], P);
        Globe.project(flat[2], flat[3], Q);
        const steps = P[2] > 0.05 && Q[2] > 0.05 ? Math.min(200, Math.ceil(Math.hypot(Q[0] - P[0], Q[1] - P[1]) / 8)) : 0;
        for (let s = 0; steps && s <= steps; s++) {
          const m = gc([flat[0], flat[1]], [flat[2], flat[3]], s / steps);
          Globe.project(m[0], m[1], P);
          if (P[2] > 0.05) tiles.push([P[0] - 4, P[1] - 4, P[0] + 4, P[1] + 4]);
        }
      }
      Globe.project(flat[2], flat[3], P);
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
        // ((P2c part 2) Its place kept from the names drawn after it; none on a square to drag (Traffic's, a Career start's).)
        if (ppd > 9) {
          ctx.font = '10.5px Roboto, "Segoe UI", Arial, sans-serif';
          const lw = ctx.measureText(`LANDING · ${i.sailHours} h`).width, ly = Q[1] - 12;
          if (!boxes.some(b => Q[0] - lw / 2 < b[2] && Q[0] + lw / 2 > b[0] && ly - 7 < b[3] && ly + 7 > b[1]))
            label(`LANDING · ${i.sailHours} h`, Q[0], ly, '#ffd0d0', 10.500, '#1c2530', true, clearing ? 'keep' : true);
        }
      }
    }

  // In the Opening moves window: what the open form names, ringed (its target, beach or point at sea; the base being taken).
  if (tool === 'opening')
    for (const mark of openingMarks()) {
      Globe.project(mark.lat, cont(mark.lon), P);
      if (!seen()) continue;
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(P[0], P[1], 13, 0, 7);
      ctx.stroke();
      label(mark.name, P[0] + 16, P[1] - 10, '#f0d0a0', 11, '#1c2530', false, true);
    }

  if (layers.land && C.landWar && ppd > 11) {
    const divisions = ppd >= 26;
    // (Units in one hex draw as one stack at the hex's centre, the chosen one on top; a click takes the next of the stack.)
    if (divisions)
      for (const stack of L.stacks().values()) {
        const held = S.selected && S.selected.kind === 'division' ? stack.indexOf(S.selected.ref) : -1;
        const moving = S.moving && S.moving.kind === 'division' && stack.includes(S.moving.ref) && S.moving.lat != null ? S.moving.ref : null;
        const d = held >= 0 ? stack[held] : stack[0], at = moving ? [S.moving.lat, S.moving.lon] : L.unitPlace(d);
        if (!at) continue;
        Globe.project(at[0], at[1], P);
        if (!seen()) continue;
        counter(P[0], P[1], sideNo(d.side), d.type, false);
        if (clearing) tiles.push([P[0] - 16, P[1] - 15, P[0] + 21, P[1] + 12]);      // ((P2c part 2) kept clear by their names
        if (held >= 0) { ctx.strokeStyle = '#f0a030'; ctx.lineWidth = 2; ctx.strokeRect(P[0] - 15, P[1] - 11, 30, 22); }
        if (stack.length > 1) {
          ctx.fillStyle = '#1c2530';
          ctx.fillRect(P[0] + 9, P[1] - 14, 11, 11);
          ctx.fillStyle = '#e8e4da';
          ctx.font = '9.5px Roboto, "Segoe UI", Arial, sans-serif';
          ctx.textAlign = 'center';
          ctx.fillText(String(stack.length), P[0] + 14.5, P[1] - 8.5);
          ctx.textAlign = 'start';
        }
        const next = stack[(held + 1) % stack.length];
        hits.push({ x: P[0], y: P[1], r: 11, kind: 'division', ref: next, top: d, name: next.name + (stack.length > 1 ? ` +${stack.length - 1}` : ''), more: `${next.type}${next.brigade ? ' brigade' : ' division'} · ${ix.corps.has(next.corps) ? ix.corps.get(next.corps).name : next.corps || 'no corps'}` });
      }
    else
      for (const c of ix.corps.values()) {
        if (!c.at) continue;
        Globe.project(c.at[0], c.at[1], P);
        if (!seen()) continue;
        counter(P[0], P[1], sideNo(c.side), 'infantry', true);
        if (clearing) tiles.push([P[0] - 17, P[1] - 13, P[0] + 19, P[1] + 12]);
        hits.push({ x: P[0], y: P[1], r: 14, kind: 'corps', ref: c.corps, name: c.name, more: `${c.divisions.length} divisions and brigades · ${c.nation}` });
      }
  }

  // ((P2c) The open airfield's runway under the bases, its handles over them: the base's tile and name stay readable on it.)
  const airfieldOpen = tool === 'bases' && S.selected && S.selected.kind === 'base' && S.selected.ref.kind === 'AirBase' && C.bases.includes(S.selected.ref);
  if (airfieldOpen) runway(S.selected.ref, hits, seen, 'body');

  if (layers.bases) {
    const order = { minor: 0, major: 1, key: 2 };
    const list = (C.bases || []).slice().sort((a, b) => (order[weightOf(a)] || 0) - (order[weightOf(b)] || 0));
    const fieldsOf = new Map();
    for (const a of C.bases || []) if (a.kind === 'AirBase' && a.port) (fieldsOf.get(a.port) || fieldsOf.set(a.port, []).get(a.port)).push(a);
    const labels = [];
    // (An airfield drawn on its own tile: the chosen one and the one being dragged, to be seen. The first other airfield beside its port
    // shares the port's tile, its right half; any further one draws its own tile, so none is hidden under another. The port and the
    // field must agree on which, or both would draw the field.)
    const alone = a => chosen('base', a) || (S.moving && S.moving.ref === a);
    const sharing = new Map();
    const sharedField = port => {
      if (sharing.has(port)) return sharing.get(port);
      let found = null;
      if (!(S.moving && S.moving.ref === port)) {
        const pa = placeOf('base', port, port.lat, port.lon);
        Globe.project(pa[0], cont(pa[1]), Q);
        const px = Q[0], py = Q[1];
        found = (fieldsOf.get(port.id) || []).find(a => { if (alone(a)) return false; Globe.project(a.lat, cont(a.lon), Q); return Math.hypot(Q[0] - px, Q[1] - py) < 18; }) || null;
      }
      sharing.set(port, found);
      return found;
    };
    for (const b of list) {
      const at = placeOf('base', b, b.lat, b.lon), moving = S.moving && S.moving.ref === b;
      Globe.project(at[0], cont(at[1]), P);
      if (!seen()) continue;
      const weight = weightOf(b), lit = chosen('base', b) || hoveredIs(b) || moving;
      const size = weight === 'minor' ? 16 : 21, side = sideNo(b.side);
      let glyphs = [b.kind === 'AirBase' ? 'field' : 'port'], litField = false;
      const x = P[0], y = P[1];
      if (b.kind === 'AirBase' && !alone(b) && b.port && ix.bases.has(b.port)) {
        const port = ix.bases.get(b.port), pa = placeOf('base', port, port.lat, port.lon), ps = weightOf(port) === 'minor' ? 16 : 21;
        if (sharedField(port) === b) {
          Globe.project(pa[0], cont(pa[1]), Q);
          const pw = weightOf(port), shown = chosen('base', port) || hoveredIs(port) || !(ppd < 9 && pw !== 'key' || ppd < 15 && pw === 'minor');
          if (shown) hits.push({ x: Q[0] + ps * 0.5, y: Q[1], r: ps * 0.6, kind: 'base', ref: b, name: b.name, more: baseMore(b) });
          continue;
        }
      }
      if (!lit && (ppd < 9 && weight !== 'key' || ppd < 15 && weight === 'minor')) continue;
      if (b.kind !== 'AirBase') {
        const shared = sharedField(b);
        if (shared) { glyphs = ['port', 'field']; litField = hoveredIs(shared); }
      }
      baseTile(x, y, size, side, glyphs, b.depot);
      if (clearing) tiles.push([x - size * glyphs.length / 2 - 2, y - size / 2 - 4, x + size * glyphs.length / 2 + 4, y + size / 2 + 2]);
      if (lit || litField) {
        // (The pointer over the field's half of a shared tile lights that half only.)
        const left = lit ? x - size * glyphs.length / 2 : x, wide = lit ? size * glyphs.length : size;
        ctx.strokeStyle = '#f0a030';
        ctx.lineWidth = 2;
        ctx.strokeRect(left - 3, y - size / 2 - 3, wide + 6, size + 6);
      }
      // (A shared tile: its left half is the port, its right half the field, which pushed its own hit above.)
      hits.push({ x: glyphs.length > 1 ? x - size * 0.5 : x, y, r: glyphs.length > 1 ? size * 0.6 : size * 0.7, kind: 'base', ref: b, name: b.name, more: baseMore(b) });
      // ((P2c) Not the open airfield's: its runway's handles stand there, and the window says its name.)
      // ((P2d part 3) Nor a port feeding the chosen front: the Fronts tool names it beside its side's ring.)
      if (layers.names && !(airfieldOpen && b === S.selected.ref) && !(fronts && fronts.portIds.has(b.id)) && (weight === 'key' && ppd > 6 || weight === 'major' && ppd > 13 || ppd > 28 || lit))
        labels.push([b.name, x + size * glyphs.length / 2 + 4, y, side === 2 ? '#f1d9d6' : '#d6e4f1', weight === 'minor' ? 11 : 12]);
    }
    for (const l of labels.reverse()) label(l[0], l[1], l[2], l[3], l[4], '#1c2530');
  }

  // ((P2c) Setup: the cable tap's marker, dragged to move it; drawn after the bases, so its words keep off their names, and before the forces
  // and the seas, whose names then keep off its words.)
  if (tool === 'setup') {
    const tap = C.cableTap, m = S.moving && S.moving.kind === 'tap' ? S.moving : null;
    if (tap && typeof tap === 'object' && typeof tap.lat === 'number' && typeof tap.lon === 'number') {
      Globe.project(m ? m.lat : tap.lat, cont(m ? m.lon : tap.lon), P);
      if (seen()) {
        const lit = m || hoveredIs(tap), x = P[0], y = P[1];
        ctx.strokeStyle = '#f0a030';
        ctx.fillStyle = lit ? 'rgba(240,160,48,.35)' : 'rgba(28,37,48,.75)';
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.arc(x, y, 10, 0, 7);
        ctx.fill();
        ctx.stroke();
        ctx.beginPath();
        ctx.moveTo(x - 4.5, y - 4.5); ctx.lineTo(x + 4.5, y + 4.5); ctx.moveTo(x + 4.5, y - 4.5); ctx.lineTo(x - 4.5, y + 4.5);
        ctx.stroke();
        // ((P2c review) Its name as the game says it, none when it has none (AdmiraltyCableTap: the order's title takes the name as it is);
        // its words where no base's name is, right, left, below or above, else none: the pointer's tip still names it.)
        const words = String(tap.name || '').trim() ? `Cable tap: ${tap.name}` : 'Cable tap (no name)';
        hits.push({ x, y, r: 12, kind: 'tap', ref: tap, name: words, more: `The order reads "Tap the ${tap.name == null ? '' : tap.name} cable" · drag it to move it` });
        ctx.font = '12px Roboto, "Segoe UI", Arial, sans-serif';
        const wide = ctx.measureText(words).width;
        for (const [lx, ly] of [[x + 15, y], [x - 15 - wide, y], [x - wide / 2, y + 20], [x - wide / 2, y - 20]])
          if (label(words, lx, ly, '#f0a030', 12, '#1c2530')) break;
      }
    }
  }

  if (layers.atSea)
    for (const f of C.forces || []) {
      const moving = S.moving && S.moving.ref === f && S.moving.lat != null;
      if (!f.at && !moving) continue;
      const at = moving ? [S.moving.lat, S.moving.lon] : f.at;
      Globe.project(at[0], cont(at[1]), P);
      if (!seen()) continue;
      const side = sideNo(f.side), lit = chosen('force', f) || hoveredIs(f) || moving;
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
      const n = (f.units || []).length;
      hits.push({ x: P[0], y: P[1], r: 10, kind: 'force', ref: f, name: f.name, more: `At sea · ${n} class${n === 1 ? '' : 'es'} · from ${ix.bases.has(f.base) ? ix.bases.get(f.base).name : f.base}` });
      if (clearing) tiles.push([P[0] - 9, P[1] - 9, P[0] + 9, P[1] + 9]);      // ((P2c part 2) kept clear by their names
      if (layers.names && (ppd > 22 || lit)) label(f.name, P[0] + 11, P[1], side === 1 ? '#b9d4ee' : '#eec4c0', 11, '#1c2530');
    }

  // ((P2c part 2) Traffic's chosen line and squares, the Career starts' squares and names: over the forces at sea, so none hides them.)
  if (traffic) trafficTop(hits, seen);
  if (starts) careerStarts(hits, seen, 'top');
  if (shapes) shapesTop(shapes, hits, seen);
  if (fronts) frontsTop(fronts, hits, seen);
  if (tablePoints) tablePointsTop(tablePoints, hits, seen);

  // (The names are the page's own, renamed at once; their places the game's fill's, or an area's middle until the fill comes.)
  const named = model.regions ? sectorPlaces(sea.sectors) : sea.sectors;
  if (layers.sectors && layers.names && named.length && ppd > 3.500 && ppd < 40)
    for (const s of named) {
      if (s.lat == null) continue;
      Globe.project(s.lat, cont(s.lon), P);
      if (!seen()) continue;
      ctx.save();
      ctx.letterSpacing = '1.5px';
      label(String(s.name).toUpperCase(), P[0], P[1], 'rgba(221,231,240,.72)', ppd > 12 ? 13 : 11, 'rgba(20,28,38,.8)', true);
      ctx.restore();
    }

  // ((Campaign editor 1.1, P2c) Setup: the AI's front latitude while its field is in use, and the cable tap's marker, dragged to move it.
  // Bases: the chosen airfield's runway as the game lays it in battle, its middle and its turn handles.)
  if (tool === 'setup' && S.frontLine != null) frontLine(S.frontLine);
  if (airfieldOpen) runway(S.selected.ref, hits, seen, 'handles');

  if (layers.notes)
    drawNotes(ctx, (lat, lon) => { Globe.project(lat, cont(lon), P); return P[2] > 0.05 ? [P[0], P[1]] : null; }, hits, w, h);
  // (A theatre being drawn, the Setup's or a new campaign's, over everything.)
  drawTheatre(ctx);
}

// ((P2c) The AI's front latitude across the theatre, dashed, with its words at the middle (AiDefinition.frontLat: AI/AiFronts.North).
function frontLine(lat) {
  const b = model.C.bounds;
  if (!(lat >= b.latMin && lat <= b.latMax)) return;
  ctx.strokeStyle = '#f0a030';
  ctx.lineWidth = 1.6;
  ctx.setLineDash([8, 5]);
  ctx.beginPath();
  trace(linear([lat, b.lonMin, lat, b.lonMax]));
  ctx.stroke();
  ctx.setLineDash([]);
  Globe.project(lat, (b.lonMin + b.lonMax) / 2, P);
  if (P[2] > 0.05) label(`${Math.abs(lat)}° ${lat < 0 ? 'S' : 'N'} · the AI's front line: north and south fronts`, P[0], P[1] + 12, '#f0a030', 12, '#1c2530', true, true);
}

// A place `nm` along a true bearing (GeoPoint's destination on the sphere).
function along(lat, lon, deg, nm) {
  const d = nm / vocab.earthRadiusNm, t = deg * RAD, f = lat * RAD;
  const f2 = Math.asin(Math.sin(f) * Math.cos(d) + Math.cos(f) * Math.sin(d) * Math.cos(t));
  return [f2 / RAD, lon + Math.atan2(Math.sin(t) * Math.sin(d) * Math.cos(f), Math.cos(d) - Math.sin(f) * Math.sin(f2)) / RAD];
}

// ((P2c) The chosen airfield's runway, drawn while it is open: its 10 nm reach round the base (dashed, when big enough to see), the runway
// along its heading through its middle (a fixed length on screen: the real one is a few pixels at the closest zoom), the square on its
// middle to move it and the ring at its end to turn it. While one is dragged, where it would go.
const RUNWAY_PX = 34;
// ((P2c review) Where the heading's words go from the runway's middle (its direction on screen dx, dy; the words tw px wide, 14 high): along
// the runway's normal, on its lower side (the left of one that runs up and down), as far as half the words' own extent that way plus the
// base's tile (11 px) and a gap, so they touch neither the runway nor the tile at any heading.
export function runwayLabelAt(dx, dy, tw) {
  let nx = -dy, ny = dx;
  if (ny < -1e-6 || (Math.abs(ny) <= 1e-6 && nx > 0)) { nx = -nx; ny = -ny; }
  const off = 18 + Math.abs(nx) * tw / 2 + Math.abs(ny) * 7;      // (18: past the tile's corner, 11 px × √2, and a gap)
  return [nx * off, ny * off];
}
export const RUNWAY_REACH = RUNWAY_PX + 22;     // (the runway's half length on screen, with its turn ring)
function runway(b, hits, seen, part) {
  const cont = model.cont, m = S.moving && S.moving.base === b ? S.moving : null, r = runwayOf(b);
  let mid = [r.lat, cont(r.lon)], heading = r.heading;
  if (m && m.kind === 'runwayMid') mid = [m.lat, m.lon];
  if (m && m.kind === 'runwayTurn') heading = bearing(mid, [m.lat, m.lon]);
  if (part === 'body') {
    const ring = [];
    for (let k = 0; k <= 48; k++) ring.push(...along(b.lat, cont(b.lon), k * 7.5, vocab.fieldMostOffNm));
    Globe.project(b.lat, cont(b.lon), P);
    Globe.project(ring[0], ring[1], Q);
    if (P[2] > 0.05 && Math.hypot(Q[0] - P[0], Q[1] - P[1]) > 14) {
      ctx.strokeStyle = 'rgba(200,206,212,.8)';
      ctx.lineWidth = 1;
      ctx.setLineDash([4, 5]);
      ctx.beginPath();
      trace(ring);
      ctx.stroke();
      ctx.setLineDash([]);
    }
  }
  Globe.project(mid[0], mid[1], P);
  if (!seen()) return;
  const x = P[0], y = P[1], ahead = along(mid[0], mid[1], heading, 0.5);
  Globe.project(ahead[0], ahead[1], Q);
  const n = Math.hypot(Q[0] - x, Q[1] - y) || 1, dx = (Q[0] - x) / n, dy = (Q[1] - y) / n;
  if (part === 'body') {
    ctx.save();
    ctx.translate(x, y);
    ctx.rotate(Math.atan2(dy, dx));
    ctx.fillStyle = 'rgba(93,93,88,.92)';
    ctx.strokeStyle = '#f0a030';
    ctx.lineWidth = 1.6;
    ctx.fillRect(-RUNWAY_PX, -4.5, RUNWAY_PX * 2, 9);
    ctx.strokeRect(-RUNWAY_PX, -4.5, RUNWAY_PX * 2, 9);
    ctx.strokeStyle = '#e8e8e8';
    ctx.lineWidth = 1;
    ctx.setLineDash([5, 4]);
    ctx.beginPath(); ctx.moveTo(-RUNWAY_PX + 4, 0); ctx.lineTo(RUNWAY_PX - 4, 0); ctx.stroke();
    ctx.setLineDash([]);
    ctx.strokeStyle = '#f0a030';
    ctx.lineWidth = 1.6;
    ctx.beginPath(); ctx.moveTo(RUNWAY_PX, 0); ctx.lineTo(RUNWAY_PX + 10, 0); ctx.stroke();
    ctx.restore();
    return;
  }
  ctx.save();
  ctx.translate(x, y);
  ctx.rotate(Math.atan2(dy, dx));
  ctx.strokeStyle = '#f0a030';
  const hov = ref => S.hovered && S.hovered.ref === ref;
  const turnLit = hov('runwayTurn') || (m && m.kind === 'runwayTurn'), midLit = hov('runwayMid') || (m && m.kind === 'runwayMid');
  ctx.lineWidth = 2;
  ctx.fillStyle = turnLit ? '#f0a030' : 'rgba(28,37,48,.85)';
  ctx.beginPath(); ctx.arc(RUNWAY_PX + 16, 0, 6, 0, 7); ctx.fill(); ctx.stroke();
  ctx.fillStyle = midLit ? '#ffd08a' : '#f0a030';
  ctx.fillRect(-5, -5, 10, 10);
  ctx.restore();
  const tx = x + dx * (RUNWAY_PX + 16), ty = y + dy * (RUNWAY_PX + 16);
  hits.push({ x, y, r: 7, kind: 'runwayMid', ref: 'runwayMid', base: b, name: `${b.name}: the runway's middle`, more: `Drag it to move the runway (at most ${vocab.fieldMostOffNm} nm from the base)` });
  hits.push({ x: tx, y: ty, r: 9, kind: 'runwayTurn', ref: 'runwayTurn', base: b, name: `${b.name}: runway heading ${Math.round(heading)}°`, more: 'Drag it round to turn the runway' });
  // ((P2c review) Its words off the runway at every heading: along the runway's normal, on its lower side (the left of one that runs up and
  // down), as far as half the words' own extent that way plus the base's tile and a gap.)
  const words = `heading ${Math.round(heading)}°`;
  ctx.font = '12px Roboto, "Segoe UI", Arial, sans-serif';
  const [ox, oy] = runwayLabelAt(dx, dy, ctx.measureText(words).width);
  label(words, x + ox, y + oy, '#f0a030', 12, '#1c2530', true, true);
}

// ---- ((Campaign editor 1.1, P2c part 2) Traffic: the shipping lanes and airways while its tool is open ----
// Each an open line through its points, straight in latitude and longitude between them (as the game measures a battle's nearness to a leg,
// on a flat grid round the battle: AirTraffic and SeaTraffic.SegmentDistanceNm). The chosen one orange with its points as squares to drag; the
// others thin grey, the lanes dashed; a line being clicked follows the pointer from its last point.
function trafficFlat(l, mine) {
  const m = mine && S.moving && S.moving.kind === 'trafficPoint' ? S.moving : null, flat = [];
  (l.points || []).forEach((q, i) => {
    if (!Array.isArray(q) || q.length < 2) return;
    if (m && m.ref === i) flat.push(m.lat, m.lon); else flat.push(q[0], model.cont(q[1]));
  });
  return flat;
}
function trafficHandles() {
  const l = chosenLine(), out = [];
  if (!l) return out;
  const flat = trafficFlat(l, true);
  for (let i = 0; i < flat.length; i += 2) { Globe.project(flat[i], flat[i + 1], P); if (P[2] > 0.05) out.push([P[0], P[1]]); }
  return out;
}
function trafficLines(hits, seen) {
  const chosen = chosenLine();
  for (const kind of ['lanes', 'airways'])
    for (const l of linesOf(kind)) {
      if (!l || l === chosen) continue;
      const flat = trafficFlat(l, false), n = flat.length / 2;
      if (!n) continue;
      ctx.strokeStyle = 'rgba(176,196,214,.72)';
      ctx.lineWidth = 1.1;
      ctx.setLineDash(kind === 'lanes' ? [6, 5] : []);
      ctx.beginPath();
      trace(linear(flat));
      ctx.stroke();
      ctx.setLineDash([]);
      // (Chosen with a click on a point or a leg's middle.)
      const more = `${kind === 'lanes' ? 'Shipping lane' : 'Airway'} · ${n} point${n === 1 ? '' : 's'} · click to choose it`;
      for (let i = 0; i < flat.length; i += 2) {
        for (const [la, lo] of i + 2 < flat.length ? [[flat[i], flat[i + 1]], [(flat[i] + flat[i + 2]) / 2, (flat[i + 1] + flat[i + 3]) / 2]] : [[flat[i], flat[i + 1]]]) {
          Globe.project(la, lo, P);
          if (seen()) hits.push({ x: P[0], y: P[1], r: 7, kind: 'traffic', ref: l, name: l.name || '(no name)', more });
        }
      }
    }
}
// ((P2c part 2) The chosen line, its squares and name, and a line being clicked: over the forces at sea.)
function trafficTop(hits, seen) {
  const chosen = chosenLine();
  if (chosen) {
    const flat = trafficFlat(chosen, true);
    ctx.strokeStyle = '#f0a030';
    ctx.lineWidth = 2.2;
    ctx.setLineDash(linesOf('lanes').includes(chosen) ? [8, 5] : []);
    ctx.beginPath();
    trace(linear(flat));
    ctx.stroke();
    ctx.setLineDash([]);
  }
  const d = S.trafficMode === 'points' && S.trafficDraft;
  if (d && d.points.length) {
    const flat = [];
    for (const q of d.points) flat.push(q[0], model.cont(q[1]));
    ctx.strokeStyle = '#f0a030';
    ctx.lineWidth = 1.6;
    ctx.beginPath();
    trace(linear(flat));
    ctx.stroke();
    Globe.project(flat[flat.length - 2], flat[flat.length - 1], P);
    if (S.mouse && P[2] > 0.02) { ctx.setLineDash([5, 4]); ctx.beginPath(); ctx.moveTo(P[0], P[1]); ctx.lineTo(S.mouse.x, S.mouse.y); ctx.stroke(); ctx.setLineDash([]); }
    ctx.fillStyle = '#f0a030';
    for (let i = 0; i < flat.length; i += 2) { Globe.project(flat[i], flat[i + 1], P); if (P[2] > 0.02) { ctx.beginPath(); ctx.arc(P[0], P[1], 3, 0, 7); ctx.fill(); } }
  }
  const l = chosen;
  if (!l) return;
  const flat = trafficFlat(l, true), m = S.moving && S.moving.kind === 'trafficPoint' ? S.moving : null, n = flat.length / 2;
  for (let i = 0; i < n; i++) {
    Globe.project(flat[i * 2], flat[i * 2 + 1], P);
    if (!seen()) continue;
    const on = (S.hovered && S.hovered.kind === 'trafficPoint' && S.hovered.ref === i) || (m && m.ref === i);
    ctx.fillStyle = on ? '#f0a030' : '#1c2530';
    ctx.strokeStyle = '#f0a030';
    ctx.lineWidth = 1.5;
    ctx.fillRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
    ctx.strokeRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
    hits.push({ x: P[0], y: P[1], r: 7, kind: 'trafficPoint', ref: i, name: `${l.name || '(no name)'}: point ${i + 1}`, more: 'Drag it to move it; Delete takes it out' });
  }
  // (Its name beside the middle of a leg in sight, the middle leg first: off the line along the leg's normal, either side, a little further out
  // each try (never on the line); where no other name, tile or square is.)
  if (n < 1) return;
  const words = l.name || '(no name)';
  ctx.font = '12px Roboto, "Segoe UI", Arial, sans-serif';
  const tw = ctx.measureText(words).width;
  // (The whole line on screen, closely sampled, as it is drawn (straight in latitude and longitude): no try puts the words on any leg of it.)
  const path = [];
  for (let k = 0; k + 1 < n; k++)
    for (let s = 0; s <= 40; s++) {
      Globe.project(flat[k * 2] + (flat[k * 2 + 2] - flat[k * 2]) * s / 40, flat[k * 2 + 1] + (flat[k * 2 + 3] - flat[k * 2 + 1]) * s / 40, Q);
      if (Q[2] > 0.05) path.push(Q[0], Q[1]);
    }
  const onLine = (cx, cy) => { for (let i = 0; i < path.length; i += 2) if (Math.abs(path[i] - cx) < tw / 2 + 3 && Math.abs(path[i + 1] - cy) < 9) return true; return false; };
  const legs = Math.max(1, n - 1), mid = Math.floor((legs - 1) / 2), order = [];
  for (let d = 0; d < legs; d++) for (const k of d ? [mid + d, mid - d] : [mid]) if (k >= 0 && k < legs) order.push(k);
  for (const k of order) {
    // (The line is straight in latitude and longitude (linear): its middle and its way there, from two places just either side of it.)
    const a = [flat[k * 2], flat[k * 2 + 1]], b = n > 1 ? [flat[k * 2 + 2], flat[k * 2 + 3]] : a, at = t => [a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t];
    Globe.project(...at(0.45), P);
    const ax = P[0], ay = P[1], az = P[2];
    Globe.project(...at(0.55), Q);
    if (az <= 0.05 || Q[2] <= 0.05) continue;
    const mx = (ax + Q[0]) / 2, my = (ay + Q[1]) / 2, len = Math.hypot(Q[0] - ax, Q[1] - ay);
    if (len < 0.5) continue;
    if (mx < 0 || my < 0 || mx > edge.w || my > edge.h) continue;
    // (The normal; the distance out takes in half the words' extent across the leg, so their box clears the line: runwayLabelAt's rule.)
    const nx = -(Q[1] - ay) / len, ny = (Q[0] - ax) / len, base = 8 + Math.abs(nx) * tw / 2 + Math.abs(ny) * 7;
    let done = false;
    for (const extra of [0, 12, 26, 44]) {
      for (const sgn of [1, -1]) {
        const cx = mx + sgn * nx * (base + extra), cy = my + sgn * ny * (base + extra);
        if (!onLine(cx, cy) && label(words, cx, cy, '#f0a030', 12, '#1c2530', true, 'clear')) { done = true; break; }
      }
      if (done) break;
    }
    if (done) break;
  }
}

// ---- ((P2c part 2) The Tables window's Career starts, drawn beside it on the globe ----
// Every start: one at sea a small square at its place, an air start a ring round its airfield, in its side's colour, a click opening its
// order. The open one: its place a square to drag (a start at sea), its first order's place (AdmiraltyFirstOrder.PlaceOf: its own point, else
// its base's, else the start's) with the order's distance as a ring, and its own point a square to drag.
function startPlace(s) {
  const m = S.moving;
  if (m && m.kind === 'startHandle' && m.ref === s.id) return [m.lat, m.lon];
  if (s.kind === 'air') { const f = model.base(s.base || ''); return f ? [f.lat, model.cont(f.lon)] : null; }
  return typeof s.lat === 'number' && typeof s.lon === 'number' ? [s.lat, model.cont(s.lon)] : null;
}
function startOrderPlace(s) {
  const o = s.firstOrder, m = S.moving;
  if (!o || typeof o !== 'object') return null;
  if (m && m.kind === 'orderHandle' && m.ref === s.id) return { at: [m.lat, m.lon], own: true };
  const moved = m && m.kind === 'startHandle' && m.ref === s.id ? Object.assign({}, s, { lat: m.lat, lon: m.lon }) : s;
  const p = orderPlace(moved, o);
  return p ? { at: [p.lat, model.cont(p.lon)], own: p.from === 'own' } : null;
}
function startHandles() {
  const s = tablesWindow.openStart(), out = [];
  if (!s) return out;
  const at = s.kind !== 'air' ? startPlace(s) : null, op = startOrderPlace(s);
  for (const p of [at, op && op.own ? op.at : null]) if (p) { Globe.project(p[0], p[1], P); if (P[2] > 0.05) out.push([P[0], P[1]]); }
  return out;
}
// ((P2c part 2) A name put where it touches no other name, no base's tile and no square: beside the point (r px out), right, left, below,
// above, then the corners, further out each round; none free, none drawn (the pointer's tip still names it).
function placeName(words, x, y, r, colour) {
  ctx.font = '12px Roboto, "Segoe UI", Arial, sans-serif';
  const half = ctx.measureText(words).width / 2;
  for (const d of [0, 14, 30, 50])
    for (const [u, v] of [[1, 0], [-1, 0], [0, 1], [0, -1], [1, 1], [-1, 1], [1, -1], [-1, -1]]) {
      const cx = x + u * (r + d + half + 6), cy = y + v * (r + d + (u ? 0 : 10));
      if (label(words, cx, cy, colour, 12, '#1c2530', true, 'clear')) return true;
    }
  return false;
}
const square = (x, y, lit) => {
  ctx.fillStyle = lit ? '#ffd08a' : '#f0a030';
  ctx.strokeStyle = '#1c2530';
  ctx.lineWidth = 1;
  ctx.fillRect(x - 5, y - 5, 10, 10);
  ctx.strokeRect(x - 5.5, y - 5.5, 11, 11);
};
function careerStarts(hits, seen, part) {
  const open = tablesWindow.openStart(), list = ((model.C.careerStarts || {}).starts) || [];
  const lit = kind => (S.hovered && S.hovered.kind === kind) || (S.moving && S.moving.kind === kind);
  if (part === 'body') {
    if (!open) return;
    const at = startPlace(open), op = startOrderPlace(open), rg = orderRing(open, op);
    if (!op) return;
    const r = rg ? rg.r : 0, ring = [];
    if (rg && r > 0) {
      for (let k = 0; k <= 48; k++) ring.push(...along(rg.at[0], rg.at[1], k * 7.5, r));
      ctx.fillStyle = 'rgba(240,160,48,.12)';
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      trace(ring);
      ctx.fill();
      ctx.stroke();
    }
    if (at && (Math.abs(at[0] - op.at[0]) > 1e-6 || Math.abs(at[1] - op.at[1]) > 1e-6)) {
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 1.2;
      ctx.setLineDash([3, 4]);
      ctx.beginPath();
      trace([at[0], at[1], op.at[0], op.at[1]], true);
      ctx.stroke();
      ctx.setLineDash([]);
    }
    return;
  }
  for (const s of list) {
    if (!s || s === open) continue;
    const at = startPlace(s);
    if (!at) continue;
    Globe.project(at[0], at[1], P);
    if (!seen()) continue;
    const side = startSideOf(s), colour = sideColour(side ? model.tint(side.id) : 0), x = P[0], y = P[1];
    ctx.strokeStyle = colour;
    ctx.lineWidth = 2;
    ctx.fillStyle = 'rgba(28,37,48,.8)';
    if (s.kind === 'air') { ctx.beginPath(); ctx.arc(x, y, 15, 0, 7); ctx.stroke(); }
    else { ctx.fillRect(x - 4, y - 4, 8, 8); ctx.strokeRect(x - 4, y - 4, 8, 8); }
    hits.push({ x, y, r: s.kind === 'air' ? 16 : 8, kind: 'careerStart', ref: 'cs:' + s.id, start: s.id, name: s.name || s.id, more: `Career start${s.kind === 'air' ? ' at an airfield' : ''} · click to open its first order` });
    if (S.layers.names) label(s.name || s.id, x + (s.kind === 'air' ? 18 : 8), y + (s.kind === 'air' ? 14 : 0), '#e8e8e8', 11, '#1c2530', false, 'clear');
  }
  if (!open) return;
  const at = startPlace(open), op = startOrderPlace(open);
  if (at) {
    Globe.project(at[0], at[1], P);
    if (seen()) {
      const x = P[0], y = P[1];
      if (open.kind === 'air') {
        ctx.strokeStyle = '#f0a030';
        ctx.lineWidth = 2.5;
        ctx.beginPath(); ctx.arc(x, y, 16, 0, 7); ctx.stroke();
        hits.push({ x, y, r: 16, kind: 'careerStart', ref: 'cs:' + open.id, start: open.id, name: open.name || open.id, more: 'Career start at an airfield: its airfield is picked in the window' });
      } else {
        square(x, y, lit('startHandle'));
        hits.push({ x, y, r: 8, kind: 'startHandle', ref: 'startHandle', start: open.id, name: `${open.name || open.id}: the start's place`, more: 'Drag it to move the start (inside the theatre)' });
      }
      placeName(`${open.name || open.id} (start)`, x, y, open.kind === 'air' ? 18 : 6, '#f0d0a0');
    }
  }
  if (op) {
    Globe.project(op.at[0], op.at[1], P);
    if (seen()) {
      const x = P[0], y = P[1], o = open.firstOrder;
      if (op.own) {
        square(x, y, lit('orderHandle'));
        hits.push({ x, y, r: 8, kind: 'orderHandle', ref: 'orderHandle', start: open.id, name: `${open.name || open.id}: its first order's place`,
                    more: o.kind === 'raid' || o.kind === 'defend' ? 'Where a hold goes if the order can\'t be given · drag it to move it' : 'Drag it to move the order\'s place' });
      }
    }
  }
  // (Its words: by its ring, or for a raid by the enemy port ringed, whose lanes it raids.)
  const o = open.firstOrder && typeof open.firstOrder === 'object' ? open.firstOrder : null, rg = op ? orderRing(open, op) : null;
  const b = o && o.base != null ? model.base(o.base) : null;
  if (o && o.kind === 'raid' && b) {
    Globe.project(b.lat, model.cont(b.lon), P);
    if (seen()) {
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 2;
      ctx.beginPath(); ctx.arc(P[0], P[1], 15, 0, 7); ctx.stroke();
      placeName(`Raid the lanes into ${b.name}`, P[0], P[1], 16, '#f0a030');
    }
  } else if (o && rg) {
    Globe.project(rg.at[0], rg.at[1], P);
    if (seen()) {
      const x = P[0], y = P[1], r = rg.r;
      const words = `${orderWords(o.kind)}${b && o.kind === 'defend' ? ` ${b.name}` : ''}${r > 0 ? ` within ${r} nm` : ''}`;
      // (Outside its ring: the ring's radius on screen, from its northern edge.)
      const up = along(rg.at[0], rg.at[1], 0, r > 0 ? r : 0);
      Globe.project(up[0], up[1], Q);
      placeName(words, x, y, Q[2] > 0.05 ? Math.max(6, Math.hypot(Q[0] - x, Q[1] - y)) : 6, '#f0a030');
    }
  }
}
// ((P2c part 2) The order's ring as the game draws its area (AdmiraltyFirstOrder.Written): a hold, an intercept, a hunt and a lane cover
// round the order's place, at its distance; a defence round its base (:120, Area the base's place), its own point only the fallback hold's;
// a raid none (LaneRaidOn: its area is on an enemy lane into the port, near the player's group, unknown before the game runs). What the game
// gives instead when the object is missing: a start at sea a hold of the place, an air start no hold (:66): no ring.
export function orderRing(s, op = startOrderPlace(s)) {
  const o = s.firstOrder, r = orderNumber(o, 'radiusNm'), air = s.kind === 'air';
  if (!o || !op || o.kind === 'raid') return null;
  const b = o.base != null ? model.base(o.base) : null;
  if (o.kind === 'defend') return b ? { at: [b.lat, model.cont(b.lon)], r } : air ? null : { at: op.at, r };
  if (!['hold', 'intercept', 'hunt', 'coverLane'].includes(o.kind) && air) return null;
  return { at: op.at, r };
}

// ---- ((Campaign editor 1.1, P2c part 3) Territories, and the land war's start areas in the Land tool, while their tool is open ----
// Each a closed outline straight in latitude and longitude between its points (the game tests a place inside one by ray casting on latitude and
// longitude: TerritoryDefinition.Contains), in its side's colour, faintly filled; in Territories the other side's dashed. The chosen one orange
// with its points as squares to drag and its name, over the forces at sea; a new one being clicked follows the pointer from its last point.
const SHAPE_FILL = { 0: 'rgba(148,154,161,.12)', 1: 'rgba(39,125,205,.16)', 2: 'rgba(211,91,85,.16)' };
function shapeFlat(r, mine) {
  const m = mine && S.moving && S.moving.kind === 'shapePoint' ? S.moving : null, flat = [];
  (r.polygon || []).forEach((q, i) => {
    if (!Array.isArray(q) || q.length < 2) return;
    if (m && m.ref === i) flat.push(m.lat, m.lon); else flat.push(q[0], model.cont(q[1]));
  });
  return flat;
}
function shapePath(flat) {
  ctx.beginPath();
  trace(linear(flat.concat([flat[0], flat[1]])));
}
function shapeHandles(shapes) {
  const out = [];
  if (!shapes.chosen) return out;
  const flat = shapeFlat(shapes.chosen, true);
  for (let i = 0; i < flat.length; i += 2) { Globe.project(flat[i], flat[i + 1], P); if (P[2] > 0.05) out.push([P[0], P[1]]); }
  return out;
}
const shapeWord = kind => kind === 'territory' ? 'Territory' : 'Start area';
function shapesBody(shapes, hits, seen) {
  for (const { ref, side, dashed } of shapes.list) {
    const flat = shapeFlat(ref, ref === shapes.chosen), n = flat.length / 2, tint = model.tint(side);
    if (n < 2) continue;
    shapePath(flat);
    ctx.fillStyle = SHAPE_FILL[tint] || SHAPE_FILL[0];
    if (n >= 3) ctx.fill();
    if (ref === shapes.chosen) continue;      // (its orange outline and squares over everything: shapesTop)
    ctx.strokeStyle = sideColour(tint);
    ctx.globalAlpha = dashed ? 0.75 : 0.9;
    ctx.lineWidth = 1.3;
    ctx.setLineDash(dashed ? [5, 4] : []);
    ctx.stroke();
    ctx.setLineDash([]);
    ctx.globalAlpha = 1;
    // (Chosen with a click on a point or an edge's middle.)
    const more = `${shapeWord(shapes.kind)} · ${model.sideName(side) || 'no side'} · ${n} point${n === 1 ? '' : 's'} · click to choose it`;
    for (let i = 0; i < flat.length; i += 2) {
      const j = (i + 2) % flat.length;
      for (const [la, lo] of [[flat[i], flat[i + 1]], [(flat[i] + flat[j]) / 2, (flat[i + 1] + flat[j + 1]) / 2]]) {
        Globe.project(la, lo, P);
        if (seen()) hits.push({ x: P[0], y: P[1], r: 7, kind: shapes.kind, ref, name: ref.name || '(no name)', more });
      }
    }
  }
}
function shapesTop(shapes, hits, seen) {
  const r = shapes.chosen;
  if (r) {
    const flat = shapeFlat(r, true), n = flat.length / 2, m = S.moving && S.moving.kind === 'shapePoint' ? S.moving : null;
    if (n >= 2) {
      shapePath(flat);
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 2;
      ctx.stroke();
    }
    for (let i = 0; i < n; i++) {
      Globe.project(flat[i * 2], flat[i * 2 + 1], P);
      if (!seen()) continue;
      const on = (S.hovered && S.hovered.kind === 'shapePoint' && S.hovered.ref === i) || (m && m.ref === i);
      ctx.fillStyle = on ? '#f0a030' : '#1c2530';
      ctx.strokeStyle = '#f0a030';
      ctx.lineWidth = 1.5;
      ctx.fillRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
      ctx.strokeRect(P[0] - 3.5, P[1] - 3.5, 7, 7);
      hits.push({ x: P[0], y: P[1], r: 7, kind: 'shapePoint', ref: i, name: `${r.name || '(no name)'}: point ${i + 1}`, more: n <= 3 ? 'Drag it to move it (it keeps at least 3 points)' : 'Drag it to move it; Delete takes it out' });
    }
    // (Its name, its side's first word and its points: at its middle where no other name, tile or square is, else
    // beside it.)
    const c = centreOf(r);
    if (c && n) {
      const side = model.sideName(shapes.kind === 'territory' ? (shapes.list.find(x => x.ref === r) || {}).side : r.side) || '';
      const words = `${r.name || '(no name)'} (${String(side).split(/[ /]/)[0] || 'no side'}, ${n} point${n === 1 ? '' : 's'})`;
      Globe.project(c[0], c[1], P);
      if (P[2] > 0.05) {
        const x = P[0], y = P[1];
        if (!label(words, x, y, '#e8e8e8', 12, '#1c2530', true, 'clear')) placeName(words, x, y, 8, '#e8e8e8');
      }
    }
  }
  const d = S.shapeMode === 'draw' && S.shapeDraft;
  if (d && d.points.length) {
    const flat = [];
    for (const q of d.points) flat.push(q[0], model.cont(q[1]));
    ctx.strokeStyle = '#f0a030';
    ctx.lineWidth = 1.6;
    ctx.beginPath();
    trace(linear(flat));
    ctx.stroke();
    Globe.project(flat[flat.length - 2], flat[flat.length - 1], P);
    if (S.mouse && P[2] > 0.02) { ctx.setLineDash([5, 4]); ctx.beginPath(); ctx.moveTo(P[0], P[1]); ctx.lineTo(S.mouse.x, S.mouse.y); ctx.stroke(); ctx.setLineDash([]); }
    ctx.fillStyle = '#f0a030';
    for (let i = 0; i < flat.length; i += 2) { Globe.project(flat[i], flat[i + 1], P); if (P[2] > 0.02) { ctx.beginPath(); ctx.arc(P[0], P[1], 3, 0, 7); ctx.fill(); } }
  }
}

// ---- ((Campaign editor 1.1, P2d part 3; the design page tools/GlobeEditor/landwar.html, part D) The Fronts tool, while it is open ----
// The chosen front: its area faintly orange, dashed, with its points as squares to drag (or its start line's, or a pocket's, after their
// RESHAPE); its start line shaded on each hand by the side holding that hand (left facing along it from its first point, CD:1491-1496); its
// pockets in their side's colour; its cities with their weights; the ports feeding it, ringed in the colour of each side they feed. The other
// fronts are thin outlines, chosen with a click on a point or an edge's middle. The Mainland places tab: the places, dragged. Straight in
// latitude and longitude between points, as the game tests a place inside an area (TerritoryDefinition.Contains). Drawn only with the rest
// of the paint: nothing per frame.
const ORANGE = '#f0a030';
function frontFlat(list, part, mine) {
  const m = mine && S.moving && S.moving.kind === 'frontPoint' ? S.moving : null, flat = [];
  (Array.isArray(list) ? list : []).forEach((q, i) => {
    if (!Array.isArray(q) || q.length < 2) return;
    if (m && m.ref === i) flat.push(m.lat, m.lon); else flat.push(q[0], model.cont(q[1]));
  });
  return flat;
}
const partList = (r, part) => part === 'line' ? (r.startLine && r.startLine.points) : typeof part === 'number' ? ((r.pockets || [])[part] || {}).polygon : r.area;
const cityAt = c => { const m = S.moving; return m && m.kind === 'frontCity' && m.ref === c ? [m.lat, m.lon] : [c.lat, model.cont(c.lon)]; };
const placeAt = (p, i) => { const m = S.moving; return m && m.kind === 'mainlandPoint' && m.ref === i ? [m.lat, m.lon] : [p[0], model.cont(p[1])]; };
function frontHandles(f) {
  const out = [], put = (la, lo) => { Globe.project(la, lo, P); if (P[2] > 0.05) out.push([P[0], P[1]]); };
  if (f.chosen) {
    const flat = frontFlat(partList(f.chosen, f.part), f.part, true);
    for (let i = 0; i < flat.length; i += 2) put(flat[i], flat[i + 1]);
    for (const c of f.cities) if (!c.fixed) put(...cityAt(c.ref));
  }
  if (f.places) f.places.forEach((p, i) => { if (Array.isArray(p)) put(...placeAt(p, i)); });
  return out;
}
function closedPath(flat) {
  ctx.beginPath();
  trace(linear(flat.concat([flat[0], flat[1]])));
}
function frontsBody(f, hits, seen) {
  for (const r of f.others) {
    const flat = frontFlat(r.area, 'area', false), n = flat.length / 2;
    if (n < 2) continue;
    closedPath(flat);
    ctx.strokeStyle = 'rgba(232,232,232,.55)';
    ctx.lineWidth = 1;
    ctx.stroke();
    const more = `Front · ${(r.divisions || []).length} land unit${(r.divisions || []).length === 1 ? '' : 's'} · click to choose it`;
    for (let i = 0; i < flat.length; i += 2) {
      const j = (i + 2) % flat.length;
      for (const [la, lo] of [[flat[i], flat[i + 1]], [(flat[i] + flat[j]) / 2, (flat[i + 1] + flat[j + 1]) / 2]]) {
        Globe.project(la, lo, P);
        if (seen()) hits.push({ x: P[0], y: P[1], r: 7, kind: 'landRegion', ref: r, name: r.name || '(no name)', more });
      }
    }
  }
  const r = f.chosen;
  if (!r) return;
  const flat = frontFlat(r.area, 'area', f.part === 'area');
  if (flat.length >= 6) { closedPath(flat); ctx.fillStyle = 'rgba(240,160,48,.08)'; ctx.fill(); }
  (r.pockets || []).forEach((k, i) => {
    if (!k) return;
    const pf = frontFlat(k.polygon, i, f.part === i), tint = model.tint(k.side);
    if (pf.length < 4) return;
    closedPath(pf);
    ctx.fillStyle = SHAPE_FILL[tint] || SHAPE_FILL[0];
    if (pf.length >= 6) ctx.fill();
    ctx.strokeStyle = sideColour(tint);
    ctx.lineWidth = 1.4;
    ctx.stroke();
  });
}
// A polyline on the screen moved d pixels to its left (facing along it), each point by the mean of its legs' directions.
function offsetPath(scr, d) {
  ctx.beginPath();
  for (let i = 0; i < scr.length; i++) {
    const a = scr[Math.max(0, i - 1)], b = scr[Math.min(scr.length - 1, i + 1)];
    let dx = b[0] - a[0], dy = b[1] - a[1];
    const n = Math.hypot(dx, dy) || 1;
    dx /= n; dy /= n;
    const x = scr[i][0] + dy * d, y = scr[i][1] - dx * d;      // (left of the way on a screen whose y runs down: (dy, -dx))
    if (i) ctx.lineTo(x, y); else ctx.moveTo(x, y);
  }
}
const LIGHT = { 1: '#9fc3e8', 2: '#e8b0ab', 0: '#c8ced4' };
function frontsTop(f, hits, seen) {
  const r = f.chosen, m = S.moving;
  if (r) {
    // (Its area, orange and dashed.)
    const flat = frontFlat(r.area, 'area', f.part === 'area');
    if (flat.length >= 4) {
      closedPath(flat);
      ctx.strokeStyle = ORANGE;
      ctx.lineWidth = 2;
      ctx.setLineDash([7, 4]);
      ctx.stroke();
      ctx.setLineDash([]);
    }
    // (Its start line: each hand shaded by its side, the line itself light.)
    const line = r.startLine && typeof r.startLine === 'object' ? r.startLine : null;
    if (line) {
      const lf = linear(frontFlat(line.points, 'line', f.part === 'line')), scr = [];
      for (let i = 0; i < lf.length; i += 2) { Globe.project(lf[i], lf[i + 1], P); if (P[2] > 0.02) scr.push([P[0], P[1]]); }
      if (scr.length >= 2) {
        ctx.globalAlpha = 0.55;
        ctx.lineWidth = 6;
        for (const [side, d] of [[line.left, 5], [line.right, -5]]) { offsetPath(scr, d); ctx.strokeStyle = sideColour(model.tint(side)); ctx.stroke(); }
        ctx.globalAlpha = 1;
        ctx.beginPath();
        scr.forEach((q, i) => (i ? ctx.lineTo(q[0], q[1]) : ctx.moveTo(q[0], q[1])));
        ctx.strokeStyle = '#e8e8e8';
        ctx.lineWidth = 1.5;
        ctx.stroke();
        for (const q of scr) tiles.push([q[0] - 4, q[1] - 4, q[0] + 4, q[1] + 4]);      // (the names below keep off it)
        // (Its hands named off each side: at its middle first, else further along it or further off, where nothing else is drawn; where every
        // place is taken (a front lined with units), at its middle over them, still inside the globe and beside the window.)
        const L3 = layoutNow(), [gw, gh] = Globe.size(), edge = (L3.panel ? L3.panel.left : gw) - 6;
        const along = [0.5, 0.35, 0.65, 0.2, 0.8].map(t => Math.min(scr.length - 1, Math.max(0, Math.round((scr.length - 1) * t))));
        const normal = k => { const a = scr[Math.max(0, k - 1)], b = scr[Math.min(scr.length - 1, k + 1)], n = Math.hypot(b[0] - a[0], b[1] - a[1]) || 1; return [(b[0] - a[0]) / n, (b[1] - a[1]) / n]; };
        for (const [side, s, word] of [[line.left, 1, 'left'], [line.right, -1, 'right']]) {
          const words = `${word} of the line: ${String(model.sideName(side) || side || 'no side').split(/[ /]/)[0]}`, colour = LIGHT[model.tint(side)] || LIGHT[0];
          ctx.font = '12px Roboto, "Segoe UI", Arial, sans-serif';
          const w2 = ctx.measureText(words).width / 2, inside = (x, y) => x - w2 > 4 && x + w2 < edge && y > 14 && y < gh - 14;
          let done = false;
          for (const k of along) {
            const [dx, dy] = normal(k);
            for (const d of [34, 60, 90, 130]) {
              const x = scr[k][0] + dy * d * s, y = scr[k][1] - dx * d * s;
              if (inside(x, y) && label(words, x, y, colour, 12, '#1c2530', true, 'clear')) { done = true; break; }
            }
            if (done) break;
          }
          if (!done) {
            const k = along[0], [dx, dy] = normal(k), x = scr[k][0] + dy * 60 * s, y = scr[k][1] - dx * 60 * s;
            if (inside(x, y)) label(words, x, y, colour, 12, '#1c2530', true, 'keep');
          }
        }
      }
    }
    // ((As the design page draws them) The ports feeding it: a filled square in the colour of each side it feeds, side by side on the port,
    // and its name.)
    for (const { base, sides } of f.ports) {
      Globe.project(base.lat, model.cont(base.lon), P);
      if (!seen()) continue;
      const pw = sides.length * 14, x0 = P[0] - pw / 2, y = P[1];
      sides.forEach((side, i) => {
        ctx.fillStyle = sideColour(model.tint(side));
        ctx.fillRect(x0 + i * 14, y - 7, 14, 14);
        ctx.strokeStyle = '#1c2530';
        ctx.lineWidth = 1;
        ctx.strokeRect(x0 + i * 14 + 0.5, y - 6.5, 13, 13);
      });
      tiles.push([x0 - 1, y - 8, x0 + pw + 1, y + 8]);
      if (!label(base.name, x0 + pw + 5, y + 4, '#e8e8e8', 11, '#1c2530', false, 'clear')) placeName(base.name, P[0], y, pw / 2 + 2, '#e8e8e8');
    }
    // (Its cities, a dot by weight, and "name · weight"; one with no station a handle to drag.)
    const w0 = (vocab.landWarSettings || {}).cityWeight == null ? 1 : vocab.landWarSettings.cityWeight;
    for (const { ref: c, fixed } of f.cities) {
      const at = cityAt(c);
      Globe.project(at[0], at[1], P);
      if (!seen()) continue;
      const weight = typeof c.weight === 'number' ? c.weight : w0, lit = (S.hovered && S.hovered.ref === c) || (m && m.ref === c);
      ctx.fillStyle = '#e8e8e8';
      ctx.strokeStyle = lit ? ORANGE : '#1c2530';
      ctx.lineWidth = lit ? 2 : 1;
      ctx.beginPath();
      ctx.arc(P[0], P[1], 3 + Math.min(4, Math.max(0, weight)) * 0.5, 0, 7);
      ctx.fill();
      ctx.stroke();
      const words = `${c.name || '(no name)'} · ${weight}`;
      hits.push(fixed ? { x: P[0], y: P[1], r: 8, kind: 'frontCityFixed', ref: c, name: words, more: 'A railway station stands on its hex' }
        : { x: P[0], y: P[1], r: 8, kind: 'frontCity', ref: c, name: words, more: 'Drag it to move it, inside the area' });
      tiles.push([P[0] - 6, P[1] - 6, P[0] + 6, P[1] + 6]);
      if (!label(words, P[0] + 9, P[1], '#e8e8e8', 12, '#1c2530', false, 'clear')) placeName(words, P[0], P[1], 8, '#e8e8e8');
    }
    // (The chosen part's points.)
    const pf = frontFlat(partList(r, f.part), f.part, true), n = pf.length / 2;
    const least = f.part === 'line' ? 2 : 3;
    for (let i = 0; i < n; i++) {
      Globe.project(pf[i * 2], pf[i * 2 + 1], P);
      if (!seen()) continue;
      const on = (S.hovered && S.hovered.kind === 'frontPoint' && S.hovered.ref === i) || (m && m.kind === 'frontPoint' && m.ref === i);
      ctx.fillStyle = on ? ORANGE : '#1c2530';
      ctx.strokeStyle = ORANGE;
      ctx.lineWidth = 1.5;
      ctx.fillRect(P[0] - 4, P[1] - 4, 8, 8);
      ctx.strokeRect(P[0] - 4, P[1] - 4, 8, 8);
      const what = f.part === 'line' ? 'start line' : typeof f.part === 'number' ? 'pocket' : 'area';
      hits.push({ x: P[0], y: P[1], r: 7, kind: 'frontPoint', ref: i, name: `${r.name || '(no name)'}: ${what}, point ${i + 1}`, more: n <= least ? `Drag it to move it (it keeps at least ${least} points)` : 'Drag it to move it; Delete takes it out' });
    }
    // (Its name and its points, low on the globe beside the window, as the design page writes it.)
    const L2 = layoutNow(), [w, h] = Globe.size(), right = (L2.panel ? L2.panel.left : w) - 14;
    const words = `${r.name || '(no name)'} · area ${flat.length / 2} point${flat.length / 2 === 1 ? '' : 's'}`;
    ctx.font = '12px Roboto, "Segoe UI", Arial, sans-serif';
    // (Placed as the page's other names are: the first free line from the bottom up, never over another label.)
    const lw = ctx.measureText(words).width;
    for (let k = 0; k < 8; k++) if (label(words, right - lw, h - 22 - k * 16, ORANGE, 12, '#1c2530', false, 'clear')) break;
  }
  // (The mainland places.)
  if (f.places)
    f.places.forEach((p, i) => {
      if (!Array.isArray(p)) return;
      const at = placeAt(p, i);
      Globe.project(at[0], at[1], P);
      if (!seen()) return;
      const lit = f.place === i || (S.hovered && S.hovered.kind === 'mainlandPoint' && S.hovered.ref === i) || (m && m.kind === 'mainlandPoint' && m.ref === i);
      ctx.fillStyle = lit ? ORANGE : '#e8e8e8';
      ctx.strokeStyle = '#1c2530';
      ctx.lineWidth = 1.5;
      ctx.beginPath();
      ctx.arc(P[0], P[1], 5, 0, 7);
      ctx.fill();
      ctx.stroke();
      const words = mainlandName(p);
      hits.push({ x: P[0], y: P[1], r: 8, kind: 'mainlandPoint', ref: i, name: `Mainland place ${words}`, more: 'Drag it to move it; Delete takes it out' });
      if (!label(words, P[0] + 9, P[1], '#e8e8e8', 12, '#1c2530', false, 'clear')) placeName(words, P[0], P[1], 8, '#e8e8e8');
    });
  // (A new area, start line or pocket being clicked follows the pointer from its last point.)
  const d = f.draft;
  if (d && d.points.length) {
    const flat = [];
    for (const q of d.points) flat.push(q[0], model.cont(q[1]));
    ctx.strokeStyle = ORANGE;
    ctx.lineWidth = 1.6;
    ctx.beginPath();
    trace(linear(flat));
    ctx.stroke();
    Globe.project(flat[flat.length - 2], flat[flat.length - 1], P);
    if (S.mouse && P[2] > 0.02) { ctx.setLineDash([5, 4]); ctx.beginPath(); ctx.moveTo(P[0], P[1]); ctx.lineTo(S.mouse.x, S.mouse.y); ctx.stroke(); ctx.setLineDash([]); }
    ctx.fillStyle = ORANGE;
    for (let i = 0; i < flat.length; i += 2) { Globe.project(flat[i], flat[i + 1], P); if (P[2] > 0.02) { ctx.beginPath(); ctx.arc(P[0], P[1], 3, 0, 7); ctx.fill(); } }
  }
}

// ((P2d part 3) The Tables window's places on the globe while it stands away: a country's supply places, or a key city with no station. Squares
// to drag, each named.)
function tablePlace(p, i) { const m = S.moving; return m && m.kind === 'tablePoint' && m.ref === i ? [m.lat, m.lon] : [p.lat, model.cont(p.lon)]; }
function tableHandles(t) {
  const out = [];
  t.points.forEach((p, i) => { const at = tablePlace(p, i); Globe.project(at[0], at[1], P); if (P[2] > 0.05) out.push([P[0], P[1]]); });
  return out;
}
function tablePointsTop(t, hits, seen) {
  t.points.forEach((p, i) => {
    const at = tablePlace(p, i);
    Globe.project(at[0], at[1], P);
    if (!seen()) return;
    const lit = (S.hovered && S.hovered.kind === 'tablePoint' && S.hovered.ref === i) || (S.moving && S.moving.kind === 'tablePoint' && S.moving.ref === i);
    square(P[0], P[1], lit);
    hits.push({ x: P[0], y: P[1], r: 8, kind: 'tablePoint', ref: i, name: p.name, more: p.more });
    if (!label(p.name, P[0] + 10, P[1], '#e8e8e8', 12, '#1c2530', false, 'clear')) placeName(p.name, P[0], P[1], 8, '#e8e8e8');
  });
}

function baseMore(b) {
  return `${kindName(b.kind)} · ${b.nation || ''}${b.depot ? ' · depot' : ''}${b.captured ? ' · taken at the start' : ''}`;
}

// The latitude and longitude figures along the theatre's edge.
function edgeFigures(ppd) {
  const b = model.C.bounds;
  const figure = (lat, lon, outLat, outLon, text) => {
    Globe.project(lat, lon, P);
    Globe.project(lat + outLat, lon + outLon, Q);
    if (P[2] < 0.15) return;
    const dx = Q[0] - P[0], dy = Q[1] - P[1], n = Math.hypot(dx, dy) || 1;
    label(text, P[0] + dx / n * 15, P[1] + dy / n * 12, '#9ea4ab', 11, '#141619', true, 'keep');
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

// The bases a force could be dropped on near a point of the screen, nearest first within reach (all of them, drawn or not).
export function basesNear(x, y, reach, fits) {
  const out = [];
  for (const b of model.C.bases || []) {
    if (fits && !fits(b)) continue;
    Globe.project(b.lat, model.cont(b.lon), P);
    if (P[2] <= 0.02) continue;
    const d = Math.hypot(P[0] - x, P[1] - y);
    if (d < reach) out.push([d, b]);
  }
  return out.sort((a, b) => a[0] - b[0]).map(e => e[1]);
}
