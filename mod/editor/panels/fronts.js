// ((Campaign editor 1.1, P2d part 3; the design page tools/GlobeEditor/landwar.html, part D) The Fronts tool under LAND: the land war's
// regions ("landWar" "regions" [{ id, name, startFront, tempo, attacker, area, startLine, pockets, cities, ports, divisions, reinforcements }],
// LandRegionDefinition, CD:1465-1489) and its mainland places ("landWar" "mainland" [[lat, lon], ...]). A front's area, its start line and its
// pockets are drawn and reshaped as the Territories tool's shapes are (shapes.js): click the points, Enter or a double click ends, Backspace
// takes one back, Esc drops it; the chosen part's points are squares to drag, Delete on one takes it out, a click on an edge (a leg of the start
// line) puts one there. Its divisions stay in the Land units tool, its reinforcement waves in Tables: nothing here edits them.
//
// What the game does with them (read in the code, worded from it):
// - a region: the land map's hexes whose middle lies inside its area make it (LandFronts.Build :183, the first region that holds one), the
//   front there named after it; its start line gives the hexes inside the area the side on each hand of it (left and right facing along it from
//   its first point, CD:1491-1496), its pockets a side's over that (:190, :194); "startFront": the war starts here, its armies are its
//   divisions and no hex of it has a garrison (:196-197); "tempo": the days a well-supplied, clearly superior side takes to overrun its depth
//   (CD:1458-1460, LandRegionDefinition.DefaultTempoDays left out); "attacker": the side that pushes from the first hour, left out the side on
//   the other's ground pushes, else both hold (CD:1461-1462); its cities' weights move war will (FrontOutcomes.Blow :960, KeyCityDefinition.Weight);
//   its "ports" are the bases across the sea feeding each side's army there, besides those of its own coast (CD:1453-1454).
// - a mainland place: the piece of land holding the hex nearest it (within 30 nm) is mainland; any other piece is an island, whose hexes take
//   no supply from a capital or a "supplyFrom" place, only their country's "islandSupply" (LandFronts.Build :252-260), and its ports' lanes.
//
// The loader's rules, each mirrored as a refusal where it is checked (CD = src/Core/Data/CampaignDefinition.cs):
//   an id of letters, digits, '_' and '-', and a name (CD:1183-1184); ids once (CD:1241-1242); an area of three [lat, lon] points or more inside
//   the bounds (CD:1185-1186); a start line of two points or more, a known side left and another right (CD:1187-1191), its points between its
//   ends inside the area (CD:1192-1194); a pocket of a known side, three points or more inside the area (CD:1195-1198); a city with a name,
//   inside the area, a weight of 0 or more (CD:1199-1201), a tier of the three if it has one (CD:1202-1203), its name once in the region
//   (CD:1204-1205) and among all key cities (CD:1277-1278); ports of a known side (CD:1208-1209), each a port or naval base (CD:1210-1212);
//   a tempo of 1-365 (CD:1229-1230); an attacker a known side (CD:1231-1232); mainland places inside the bounds (CD:1163-1165).
// A region taken out loses what it holds (its divisions, its reinforcement waves, its cities): the loader then simply has none of them. Asked
// first, as the editor's other deletes are. Refused only where the loader would refuse what is left: a pool sent to its front (CD:1157-1160),
// a war end's capital among its cities (CD:1172-1173, rules.js cityRemoveRefused).

import { model } from '../model.js';
import { Globe } from '../globe.js';
import * as L from '../landwar.js';
import * as R from '../rules.js';
import { S, sideColour } from '../state.js';
import { vocab } from '../vocab.js';
import { ask } from '../dialog.js';
import { esc, field, pick, tick } from './kit.js';

const war = () => model.C.landWar;
export const regions = () => (war() && Array.isArray(war().regions) ? war().regions : []);
export const mainland = () => (war() && Array.isArray(war().mainland) ? war().mainland : []);
const LW = () => vocab.landWarSettings || {};
const plural = (n, one) => `${n} ${one}${n === 1 ? '' : 's'}`;
const shortSide = id => String(model.sideName(id) || id || '').split(/[ /]/)[0];
const nameOf = r => String(r && r.name || '').trim() || '(no name)';
const pts = list => (Array.isArray(list) ? list.filter(p => Array.isArray(p) && p.length >= 2) : []);
const round = (lat, lon) => [R.round(lat), R.round(model.cont(lon))];
const tile = (act, name, on, why) => `<div class="tile${on ? ' on' : ''}${why ? ' off' : ''}" ${why ? `title="${esc(why)}"` : `data-act="${act}"`}>${esc(name)}</div>`;
// (TerritoryDefinition.Contains on the area as written: a box first, then ray casting on latitude and longitude as stored, CD:1314-1335.)
const inside = (poly, lat, lon) => R.regionContains({ area: poly }, lat, lon);
const inBounds = (lat, lon) => { const b = model.C.bounds; return lat >= b.latMin && lat <= b.latMax && lon >= b.lonMin && lon <= b.lonMax; };      // (Bounds.Contains, CD:1642-1643)

// ((Like shapes.js) The last refusal said here, taken off the status line when the tool is left (app.js setTool).)
export let frontRefusal = '';
const refuse = no => { frontRefusal = no; S.say(no, true); return true; };

