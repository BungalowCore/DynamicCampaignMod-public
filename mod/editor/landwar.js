// The land war worked out from the campaign and the land cells, as the flat editor worked it out (tools/CampaignEditor/editor.js) and
// the game does when the land war opens (LandRail, LandFronts): where a unit or a station stands, the track along the hexes, the front,
// units falling back to it and coming up to man it. Nothing here touches the page; what is costly is kept until what it is worked out
// from changes (the rail and the places for the track).

import { model } from './model.js';
import { land, cellAt } from './maps.js';
import { weightOf } from './rules.js';

const RAD = Math.PI / 180;

// The great-circle distance in nautical miles.
export function nm(lat1, lon1, lat2, lon2) {
  const dLat = (lat2 - lat1) * RAD, dLon = (lon2 - lon1) * RAD;
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(lat1 * RAD) * Math.cos(lat2 * RAD) * Math.sin(dLon / 2) ** 2;
  return 3440.065 * 2 * Math.asin(Math.min(1, Math.sqrt(h)));
}

const rail = () => model.C && model.C.landWar && model.C.landWar.rail;
export const links = () => (rail() && rail().links) || [];
export const nodes = () => (rail() && rail().nodes) || [];
export const crossings = () => (rail() && rail().crossings) || [];
export const node = id => model.index().nodes.get(id);
export const crossingOf = (a, b) => crossings().find(c => (c.a === a && c.b === b) || (c.a === b && c.b === a));
export const linked = (a, b) => links().some(l => l.includes(a) && l.includes(b));
export const centreOf = c => [land.centres[c * 2], land.centres[c * 2 + 1]];
// (A place written into the campaign: a hex centre, to four places, on the theatre's own run of longitude, which is what the game's
// bounds hold: a theatre across the date line counts past 180.)
export const written = c => [Math.round(land.centres[c * 2] * 1e4) / 1e4, Math.round(land.centres[c * 2 + 1] * 1e4) / 1e4];
export const cellOf = (lat, lon) => cellAt(lat, model.cont(lon));

// ---- Caches, each emptied when what it is worked out from changes ----
let loaded = null;                      // the land cells the caches were made on
const near = new Map(), chains = new Map();
let lineKey = null, lines = null, hexKey = null, hexes = null, placesKey = null, placesIndex = null, places = null;

function fresh() {
  if (loaded === land.centres)
    return;
  loaded = land.centres;
  near.clear();
  chains.clear();
  lineKey = hexKey = placesKey = placesIndex = null;
}

// The nearest cell's index within reach (nm), for a place on no cell: kept, since a place rarely moves.
function nearestCell(lat, lon, reach) {
  const key = `${reach}:${lat},${lon}`;
  if (near.has(key)) return near.get(key);
  let best = reach, found = -1;
  const x = model.cont(lon), c = land.centres;
  for (let i = 0; i < land.n; i++) {
    if (Math.abs(c[i * 2] - lat) > reach / 60) continue;
    const d = nm(lat, x, c[i * 2], c[i * 2 + 1]);
    if (d < best) { best = d; found = i; }
  }
  near.set(key, found);
  return found;
}

// ---- Land units on the hexes ----
// As the game's start (LandFronts): a unit stands on the cell under its place, else the nearest within 30 nm.
export function unitCell(d) {
  if (land.none || !d.at) return -1;
  fresh();
  const c = cellOf(d.at[0], d.at[1]);
  return c >= 0 ? c : nearestCell(d.at[0], d.at[1], 30);
}

export function unitPlace(d) {
  const c = unitCell(d);
  return c >= 0 ? centreOf(c) : d.at ? [d.at[0], model.cont(d.at[1])] : null;
}

// The units on each hex, for the counters drawn as one stack and the window's "Also in this hex".
export function stacks() {
  const out = new Map();
  for (const d of model.index().divisions) {
    if (!d.at) continue;
    const c = unitCell(d), key = c >= 0 ? c : `${d.at}`;
    (out.get(key) || out.set(key, []).get(key)).push(d);
  }
  return out;
}

export const placed = () => model.index().divisions.filter(d => d.at);
export const onEnemyLand = d => { const c = unitCell(d); return c >= 0 && land.owner[c] > 0 && land.owner[c] !== model.sideNo(d.side); };

