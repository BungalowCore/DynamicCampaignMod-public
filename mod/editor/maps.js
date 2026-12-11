// The host's baked maps as the page reads them: the land cells (who holds what at the start, the front) and the sea sectors, each a
// window of pixels on the heightmap's own grid, and the heightmap itself for what is land. The globe's shader reads the land window
// the same way (globe.js); these are the page's own lookups, for the status bar and the tools.

import { bytesOf } from './api.js';
import { model } from './model.js';
import { Globe } from './globe.js';

const LAND_DEG = 0.05, SEA_DEG = 0.1, RAD = Math.PI / 180;

// The land: cells by index (ids, centres, neighbours, country), who holds each at the start without the painted cells (base) and with
// them (owner), and the picture of the cells.
// stamp counts changes of owner, so what is worked out from who holds the land (landwar.js) knows when to work it out again.
export const land = {
  stamp: 0, none: true, stale: false, n: 0, ids: [], byId: new Map(), countries: [], country: [], centres: null, neighbours: [], coast: [], q: [], r: [],
  base: new Uint8Array(0), owner: new Uint8Array(0), borders: [], win: null, index: null, origin: null,
};
// The sea: the sectors (id, name, a place for the name), their outlines, and the picture saying which sector each pixel is in.
export const sea = { none: true, stale: false, sectors: [], byId: new Map(), lines: [], win: null, index: null };
let heights = null;

// A window's first column, moved by whole turns to the theatre's own longitudes: the host's may count from either side of 180.
function columnOnTheatre(col0, deg) {
  const turn = Math.round(360 / deg), west = -180 + col0 * deg, b = model.C.bounds;
  return col0 + Math.round((b.lonMin - west) / 360) * turn;
}

export function setLand(answer) {
  const C = model.C;
  land.stamp++;
  if (!answer || answer.none) {
    Object.assign(land, { none: true, stale: false, n: 0, ids: [], byId: new Map(), countries: [], country: [], centres: null, neighbours: [], coast: [], q: [], r: [],
                          base: new Uint8Array(0), owner: new Uint8Array(0), borders: [], win: null, index: null, origin: null });
    Globe.setTheatre(C.bounds, null);
    return;
  }
  const cells = answer.cells, n = cells.ids.length, w = answer.window;
  const bytes = bytesOf(answer.raster);
  if (bytes.length < w.rows * w.cols * 2)
    throw new Error('The land map the host sent is shorter than its size says.');
  const index = new Uint16Array(bytes.buffer, 0, w.rows * w.cols);        // (little-endian, as every browser's machine is)
  const centres = new Float64Array(n * 2);
  for (let i = 0; i < n; i++) {
    centres[i * 2] = cells.centres[i * 2];
    centres[i * 2 + 1] = model.cont(cells.centres[i * 2 + 1]);
  }
  const base = new Uint8Array(n);
  for (let i = 0; i < n; i++)
    base[i] = model.sideNo(cells.owner[i] || '');
  Object.assign(land, {
    none: false, stale: !!answer.stale, n, ids: cells.ids, byId: new Map(cells.ids.map((id, i) => [id, i])), countries: answer.countries || [],
    country: cells.country, centres, neighbours: cells.neighbours || [], coast: cells.coast || [], q: cells.q, r: cells.r,
    base, owner: base.slice(), borders: answer.borders || [], index, origin: answer.origin,
    win: { row0: w.row0, col0: columnOnTheatre(w.col0, LAND_DEG), rows: w.rows, cols: w.cols },
  });
  const painted = (C.landWar && C.landWar.startCells) || {};
  for (const [id, side] of Object.entries(painted)) {
    const i = land.byId.get(id);
    if (i !== undefined && model.sideNo(side))
      land.owner[i] = model.sideNo(side);
  }
  Globe.setTheatre(C.bounds, { rows: w.rows, cols: w.cols, row0: land.win.row0, col0: land.win.col0, index, origin: answer.origin });
  Globe.setOwners(land.owner, null);
}

// ---- landWar.startCells as data the campaign already holds ----
// ((Campaign editor 1.1, P1) Since 1.0.x the shipped campaigns carry painted hexes of their own (Pacific's hundreds). They are the
// campaign's start like any other key: "As at the start" gives a hex back the value the file had (not none), a side's brush keeps a
// hex the file gives that side, and an undo puts startCells back exactly, its keys in their order (CampaignDefinition reads it as a
// dictionary, but the file and the page's undo must not change under a stroke and its taking back).)
let cellsAtLoad = {}, cellsKeyAtLoad = false;
model.on(e => {
  if (e.kind !== 'load') return;
  const war = (model.C && model.C.landWar) || {};
  cellsKeyAtLoad = 'startCells' in war;
  cellsAtLoad = { ...(war.startCells || {}) };
});
// What the file had for a hex when the campaign was opened (undefined: nothing).
export const loadedCell = id => cellsAtLoad[id];
// The value a hex takes under a brush: side 0 is the campaign's own start (the file's value), a side the file gives it already keeps
// the file's word, else none where the bake gives it that side anyway (a hex painted to the side it has without is taken out), else
// the side's id.
export function cellWanted(i, side, sideId) {
  const was = cellsAtLoad[land.ids[i]];
  if (side === 0 || was === sideId) return was;
  return land.base[i] === side ? undefined : sideId;
}
// Who holds a hex with that value in startCells.
export const ownerWith = (i, v) => v !== undefined && model.sideNo(v) ? model.sideNo(v) : land.base[i];