// ---- What is chosen ----
export function chosenRegion() {
  const s = S.selected;
  return S.tool === 'fronts' && s && s.kind === 'landRegion' && regions().includes(s.ref) ? s.ref : null;
}
// The chosen front's part whose points are the squares: 'area', 'line' or a pocket's place in "pockets". Its area unless RESHAPE chose another.
export function target() {
  const r = chosenRegion(), e = S.frontEdit;
  if (!r || !e || e.of !== r) return 'area';
  if (e.part === 'line') return r.startLine && typeof r.startLine === 'object' ? 'line' : 'area';
  if (typeof e.part === 'number') return Array.isArray(r.pockets) && r.pockets[e.part] ? e.part : 'area';
  return 'area';
}
// The points of a part of a region (its area, its start line's, a pocket's).
export function partPoints(r, part) {
  if (!r) return [];
  if (part === 'line') return r.startLine && Array.isArray(r.startLine.points) ? r.startLine.points : [];
  if (typeof part === 'number') return ((r.pockets || [])[part] || {}).polygon || [];
  return Array.isArray(r.area) ? r.area : [];
}
export const drawing = () => S.tool === 'fronts' && (S.frontMode === 'area' || S.frontMode === 'line' || S.frontMode === 'pocket') && !!S.frontDraft;
export const placing = () => S.tool === 'fronts' && (S.frontMode === 'city' || S.frontMode === 'mainland');

// ---- The loader's rules ----
// A region's area as it would be (CD:1185-1186), and what must stay inside it: its cities (CD:1200), its pockets' points (CD:1197), its start
// line's points between its ends (CD:1193).
export function areaRefused(r, area) {
  if (area.length < 3) return 'A front\'s area keeps at least 3 points (the game refuses fewer).';
  if (area.some(p => !inBounds(p[0], p[1]))) return 'A front\'s area lies inside the campaign\'s map.';
  const city = (r.cities || []).find(c => c && typeof c.lat === 'number' && !inside(area, c.lat, c.lon));
  if (city) return `${city.name} would be outside the area: a front's cities lie inside it.`;
  const pocket = (r.pockets || []).find(k => k && pts(k.polygon).some(p => !inside(area, p[0], p[1])));
  if (pocket) return `${pocket.name ? `The pocket ${pocket.name}` : 'A pocket'} would reach outside the area: a pocket lies inside it.`;
  const line = pts(r.startLine && r.startLine.points);
  if (line.slice(1, -1).some(p => !inside(area, p[0], p[1]))) return 'The start line would run out of the area between its ends: only its two ends may lie outside.';
  return null;
}
// A start line's points as they would be: two or more (CD:1188), those between its ends inside the area (CD:1193).
export function lineRefused(r, points) {
  if (points.length < 2) return 'A start line keeps at least 2 points (the game refuses fewer).';
  const k = points.slice(1, -1).findIndex(p => !inside(r.area || [], p[0], p[1]));
  if (k >= 0) return `The start line's point ${k + 2} is outside the area: only its two ends may be.`;
  return null;
}
// A pocket's points as they would be: three or more, every one inside the area (CD:1196-1197).
export function pocketRefused(r, points) {
  if (points.length < 3) return 'A pocket keeps at least 3 points (the game refuses fewer).';
  if (points.some(p => !inside(r.area || [], p[0], p[1]))) return 'A pocket lies inside its front\'s area.';
  return null;
}
// A city's name: not blank (CD:1200), once in its region (CD:1204-1205) and among all the key cities (CD:1277-1278).
export function cityNameRefused(city, name) {
  if (!String(name).trim()) return 'A city needs a name.';
  if (name !== city.name && model.index().cities.some(c => c && c !== city && c.name === name)) return `${name} is a key city already: the game takes one city of a name.`;
  return R.cityRenameRefused(city, name);
}
const portOk = id => { const b = model.base(id); return !!b && b.kind !== 'AirBase'; };     // (CD:1211: a base of the campaign, no air base)
// A region taken out: refused while a pool is sent to its front (CD:1157-1160) or a war end names one of its cities its capital (CD:1172-1173).
export function deleteRefused(r) {
  // (A pool's "front" is a region's id or a land's name, LandSideOf: a land of a side keeps it good without the region.)
  const landSide = name => { const s = (model.C.landNations || {})[name]; return s != null && s !== R.NEUTRAL; };
  const pool = ((war() || {}).pools || []).find(p => p && p.front === r.id && !regions().some(x => x !== r && x.id === r.id) && !landSide(p.front));
  if (pool) return `The reinforcements ${pool.name} are sent to ${nameOf(r)}: the game wants their front to be one of the campaign's.`;
  for (const c of r.cities || []) { const no = c && R.cityRemoveRefused(c); if (no) return no; }
  return null;
}
// An id made from a name: letters, digits and '_' (CD:1183), once among the regions (CD:1241).
export function idFor(name) {
  const base = R.slug(String(name || '')) || 'front';
  return R.unique(base, id => regions().some(x => x && x.id === id));
}

// ---- The window ----
export const frontsPanel = {
  title: 'Fronts',
  html() {
    if (!war()) return '<div class="note">This campaign has no land war.</div>';
    const list = regions(), tab = S.frontTab === 'mainland' ? 'mainland' : 'fronts';
    const tabs = `<div class="tabs whole"><button class="${tab === 'fronts' ? 'on' : ''}" data-act="frontTab" data-arg="fronts">Fronts · ${list.length}</button>`
      + `<button class="${tab === 'mainland' ? 'on' : ''}" data-act="frontTab" data-arg="mainland">Mainland places · ${mainland().length}</button></div>`;
    return tabs + (tab === 'mainland' ? mainlandHtml() : frontsHtml());
  },
  click(t, d) { return act(d); },
  change(t) { return changed(t); },
};

function frontsHtml() {
  const list = regions(), chosen = chosenRegion(), area = S.frontMode === 'area' && S.frontDraft;
  const rows = list.map((r, i) => {
    const on = r === chosen, n = (r.divisions || []).length;
    const more = r.startFront ? ' · war starts here' : r.attacker ? ` · ${shortSide(r.attacker)} attacks` : '';
    // (Its dot: orange chosen, else its attacker's colour, as the design page draws them.)
    const dot = on ? 'var(--orange)' : model.sideOf(r.attacker) ? sideColour(model.tint(r.attacker)) : 'var(--ink)';
    return `<div class="row${on ? ' sel' : ''}" data-act="pickFront" data-arg="${i}"><span class="dot" style="background:${dot}"></span><span class="name">${esc(nameOf(r))}</span><small>${plural(n, 'unit')}${esc(more)}</small></div>`;
  }).join('');
  return `<div class="tiles" style="grid-template-columns:1fr 1fr">${tile('drawFront', 'Draw a front', !!area)}${tile('deleteFront', 'Delete', false, chosen ? null : 'Choose a front first')}</div>
    ${area ? draftNote('area') : ''}
    <div class="tlist">${rows || '<div class="note">None yet.</div>'}</div>
    ${chosen ? card(chosen) : ''}`;
}