// ---- Rail along the hexes ----
// The places a hex's node stands at: its key cities and its ports (never an airfield: a field is not what a railway serves). The map
// holds the campaign's own objects, so it is made again with every new index (a Quickload or an undo puts new objects in place with
// the same values); placesKey (what the track's drawing depends on) changes only when a place moved.
function hexPlaces() {
  fresh();
  const ix = model.index(), C = model.C;
  if (ix === placesIndex) return places;
  placesIndex = ix;
  placesKey = JSON.stringify([ix.cities.map(k => [k.name, k.lat, k.lon]), (C.bases || []).filter(b => b.kind !== 'AirBase').map(b => [b.id, b.lat, b.lon])]);
  places = new Map();
  const at = c => places.get(c) || places.set(c, { cities: [], ports: [] }).get(c);
  for (const k of ix.cities) { const c = cellOf(k.lat, k.lon); if (c >= 0) at(c).cities.push(k); }
  for (const b of C.bases || []) if (b.kind !== 'AirBase') { const c = cellOf(b.lat, b.lon); if (c >= 0) at(c).ports.push(b); }
  return places;
}

// As LandRail: a node stands on the cell under it, else the nearest within 15 nm.
export function nodeCell(n) {
  if (land.none) return -1;
  fresh();
  const c = cellOf(n.lat, n.lon);
  return c >= 0 ? c : nearestCell(n.lat, n.lon, 15);
}

// The country whose cell a place (a key city) stands in: the cell under it, else the nearest within 15 nm. The game's LandBaker.CellOfPlace
// snaps a place to the nearest land pixel within 3 pixels (LandBaker.cs:459-462, 552-570); the page has cells, not pixels: this is as near as it gets.
export function countryAt(lat, lon) {
  if (land.none) return null;
  const c0 = cellOf(lat, lon), c = c0 >= 0 ? c0 : nearestCell(lat, lon, 15);
  return c >= 0 ? land.countries[land.country[c]] : null;
}
// The station a key city has: the node of its hex whose Key city tick it is (cityOfHex, the panel's cityTag), else none.
export const stationOfCity = k => (k && nodes().find(n => n && !n.bend && cityOfHex(n) === k)) || null;

// A hex holds one node. It stands at the true place: the city of its name, else the hex's key city, else its port, else where it was
// put. A waypoint keeps to the hex's centre.
export function placeInHex(c, n) {
  if (c < 0) return null;
  const p = hexPlaces().get(c);
  if (!p) return null;
  const at = p.cities.find(k => n && k.name === n.name) || p.cities[0] || p.ports.find(b => n && b.id === n.baseId) || p.ports[0];
  return at ? [at.lat, model.cont(at.lon)] : null;
}

export function nodePlace(n) {
  const c = nodeCell(n);
  if (n.bend) return c >= 0 ? centreOf(c) : [n.lat, model.cont(n.lon)];
  return placeInHex(c, n) || [n.lat, model.cont(n.lon)];
}

// LandRail.HexPath's rule, for the page's own drawing (the game works its chains out itself as the land war opens): A* over the cells'
// neighbours, the cost the miles between centres. Null when no land joins the two.
export function trackChain(p, q) {
  if (land.none) return null;
  const from = nodeCell(p), to = nodeCell(q);
  if (from < 0 || to < 0) return null;
  const key = from * 65536 + to;
  if (chains.has(key)) return chains.get(key);
  const C2 = land.centres, nb = land.neighbours;
  const gx = C2[to * 2], gy = C2[to * 2 + 1], best = new Map([[from, 0]]), came = new Map(), open = [[0, from]];
  const push = e => { let i = open.push(e) - 1; while (i) { const up = (i - 1) >> 1; if (open[up][0] <= open[i][0]) break; [open[up], open[i]] = [open[i], open[up]]; i = up; } };
  const pop = () => {
    const top = open[0], last = open.pop();
    if (open.length) {
      open[0] = last;
      for (let i = 0; ;) {
        let m = i; const l = 2 * i + 1, r = l + 1;
        if (l < open.length && open[l][0] < open[m][0]) m = l;
        if (r < open.length && open[r][0] < open[m][0]) m = r;
        if (m === i) break;
        [open[m], open[i]] = [open[i], open[m]]; i = m;
      }
    }
    return top;
  };
  let chain = null;
  while (open.length) {
    const at = pop()[1];
    if (at === to) {
      chain = [to];
      while (chain[chain.length - 1] !== from) chain.push(came.get(chain[chain.length - 1]));
      chain.reverse();
      break;
    }
    for (const next of nb[at]) {
      const cost = best.get(at) + nm(C2[at * 2], C2[at * 2 + 1], C2[next * 2], C2[next * 2 + 1]);
      if (best.has(next) && best.get(next) <= cost) continue;
      best.set(next, cost);
      came.set(next, at);
      push([cost + nm(C2[next * 2], C2[next * 2 + 1], gx, gy), next]);
    }
  }
  chains.set(key, chain);
  return chain;
}