// startCells as it is now, to be put back exactly: whether landWar has the key, where among its keys, its entries in their order.
export function cellsNow() {
  const war = model.C.landWar;
  return { had: 'startCells' in war, at: Object.keys(war).indexOf('startCells'), cells: { ...(war.startCells || {}) } };
}
export function cellsPut(snap) {
  const war = model.C.landWar;
  if (!snap.had) { delete war.startCells; return; }
  if (war.startCells) {
    for (const k of Object.keys(war.startCells)) delete war.startCells[k];
    Object.assign(war.startCells, snap.cells);
    return;
  }
  const after = Object.keys(war).slice(Math.max(0, snap.at)).map(k => [k, war[k]]);
  for (const [k] of after) delete war[k];
  war.startCells = { ...snap.cells };
  for (const [k, v] of after) war[k] = v;
}
// After a change: the file's own hexes first, in the file's order, then the new ones in the order they came; an emptied startCells the
// file never had goes, so painting back to the start leaves the campaign as it was and the save writes no key nobody made.
export function cellsTidy() {
  const war = model.C.landWar, now = war.startCells;
  if (!now) return;
  const entries = Object.entries(now);
  if (!entries.length && !cellsKeyAtLoad) { delete war.startCells; return; }
  const values = new Map(entries), first = Object.keys(cellsAtLoad).filter(k => values.has(k)), rest = entries.filter(([k]) => !(k in cellsAtLoad));
  for (const k of Object.keys(now)) delete now[k];
  for (const k of first) now[k] = values.get(k);
  for (const [k, v] of rest) now[k] = v;
}

// After landWar.startCells changed for these cell ids: their owners again, and the front's field round them.
export function ownersChanged(ids) {
  if (land.none || !ids.length)
    return;
  land.stamp++;
  const painted = (model.C.landWar && model.C.landWar.startCells) || {}, changed = [];
  for (const id of ids) {
    const i = land.byId.get(id);
    if (i === undefined)
      continue;
    land.owner[i] = painted[id] && model.sideNo(painted[id]) ? model.sideNo(painted[id]) : land.base[i];
    changed.push(i);
  }
  if (changed.length)
    Globe.setOwners(land.owner, boxOf(changed));
}

// The land pixels round some cells (a cell is a hex 25 km across: 0.3° holds it).
export function boxOf(cells) {
  let latMin = 90, latMax = -90, lonMin = 1e9, lonMax = -1e9;
  for (const i of cells) {
    const lat = land.centres[i * 2], lon = land.centres[i * 2 + 1];
    if (lat < latMin) latMin = lat;
    if (lat > latMax) latMax = lat;
    if (lon < lonMin) lonMin = lon;
    if (lon > lonMax) lonMax = lon;
  }
  return boxAround(latMin, latMax, lonMin, lonMax, 0.3);
}

export function boxAround(latMin, latMax, lonMin, lonMax, margin) {
  const w = land.win, top = Math.min(89.9, latMax + margin), bottom = Math.max(-89.9, latMin - margin);
  const widen = margin / Math.max(0.05, Math.cos(Math.max(Math.abs(top), Math.abs(bottom)) * RAD));
  return {
    x0: Math.floor((lonMin - widen + 180) / LAND_DEG) - w.col0, x1: Math.ceil((lonMax + widen + 180) / LAND_DEG) - w.col0,
    y0: Math.floor((90 - top) / LAND_DEG) - w.row0, y1: Math.ceil((90 - bottom) / LAND_DEG) - w.row0,
  };
}

// The cell under a place (longitude on the theatre's run), -1 off the land.
export function cellAt(lat, lon) {
  const w = land.win;
  if (!w)
    return -1;
  const x = Math.floor((lon + 180) / LAND_DEG) - w.col0, y = Math.floor((90 - lat) / LAND_DEG) - w.row0;
  if (x < 0 || y < 0 || x >= w.cols || y >= w.rows)
    return -1;
  return land.index[y * w.cols + x] - 1;
}

// Who holds the ground under a place: a side number, 0 nobody's, -1 no land cell.
export function ownerAt(lat, lon) {
  const c = cellAt(lat, lon);
  return c < 0 ? -1 : land.owner[c];
}

export function setSectors(answer) {
  if (!answer || answer.none) {
    Object.assign(sea, { none: true, stale: false, sectors: [], byId: new Map(), lines: [], win: null, index: null });
    return;
  }
  const w = answer.window, bytes = bytesOf(answer.raster);
  if (bytes.length < w.rows * w.cols)
    throw new Error('The sea sectors the host sent are shorter than their size says.');
  Object.assign(sea, {
    none: false, stale: !!answer.stale, sectors: answer.sectors || [], byId: new Map((answer.sectors || []).map(s => [s.id, s])), lines: answer.lines || [],
    index: bytes, win: { row0: w.row0, col0: columnOnTheatre(w.col0, SEA_DEG), rows: w.rows, cols: w.cols },
  });
}

