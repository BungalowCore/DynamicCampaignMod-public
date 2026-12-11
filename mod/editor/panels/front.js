// The front line: the brush that paints whose ground each hex is at the start. It writes landWar.startCells as the flat editor did
// (cell id -> side id, over every other start rule; a cell painted back to the side it would have anyway is taken out). A stroke is
// one undo step, and so is what follows it, as the flat page did: units behind the new line fall back to it, units come up to man an
// empty stretch (each when its tick is on). "Paint a country" paints all of a country's hexes to the brush's side in one go (startCells:
// the start of the war, the country still its owner's); "Make it neutral" takes the country out of the war ("landNations", as Setup
// does: the land map is made again on saving), since a painted hex can only be a side's.

import { model } from '../model.js';
import { Globe } from '../globe.js';
import { land, ownersChanged, boxAround, cellAt, cellWanted, ownerWith, cellsNow, cellsPut, cellsTidy } from '../maps.js';
import { followFront, fillFront, unitsOnFront } from '../landwar.js';
import { S } from '../state.js';
import { esc, tick } from './kit.js';
import { takeCountry } from './campaign.js';
import { hasLand, NO_LAND } from '../rules.js';

const RAD = Math.PI / 180, KM_PER_DEG = 111.2, HEX_KM = 12.5;   // (the brush's size counts hexes across: 12.5 km of radius each)
let stroke = null;      // { before: Map(cell id -> its startCells value before the stroke, undefined for none), snap (cellsNow), last, wasFront }

export const front = {
  title: 'Front line',
  html() {
    const C = model.C;
    if (!C.landWar || land.none)
      return `<div class="note">${!C.landWar ? 'This campaign has no land war.' : hasLand() ? 'The land map has not been made yet: save the campaign once and the game makes it.' : esc(NO_LAND)}</div>`;
    const painted = Object.keys(C.landWar.startCells || {}).length;
    return `
      <div class="note">Paint whose ground it is; the front is the line between the two colours. Hold the left button and drag. The right button turns the globe.</div>
      <h4>Brush</h4>
      <div class="tiles"><div class="tile${S.brushSide === 1 ? ' on' : ''}" data-brush="1">${esc(C.sides[0].name.split(/[ /]/)[0])}</div><div class="tile${S.brushSide === 2 ? ' on' : ''}" data-brush="2">${esc(C.sides[1].name.split(/[ /]/)[0])}</div><div class="tile${S.brushSide === 0 ? ' on' : ''}" data-brush="0" title="Back to the campaign's own start">As at the start</div></div>
      <h4>Size · <span id="brushLabel">${S.brushSize}</span> hexes across</h4>
      <input type="range" min="1" max="25" value="${S.brushSize}" id="brushSize">
      <div class="note">${painted} hex${painted === 1 ? '' : 'es'} painted by hand.</div>
      <h4>After a stroke</h4>
      ${tick('follow', 'Units behind the new line fall back to it', S.follow)}
      ${tick('fill', 'Units come up to man an empty stretch', S.fill)}
      <h4>Whole countries</h4>
      <div class="note">Choose one, then click a country on the globe. Paint a country: all its hexes to the brush's side at the start of the war; whose country it is stays as Setup says. Make it neutral: it leaves the war, closed to both sides, and the land map is made again on saving.</div>
      <div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile${S.countryMode === 'paint' ? ' on' : ''}" data-act="country">Paint a country</div><div class="tile${S.countryMode === 'neutral' ? ' on' : ''}" data-act="neutral">Make it neutral</div></div>`;
  },

  click(t, d) {
    if ('tick' in d && (d.tick === 'follow' || d.tick === 'fill')) {
      S[d.tick] = !S[d.tick];
      t.classList.toggle('on', S[d.tick]);
      return true;
    }
    if (d.act === 'country' || d.act === 'neutral') {
      const mode = d.act === 'country' ? 'paint' : 'neutral';
      S.countryMode = S.countryMode === mode ? false : mode;
      S.say(!S.countryMode ? '' : mode === 'paint' ? `Click a country: all of its hexes go to ${brushWord()} at the start. Esc to stop.`
        : 'Click a country of the war: it leaves the war, neutral ground. Esc to stop.');
      S.openPanel();
      return true;
    }
    if (d.brush == null) return false;
    S.brushSide = +d.brush;
    S.openPanel();
    return true;
  },

  input(t) {
    if (t.id !== 'brushSize') return false;
    S.brushSize = +t.value;
    const shown = document.getElementById('brushLabel');
    if (shown) shown.textContent = S.brushSize;
    Globe.brush.km = Globe.brush.km ? S.brushSize * HEX_KM : 0;
    S.redraw();
    return true;
  },
};