function draftNote(mode) {
  const n = S.frontDraft.points.length;
  const what = mode === 'area' ? 'A new front' : mode === 'line' ? 'The start line' : 'A new pocket';
  const where = mode === 'area' ? ', inside the campaign\'s map' : mode === 'pocket' ? ', inside the front\'s area' : ' (between its ends, inside the area)';
  return `<div class="note"><b>${what}: ${plural(n, 'point')}.</b> Click its points on the globe${where}. Enter or a double click ends it, Backspace takes the last point back, Esc drops it.</div>`;
}

function card(r) {
  const s = LW(), sides = model.C.sides, line = r.startLine && typeof r.startLine === 'object' ? r.startLine : null, part = target();
  // (Left out, the game has the side on the other's ground push, else both hold (CD:1461-1462).)
  const attackerOptions = [['', 'by ground held']].concat(model.sideOf(r.attacker) || r.attacker == null ? [] : [[r.attacker, r.attacker]]).concat(sides.map(x => [x.id, x.name]));
  const tempo = typeof r.tempo === 'number' && Object.prototype.hasOwnProperty.call(r, 'tempo') ? r.tempo : '';
  const reshape = (p, on) => `<button class="btn${on ? ' main' : ''}" data-act="frontReshape" data-arg="${p}">RESHAPE</button>`;
  const lineDraft = S.frontMode === 'line' && S.frontDraft, pocketDraft = S.frontMode === 'pocket' && S.frontDraft;
  // (The start line: its points, RESHAPE, SWAP SIDES; the words say which side is on each hand.)
  let lineHtml;
  if (lineDraft) lineHtml = draftNote('line');
  else if (line) {
    const n = pts(line.points).length;
    lineHtml = `<div class="btnRow oneRow"><span class="value" style="align-self:center;margin-right:4px">${plural(n, 'point')}</span>${reshape('line', part === 'line')}<button class="btn" data-act="frontSwap">SWAP SIDES</button><button class="btn" data-act="frontLineDelete" title="Take the start line out">DELETE</button></div>
      <div class="note sub">Left of it: ${esc(shortSide(line.left) || 'no side')}. Right of it: ${esc(shortSide(line.right) || 'no side')}. Its ends may run outside the area; its inner points must be inside.</div>`;
  } else lineHtml = `<div class="btnRow"><button class="btn" data-act="frontDraw" data-arg="line">DRAW</button></div>`;
  // (Its pockets: each its name, its side, its points.)
  const pockets = Array.isArray(r.pockets) ? r.pockets : [];
  const pocketHtml = pockets.map((k, i) => {
    const sideOptions = (model.sideOf(k && k.side) ? [] : [[k && k.side != null ? k.side : '', k && k.side != null ? k.side : 'none']]).concat(sides.map(x => [x.id, x.name]));
    return `<div class="card${part === i ? ' sel' : ''}" style="margin:0 0 6px">
      ${field('Name', `<input type="text" data-key="front.pocketName.${i}" value="${esc(k && k.name != null ? k.name : '')}" placeholder="none">`)}
      ${field('Side', pick(`front.pocketSide.${i}`, sideOptions, k && k.side != null ? k.side : ''))}
      <div class="btnRow"><span class="value" style="align-self:center;margin-right:4px">${plural(pts(k && k.polygon).length, 'point')}</span>${reshape(i, part === i)}<button class="btn" data-act="frontPocketDelete" data-arg="${i}">DELETE</button></div></div>`;
  }).join('');
  // (Its cities: name and weight, a tier where the file gives one; + city places one by a click inside the area.)
  const cities = Array.isArray(r.cities) ? r.cities : [];
  const tiers = vocab.cityTiers || [];
  const chips = cities.map((c, i) => {
    const name = c && c.name != null ? String(c.name) : '';
    const tier = c && c.tier != null ? `<select data-key="front.cityTier.${i}" title="Its tier">${[['', 'by weight']].concat(tiers.includes(c.tier) ? [] : [[c.tier, c.tier]]).concat(tiers.map(x => [x, x])).map(([v, l]) => `<option value="${esc(v)}"${v === c.tier ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>` : '';
    return `<span class="st city"><input type="text" class="nm" data-key="front.cityName.${i}" value="${esc(name)}" size="${Math.max(4, name.length)}" title="Its name"><input type="number" data-key="front.cityWeight.${i}" value="${esc(c && Object.prototype.hasOwnProperty.call(c, 'weight') ? c.weight : '')}" placeholder="${esc(String(s.cityWeight == null ? 1 : s.cityWeight))}" title="Its weight">${tier}<i class="x" data-act="frontCityX" data-arg="${i}" title="Take it out">×</i></span>`;
  }).join('');
  const cityAdd = `<span class="chip add${S.frontMode === 'city' ? ' on' : ''}" data-act="frontCityAdd" title="Click the globe inside the area where it stands">+ city</span>`;
  // (The ports feeding each side's army there: a port or naval base of the campaign, chosen from those.)
  const ports = r.ports && typeof r.ports === 'object' ? r.ports : {};
  const offered = (model.C.bases || []).filter(b => b && b.kind !== 'AirBase').slice().sort((a, b) => String(a.name).localeCompare(String(b.name)));
  const portRows = sides.map(x => {
    const list = Array.isArray(ports[x.id]) ? ports[x.id] : [];
    const chipsOf = list.map((id, i) => `<span class="chip${portOk(id) ? '' : ' badchip'}">${esc((model.base(id) || {}).name || id)}<i class="x" data-act="frontPortX" data-arg="${esc(x.id)}" data-i="${i}" title="Take it out">×</i></span>`).join('');
    const add = `<select class="chipadd" data-key="front.port.${esc(x.id)}"><option value="">+</option>${offered.filter(b => !list.includes(b.id)).map(b => `<option value="${esc(b.id)}">${esc(b.name)}</option>`).join('')}</select>`;
    return field(shortSide(x.id), `<div class="chips">${chipsOf}${add}</div>`);
  }).join('');
  return `<div class="card sel frontCard">
    ${field('Name', `<input type="text" data-key="front.name" value="${esc(r.name == null ? '' : r.name)}">`)}
    ${field('Area', `<div class="btnRow" style="margin:0"><span class="value" style="align-self:center;margin-right:4px">${plural(pts(r.area).length, 'point')}</span>${reshape('area', part === 'area')}</div>`)}
    ${tick('front.start', 'The war starts here: its divisions, no garrison', !!r.startFront)}
    ${field('Attacker', pick('front.attacker', attackerOptions, r.attacker == null ? '' : r.attacker))}
    ${field('Tempo', `<div class="btnRow" style="margin:0;flex-wrap:nowrap"><input type="number" class="n" style="width:62px;text-align:right" data-key="front.tempo" value="${esc(tempo)}" placeholder="${esc(String(s.regionTempo))}"><small style="align-self:center;color:var(--ink);white-space:nowrap">days · the game's: ${esc(String(s.regionTempo))}</small></div>`)}
    <div class="note sub">The days a well-supplied, clearly superior side takes to overrun it.</div>
    <h4>START LINE</h4>
    ${lineHtml}
    <h4>POCKETS · ${pockets.length ? pockets.length : 'NONE'}</h4>
    ${pocketHtml}
    ${pocketDraft ? draftNote('pocket') : `<div class="btnRow"><button class="btn" data-act="frontDraw" data-arg="pocket">+ DRAW A POCKET</button></div>`}
    <h4>CITIES · ${cities.length} · WEIGHT</h4>
    <div class="chips">${chips}${cityAdd}</div>
    <h4>PORTS FEEDING IT</h4>
    ${portRows}
    <div class="note">Refusals as the game's: area 3+ points, cities and pockets inside it, a pocket of a known side, ports only a port or naval base, tempo ${esc(String(s.tempoLeast))}-${esc(String(s.tempoMost))}, the start line's two sides different.</div>
  </div>`;
}

// ---- Mainland places ----
// Each place: the nearest key city's name when one stands within 100 km, else its latitude and longitude.
const twoPlaces = (lat, lon) => { const east = ((lon + 540) % 360) - 180; return `${Math.abs(lat).toFixed(2)}° ${lat < 0 ? 'S' : 'N'}, ${Math.abs(east).toFixed(2)}° ${east < 0 ? 'W' : 'E'}`; };
export function placeName(p) {
  let best = null, km = 100;
  for (const c of model.index().cities) {
    if (!c || typeof c.lat !== 'number') continue;
    const d = L.nm(p[0], model.cont(p[1]), c.lat, model.cont(c.lon)) * 1.852;
    if (d < km) { km = d; best = c; }
  }
  return best ? `near ${best.name}` : twoPlaces(p[0], p[1]);
}
const chosenPlace = () => (typeof S.frontPlace === 'number' && mainland()[S.frontPlace] ? S.frontPlace : null);
function mainlandHtml() {
  const list = mainland(), on = chosenPlace(), adding = S.frontMode === 'mainland';
  const rows = list.map((p, i) => `<div class="row${i === on ? ' sel' : ''}" data-act="pickPlace" data-arg="${i}"><span class="dot" style="background:${i === on ? 'var(--orange)' : 'var(--white)'}"></span><span class="name">${esc(Array.isArray(p) ? placeName(p) : '?')}</span><small>${Array.isArray(p) && placeName(p) !== twoPlaces(p[0], p[1]) ? esc(twoPlaces(p[0], p[1])) : ''}</small></div>`).join('');
  return `<div class="note">A dot on each mainland. Land joined by land to one of them is mainland; any other piece of land is an island, whose supply comes only through its ports and from its country's island supply.</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr">${tile('addPlace', 'Add a place', adding)}${tile('deletePlace', 'Delete', false, on == null ? 'Choose a place first' : null)}</div>
    ${adding ? '<div class="note"><b>Click the globe where the place is, inside the campaign\'s map.</b> Esc to stop.</div>' : ''}
    <div class="tlist">${rows || '<div class="note">None yet.</div>'}</div>
    <div class="note">Drag a place on the globe to move it; Delete on one takes it out.</div>`;
}

// ---- Clicks in the window ----
function act(d) {
  const r = chosenRegion();
  if (d.tick) return frontTick(d);
  if (d.act === 'frontTab') {
    S.frontTab = d.arg === 'mainland' ? 'mainland' : 'fronts';
    stopMode(true);
    S.openPanel(); S.redraw();
    return true;
  }
  if (d.act === 'pickFront') {
    const x = regions()[+d.arg];
    if (!x) return true;
    stopMode(true);
    S.frontEdit = { of: x, part: 'area' };
    S.select('landRegion', x, false);
    flyTo(pts(x.area));
    return true;
  }
  if (d.act === 'drawFront') {
    if (S.frontMode === 'area') return stopMode(), true;
    S.selected = null;
    startMode('area', 'Click the points of the new front\'s area on the globe, inside the campaign\'s map. Enter or a double click ends it, Backspace takes a point back, Esc drops it.');
    return true;
  }
  if (d.act === 'deleteFront' && r) { deleteFront(r); return true; }
  if (d.act === 'frontReshape' && r) {
    const part = d.arg === 'area' || d.arg === 'line' ? d.arg : +d.arg;
    stopMode(true);
    S.frontEdit = { of: r, part };
    flyTo(partPoints(r, part === 'line' ? 'line' : part));
    S.say('Drag a point to move it, click an edge to put a point there, Delete on a point takes it out.');
    S.openPanel(); S.redraw();
    return true;
  }
  if (d.act === 'frontDraw' && r) {
    const mode = d.arg === 'line' ? 'line' : 'pocket';
    if (S.frontMode === mode) return stopMode(), true;
    startMode(mode, mode === 'line' ? 'Click the start line\'s points on the globe, from its first end to its last: its points between its ends inside the area. Enter or a double click ends it.'
      : 'Click the new pocket\'s points on the globe, inside the front\'s area. Enter or a double click ends it, Backspace takes a point back, Esc drops it.');
    return true;
  }
  if (d.act === 'frontSwap' && r && r.startLine) {
    // (Its two sides change hands: still a known side each and different, CD:1189.)
    model.edit(r.startLine, `${nameOf(r)}: the start line's sides swapped`, o => { const left = o.left; o.left = o.right; o.right = left; });
    return true;
  }
  if (d.act === 'frontLineDelete' && r && r.startLine) {
    if (S.frontEdit && S.frontEdit.of === r && S.frontEdit.part === 'line') S.frontEdit = { of: r, part: 'area' };
    model.set(r, 'startLine', undefined, `${nameOf(r)}: no start line`);
    return true;
  }
  if (d.act === 'frontPocketDelete' && r && Array.isArray(r.pockets) && r.pockets[+d.arg]) {
    const k = r.pockets[+d.arg];
    S.frontEdit = { of: r, part: 'area' };
    model.batch(`${nameOf(r)}: no pocket ${k.name || ''}`.trim(), () => {
      model.remove(r.pockets, k, 'Delete');
      if (!r.pockets.length) model.set(r, 'pockets', undefined, 'Delete');
    });
    return true;
  }
  if (d.act === 'frontCityAdd' && r) {
    if (S.frontMode === 'city') return stopMode(), true;
    startMode('city', `Click the globe inside ${nameOf(r)}'s area where the city stands. Esc to stop.`);
    return true;
  }
  if (d.act === 'frontCityX' && r && Array.isArray(r.cities) && r.cities[+d.arg]) {
    const c = r.cities[+d.arg], no = R.cityRemoveRefused(c);      // (a war end's capital stays, CD:1172-1173)
    if (no) return refuse(no);
    model.batch(`${nameOf(r)}: no city ${c.name || ''}`.trim(), () => {
      model.remove(r.cities, c, 'Delete');
      if (!r.cities.length) model.set(r, 'cities', undefined, 'Delete');
    });
    return true;
  }
  if (d.act === 'frontPortX' && r && r.ports && Array.isArray(r.ports[d.arg])) {
    const side = d.arg, list = r.ports[side], id = list[+d.i];
    if (id == null) return true;
    const label = `${nameOf(r)}: ${(model.base(id) || {}).name || id} no longer feeds ${shortSide(side)}`;
    // (A side's last port takes its list out, the last list "ports": an emptied one is not written.)
    model.batch(label, () => {
      model.edit(r.ports, label, o => {
        o[side] = o[side].filter((x, i) => i !== +d.i);
        if (!o[side].length) delete o[side];
      });
      if (!Object.keys(r.ports).length) model.set(r, 'ports', undefined, label);
    });
    return true;
  }
  // ---- Mainland places ----
  if (d.act === 'pickPlace') {
    const p = mainland()[+d.arg];
    if (!p) return true;
    stopMode(true);
    S.frontPlace = +d.arg;
    S.fly(p[0], model.cont(p[1]), 0);
    S.openPanel(); S.redraw();
    return true;
  }
  if (d.act === 'addPlace') {
    if (S.frontMode === 'mainland') return stopMode(), true;
    startMode('mainland', 'Click the globe where the mainland place is, inside the campaign\'s map. Esc to stop.');
    return true;
  }
  if (d.act === 'deletePlace' && chosenPlace() != null) { removeMainland(chosenPlace()); return true; }
  return false;
}

function startMode(mode, hint) {
  S.frontMode = mode;
  S.frontDraft = mode === 'area' || mode === 'line' || mode === 'pocket' ? { points: [] } : null;
  S.say(hint);
  S.openPanel(); S.redraw();
}
export function stopMode(quiet) {
  if (!S.frontMode) return;
  S.frontMode = null;
  S.frontDraft = null;
  if (!quiet) S.say('');
  S.openPanel(); S.redraw();
}
// Brought whole into sight, zoomed in as far as it fits.
function flyTo(list) {
  const p = pts(list);
  if (!p.length) return;
  const lats = p.map(q => q[0]), lons = p.map(q => model.cont(q[1])), mid = (Math.min(...lats) + Math.max(...lats)) / 2;
  const span = Math.max(Math.max(...lats) - Math.min(...lats), (Math.max(...lons) - Math.min(...lons)) * Math.cos(mid * Math.PI / 180));
  const [w, h] = Globe.size();
  S.fly(mid, (Math.min(...lons) + Math.max(...lons)) / 2, span > 0 ? Math.min(w, h) * 0.6 / span : 0);
}
export const centreOf = r => { const p = pts(r && r.area); if (!p.length) return null; const lats = p.map(q => q[0]), lons = p.map(q => model.cont(q[1])); return [(Math.min(...lats) + Math.max(...lats)) / 2, (Math.min(...lons) + Math.max(...lons)) / 2]; };

// ---- Fields in the window ----
function changed(t) {
  const k = t.dataset.key || '', r = chosenRegion();
  if (!r || !k.startsWith('front.')) return false;
  const v = String(t.value);
  if (k === 'front.name') {
    const name = v.trim();
    if (!name) return refuse('A front needs a name (the game refuses one without).');                         // (CD:1183-1184)
    // (model.set, never model.edit of the region: its divisions and cities are objects the page holds on to.)
    if (name !== r.name) model.set(r, 'name', name, `Front ${name}: its name`);
    return true;
  }
  if (k === 'front.attacker') {
    if (v && !model.sideOf(v)) return refuse('Choose a side of this campaign, or "by ground held".');                   // (CD:1231-1232)
    model.set(r, 'attacker', v || undefined, `${nameOf(r)}: ${v ? `${shortSide(v)} attacks` : 'no attacker'}`);
    return true;
  }
  if (k === 'front.tempo') {
    const s = LW(), raw = v.trim();
    if (raw === '') { model.set(r, 'tempo', undefined, `${nameOf(r)}: the game's tempo`); return true; }
    const n = Number(raw);
    if (!isFinite(n)) return refuse('That is a number.');
    if (!(n >= s.tempoLeast && n <= s.tempoMost)) return refuse(`A front's tempo is ${s.tempoLeast} to ${s.tempoMost} days.`);   // (CD:1229-1230)
    model.set(r, 'tempo', n, `${nameOf(r)}: its tempo`);
    return true;
  }
  let m = /^front\.pocket(Name|Side)\.(\d+)$/.exec(k);
  if (m) {
    const pk = (r.pockets || [])[+m[2]];
    if (!pk) return true;
    if (m[1] === 'Side') {
      if (!model.sideOf(v)) return refuse('A pocket is of a side of this campaign.');                        // (CD:1196)
      model.edit(pk, `${nameOf(r)}: the pocket ${pk.name || ''} ${shortSide(v)}'s`.replace('  ', ' '), o => { o.side = v; });
    } else model.edit(pk, `${nameOf(r)}: the pocket's name`, o => { if (v.trim()) o.name = v.trim(); else delete o.name; });
    return true;
  }
  m = /^front\.city(Name|Weight|Tier)\.(\d+)$/.exec(k);
  if (m) {
    const c = (r.cities || [])[+m[2]];
    if (!c) return true;
    if (m[1] === 'Name') {
      const name = v.trim(), no = cityNameRefused(c, name);
      if (no) return refuse(no);
      if (name !== c.name) model.edit(c, `${nameOf(r)}: the city ${name}`, o => { o.name = name; });
    } else if (m[1] === 'Weight') {
      const raw = v.trim();
      if (raw === '') { model.edit(c, `${nameOf(r)}: ${c.name}'s weight`, o => { delete o.weight; }); return true; }
      const n = Number(raw);
      if (!isFinite(n)) return refuse('That is a number.');
      if (!(n >= 0)) return refuse('A city\'s weight is 0 or more.');                                        // (CD:1200)
      model.edit(c, `${nameOf(r)}: ${c.name}'s weight`, o => { o.weight = n; });
    } else {
      if (v && !(vocab.cityTiers || []).includes(v)) return refuse('Capital, major or minor.');               // (CD:1202-1203)
      model.edit(c, `${nameOf(r)}: ${c.name}'s tier`, o => { if (v) o.tier = v; else delete o.tier; });
    }
    return true;
  }
  m = /^front\.port\.(.+)$/.exec(k);
  if (m) {
    const side = m[1], id = v;
    if (!id) return true;
    if (!model.sideOf(side)) return refuse('Ports feed a side of this campaign.');                           // (CD:1208-1209)
    if (!portOk(id)) return refuse('A front is fed through a port or naval base, not an air base.');        // (CD:1210-1212)
    const label = `${nameOf(r)}: ${(model.base(id) || {}).name || id} feeds ${shortSide(side)}`;
    if (!r.ports || typeof r.ports !== 'object') model.set(r, 'ports', { [side]: [id] }, label);
    else model.edit(r.ports, label, o => { o[side] = (Array.isArray(o[side]) ? o[side] : []).concat([id]); });
    return true;
  }
  return false;
}
// The tick "The war starts here" (left out unticked: false, CD:1476).
export function frontTick(d) {
  const r = chosenRegion();
  if (!r || d.tick !== 'front.start') return false;
  model.set(r, 'startFront', r.startFront ? undefined : true, `${nameOf(r)}: ${r.startFront ? 'the war does not start here' : 'the war starts here'}`);
  return true;
}

// ---- Deleting a front ----
async function deleteFront(r) {
  const no = deleteRefused(r);
  if (no) return refuse(no);
  const n = (r.divisions || []).length, waves = (r.reinforcements || []).filter(x => x && x.name).map(x => x.name), cities = (r.cities || []).length;
  // (The enemy's landings and small landings with a beach in it: the game leaves them out, EnemyLandingPlaces.cs:80, :150, :166-173.)
  const beaches = ['enemyLandings', 'enemyDistractions'].flatMap(list => (model.C[list] || []).filter(e => e && e.beach && e.beach.region === r.id && !regions().some(x => x !== r && x.id === r.id)));
  const goes = [n ? plural(n, 'land unit') : '', waves.length ? `the reinforcement ${waves.length === 1 ? 'wave' : 'waves'} ${waves.join(', ')}` : '', cities ? `${cities} key ${cities === 1 ? 'city' : 'cities'}` : ''].filter(Boolean);
  if (goes.length || beaches.length) {
    const one = goes.length === 1 && (n === 1 || cities === 1 || waves.length === 1);
    const text = (goes.length ? `${nameOf(r)} holds ${goes.length > 1 ? `${goes.slice(0, -1).join(', ')} and ${goes[goes.length - 1]}` : goes[0]}: ${one ? 'it goes' : 'they go'} with it.` : '')
      + (beaches.length ? ` The enemy's ${beaches.length === 1 ? 'landing' : 'landings'} on ${beaches.map(e => e.beach.name || '?').join(', ')} ${beaches.length === 1 ? 'lands' : 'land'} in it: the game then leaves ${beaches.length === 1 ? 'it' : 'them'} out.` : '');
    const yes = await ask({ title: `Delete ${nameOf(r)}`, answers: ['DELETE', 'CANCEL'], text: text.trim() });
    if (yes !== 0 || !regions().includes(r)) return;
  }
  S.selected = null;
  S.frontEdit = null;
  stopMode(true);
  const list = regions();
  model.batch(`Delete the front ${nameOf(r)}`, () => {
    model.remove(list, r, 'Delete');
    if (!list.length) model.set(war(), 'regions', undefined, 'Delete');
  });
}

// ---- Clicks on the globe ----
// A point of a new area, start line or pocket. An area's inside the bounds (CD:1185); the others are checked as a whole at the end.
export function frontClick(g) {
  const d = S.frontDraft;
  if (!d) return;
  const p = round(g.lat, g.lon);
  if (S.frontMode === 'area' && !inBounds(p[0], p[1])) return refuse('A front\'s area lies inside the campaign\'s map.');
  if (S.frontMode === 'pocket' && !inside(chosenRegion() ? chosenRegion().area || [] : [], p[0], p[1])) return refuse('A pocket lies inside its front\'s area.');   // (CD:1197)
  d.points.push(p);
  S.openPanel(); S.redraw();
}
export function frontBack() {
  if (S.frontDraft && S.frontDraft.points.length) S.frontDraft.points.pop();
  S.openPanel(); S.redraw();
}
// Enter or a double click: the drawing made the campaign's, one step.
export async function frontDone() {
  const d = S.frontDraft, mode = S.frontMode, r = chosenRegion(), sides = model.C.sides;
  if (!d) return;
  const points = d.points.slice();
  if (mode === 'area') {
    const no = areaRefused({}, points);
    if (no) return refuse(no.replace('keeps at least 3 points', 'needs three points or more'));
    const name = await ask({ title: 'A new front', answers: ['MAKE THE FRONT', 'CANCEL'], text: 'Its name, as the land war\'s fronts will show it.',
      name: { label: 'Name', what: null, value: R.uniqueName('New front', n => regions().some(x => x.name === n)), works: t => ({ refused: String(t).trim() ? null : 'A front needs a name.' }) } });
    if (!name || S.frontDraft !== d) return;       // (the points stay: Enter again or Esc)
    const item = { id: idFor(name.trim()), name: name.trim(), area: points };
    S.frontMode = null; S.frontDraft = null;
    model.batch(`New front ${item.name}`, () => model.insert(model.list(war(), 'regions', 'Fronts'), item, `New front ${item.name}`));
    S.frontEdit = { of: item, part: 'area' };
    S.select('landRegion', item, false);
    S.say(`${item.name}: ${plural(points.length, 'point')}. Its divisions are placed in the Land units tool.`);
    return;
  }
  if (!r) return stopMode();
  if (mode === 'line') {
    const no = lineRefused(r, points);
    if (no) return refuse(no.replace('keeps at least 2 points', 'needs two points or more'));
    // (Its left the attacker's, or the first side's; its right the other: two known sides, different, CD:1189.)
    const left = model.sideOf(r.attacker) ? r.attacker : sides[0].id, right = (sides.find(x => x.id !== left) || {}).id;
    S.frontMode = null; S.frontDraft = null;
    model.set(r, 'startLine', { points, left, right }, `${nameOf(r)}: a start line`);
    S.frontEdit = { of: r, part: 'line' };
    S.say(`The start line: ${plural(points.length, 'point')}. Left of it: ${shortSide(left)}. SWAP SIDES turns it round.`);
    return;
  }
  if (mode === 'pocket') {
    const no = pocketRefused(r, points);
    if (no) return refuse(no.replace('keeps at least 3 points', 'needs three points or more'));
    const side = model.sideOf(r.attacker) ? r.attacker : sides[0].id;
    const item = { name: R.uniqueName(`${nameOf(r)} pocket`, n => (r.pockets || []).some(k => k && k.name === n)), side, polygon: points };
    S.frontMode = null; S.frontDraft = null;
    model.batch(`${nameOf(r)}: a pocket`, () => model.insert(model.list(r, 'pockets', 'Pockets'), item, `${nameOf(r)}: a pocket`));
    S.frontEdit = { of: r, part: r.pockets.indexOf(item) };
    S.say(`${item.name}: ${shortSide(side)}'s at the start. Its side is chosen in the window.`);
  }
}
// The click of + city or Add a place.
export function frontPlaceClick(g) {
  const mode = S.frontMode, p = round(g.lat, g.lon), r = chosenRegion();
  if (mode === 'mainland') {
    if (!inBounds(p[0], p[1])) return refuse('A mainland place lies inside the campaign\'s map.');            // (CD:1163-1165)
    S.frontMode = null;
    // (The new place chosen before the window is drawn again, its row shown.)
    S.frontPlace = mainland().length;
    model.set(war(), 'mainland', mainland().concat([p]), 'A mainland place');
    S.say(`A mainland place ${placeName(p)}.`);
    S.openPanel(); S.redraw();
    const row = document.querySelector(`#panelBody [data-act="pickPlace"][data-arg="${S.frontPlace}"]`);
    if (row) row.scrollIntoView({ block: 'nearest' });
    return;
  }
  if (mode === 'city' && r) {
    if (!inside(r.area || [], p[0], p[1])) return refuse(`A city of ${nameOf(r)} stands inside its area.`);  // (CD:1200)
    S.frontMode = null;
    const name = R.uniqueName('New city', n => model.index().cities.some(c => c && c.name === n));            // (CD:1204-1205, :1277-1278)
    const c = { name, lat: p[0], lon: p[1], weight: LW().cityWeight == null ? 1 : LW().cityWeight };
    model.batch(`${nameOf(r)}: the city ${name}`, () => model.insert(model.list(r, 'cities', 'Cities'), c, `${nameOf(r)}: the city ${name}`));
    S.say(`${name} placed: give it its name and weight.`);
    // (Its name in the window, ready to be typed over.)
    const box = document.querySelector(`#panelBody [data-key="front.cityName.${r.cities.indexOf(c)}"]`);
    if (box) { box.focus(); box.select(); }
  }
}

// ---- The chosen part's points ----
function setPart(r, part, next, label) {
  if (part === 'line') return model.edit(r.startLine, label, o => { o.points = next; });
  if (typeof part === 'number') return model.edit(r.pockets[part], label, o => { o.polygon = next; });
  return model.set(r, 'area', next, label);
}
function partRefused(r, part, next) {
  if (part === 'line') return lineRefused(r, next);
  if (typeof part === 'number') return pocketRefused(r, next);
  return areaRefused(r, next);
}
const partWord = part => part === 'line' ? 'the start line' : typeof part === 'number' ? 'a pocket' : 'its area';
export function moveFrontPoint(i, lat, lon) {
  const r = chosenRegion(), part = target(), list = partPoints(r, part);
  if (!r || !list[i]) return;
  const next = list.map(p => p.slice());
  next[i] = round(lat, lon);
  const no = partRefused(r, part, next);
  if (no) return refuse(no);
  setPart(r, part, next, `${nameOf(r)}: ${partWord(part)}, a point moved`);
}
export function removeFrontPoint(i) {
  const r = chosenRegion(), part = target(), list = partPoints(r, part);
  if (!r || !list[i]) return;
  const next = list.filter((p, k) => k !== i).map(p => p.slice());
  const no = partRefused(r, part, next);
  if (no) return refuse(no);
  S.hovered = null;
  setPart(r, part, next, `${nameOf(r)}: ${partWord(part)}, a point taken out`);
}
// A click on an edge of the chosen part (a leg of the start line), within 6 pixels: a point put there. Returns whether it did (or refused).
const P = [0, 0, 0];
export function frontEdgeClick(g) {
  const r = chosenRegion(), part = target(), list = partPoints(r, part);
  if (!r || list.length < 2) return false;
  const closed = part !== 'line', n = closed ? list.length : list.length - 1;
  let best = null, reach = 6;
  for (let i = 0; i < n; i++) {
    const a = list[i], b = list[(i + 1) % list.length];
    Globe.project(a[0], model.cont(a[1]), P);
    if (P[2] <= 0.02) continue;
    const ax = P[0], ay = P[1];
    Globe.project(b[0], model.cont(b[1]), P);
    if (P[2] <= 0.02) continue;
    const dx = P[0] - ax, dy = P[1] - ay, len = dx * dx + dy * dy || 1;
    const k = Math.max(0, Math.min(1, ((g.x - ax) * dx + (g.y - ay) * dy) / len)), dist = Math.hypot(ax + k * dx - g.x, ay + k * dy - g.y);
    if (dist < reach && k > 0.02 && k < 0.98) { reach = dist; best = i + 1; }
  }
  if (best == null) return false;
  const next = list.map(p => p.slice());
  next.splice(best, 0, round(g.lat, g.lon));
  const no = partRefused(r, part, next);
  if (no) { refuse(no); return true; }
  setPart(r, part, next, `${nameOf(r)}: ${partWord(part)}, a point added`);
  return true;
}
// A city of the chosen front with no station dragged: inside the area (CD:1200). A city with a station is not dragged here.
export function moveFrontCity(c, lat, lon) {
  const r = chosenRegion();
  if (!r || !(r.cities || []).includes(c) || L.stationOfCity(c)) return;
  const p = round(lat, lon);
  if (!inside(r.area || [], p[0], p[1])) return refuse(`${c.name} stands inside ${nameOf(r)}'s area (the game refuses a front's city outside it).`);
  model.edit(c, `${nameOf(r)}: ${c.name} moved`, o => { o.lat = p[0]; o.lon = p[1]; });
}
export function moveMainland(i, lat, lon) {
  const list = mainland();
  if (!list[i]) return;
  const p = round(lat, lon);
  if (!inBounds(p[0], p[1])) return refuse('A mainland place lies inside the campaign\'s map.');            // (CD:1163-1165)
  model.set(war(), 'mainland', list.map((q, k) => (k === i ? p : q)), 'A mainland place moved');
}
export function removeMainland(i) {
  const list = mainland();
  if (!list[i]) return;
  S.hovered = null;
  if (S.frontPlace === i) S.frontPlace = null;
  const next = list.filter((q, k) => k !== i);
  model.set(war(), 'mainland', next.length ? next : undefined, 'A mainland place taken out');
}

// ---- What the globe draws while the tool is open (draw.js) ----
// { chosen, part, others: [region], line, pockets, cities: [{ ref, fixed }], ports: [{ base, sides: [side] }], places: [[lat, lon]] | null, draft }
export function frontsShown() {
  if (S.tool !== 'fronts' || !war()) return null;
  const chosen = S.frontTab === 'mainland' ? null : chosenRegion(), part = target();
  const out = { chosen, part, others: regions().filter(r => r && r !== chosen), cities: [], ports: [], portIds: new Set(), places: S.frontTab === 'mainland' ? mainland() : null,
                place: chosenPlace(), draft: drawing() ? { mode: S.frontMode, points: S.frontDraft.points } : null };
  if (chosen) {
    for (const c of chosen.cities || []) if (c && typeof c.lat === 'number' && typeof c.lon === 'number') out.cities.push({ ref: c, fixed: !!L.stationOfCity(c) });
    const by = new Map();
    for (const [side, list] of Object.entries(chosen.ports && typeof chosen.ports === 'object' ? chosen.ports : {}))
      for (const id of Array.isArray(list) ? list : []) { const b = model.base(id); if (b) { if (!by.has(b)) by.set(b, []); by.get(b).push(side); } }
    for (const [base, sides] of by) { out.ports.push({ base, sides }); out.portIds.add(base.id); }
  }
  return out;
}