// LandRail.TrackLine: through the hexes' centres, the corners rounded (TRACK_ROUNDING passes of Chaikin), pinned at what stands in a hex.
const TRACK_ROUNDING = 3, TRACK_APPROACH = 4;

function roundPiece(points) {
  let pts = points;
  for (let pass = 0; pass < TRACK_ROUNDING && pts.length > 2; pass++) {
    const next = [pts[0]];
    for (let s = 0; s + 1 < pts.length; s++) {
      const [ax, ay] = pts[s], [bx, by] = pts[s + 1];
      next.push([0.75 * ax + 0.25 * bx, 0.75 * ay + 0.25 * by], [0.25 * ax + 0.75 * bx, 0.25 * ay + 0.75 * by]);
    }
    next.push(pts[pts.length - 1]);
    pts = next;
  }
  return pts;
}

function rounded(chain, startAt, endAt, pinIn) {
  const last = chain.length - 1, pts = chain.map(c => [land.centres[c * 2 + 1], land.centres[c * 2]]);
  // (Every station, city or port on the line is a fixed point. A fixed point stands off its hex's centre: the line would run on to the
  // centre and hook back, so its offset is shared over the hexes either side, and the line comes in straight.)
  const pins = new Map();
  // (A line ending on a waypoint in a city's hex still runs to the city.)
  chain.forEach((c, i) => { const at = pinIn(c) || (i === 0 ? startAt : i === last ? endAt : null); if (at) pins.set(i, [at[1], at[0]]); });
  const shifts = pts.map(() => [0, 0, 0]);
  for (const [i, at] of pins) {
    const dx = at[0] - pts[i][0], dy = at[1] - pts[i][1];
    for (let k = -TRACK_APPROACH + 1; k < TRACK_APPROACH; k++) {
      const s = shifts[i + k];
      if (!s) continue;
      const share = 1 - Math.abs(k) / TRACK_APPROACH;
      s[0] += dx * share; s[1] += dy * share; s[2] += share;
    }
  }
  pts.forEach((p, i) => { if (shifts[i][2]) { p[0] += shifts[i][0] / Math.max(1, shifts[i][2]); p[1] += shifts[i][1] / Math.max(1, shifts[i][2]); } });
  for (const [i, at] of pins) pts[i] = at;
  // (Each stretch between fixed points is rounded alone, so the corners never pull the line off them.)
  const stops = [...pins.keys()].sort((a, b) => a - b), line = [];
  for (let k = 0; k + 1 < stops.length; k++) {
    const piece = roundPiece(pts.slice(stops[k], stops[k + 1] + 1));
    line.push(...(k ? piece.slice(1) : piece));
  }
  return line.map(([x, y]) => [y, x]);
}

// Whether a line turns hard at a station: then it stops there instead of looping past it.
function sharpAt(from, at, to) {
  const place = nodePlace(node(at)), pointOn = (a, b, n) => { const chain = trackChain(node(a), node(b)); return centreOf(chain[Math.min(n, chain.length - 1)]); };
  const angle = v => Math.atan2(v[0] - place[0], (v[1] - place[1]) * Math.cos(place[0] * RAD));
  const between = n => { const a = angle(pointOn(at, from, n)), b = angle(pointOn(at, to, n)); return Math.abs(Math.atan2(Math.sin(a - b), Math.cos(a - b))) / RAD; };
  // (Over four hexes for the line's lie, over one for a spike right at the station.)
  return between(4) < 130 || between(1) < 70;
}

// What the track's drawing depends on: the rail itself and what a node stands at.
const railKey = () => JSON.stringify([links(), nodes().map(n => [n.id, n.lat, n.lon, n.bend ? 1 : 0, n.name, n.baseId]), crossings(), placesKey]);