export const canPaint = () => !!(model.C && model.C.landWar && !land.none);
export const painting = () => !!stroke;

export function strokeStart(g) {
  if (!canPaint())
    return false;
  const war = model.C.landWar;
  // (Who held the front before: a unit that did and no longer does falls back to the new line.)
  stroke = { before: new Map(), snap: cellsNow(), last: null, wasFront: S.follow ? unitsOnFront() : new Set() };
  war.startCells = war.startCells || {};
  strokeTo(g);
  return true;
}

// The brush from the stroke's last place to this one: every hex whose centre is within the ring of the line between them changes,
// so a fast stroke skips none. One pass over the cells a move, whatever its length.
export function strokeTo(g) {
  if (!stroke)
    return;
  const C = model.C, painted = C.landWar.startCells, km = S.brushSize * HEX_KM, from = stroke.last || g;
  const cos = Math.cos(g.lat * RAD), kx = KM_PER_DEG * cos, reach = km / KM_PER_DEG;
  const latLo = Math.min(from.lat, g.lat) - reach, latHi = Math.max(from.lat, g.lat) + reach;
  const lonLo = Math.min(from.lon, g.lon) - reach / Math.max(0.05, cos) - 1, lonHi = Math.max(from.lon, g.lon) + reach / Math.max(0.05, cos) + 1;
  const ax = (from.lon - g.lon) * kx, ay = (from.lat - g.lat) * KM_PER_DEG, len = ax * ax + ay * ay;
  const side = S.brushSide, sideId = side ? C.sides[side - 1].id : null, centres = land.centres, changed = [];
  for (let i = 0; i < land.n; i++) {
    const lat = centres[i * 2], lon = centres[i * 2 + 1];
    if (lat < latLo || lat > latHi || lon < lonLo || lon > lonHi)
      continue;
    const px = (lon - g.lon) * kx, py = (lat - g.lat) * KM_PER_DEG;
    const k = len > 0 ? Math.max(0, Math.min(1, (px * ax + py * ay) / len)) : 0;
    const dx = px - k * ax, dy = py - k * ay;
    if (dx * dx + dy * dy > km * km)
      continue;
    const id = land.ids[i], want = cellWanted(i, side, sideId);
    if (painted[id] === want)
      continue;
    if (!stroke.before.has(id))
      stroke.before.set(id, painted[id]);
    if (want === undefined) delete painted[id]; else painted[id] = want;
    land.owner[i] = ownerWith(i, want);
    changed.push(i);
  }
  if (changed.length)
    land.stamp++;
  stroke.last = { lat: g.lat, lon: g.lon };
  Globe.brush.lat = g.lat;
  Globe.brush.lon = g.lon;
  Globe.brush.km = km;
  if (changed.length)
    Globe.setOwners(land.owner, boxAround(latLo, latHi, Math.min(from.lon, g.lon) - reach / Math.max(0.05, cos), Math.max(from.lon, g.lon) + reach / Math.max(0.05, cos), 0.3));
  S.redraw();
}

const brushWord = () => S.brushSide === 0 ? 'the side it has at the campaign\'s start' : model.C.sides[S.brushSide - 1].name;

export function strokeEnd() {
  if (!stroke)
    return;
  const { before, snap, wasFront } = stroke;
  stroke = null;
  if (!before.size) {
    cellsPut(snap);
    return;
  }
  const label = S.brushSide === 0 ? `Front as at the start (${before.size} hexes)` : `Paint ${model.C.sides[S.brushSide - 1].name.split(/[ /]/)[0]} ground (${before.size} hexes)`;
  finish(before, snap, wasFront, label);
}

