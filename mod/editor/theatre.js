// Drawing a theatre on the globe: a rectangle of latitude and longitude, dragged out from one corner or reshaped one edge at a time,
// snapped to half degrees. The Setup window draws the open campaign's own bounds (each drag one undo step, refused as the game would
// refuse the bounds); a new campaign draws its draft. While drawing, the left button draws and the right one still turns the globe.
//
// S.theatreDraw: { for: 'setup' | 'new', box: { latMin, latMax, lonMin, lonMax } or null, drag: null | { edge: 'new' | 'n' | 's' | 'w'
// | 'e', from: { lat, lon }, was }, hover: edge under the pointer, done(box) -> refusal text or null (a box let go of) }

import { Globe } from './globe.js';
import { S } from './state.js';
import { snapHalf, THEATRE_LEAST } from './rules.js';

const P = [0, 0, 0], RAD = Math.PI / 180, KM = 111.2, REACH = 9;

// Starts drawing. box: the rectangle there is now (null: none yet); done(box) takes a box when the button comes up.
export function startDrawing(kind, box, done) {
  S.theatreDraw = { for: kind, box: box ? { ...box } : null, drag: null, hover: null, done };
  S.redraw();
}
export function stopDrawing() {
  S.theatreDraw = null;
  S.redraw();
}
export const drawing = () => !!S.theatreDraw;
export const dragging = () => !!(S.theatreDraw && S.theatreDraw.drag);

// A longitude near another one (a drag never jumps a whole turn at the date line).
const near = (lon, to) => to + ((((lon - to + 180) % 360) + 360) % 360) - 180;

// The edge of the box near a point of the screen, or null.
function edgeAt(box, x, y) {
  if (!box) return null;
  let best = null, bestD = REACH;
  const edges = { n: [[box.latMax, box.lonMin], [box.latMax, box.lonMax]], s: [[box.latMin, box.lonMin], [box.latMin, box.lonMax]],
                  w: [[box.latMin, box.lonMin], [box.latMax, box.lonMin]], e: [[box.latMin, box.lonMax], [box.latMax, box.lonMax]] };
  for (const [edge, [a, b]] of Object.entries(edges)) {
    const steps = Math.max(2, Math.ceil(Math.max(Math.abs(b[0] - a[0]), Math.abs(b[1] - a[1]))));
    let px = null, py = null;
    for (let i = 0; i <= steps; i++) {
      Globe.project(a[0] + (b[0] - a[0]) * i / steps, a[1] + (b[1] - a[1]) * i / steps, P);
      if (P[2] <= 0.02) { px = null; continue; }
      if (px != null) {
        const dx = P[0] - px, dy = P[1] - py, len = dx * dx + dy * dy, k = len ? Math.max(0, Math.min(1, ((x - px) * dx + (y - py) * dy) / len)) : 0;
        const d = Math.hypot(x - (px + k * dx), y - (py + k * dy));
        if (d < bestD) { bestD = d; best = edge; }
      }
      px = P[0]; py = P[1];
    }
  }
  return best;
}

// The box a drag makes, from where it started to the pointer now: whole half degrees, the poles the limit, the longitudes on the
// run of the box (or of the drag's start) so that one across the date line stays whole.
function boxNow(d, g) {
  const t = S.theatreDraw, lat = Math.max(-90, Math.min(90, snapHalf(g.lat)));
  if (d.edge === 'new') {
    const lon = snapHalf(near(g.lon, d.from.lon)), from = { lat: Math.max(-90, Math.min(90, snapHalf(d.from.lat))), lon: snapHalf(d.from.lon) };
    return { latMin: Math.min(from.lat, lat), latMax: Math.max(from.lat, lat), lonMin: Math.min(from.lon, lon), lonMax: Math.max(from.lon, lon) };
  }
  const b = { ...d.was };
  if (d.edge === 'n') b.latMax = lat;
  if (d.edge === 's') b.latMin = lat;
  if (d.edge === 'w') b.lonMin = snapHalf(near(g.lon, b.lonMin));
  if (d.edge === 'e') b.lonMax = snapHalf(near(g.lon, b.lonMax));
  // (An edge dragged past the one across from it swaps with it: the box stays a box.)
  if (b.latMin > b.latMax) [b.latMin, b.latMax] = [b.latMax, b.latMin];
  if (b.lonMin > b.lonMax) [b.lonMin, b.lonMax] = [b.lonMax, b.lonMin];
  return t ? b : null;
}

// The left button down on the globe: an edge to drag, or a new box from here.
export function theatreDown(g) {
  const t = S.theatreDraw;
  if (!t || !g) return false;
  const edge = edgeAt(t.box, g.x, g.y);
  t.drag = edge ? { edge, from: { lat: g.lat, lon: g.lon }, was: { ...t.box } } : { edge: 'new', from: { lat: g.lat, lon: g.lon }, was: t.box ? { ...t.box } : null };
  if (!edge) t.box = boxNow(t.drag, g);
  S.say(sizeText(t.box));
  S.redraw();
  return true;
}

export function theatreMove(g) {
  const t = S.theatreDraw;
  if (!t || !t.drag || !g) return;
  t.box = boxNow(t.drag, g);
  S.say(sizeText(t.box));
  S.redraw();
}