// The sea sector under a place, or null. Land belongs to its nearest sea's sector in the bake (a base's fleet is found that way);
// seaOnly leaves the land out (the status bar).
export function sectorAt(lat, lon, seaOnly) {
  const w = sea.win;
  if (!w)
    return null;
  const x = Math.floor((lon + 180) / SEA_DEG) - w.col0, y = Math.floor((90 - lat) / SEA_DEG) - w.row0;
  if (x < 0 || y < 0 || x >= w.cols || y >= w.rows)
    return null;
  const raw = sea.index[y * w.cols + x], v = raw & 0x7f;
  if (seaOnly && !(raw & 0x80))
    return null;
  return v > 0 ? sea.sectors[v - 1] || null : null;
}

export function setHeights(h) { heights = h; }

// Land, by the game's own heightmap (above sea level). Without it, nothing is land: the host's check still knows better.
export function isLand(lat, lon) {
  if (!heights)
    return false;
  const y = Math.min(3599, Math.max(0, Math.floor((90 - lat) / LAND_DEG)));
  const x = ((Math.floor((lon + 180) / LAND_DEG) % 7200) + 7200) % 7200;
  return heights[y * 7200 + x] > 0;
}

// ((P2c part 2) Open water as the game tests it (NavGrid.IsOpenWater): the heightmap's pixel there and the eight round it all at least
// `depthM` deep. Asked once a drop, never per frame.
export function openWater(lat, lon, depthM) {
  if (!heights)
    return true;
  for (let i = -1; i <= 1; i++)
    for (let j = -1; j <= 1; j++) {
      const y = Math.min(3599, Math.max(0, Math.floor((90 - (lat + i * LAND_DEG)) / LAND_DEG)));
      const x = ((Math.floor((lon + j * LAND_DEG + 180) / LAND_DEG) % 7200) + 7200) % 7200;
      if (heights[y * 7200 + x] > -depthM) return false;
    }
  return true;
}

// (The water nearest a place, for a group set "At sea" at its port: the heightmap's pixels in rings out from it
// (3° at most), the nearest point (rounded as the page writes it, `round`) whose pixel and the eight round it are all water (no land in
// isLand's words, so the Check's "sits on land" never says it), inside `inside`. null with no terrain yet or none that near.
export const terrainCame = () => !!heights;
export function waterNear(lat, lon, inside, round = v => v) {
  if (!heights)
    return null;
  const cos = Math.max(0.1, Math.cos(lat * RAD));
  let best = null, far = Infinity;
  for (let r = 0; r <= 60; r++) {
    if (r * LAND_DEG * Math.min(1, cos) - LAND_DEG > far) break;
    for (let i = -r; i <= r; i++)
      for (let j = -r; j <= r; j++) {
        if (Math.max(Math.abs(i), Math.abs(j)) !== r) continue;
        const p = [round(lat + i * LAND_DEG), round(lon + j * LAND_DEG)];
        const d = Math.hypot(p[0] - lat, (p[1] - lon) * cos);
        if (d >= far || !openWater(p[0], p[1], 0) || !inside(p[0], p[1])) continue;
        far = d;
        best = p;
      }
  }
  return best;
}

// (The land cell at a place, else the nearest within `most` degrees (a base clicked on the coast, on a
// pixel of sea beside its land): -1 with none.
export function landCellNear(lat, lon, most = 0.15) {
  const c = cellAt(lat, lon);
  if (c >= 0 || !land.win) return c;
  const cos = Math.max(0.1, Math.cos(lat * RAD)), steps = Math.ceil(most / LAND_DEG);
  let best = -1, far = Infinity;
  for (let i = -steps; i <= steps; i++)
    for (let j = -steps; j <= steps; j++) {
      const d = Math.hypot(i * LAND_DEG, j * LAND_DEG * cos);
      if (d > most || d >= far) continue;
      const k = cellAt(lat + i * LAND_DEG, lon + j * LAND_DEG);
      if (k >= 0) { far = d; best = k; }
    }
  return best;
}

// The open sea nearest a place, for a group put to sea from its port: rings every 10 nm out to 150, sixteen bearings each.
export function seaNear(lat, lon, inside) {
  for (let nm = 10; nm <= 150; nm += 10)
    for (let k = 0; k < 16; k++) {
      const a = k * Math.PI / 8, dLat = nm / 60 * Math.cos(a), dLon = nm / 60 * Math.sin(a) / Math.max(0.1, Math.cos(lat * RAD));
      const p = [lat + dLat, lon + dLon];
      if (!isLand(p[0], p[1]) && !isLand(p[0] + 0.05, p[1]) && !isLand(p[0] - 0.05, p[1]) && inside(p[0], p[1]))
        return p;
    }
  return null;
}