// The painted hexes as one undo step, with the units that followed the new front: they fall back to it and come up to man it (the
// flat page's followFront and fillFront, each when its tick is on), and go back with the undo.
// ((Campaign editor 1.1, P1) startCells kept whole before and after (cellsNow): undo and redo put it back exactly, keys in their order.)
function finish(before, snap, wasFront, label) {
  const ids = [...before.keys()];
  cellsTidy();
  const after = cellsNow();
  if (JSON.stringify(after) === JSON.stringify(snap)) { ownersChanged(ids); return; }
  const changed = ids.map(id => land.byId.get(id)).filter(i => i !== undefined);
  const moved = [...(S.follow ? followFront(wasFront, new Set(changed)) : []), ...(S.fill ? fillFront(changed) : [])];
  const units = moved.map(([d, at]) => [d, at, d.at]);
  model.run({
    label: units.length ? `${label}, ${units.length} unit${units.length === 1 ? '' : 's'} moved` : label,
    do: () => { cellsPut(after); ownersChanged(ids); for (const [d, , to] of units) d.at = to; },
    undo: () => { for (let i = units.length - 1; i >= 0; i--) units[i][0].at = units[i][1]; cellsPut(snap); ownersChanged(ids); },
  }, true);
  if (units.length) S.say(`${units.length} unit${units.length === 1 ? '' : 's'} followed the front.`);
}

// Give a country: every hex of the country under the click goes to the brush's side (or back to its start side), one undo step, the
// units following as after a stroke.
export function giveCountry(g) {
  if (!canPaint()) return;
  const c = cellAt(g.lat, g.lon);
  if (c < 0) return S.say('Click a country in the war: not the sea or neutral ground.', true);
  const country = land.country[c], name = land.countries[country], C = model.C, war = C.landWar;
  if (S.countryMode === 'neutral') {
    S.countryMode = false;
    S.openPanel();
    takeCountry(name);
    return;
  }
  const side = S.brushSide, sideId = side ? C.sides[side - 1].id : null, wasFront = S.follow ? unitsOnFront() : new Set();
  const snap = cellsNow();
  war.startCells = war.startCells || {};
  const before = new Map();
  for (let i = 0; i < land.n; i++) {
    if (land.country[i] !== country) continue;
    const id = land.ids[i], want = cellWanted(i, side, sideId);
    if (war.startCells[id] === want) continue;
    before.set(id, war.startCells[id]);
    if (want === undefined) delete war.startCells[id]; else war.startCells[id] = want;
  }
  S.countryMode = false;
  if (!before.size) {
    cellsPut(snap);
    S.say(`${name} is ${brushWord()}'s already.`);
    S.openPanel();
    return;
  }
  ownersChanged([...before.keys()]);
  finish(before, snap, wasFront, `${name} to ${side === 0 ? 'its start side' : C.sides[side - 1].name.split(/[ /]/)[0]} (${before.size} hexes)`);
  S.openPanel();
}

// Some hexes (cell indexes) to a side (1 or 2) or back to their start side (0), one undo step, with no unit moving: the bridge's paint,
// as the flat page's is today. Returns how many hexes changed.
export function paintCells(side, cells, label) {
  const C = model.C, war = C.landWar, sideId = side ? C.sides[side - 1].id : null, snap = cellsNow();
  war.startCells = war.startCells || {};
  const before = new Map();
  for (const i of cells) {
    const id = land.ids[i], want = cellWanted(i, side, sideId);
    if (war.startCells[id] === want) continue;
    before.set(id, war.startCells[id]);
    if (want === undefined) delete war.startCells[id]; else war.startCells[id] = want;
  }
  const ids = [...before.keys()];
  if (!ids.length) {
    cellsPut(snap);
    return 0;
  }
  cellsTidy();
  const after = cellsNow();
  ownersChanged(ids);
  model.run({ label, do: () => { cellsPut(after); ownersChanged(ids); }, undo: () => { cellsPut(snap); ownersChanged(ids); } }, true);
  return ids.length;
}

// Esc in mid-stroke: the land goes back as it was.
export function strokeCancel() {
  if (!stroke)
    return;
  const { before, snap } = stroke;
  stroke = null;
  cellsPut(snap);
  ownersChanged([...before.keys()]);
  S.redraw();
}