// LandRail.DrawnLines: links joined through their bends into one line and rounded as one, so a drawn line has no corner at each click;
// segments are the stretches between stations, what Lift track takes, each with its slice of the line; a link with no land route is
// drawn dashed end to end (blocked).
export function drawnLines() {
  if (land.none || !rail()) return { lines: [], blocked: [], segments: [] };
  hexPlaces();
  const key = railKey();
  if (key === lineKey) return lines;
  const stationAt = new Map();
  for (const n of nodes()) if (!n.bend) { const c = nodeCell(n); if (c >= 0 && !stationAt.has(c)) stationAt.set(c, n); }
  const pinIn = c => { const s = stationAt.get(c); return s ? nodePlace(s) : placeInHex(c); };
  const next = new Map(), used = new Set(), blocked = [], out = [];
  const pairKey = (a, b) => (a < b ? `${a}|${b}` : `${b}|${a}`);
  for (const [a, b] of links()) {
    if (!node(a) || !node(b)) continue;
    if (trackChain(node(a), node(b))) { (next.get(a) || next.set(a, []).get(a)).push(b); (next.get(b) || next.set(b, []).get(b)).push(a); }
    else blocked.push([node(a), node(b)]);
  }
  const crossesAt = new Set(crossings().flatMap(c => [c.a, c.b]));
  const passes = id => next.get(id).length === 2 && !crossesAt.has(id);
  const walk = (from, to) => {
    const chain = [], pairs = [];
    for (let at = from, on = to; ;) {
      used.add(pairKey(at, on));
      pairs.push([at, on]);
      const part = trackChain(node(at), node(on));
      chain.push(...(chain.length ? part.slice(1) : part));
      if (!passes(on)) break;
      const after = next.get(on).find(id => !used.has(pairKey(on, id)));
      if (after === undefined || (!node(on).bend && sharpAt(at, on, after))) break;
      at = on; on = after;
    }
    out.push({ points: rounded(chain, nodePlace(node(from)), nodePlace(node(pairs[pairs.length - 1][1])), pinIn), pairs });
  };
  for (const id of next.keys()) if (!passes(id)) for (const to of next.get(id)) if (!used.has(pairKey(id, to))) walk(id, to);
  for (const id of next.keys()) for (const to of next.get(id)) if (!used.has(pairKey(id, to))) walk(id, to);
  const segments = blocked.map(([p, q]) => ({ pairs: [[p.id, q.id]], points: [nodePlace(p), nodePlace(q)], blocked: true }));
  for (const line of out) {
    let part = [], from = 0;
    const close = end => {
      const at = end ? nodePlace(node(end)) : null;
      let to = at ? line.points.findIndex((p, i) => i >= from && Math.abs(p[0] - at[0]) < 1e-6 && Math.abs(p[1] - at[1]) < 1e-6) : -1;
      if (to < 0) to = line.points.length - 1;
      segments.push({ pairs: part, points: line.points.slice(from, to + 1) });
      part = [];
      from = to;
    };
    for (const pair of line.pairs) {
      part.push(pair);
      if (!(node(pair[1]) || {}).bend) close(pair[1]);
    }
    if (part.length) close(null);
  }
  // (Each also as one flat run of lat, lon, the way the drawing takes it, made once here and not on every redraw.)
  const flat = points => { const f = new Float64Array(points.length * 2); points.forEach((p, i) => { f[i * 2] = p[0]; f[i * 2 + 1] = p[1]; }); return f; };
  for (const x of out) x.flat = flat(x.points);
  for (const x of segments) { x.flat = flat(x.points); x.screen = new Float32Array(x.points.length * 2); }
  lineKey = key;
  return lines = { lines: out, blocked, segments };
}

// Every hex a track runs through: whatever stands on one is a station, the track's ends or not.
export function railHexes() {
  if (land.none) return new Set();
  hexPlaces();
  const key = JSON.stringify([links(), nodes().map(n => [n.id, n.lat, n.lon])]);
  if (key === hexKey) return hexes;
  hexKey = key;
  hexes = new Set();
  for (const [a, b] of links()) if (node(a) && node(b)) for (const c of trackChain(node(a), node(b)) || []) hexes.add(c);
  return hexes;
}