// The button up: the box goes to whoever drew it; one it refuses springs back.
export function theatreUp() {
  const t = S.theatreDraw;
  if (!t || !t.drag) return;
  const was = t.drag.was, box = t.box;
  t.drag = null;
  const no = box.latMax - box.latMin < THEATRE_LEAST || box.lonMax - box.lonMin < THEATRE_LEAST
    ? `The theatre is at least ${THEATRE_LEAST} degrees each way: drag a larger one.` : t.done(box);
  if (no) {
    if (S.theatreDraw === t) t.box = was;
    S.say(no, true);
  } else S.say(sizeText(box));
  S.redraw();
}

// The edge under the pointer, for its cursor; true when it changed.
export function theatreHover(g) {
  const t = S.theatreDraw;
  if (!t) return false;
  const edge = g ? edgeAt(t.box, g.x, g.y) : null;
  if (edge === t.hover) return false;
  t.hover = edge;
  return true;
}
export const cursorFor = edge => edge === 'n' || edge === 's' ? 'ns-resize' : edge === 'w' || edge === 'e' ? 'ew-resize' : 'crosshair';

// "20° by 12.5°, about 1,400 by 1,390 km" (across at its middle latitude).
export function sizeText(b) {
  if (!b) return 'Drag a rectangle on the globe with the left button; the right button turns the globe.';
  const w = b.lonMax - b.lonMin, h = b.latMax - b.latMin, across = w * KM * Math.cos((b.latMin + b.latMax) / 2 * RAD), down = h * KM;
  const km = v => Math.round(v / 10) * 10;
  return `${w}° by ${h}° · about ${km(across).toLocaleString('en-GB')} by ${km(down).toLocaleString('en-GB')} km`;
}

// The edges as the game counts them: north and south, west and east (a longitude past 180 named from the west: 190 is 170°W).
export function edgesText(b) {
  const lat = v => `${Math.abs(v)}°${v < 0 ? 'S' : v > 0 ? 'N' : ''}`;
  const lon = v => { const l = ((v + 540) % 360) - 180; return Math.abs(l) === 180 ? '180°' : `${Math.abs(l)}°${l < 0 ? 'W' : l > 0 ? 'E' : ''}`; };
  return `${lat(b.latMax)} to ${lat(b.latMin)} · ${lon(b.lonMin)} to ${lon(b.lonMax)}`;
}

// The box drawn over the globe (draw.js calls this last): its outline along the parallels and meridians, the edge under the pointer
// lit, its size at its middle. (`still`: a box drawn and done, shown when no drawing is under way (the new
// campaign's theatre on the start screen).)
export function drawTheatre(ctx, still) {
  const t = S.theatreDraw && S.theatreDraw.box ? S.theatreDraw : still ? { box: still } : null;
  if (!t) return;
  const b = t.box, ring = [];
  const along = (a, c) => { const n = Math.max(2, Math.ceil(Math.max(Math.abs(c[0] - a[0]), Math.abs(c[1] - a[1])))); for (let i = 0; i < n; i++) ring.push([a[0] + (c[0] - a[0]) * i / n, a[1] + (c[1] - a[1]) * i / n]); };
  along([b.latMax, b.lonMin], [b.latMax, b.lonMax]);
  along([b.latMax, b.lonMax], [b.latMin, b.lonMax]);
  along([b.latMin, b.lonMax], [b.latMin, b.lonMin]);
  along([b.latMin, b.lonMin], [b.latMax, b.lonMin]);
  ctx.save();
  ctx.beginPath();
  let pen = false, seen = 0;
  for (const [lat, lon] of ring.concat([ring[0]])) {
    Globe.project(lat, lon, P);
    if (P[2] <= 0.02) { pen = false; continue; }
    seen++;
    if (pen) ctx.lineTo(P[0], P[1]); else ctx.moveTo(P[0], P[1]);
    pen = true;
  }
  if (seen === ring.length + 1) { ctx.fillStyle = 'rgba(224,169,59,.10)'; ctx.fill(); }
  ctx.strokeStyle = '#e0a93b';
  ctx.lineWidth = 2;
  ctx.stroke();
  const lit = t.drag ? (t.drag.edge === 'new' ? null : t.drag.edge) : t.hover;
  if (lit) {
    const ends = { n: [[b.latMax, b.lonMin], [b.latMax, b.lonMax]], s: [[b.latMin, b.lonMin], [b.latMin, b.lonMax]], w: [[b.latMin, b.lonMin], [b.latMax, b.lonMin]], e: [[b.latMin, b.lonMax], [b.latMax, b.lonMax]] }[lit];
    ctx.beginPath();
    pen = false;
    const n = Math.max(2, Math.ceil(Math.max(Math.abs(ends[1][0] - ends[0][0]), Math.abs(ends[1][1] - ends[0][1]))));
    for (let i = 0; i <= n; i++) {
      Globe.project(ends[0][0] + (ends[1][0] - ends[0][0]) * i / n, ends[0][1] + (ends[1][1] - ends[0][1]) * i / n, P);
      if (P[2] <= 0.02) { pen = false; continue; }
      if (pen) ctx.lineTo(P[0], P[1]); else ctx.moveTo(P[0], P[1]);
      pen = true;
    }
    ctx.strokeStyle = '#f5c56a';
    ctx.lineWidth = 4;
    ctx.stroke();
  }
  Globe.project((b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2, P);
  if (P[2] > 0.05) {
    const text = sizeText(b);
    ctx.font = '12px Roboto, "Segoe UI", sans-serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.lineWidth = 3;
    ctx.strokeStyle = 'rgba(20,22,25,.85)';
    ctx.strokeText(text, P[0], P[1]);
    ctx.fillStyle = '#f5c56a';
    ctx.fillText(text, P[0], P[1]);
  }
  ctx.restore();
}