// A node's tags as shown: city, port, and "station" when a track reaches it. The flat page kept the tags on the node; the game reads
// what they stand for from its own data, so the page does too: "city" is a key city on the node's hex (what the game's land war
// holds and takes), "port" the game's own kind "port" or a port standing on its hex. Its other kinds (junction, depot: strike targets)
// are kept as they are.
export const portOnHex = n => !n.bend && !!(hexPlaces().get(nodeCell(n)) || { ports: [] }).ports.length;
export const cityOnHex = n => !n.bend && !!(hexPlaces().get(nodeCell(n)) || { cities: [] }).cities.length;
export const hexPortIn = c => c >= 0 && !!(hexPlaces().get(c) || { ports: [] }).ports.length;
export const cityOfHex = n => (hexPlaces().get(nodeCell(n)) || { cities: [] }).cities[0] || null;
export const onTrack = n => links().some(l => l.includes(n.id)) || railHexes().has(nodeCell(n)) || crossings().some(c => c.a === n.id || c.b === n.id);
export function tagsOf(n) {
  const out = [];
  if (cityOnHex(n)) out.push('city');
  if (!n.bend && (n.kind === 'port' || portOnHex(n))) out.push('port');
  return onTrack(n) ? out.concat('station') : out;
}

// Key cities and ports with no node on their hex yet: listed with the nodes, so everything is in one place.
export function unlinkedPlaces() {
  if (land.none) return [];
  const taken = new Set(nodes().filter(n => !n.bend).map(nodeCell)), out = new Map(), track = railHexes();
  const place = (name, lat, lon, tag) => {
    const c = cellOf(lat, lon);
    if (c < 0 || taken.has(c)) return;
    const p = out.get(c) || { name, lat, lon: model.cont(lon), tags: [], cell: c };
    if (!p.tags.includes(tag)) p.tags.push(tag);
    if (track.has(c) && !p.tags.includes('station')) p.tags.push('station');
    out.set(c, p);
  };
  for (const k of model.index().cities) place(k.name, k.lat, k.lon, 'city');
  for (const b of model.C.bases || []) if (b.kind !== 'AirBase') place(b.name, b.lat, b.lon, 'port');
  return [...out.values()];
}

export const linksWithNoRoute = () => land.none ? [] : links().filter(([a, b]) => node(a) && node(b) && !trackChain(node(a), node(b)));

// ---- The front ----
// (Sides here are side numbers, 1 or 2, as land.owner holds them.)
export const isFront = (c, side) => land.owner[c] === side && land.neighbours[c].some(n => land.owner[n] && land.owner[n] !== side);

// How many hexes each of a side's cells is behind its front, over its own land; -1 on land with no front.
export function behindFront(side) {
  const depth = new Int32Array(land.n).fill(-1), queue = new Int32Array(land.n);
  let tail = 0;
  for (let i = 0; i < land.n; i++) if (isFront(i, side)) { depth[i] = 0; queue[tail++] = i; }
  for (let q = 0; q < tail; q++) for (const n of land.neighbours[queue[q]]) if (land.owner[n] === side && depth[n] < 0) { depth[n] = depth[queue[q]] + 1; queue[tail++] = n; }
  return depth;
}

// The nearest hex to a unit's that fits, through its side's land (or any land, when it stands on the enemy's), within reach hexes.
export function nearestHex(start, side, fits, any, reach = Infinity) {
  const hops = new Map([[start, 0]]), queue = [start];
  for (let q = 0; q < queue.length && q < 8000; q++) {
    const at = queue[q];
    if (fits(at)) return at;
    if (hops.get(at) >= reach) continue;
    for (const n of land.neighbours[at]) if (!hops.has(n) && (any || land.owner[n] === side)) { hops.set(n, hops.get(at) + 1); queue.push(n); }
  }
  return -1;
}

// What a side should guard, most important first, from what the game has: its rail hubs (a station of the kind junction or depot, the
// game's strike targets and the hubs its land war moves divisions by, LandRail.IsTarget, LandBattle.Transfers), capitals and key bases
// (KeyCityDefinition.Tier, BaseDefinition.Weight), ports, airfields and major cities, other cities.
export function garrisonPlaces(side) {
  const out = [], put = (lat, lon, rank) => { const c = cellOf(lat, lon); if (c >= 0 && land.owner[c] === side) out.push({ c, rank }); };
  for (const n of nodes()) if (!n.bend && (n.kind === 'junction' || n.kind === 'depot')) { const c = nodeCell(n); if (c >= 0 && land.owner[c] === side) out.push({ c, rank: 0 }); }
  for (const k of model.index().cities) put(k.lat, k.lon, k.tier === 'capital' || k.weight >= 4 ? 1 : k.tier === 'major' || k.weight >= 2 ? 3 : 4);
  for (const b of model.C.bases || []) put(b.lat, b.lon, weightOf(b) === 'key' ? 1 : b.kind === 'AirBase' ? 3 : 2);
  const seen = new Set();
  return out.sort((a, b) => a.rank - b.rank).filter(p => !seen.has(p.c) && seen.add(p.c));
}

const UNIT_REACH = 20, FILL_REACH = 12;

export const unitsOnFront = () => new Set(placed().filter(d => { const c = unitCell(d); return c >= 0 && isFront(c, model.sideNo(d.side)); }));

// After the land changed hands: a unit on ground just lost, or one that held the front and no longer does, goes to the nearest free hex
// of its side's front within UNIT_REACH hexes. One overrun with no front in reach falls back to the nearest ground its side holds; a
// garrison left behind by the front stays on guard; a unit on enemy ground the stroke never touched is the designer's business.
// wasFront: the units on the front before; changed: the hexes that changed hands. Moves the units and returns [unit, at before].
export function followFront(wasFront, changed) {
  const before = [], all = placed(), taken = new Set(all.map(unitCell)), guards = new Map();
  const guarded = side => { if (!guards.has(side)) guards.set(side, new Set(garrisonPlaces(side).map(p => p.c))); return guards.get(side); };
  for (const d of all) {
    const c = unitCell(d), side = model.sideNo(d.side);
    if (c < 0 || !side) continue;
    const lost = land.owner[c] !== side && changed.has(c);
    if (!lost && !(wasFront.has(d) && land.owner[c] === side && !isFront(c, side) && !guarded(side).has(c))) continue;
    let to = nearestHex(c, side, n => isFront(n, side) && !taken.has(n), lost, UNIT_REACH);
    if (to < 0 && lost) to = nearestHex(c, side, n => land.owner[n] === side && !taken.has(n), true);
    if (to < 0) continue;
    taken.delete(c);
    taken.add(to);
    before.push([d, d.at]);
    d.at = written(to);
  }
  return before;
}

// After the front moved: the units behind it come up to man the new line, for both sides. Each empty stretch of front near changed
// (hex indices; every front when left out) takes the nearest unit within FILL_REACH hexes, every other hex; a unit on a rail hub, port,
// airfield or key city (garrisonPlaces) stays on guard. Moves the units and returns [unit, at before].
export function fillFront(changed) {
  const moved = [], nearby = changed ? new Set() : null;
  if (changed) {
    let ring = [...changed];
    for (let step = 0; step < 4; step++) {
      const next = [];
      for (const c of ring) for (const n of land.neighbours[c]) if (!nearby.has(n)) { nearby.add(n); next.push(n); }
      ring = next;
    }
    for (const c of changed) nearby.add(c);
  }
  for (const side of [1, 2]) {
    const depth = behindFront(side), guarded = new Set(garrisonPlaces(side).map(p => p.c));
    // (Each hex's units, all of them: a stack gives up one, and a garrison keeps one on guard.)
    const byHex = new Map();
    for (const d of placed()) if (model.sideNo(d.side) === side) { const c = unitCell(d); if (!byHex.has(c)) byHex.set(c, []); byHex.get(c).push(d); }
    const line = [];
    for (let i = 0; i < land.n; i++) if (depth[i] === 0 && (!nearby || nearby.has(i))) line.push(i);
    for (const hex of line) {
      if (byHex.has(hex) || land.neighbours[hex].some(n => depth[n] === 0 && byHex.has(n))) continue;
      const hops = new Map([[hex, 0]]), queue = [hex];
      for (let q = 0; q < queue.length; q++) {
        const c = queue[q], units = byHex.get(c);
        if (units && depth[c] > 0 && (!guarded.has(c) || units.length > 1)) {
          const d = units.pop();
          moved.push([d, d.at]);
          d.at = written(hex);
          if (!units.length) byHex.delete(c);
          byHex.set(hex, [d]);
          break;
        }
        if (hops.get(c) >= FILL_REACH) continue;
        for (const n of land.neighbours[c]) if (land.owner[n] === side && !hops.has(n)) { hops.set(n, hops.get(c) + 1); queue.push(n); }
      }
    }
  }
  return moved;
}
