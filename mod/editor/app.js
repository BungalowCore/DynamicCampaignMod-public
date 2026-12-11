// The campaign editor: the page around the globe. It reads the campaign and the game's maps from the host (api.js), holds the
// campaign in the model (model.js), draws it (globe.js, draw.js), opens one tool window at a time (panels/), and asks the host to
// check and to save. The look is the design pages' (tools/GlobeEditor).

import { Globe } from './globe.js';
import { api } from './api.js';
import { setVocab } from './vocab.js';
import { model } from './model.js';
import * as maps from './maps.js';
import { land, sea } from './maps.js';
import * as R from './rules.js';
import { S, esc, sideColour } from './state.js';
import { setCanvas, paint, basesNear, forgetLayout } from './draw.js';
import { setup, moveTap } from './panels/campaign.js';
import { textsWindow } from './panels/texts.js';
import { tablesWindow, moveStart, moveOrder } from './panels/tables.js';
import { trafficPanel, chosenLine, kindOf as trafficKindOf, stopTraffic, trafficClick, trafficBack, trafficDone, moveTrafficPoint, removeTrafficPoint, trafficLegClick } from './panels/traffic.js';
import { territoriesPanel, shapeKind, shapeRefusal, chosenShape, inCampaign as shapeInCampaign, stopShape, shapeClick, shapeBack, shapeDone, moveShapePoint, removeShapePoint, shapeEdgeClick } from './panels/shapes.js';
import { patrols, chooseForce, stopRoute, routeClick, routeBack, routeDone, moveRoutePoint, removeRoutePoint, legClick } from './panels/patrols.js';
import { opening, openingBase, openingPlace } from './panels/opening.js';
import { sectors, supply, sketchClick, sketchBack, sketchDone, movePoint, removePoint, edgeClick, lanesKey, previewKey } from './panels/sea.js';
import { bases, placeBase, moveBase, moveRunway, turnRunway, runwayOf, bearing } from './panels/bases.js';
import { forces, dropForce } from './panels/forces.js';
import { landUnits, rail, dropDivision, placeDivision, placeStation, railClick, crossingClick, lineAt, liftTrack, moveNode, removeNode } from './panels/land.js';
import { front, strokeStart, strokeTo, strokeEnd, strokeCancel, painting, canPaint, giveCountry } from './panels/front.js';
import * as L from './landwar.js';
import { check } from './panels/check.js';
import { morph } from './morph.js';
import { ask } from './dialog.js';
import { setupNotes, writeNote, readNote, closeNote, mergeNotes, keepNotes } from './notes.js';
import * as quick from './quicksave.js';
import * as edits from './edits.js';
import { startBridge } from './bridge.js';
import { theatreDown, theatreMove, theatreUp, theatreHover, dragging as theatreDragging, stopDrawing, cursorFor } from './theatre.js';
import { setupNew, openNew, escape as newEscape } from './panels/newcampaign.js';
import { frontsPanel, chosenRegion, regions as frontRegions, frontRefusal, drawing as frontDrawing, placing as frontPlacing, stopMode as stopFront, frontClick, frontBack, frontDone,
         frontPlaceClick, moveFrontPoint, removeFrontPoint, frontEdgeClick, moveFrontCity, moveMainland, removeMainland } from './panels/fronts.js';

const $ = id => document.getElementById(id);
const map = $('map');
const RAD = Globe.RAD, view = Globe.view;
const PANELS = { setup, sectors, patrols, traffic: trafficPanel, supply, bases, forces, land: landUnits, front, rail, fronts: frontsPanel, opening, territories: territoriesPanel, check };
const HOME = { base: 'bases', force: 'forces', fleet: 'sectors', division: 'land', corps: 'land', patrol: 'patrols', node: 'rail', place: 'rail', sector: 'sectors', strait: 'sectors', invasion: 'opening', traffic: 'traffic',
               territory: 'territories', startArea: 'land', landRegion: 'fronts' };
// ((P2c part 2) The handles carried like a point: the cable tap, a runway's, a traffic line's points, a Career start's place and its first order's.
// ((P2c part 3) And the chosen territory's or start area's points.)
// ((P2d part 3) The chosen front's points, its cities with no station, the mainland places; the Tables window's places on the globe (a
// country's supply places, a key city with no station).)
const HANDLES = new Set(['tap', 'runwayMid', 'runwayTurn', 'trafficPoint', 'startHandle', 'orderHandle', 'shapePoint', 'frontPoint', 'frontCity', 'mainlandPoint', 'tablePoint']);
const LAYERS = [['MAP', ['graticule', 'Graticule'], ['borders', 'Country borders'], ['grid', 'Hex grid'], ['sides', 'Land sides'], ['front', 'Front line'], ['sectors', 'Sea sectors'], ['names', 'Names'], ['notes', 'Notes']],
                ['FORCES', ['bases', 'Bases'], ['atSea', 'Forces at sea'], ['land', 'Land units'], ['rail', 'Railways'], ['patrols', 'Patrol routes'], ['opening', 'Opening moves'], ['supply', 'Supply']]];
let revision = 0, landAsked = false;
// (What of the land map's inputs the page itself changes: the theatre, the countries on land, the grid's centre. The host's "stale"
// answers for the file on disk; this, for the page's own changes since it was read or saved.)
const landKey = () => JSON.stringify([model.C.bounds, model.C.landNations || null, model.C.landGridOrigin || null]);
let landSaved = '';
// ((P2c part 3) The land war's start areas the land map on the page was given its owners for (the host's, from the file).)
const areasKey = () => JSON.stringify(((model.C.landWar || {}).startAreas) || null);
let areasShown = '';

// ---- The rail's tools ----
const TOOLS = [
  ['CAMPAIGN'],
  ['setup', 'Setup', 'Name, date, sides and nations, rules', '<path d="M4 7h9M17 7h3M4 12h3M11 12h9M4 17h11M19 17h1"/><circle cx="15" cy="7" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="17" r="2"/>'],
  ['texts', 'Briefings and texts', 'Briefings, messages, medals, commanders, reports', '<path d="M7 3h8l4 4v14H7zM15 3v4h4M10 12h6M10 16h6"/>'],
  // ((Campaign editor 1.1, P2b) The Tables window: a wide window of its own, as Texts is.)
  ['tables', 'Tables', 'Ranks, what can be bought, prices, yards, air wings, war will', '<rect x="4" y="5" width="16" height="14"/><path d="M4 10h16M4 14.5h16M10 5v14"/>'],
  ['SEA'],
  ['sectors', 'Sea sectors and fleets', 'Draw the sectors, give them to fleets', '<path d="M3 6l6-2 6 3 6-2v13l-6 2-6-3-6 2zM9 4v13M15 7v13"/>'],
  ['patrols', 'Patrol routes', 'Where each group patrols', '<path d="M6 16c1-7 5-3 7-7s3-3 5-3"/><circle cx="5" cy="18" r="2"/><circle cx="19" cy="6" r="2"/>'],
  // ((Campaign editor 1.1, P2c part 2) The neutral traffic of a battle: shipping lanes and airways.)
  ['traffic', 'Traffic', 'Shipping lanes and airways', '<path d="M3 17c4-1 6-6 9-6s5 3 9 2" stroke-dasharray="2.500 2"/><path d="M4 8l7-3 9 2M15 4l5 3-4 3"/>'],
  ['supply', 'Supply', 'Depots, and who feeds whom', '<path d="M4 8l8-4 8 4v8l-8 4-8-4zM4 8l8 4 8-4M12 12v8"/>'],
  ['FORCES'],
  ['bases', 'Bases', 'Ports and airfields', '<circle cx="12" cy="5" r="2"/><path d="M12 7v13M8 11h8M5 14c0 4 3 6 7 6s7-2 7-6"/>'],
  ['forces', 'Naval and air forces', 'Task forces, submarines, squadrons', '<path d="M3 16h18l-2.500 4h-13zM7 16v-4h10v4M10 12V8h4v4M12 8V5"/>'],
  ['land', 'Land units', 'Corps and divisions', '<rect x="4" y="7" width="16" height="10"/><path d="M4 7l16 10M20 7 4 17"/>'],
  ['LAND'],
  ['front', 'Front line', 'Paint whose ground it is', '<path d="M12 3c-3 3 3 5 0 9s3 5 0 9M5 7l3 2-3 2M19 13l-3 2 3 2"/>'],
  ['rail', 'Railways', 'Stations and track', '<path d="M8 3v18M16 3v18M8 7h8M8 12h8M8 17h8"/>'],
  // ((Campaign editor 1.1, P2d part 3) The land war's regions and its mainland places.)
  ['fronts', 'Fronts', 'Where the land war is set, mainland places', '<path d="M4 7l7-3 9 3-1 11-8 3-7-4z"/><path d="M10 4.500l2 5-2 4 2 6.500" stroke-dasharray="2 1.500"/>'],
  ['WAR'],
  ['opening', 'Opening moves', 'Landings under way, ground already taken', '<path d="M4 19c1-8 6-12 14-12M14 4l4 3-3 4"/>'],
  // ((Campaign editor 1.1, P2c part 3) Each side's home land.)
  ['territories', 'Territories', 'Each side\'s home land', '<path d="M4 8l6-4 8 3 2 8-6 6-8-3z"/><path d="M11 17V9h4l-1 1.500 1 1.500h-4"/>'],
];

function buildRail() {
  const rail = $('rail');
  rail.innerHTML = TOOLS.map((t, i) => t.length === 1 ? (i ? '<hr>' : '') + `<small>${t[0]}</small>`
    : `<button data-tool="${t[0]}" aria-label="${esc(t[1])}" data-tip="${esc(t[1])}" data-more="${esc(t[2])}"><svg viewBox="0 0 24 24">${t[3]}</svg></button>`).join('') + '<div class="gap"></div>';
  rail.onclick = e => {
    const b = e.target.closest('button');
    if (b && model.C)
      setTool(S.tool === b.dataset.tool ? null : b.dataset.tool);
  };
  rail.onmousemove = e => {
    const b = e.target.closest('button');
    if (!b)
      return hideTip();
    const box = b.getBoundingClientRect();
    showTip(60, box.top + 4, b.dataset.tip, model.C ? b.dataset.more : NEEDS_CAMPAIGN);
  };
  rail.onmouseleave = hideTip;
}

// (With no campaign open (the start screen) the tools that work on one are greyed, saying why.)
const NEEDS_CAMPAIGN = 'Open or make a campaign first';
function gate() {
  const none = !model.C;
  for (const b of $('rail').querySelectorAll('button')) b.classList.toggle('off', none);
  for (const id of ['notesButton', 'layersButton', 'checkStat']) {
    const el = $(id);
    if (!('own' in el.dataset)) el.dataset.own = el.title || '';
    el.classList.toggle('off', none);
    el.title = none ? NEEDS_CAMPAIGN : el.dataset.own;
  }
}

function showTip(x, y, text, more) {
  const tip = $('tip');
  tip.innerHTML = esc(text) + (more ? `<small>${esc(more)}</small>` : '');
  tip.style.display = 'block';
  tip.style.left = Math.min(x, innerWidth - tip.offsetWidth - 8) + 'px';
  tip.style.top = y + 'px';
}
function hideTip() { $('tip').style.display = 'none'; }

// A message in the status bar, held a while against the pointer's own readings: a refusal (stop) in red, anything else in sand.
let heldUntil = 0;
function say(text, stop) {
  const where = $('where');
  // (Cleared means gone: a message said no longer shows until the pointer's next reading.)
  if (!text) { heldUntil = 0; if (where.className) where.textContent = ''; where.className = ''; return; }
  where.className = 'said' + (stop ? ' stop' : '');
  where.innerHTML = `<b>${esc(text)}</b>`;
  heldUntil = performance.now() + (stop ? 6000 : 4500);
}

// ---- The top strip ----
function stats() {
  // (The start screen: no campaign open, the strip empty.)
  if (!model.C) {
    $('title').textContent = 'No campaign open';
    document.title = 'Campaign Editor';
    for (const id of ['sDate', 'sSides', 'sBases', 'sBases2', 'sForces', 'sForces2', 'sLand', 'sLand2', 'sFleets', 'sFleets2', 'sCheck', 'sCheck2']) $(id).textContent = '—';
    $('sCheck').className = '';
    gate();
    buttons();
    return;
  }
  gate();
  const C = model.C, ix = model.index();
  $('title').textContent = String(C.name || model.folder).replace(/^DCM /, '');
  document.title = String(C.name || model.folder).replace(/^DCM /, '') + ' · Campaign Editor';
  const start = new Date(C.start);
  $('sDate').textContent = isNaN(start) ? '?' : start.toISOString().slice(0, 10);
  $('sSides').textContent = (C.sides || []).map(s => s.aiOnly ? 'AI' : 'playable').join(' · ');
  const all = C.bases || [];
  $('sBases').textContent = all.length;
  $('sBases2').textContent = `${all.filter(b => b.depot).length} depots · ${all.filter(b => b.captured).length} taken`;
  $('sForces').textContent = (C.forces || []).length;
  $('sForces2').textContent = `${(C.forces || []).filter(f => f.at).length} at sea · ${(C.patrols || []).length} patrols`;
  $('sLand').textContent = ix.divisions.length;
  $('sLand2').textContent = `${ix.corps.size} corps and armies`;
  $('sFleets').textContent = (C.fleets || []).length;
  $('sFleets2').textContent = `${model.regions ? R.regionList().length : sea.sectors.length} sea sectors`;

  S.problems = R.problems({ isLand: maps.isLand, ownerAt: maps.ownerAt, sectors: sea.none ? null : sea.sectors,
                             landStale: land.stale || landKey() !== landSaved, sectorsStale: sea.stale || (!!model.regions && previewKey() !== previewSaved), landMissing: landAsked && land.none,
                             onEnemyLand: L.onEnemyLand, linksWithNoRoute: L.linksWithNoRoute });
  const a = S.check.answer, errors = a ? (a.errors || []).length : 0, warnings = a ? (a.warnings || []).length : 0;
  const stops = errors + S.problems.filter(p => p.stop).length, total = errors + warnings + S.problems.length;
  const cell = $('sCheck');
  cell.textContent = stops ? `${stops} to fix` : total ? `${total} to look at` : a && !S.check.stale ? 'Ready to play' : 'Not checked yet';
  cell.className = stops ? 'stop' : total ? 'bad' : a && !S.check.stale ? 'ok' : '';
  $('sCheck2').textContent = S.check.busy ? 'asking the game…' : a && S.check.stale ? 'changed since the game looked' : 'by the game\'s own rules';
  buttons();
}

function buttons() {
  const undo = $('undo'), redo = $('redo'), n = model.changes();
  undo.disabled = !model.canUndo() || painting();
  redo.disabled = !model.canRedo() || painting();
  undo.title = model.canUndo() ? `Undo: ${model.undoLabel()} (Ctrl+Z)` : 'Nothing to undo (Ctrl+Z)';
  redo.title = model.canRedo() ? `Redo: ${model.redoLabel()} (Ctrl+Y)` : 'Nothing to redo (Ctrl+Y)';
  $('changes').textContent = n ? `${n} change${n === 1 ? '' : 's'} not saved` : '';
  const copy = !!model.C && !model.mine && !S.info.writeShipped, save = $('save');
  save.disabled = saving || !model.C;
  save.textContent = copy ? 'SAVE AS MY OWN COPY' : 'SAVE';
  save.title = !model.C ? 'No campaign is open' : copy ? 'The mod\'s own campaigns stay as they are: this saves yours, beside them, ready to play' : saveTitle();
  $('ownBadge').textContent = copy ? 'THE MOD\'S OWN CAMPAIGN' : '';
}

// (Where SAVE writes, by the host (/api/info "host"): the game's, where the game finds it (the player's own
// campaigns folder, Core/Data/MyCampaigns); the developers' host names its folders (/api/info "playerRoot", "shippedRoot"): its drafts for a
// player's campaign, the mod's own folder for a shipped one it may write.
function saveTitle() {
  const info = S.info || {};
  if (info.host !== 'dev') return 'Writes the campaign where the game finds it (Ctrl+S)';
  const root = model.mine ? info.playerRoot : info.shippedRoot, folder = model.mine ? String(model.folder || '').replace(/^mine\./, '') : model.folder;
  const where = root ? `${root}\\${folder}` : model.mine ? 'the developers\' drafts folder' : 'the mod\'s own campaign folder';
  return `${model.mine ? 'Writes the campaign into the drafts folder' : 'Writes the mod\'s own campaign file'}: ${where} (Ctrl+S)`;
}

// ---- Drawing ----
let asked = false;
function redraw() {
  if (asked)
    return;
  asked = true;
  requestAnimationFrame(() => { asked = false; paint(); });
}

let flight = 0;
function fly(lat, lon, ppd) {
  const from = { lat: view.lat, lon: view.lon, ppd: view.ppd }, id = ++flight, t0 = performance.now();
  const to = Math.max(Globe.smallest(), Math.max(view.ppd, ppd || 0));
  // ((P2c part 2) With the Tables window standing aside on the left (Career starts), the place comes to the middle of the globe that shows.)
  const tb = $('tables');
  if (tb.classList.contains('open') && tb.classList.contains('docked')) {
    const m = map.getBoundingClientRect(), b = tb.getBoundingClientRect(), x = (Math.max(b.right, m.left) + m.right) / 2 - m.left;
    view.lat = lat; view.lon = lon; view.ppd = to;
    Globe.bring({ lat, lon }, x, m.height / 2);
    lat = view.lat; lon = view.lon;
    Object.assign(view, from);
  }
  const dLon = ((lon - from.lon + 540) % 360) - 180;
  const step = now => {
    if (id !== flight) return;
    const t = Math.min(1, (now - t0) / 450), k = t * t * (3 - 2 * t);
    view.lat = from.lat + (lat - from.lat) * k;
    view.lon = from.lon + dLon * k;
    view.ppd = from.ppd * Math.pow(to / from.ppd, k);
    paint();
    if (t < 1) requestAnimationFrame(step);
  };
  requestAnimationFrame(step);
}

// ---- The status bar ----
const dms = (v, pos, neg, pad) => Math.abs(v).toFixed(2).padStart(pad, '0') + '°' + (v < 0 ? neg : pos);
function describe(g) {
  if (!g)
    return 'Space';
  const C = model.C, east = ((g.lon + 540) % 360) - 180;
  const parts = [`<b>${dms(g.lat, 'N', 'S', 5)} ${dms(east, 'E', 'W', 6)}</b>`];
  if (!R.insideBounds(g.lat, g.lon))
    return parts[0] + ' · outside the theatre';
  const c = maps.cellAt(g.lat, g.lon);
  if (c >= 0) {
    const o = land.owner[c];
    parts.push(esc(land.countries[land.country[c]] || ''), `hex ${esc(land.ids[c])}`,
      o ? `held by <b style="color:${model.colourOfNo(o) === 1 ? '#80e0ff' : '#ff8080'}">${esc(C.sides[o - 1].name)}</b>` : 'no side');
  } else {
    const s = maps.sectorAt(g.lat, g.lon, true);
    if (s) {
      const fleets = (C.fleets || []).filter(f => (f.regions || []).includes(s.id));
      parts.push(esc(s.name), fleets.map(f => `<span style="color:${sideColour(model.tint(f.side))}">${esc(f.name)}</span>`).join(' · '));
    } else if (maps.isLand(g.lat, g.lon))
      parts.push('land outside the war');
  }
  return parts.filter(Boolean).join(' · ');
}

// ---- The pointer ----
function place(e) {
  const box = map.getBoundingClientRect(), x = e.clientX - box.left, y = e.clientY - box.top;
  const g = Globe.unproject(x, y);
  return g ? { lat: g.lat, lon: model.cont(g.lon), x, y } : null;
}
const overMap = e => { const box = map.getBoundingClientRect(); return e.clientX >= box.left && e.clientX < box.right && e.clientY >= box.top && e.clientY < box.bottom; };

let pan = null, carry = null;     // pan: { g, x, y, moved, later: what a click without a pan does, or null }; carry: a base or force being dragged, { kind, ref, x, y, moved, fromList }

// Where a force carried here would dock: a base it can use within reach, else a base of the other side there (which refuses it).
function dockFor(f, x, y) {
  const fits = basesNear(x, y, 14, b => R.fitsBase(f, b))[0];
  if (fits) return fits;
  const any = basesNear(x, y, 14)[0];
  return any && any.side !== f.side ? any : null;
}

map.addEventListener('contextmenu', e => e.preventDefault());
map.addEventListener('mousedown', e => {
  // (The start screen, no campaign open: the globe turns, and a new campaign's theatre is drawn.)
  if (!model.C) {
    const g0 = place(e);
    if (e.button === 0 && S.theatreDraw && g0) { e.preventDefault(); theatreDown(g0); return; }
    pan = { g: g0, x: e.clientX, y: e.clientY, moved: false, later: null };
    return;
  }
  const g = place(e);
  // (A theatre being drawn takes the left button whatever tool is open: Setup's or a new campaign's.)
  if (e.button === 0 && S.theatreDraw && g) { e.preventDefault(); theatreDown(g); return; }
  // (Notes come first: a pin is read wherever it is clicked; with NOTES on, a click anywhere else pins a new one.)
  if (e.button === 0 && S.hovered && S.hovered.kind === 'note') { readNote(S.hovered.ref, S.hovered.x, S.hovered.y); return; }
  if (e.button === 0 && S.noteMode && g) { e.preventDefault(); writeNote(g); return; }     // (no default: it would take the focus off the box)
  if (e.button === 0 && $('noteWin').classList.contains('open')) closeNote();
  if (e.button === 0 && S.tool === 'front' && g && canPaint()) {
    if (S.countryMode) { giveCountry(g); return; }
    if (strokeStart(g)) { buttons(); return; }
  }
  if (e.button === 0 && S.tool === 'bases' && S.placing && g) {
    placeBase(S.placing, g);
    return;
  }
  // (The sea's drawing: a click adds a point, the second click of a double-click closes the area; reshaping drags the chosen
  // sector's or strait's points, and a click on its edge adds one.)
  if (e.button === 0 && g && S.tool === 'sectors' && S.seaMode && S.seaMode !== 'reshape') {
    e.preventDefault();
    if (e.detail >= 2) sketchDone(); else sketchClick(g);
    return;
  }
  // (A click that puts something in place, a point on an edge or a leg, or a base for Opening moves, waits for the button to come up
  // without a pan: pressing near one to drag the globe must not change the campaign.)
  let later = null;
  if (e.button === 0 && g && S.tool === 'sectors' && S.seaMode === 'reshape') {
    if (S.hovered && S.hovered.kind === 'vertex') {
      carry = { kind: 'vertex', ref: S.hovered.ref, label: S.hovered.name, x: e.clientX, y: e.clientY, moved: false, fromList: false };
      return;
    }
    later = () => edgeClick(g);
  }
  // (Patrol routes: New route takes a group at sea from the globe, then the route's points; the chosen route's points are dragged, and a
  // click on one of its legs puts a point there.)
  if (e.button === 0 && g && S.tool === 'patrols') {
    const h = S.hovered;
    if (S.routeMode === 'pick' && h && h.kind === 'force') { chooseForce(h.ref); return; }
    if (S.routeMode === 'pick' && h) { say('Click a group of ships at sea, or choose one in the window.', true); return; }
    if (S.routeMode === 'points') { e.preventDefault(); routeClick(g); return; }
    if (h && h.kind === 'routePoint') { carry = { kind: 'routePoint', ref: h.ref, label: h.name, x: e.clientX, y: e.clientY, moved: false, fromList: false }; return; }
    if (!S.routeMode) later = () => legClick(g);
  }
  // (Opening moves: a beach or a point at sea for the open form, or a base for the landing's target or the base taken.)
  if (e.button === 0 && g && S.tool === 'opening') {
    if (openingPlace(g)) return;
    // (The base nearest the click, whatever else is drawn over it: a land unit's counter often is.)
    const b = S.hovered && S.hovered.kind === 'base' ? S.hovered.ref : basesNear(g.x, g.y, 14)[0];
    if (b) later = () => openingBase(b);
  }
  // ((P2c part 2) Traffic: a new line's points clicked; the chosen line's points dragged, a click on one of its legs puts a point there.)
  if (e.button === 0 && g && S.tool === 'traffic') {
    const h = S.hovered;
    if (S.trafficMode === 'points') { e.preventDefault(); trafficClick(g); return; }
    if (h && h.kind === 'trafficPoint') { carry = { kind: 'trafficPoint', ref: h.ref, label: h.name, x: e.clientX, y: e.clientY, moved: false, fromList: false }; return; }
    later = () => trafficLegClick(g);
  }
  // ((P2c part 3) Territories and the Land tool's start areas: a new one's points clicked (a double click closes it); the chosen one's points
  // dragged, a click on one of its edges puts a point there.)
  if (e.button === 0 && g && shapeKind() && !S.landMode) {
    const h = S.hovered;
    if (S.shapeMode === 'draw') { e.preventDefault(); if (e.detail >= 2) shapeDone(); else shapeClick(g); return; }
    if (h && h.kind === 'shapePoint') { carry = { kind: 'shapePoint', ref: h.ref, label: h.name, x: e.clientX, y: e.clientY, moved: false, fromList: false }; return; }
    if (chosenShape()) later = () => shapeEdgeClick(g);
  }
  // ((P2d part 3) Fronts: a new area's, start line's or pocket's points clicked (a double click ends it); + city and Add a place take the next
  // click (without a pan); the chosen part's points, the front's cities with no station and the mainland places dragged; a click on an edge of
  // the chosen part puts a point there.)
  if (e.button === 0 && g && S.tool === 'fronts') {
    const h = S.hovered;
    if (frontDrawing()) { e.preventDefault(); if (e.detail >= 2) frontDone(); else frontClick(g); return; }
    if (frontPlacing()) later = () => { frontPlaceClick(g); return true; };
    else if (h && (h.kind === 'frontPoint' || h.kind === 'frontCity' || h.kind === 'mainlandPoint')) { carry = { kind: h.kind, ref: h.ref, label: h.name, x: e.clientX, y: e.clientY, moved: false, fromList: false }; return; }
    else if (h && h.kind === 'frontCityFixed') later = () => true;      // (a city with a station: named by the pointer's tip, nothing to choose)
    else if (chosenRegion() && S.frontTab !== 'mainland') later = () => frontEdgeClick(g);
  }
  // ((P2d part 3) The Tables window's places on the globe: dragged, a click adds one (a country's supply places).)
  if (e.button === 0 && g && S.tool === 'tables' && tablesWindow.globeEdit()) {
    const h = S.hovered;
    if (h && h.kind === 'tablePoint') { carry = { kind: h.kind, ref: h.ref, label: h.name, x: e.clientX, y: e.clientY, moved: false, fromList: false }; return; }
    later = () => { tablesWindow.globeClick(g); return true; };
  }
  // ((P2c part 2) The Tables window's Career starts beside the globe: the open start's place and its order's dragged by their squares; a click
  // picks the order's place (PICK ON THE GLOBE), or opens the start clicked.)
  // ((P2d part 2) Key cities' + ADD A CITY: the window stands away and the click (without a pan) places the new city.)
  if (e.button === 0 && g && S.tool === 'tables' && tablesWindow.cityPicking()) later = () => { tablesWindow.pickCity(g); return true; };
  if (e.button === 0 && g && S.tool === 'tables' && tablesWindow.startsShown()) {
    const h = S.hovered;
    if (h && (h.kind === 'startHandle' || h.kind === 'orderHandle')) { carry = { kind: h.kind, ref: h.start, label: h.name, x: e.clientX, y: e.clientY, moved: false, fromList: false }; return; }
    if (S.orderPick) later = () => { tablesWindow.pickOrderPlace(g); return true; };
    else if (h && h.kind === 'careerStart') later = () => { tablesWindow.openOrder(h.start, false); return true; };
    else later = () => true;      // (nothing here is chosen by a click on the globe)
  }
  if (e.button === 0 && g && S.tool === 'rail' && S.landMode === 'crossing') return crossingClick(g, g.x, g.y);
  // (The land tools' click modes: a new division, a new station, laying and lifting track.)
  if (e.button === 0 && g && S.landMode && (S.tool === 'land' || S.tool === 'rail')) {
    if (S.landMode === 'division') return placeDivision(g);
    if (S.landMode === 'station') return placeStation(g, g.x, g.y);
    if (S.landMode === 'line') return railClick(g, g.x, g.y);
    if (S.landMode === 'erase') {
      const segment = lineAt(g.x, g.y);
      if (segment) { S.doomed = null; liftTrack(segment); } else say('No track here.', true);
      return;
    }
  }
  const h = S.hovered;
  // ((P2c) Setup's cable tap, the chosen airfield's runway: carried like a point.)
  if (e.button === 0 && h && (h.kind === 'tap' && S.tool === 'setup' || (h.kind === 'runwayMid' || h.kind === 'runwayTurn') && S.tool === 'bases')) {
    carry = { kind: h.kind, ref: h.kind === 'tap' ? h.ref : h.base, label: h.name, x: e.clientX, y: e.clientY, moved: false, fromList: false };
    return;
  }
  if (e.button === 0 && h && (h.kind === 'base' && S.tool === 'bases' || h.kind === 'force' && S.tool === 'forces' || h.kind === 'division' && S.tool === 'land' || h.kind === 'node' && S.tool === 'rail')) {
    carry = { kind: h.kind, ref: h.top || h.ref, pick: h.ref, x: e.clientX, y: e.clientY, moved: false, fromList: false };
    return;
  }
  pan = { g, x: e.clientX, y: e.clientY, moved: false, later };
});

// A row of a list carried onto the globe (a base to move it, a force to dock it or put it to sea).
$('panelBody').addEventListener('mousedown', e => {
  const row = e.target.closest('[data-drag]');
  if (!row || e.button !== 0) return;
  const kind = row.dataset.drag, ix = model.index();
  const ref = kind === 'base' ? model.base(row.dataset.base) : kind === 'force' ? model.force(row.dataset.force)
    : kind === 'node' ? ix.nodes.get(row.dataset.node)
    : kind === 'division' ? (row.dataset.loose != null ? ix.divisions[+row.dataset.loose] : (() => { const [id, i] = (row.dataset.division || '').split(':'), c = ix.corps.get(id); return c && c.divisions[+i]; })())
    : null;
  if (ref) carry = { kind, ref, pick: ref, x: e.clientX, y: e.clientY, moved: false, fromList: true };
});

addEventListener('mousemove', e => {
  if (!model.C) {
    if (theatreDragging()) { const g = overMap(e) ? place(e) : null; if (g) theatreMove(g); }
    else if (pan) panTo(e);
    else if (e.target === map && S.theatreDraw) { const g = place(e); if (theatreHover(g)) redraw(); map.style.cursor = cursorFor(S.theatreDraw.hover); }
    return;
  }
  if (painting()) {
    const g = overMap(e) ? place(e) : null;
    if (g) strokeTo(g);
    return;
  }
  if (theatreDragging()) {
    const g = overMap(e) ? place(e) : null;
    if (g) theatreMove(g);
    return;
  }
  if (carry) {
    if (Math.hypot(e.clientX - carry.x, e.clientY - carry.y) > 4) carry.moved = true;
    if (!carry.moved) return;
    e.preventDefault();
    const ghost = $('ghost');
    ghost.style.display = 'block';
    ghost.textContent = carry.label || carry.ref.name;
    ghost.style.left = e.clientX + 14 + 'px';
    ghost.style.top = e.clientY + 10 + 'px';
    hideTip();
    const g = overMap(e) ? place(e) : null;
    if (!g) { S.moving = null; S.hovered = null; redraw(); return; }
    if (carry.kind === 'base' || carry.kind === 'vertex' || carry.kind === 'routePoint' || (HANDLES.has(carry.kind) && carry.kind !== 'runwayMid' && carry.kind !== 'runwayTurn'))
      S.moving = { kind: carry.kind, ref: carry.ref, lat: g.lat, lon: g.lon };
    // ((P2c) A runway's handle: the base it is of, never its "ref", which would draw the base itself where the pointer is.)
    else if (carry.kind === 'runwayMid' || carry.kind === 'runwayTurn')
      S.moving = { kind: carry.kind, ref: null, base: carry.ref, lat: g.lat, lon: g.lon };
    else if (carry.kind === 'division' || carry.kind === 'node') {
      // (Shown where it would stand: the centre of the hex under the pointer, or nowhere off the land in the war.)
      const c = maps.cellAt(g.lat, g.lon);
      S.moving = { kind: carry.kind, ref: carry.ref, lat: c >= 0 ? L.centreOf(c)[0] : null, lon: c >= 0 ? L.centreOf(c)[1] : null };
    } else {
      const dock = dockFor(carry.ref, g.x, g.y);
      S.hovered = dock ? { kind: 'base', ref: dock } : null;
      S.moving = { kind: 'force', ref: carry.ref, lat: dock || carry.ref.type !== 'Surface' ? null : g.lat, lon: g.lon };
    }
    $('where').innerHTML = describe(g);
    redraw();
    return;
  }
  if (pan) {
    panTo(e);
    return;
  }
  if (e.target === map)
    hover(e);
});

function panTo(e) {
  if (Math.hypot(e.clientX - pan.x, e.clientY - pan.y) > 3) pan.moved = true;
  if (pan.moved && pan.g) {
    const box = map.getBoundingClientRect();
    Globe.bring(pan.g, e.clientX - box.left, e.clientY - box.top);
    map.style.cursor = 'grabbing';
    hideTip();
    redraw();
  }
}

let hoverCell = -1;
function hover(e) {
  const g = place(e);
  let best = null, bestD = 1e9;
  // (A note is drawn over everything, so it is what the pointer finds first; ((P2c) then the cable tap and a runway's handles, drawn over
  // the base they stand on.)
  // ((P2c part 2) A first order's square over its start's, drawn on top of it where the order's place is the start's own point.)
  const rank = h => h.kind === 'note' ? 2 : h.kind === 'orderHandle' ? 1.5 : HANDLES.has(h.kind) ? 1 : 0;
  if (g)
    for (const h of S.hits) {
      const d = Math.hypot(h.x - g.x, h.y - g.y);
      if (d < h.r && (best && rank(h) !== rank(best) ? rank(h) > rank(best) : d < bestD)) { best = h; bestD = d; }
    }
  const changed = (best && best.ref) !== (S.hovered && S.hovered.ref);
  S.hovered = best;
  if (best) showTip(e.clientX + 14, e.clientY + 12, best.name, best.more); else hideTip();
  S.pointer = g ? { lat: g.lat, lon: g.lon } : null;
  const movable = best && (HANDLES.has(best.kind) || best.kind === 'base' && S.tool === 'bases' || best.kind === 'force' && S.tool === 'forces' || best.kind === 'division' && S.tool === 'land' || best.kind === 'node' && S.tool === 'rail' || best.kind === 'vertex' || best.kind === 'routePoint');
  const routing = S.tool === 'patrols' && S.routeMode === 'points', laying = S.tool === 'traffic' && S.trafficMode === 'points' && !!S.trafficDraft;
  const outlining = !!shapeKind() && S.shapeMode === 'draw' && !!S.shapeDraft;      // ((P2c part 3) a territory or start area being clicked
  const fronting = frontDrawing();      // ((P2d part 3) a front's area, start line or pocket being clicked
  const drawing = S.tool === 'sectors' && S.seaMode && S.seaMode !== 'reshape' || routing || laying || outlining || fronting;
  const clicking = S.noteMode || S.placing || S.countryMode || S.landMode && (S.tool === 'land' || S.tool === 'rail') || drawing || S.tool === 'opening' && S.openPick || S.tool === 'tables' && (S.orderPick || tablesWindow.cityPicking())
    || frontPlacing() || S.tool === 'tables' && (tablesWindow.globeEdit() || {}).kind === 'supply' && !best;
  map.style.cursor = best && best.kind === 'note' ? 'pointer' : clicking ? 'crosshair' : movable ? 'move' : best ? 'pointer' : S.tool === 'front' && canPaint() ? 'crosshair' : '';
  if (S.theatreDraw) {
    if (theatreHover(g)) redraw();
    map.style.cursor = cursorFor(S.theatreDraw.hover);
  }
  // (Laying track: the line from the last station follows the pointer. Lifting it: the stretch under the pointer shows red.)
  let land2 = false;
  if (S.tool === 'rail' && S.landMode === 'line' && S.lineFrom || S.tool === 'rail' && S.crossFrom || drawing && (routing ? S.route && S.route.points.length : laying ? S.trafficDraft.points.length : outlining ? S.shapeDraft.points.length : fronting ? S.frontDraft.points.length : S.sketch.length)) { S.mouse = g ? { x: g.x, y: g.y } : null; land2 = true; }
  if (S.tool === 'rail' && S.landMode === 'erase') { const doomed = g ? lineAt(g.x, g.y) : null; if (doomed !== S.doomed) { S.doomed = doomed; land2 = true; } }
  if (performance.now() > heldUntil) {
    $('where').className = '';
    $('where').innerHTML = describe(g);
  }
  const cell = g && view.ppd > 9 ? maps.cellAt(g.lat, g.lon) : -1;
  let again = changed || land2;
  if (S.tool === 'front' && g && canPaint() && !S.countryMode && !S.noteMode) {
    Globe.brush.lat = g.lat;
    Globe.brush.lon = g.lon;
    Globe.brush.km = S.brushSize * 12.5;
    again = true;
  } else
    Globe.setHover(cell + 1);
  if (again || cell !== hoverCell) redraw();
  hoverCell = cell;
}

addEventListener('mouseup', e => {
  if (!model.C) {
    if (theatreDragging()) theatreUp();
    pan = null;
    map.style.cursor = '';
    return;
  }
  if (painting()) {
    strokeEnd();
    buttons();
    return;
  }
  if (theatreDragging()) {
    theatreUp();
    if (S.tool === 'setup') openPanel();
    return;
  }
  if (carry) {
    const c = carry;
    carry = null;
    S.moving = null;
    $('ghost').style.display = 'none';
    const handle = HANDLES.has(c.kind);
    if (!c.moved) {
      if (c.kind === 'mainlandPoint') { S.frontPlace = c.ref; openPanel(); }      // ((P2d part 3) a mainland place clicked: chosen in the window
      if (!c.fromList && c.kind !== 'vertex' && c.kind !== 'routePoint' && !handle) select(c.kind, c.pick || c.ref, false);
      else if (handle) redraw();
      return;
    }
    const g = overMap(e) ? place(e) : null;
    S.hovered = null;
    if (handle) {
      if (g && c.kind === 'tap') moveTap(g.lat, g.lon);
      else if (g && c.kind === 'runwayMid') moveRunway(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'runwayTurn') { const r = runwayOf(c.ref); turnRunway(c.ref, bearing([r.lat, r.lon], [g.lat, g.lon])); }
      else if (g && c.kind === 'trafficPoint') moveTrafficPoint(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'startHandle') moveStart(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'orderHandle') moveOrder(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'shapePoint') moveShapePoint(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'frontPoint') moveFrontPoint(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'frontCity') moveFrontCity(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'mainlandPoint') moveMainland(c.ref, g.lat, g.lon);
      else if (g && c.kind === 'tablePoint') tablesWindow.moveGlobePoint(c.ref, g.lat, g.lon);
      redraw();
      return;
    }
    if (g && c.kind === 'vertex') { movePoint(c.ref, g.lat, g.lon); redraw(); return; }
    if (g && c.kind === 'routePoint') { moveRoutePoint(c.ref, g.lat, g.lon); redraw(); return; }
    if (c.kind === 'routePoint') { redraw(); return; }
    if (g) {
      if (c.kind === 'base') moveBase(c.ref, g.lat, g.lon);
      else if (c.kind === 'division') dropDivision(c.ref, g.lat, g.lon);
      else if (c.kind === 'node') moveNode(c.ref, g.lat, g.lon);
      else dropForce(c.ref, dockFor(c.ref, g.x, g.y), g.lat, g.lon);
      select(c.kind, c.ref, false);
    } else
      redraw();
    return;
  }
  if (pan) {
    if (!pan.moved && e.target === map && e.button === 0 && !(pan.later && pan.later())) select(S.hovered ? S.hovered.kind : null, S.hovered ? S.hovered.ref : null, false);
    pan = null;
    map.style.cursor = '';
  }
});

map.addEventListener('mouseleave', () => {
  hideTip();
  if (!painting() && Globe.brush.km) { Globe.brush.km = 0; redraw(); }
});
map.addEventListener('wheel', e => {
  e.preventDefault();
  const box = map.getBoundingClientRect();
  Globe.zoom(Math.exp(-e.deltaY * 0.0015), e.clientX - box.left, e.clientY - box.top);
  redraw();
}, { passive: false });

// ---- The keyboard ----
const typing = () => { const a = document.activeElement; return a && (a.tagName === 'SELECT' || a.tagName === 'TEXTAREA' || (a.tagName === 'INPUT' && !['checkbox', 'range'].includes(a.type))); };
addEventListener('keydown', e => {
  if (S.asking)
    return;
  // (The start screen: Esc ends the new campaign's drawing, then closes its window.)
  if (!model.C) {
    if (e.key === 'Escape') newEscape();
    return;
  }
  const key = e.key.toLowerCase();
  if (e.ctrlKey && key === 's') { e.preventDefault(); save().catch(() => {}); return; }
  if (e.ctrlKey && !typing() && !painting()) {
    if (key === 'z' && !e.shiftKey) { e.preventDefault(); undo(); return; }
    if (key === 'y' || key === 'z' && e.shiftKey) { e.preventDefault(); redo(); return; }
  }
  // (A new area or strait: Enter closes it, Backspace takes the last point back.)
  const sketching = S.tool === 'sectors' && S.seaMode && S.seaMode !== 'reshape';
  if (sketching && !typing() && e.key === 'Enter') { e.preventDefault(); sketchDone(); return; }
  if (sketching && !typing() && e.key === 'Backspace') { e.preventDefault(); if (S.sketch.length) sketchBack(); return; }
  // (A new patrol route: Enter ends it, Backspace takes the last point back.)
  const routing = S.tool === 'patrols' && S.routeMode === 'points';
  if (routing && !typing() && e.key === 'Enter') { e.preventDefault(); routeDone(); return; }
  if (routing && !typing() && e.key === 'Backspace') { e.preventDefault(); routeBack(); return; }
  // ((P2c part 2) A new shipping lane or airway: Enter ends it, Backspace takes the last point back.)
  const laying = S.tool === 'traffic' && S.trafficMode === 'points';
  if (laying && !typing() && e.key === 'Enter') { e.preventDefault(); trafficDone(); return; }
  if (laying && !typing() && e.key === 'Backspace') { e.preventDefault(); trafficBack(); return; }
  // ((P2c part 3) A new territory or start area: Enter closes it, Backspace takes the last point back.)
  const outlining = !!shapeKind() && S.shapeMode === 'draw';
  if (outlining && !typing() && e.key === 'Enter') { e.preventDefault(); shapeDone(); return; }
  if (outlining && !typing() && e.key === 'Backspace') { e.preventDefault(); shapeBack(); return; }
  // ((P2d part 3) A new front, start line or pocket: Enter ends it, Backspace takes the last point back.)
  if (frontDrawing() && !typing() && e.key === 'Enter') { e.preventDefault(); frontDone(); return; }
  if (frontDrawing() && !typing() && e.key === 'Backspace') { e.preventDefault(); frontBack(); return; }
  if (e.key === 'Escape') {
    if (painting()) { strokeCancel(); buttons(); return; }
    if (newEscape()) return;
    if (S.theatreDraw) { stopDrawing(); say(''); openPanel(); return; }
    if (carry && (carry.kind === 'vertex' || carry.kind === 'routePoint' || HANDLES.has(carry.kind))) { carry = null; S.moving = null; $('ghost').style.display = 'none'; redraw(); return; }
    if (S.tool === 'patrols' && S.routeMode) { stopRoute(); return; }
    if (S.tool === 'traffic' && (S.trafficMode || S.airlinerAdd)) { stopTraffic(); return; }
    if (shapeKind() && S.shapeMode) { stopShape(); return; }
    if (S.tool === 'fronts' && S.frontMode) { stopFront(); return; }
    if (S.tool === 'tables' && tablesWindow.globeEdit()) { tablesWindow.stopGlobe(); return; }
    if (S.tool === 'tables' && S.orderPick) { S.orderPick = false; say(''); openPanel(); redraw(); return; }
    if (S.tool === 'tables' && tablesWindow.cityPicking()) { tablesWindow.stopCityPick(); return; }
    if (S.tool === 'opening' && S.openPick) { S.openPick = null; say(''); openPanel(); redraw(); return; }
    if (S.tool === 'opening' && (S.landingForm || S.captureForm || S.enemyForm)) { S.landingForm = null; S.captureForm = null; S.enemyForm = null; say(''); openPanel(); redraw(); return; }
    if (S.tool === 'sectors' && S.seaMode) { S.seaMode = null; S.sketch = []; say(''); openPanel(); redraw(); return; }
    if (S.crossForm) { S.crossForm = null; openPanel(); redraw(); return; }
    if (carry) { carry = null; S.moving = null; S.hovered = null; $('ghost').style.display = 'none'; redraw(); return; }
    if ($('noteWin').classList.contains('open')) { closeNote(); return; }
    if (S.noteMode) { setNoteMode(false); return; }
    if (S.placing) { S.placing = null; say(''); openPanel(); return; }
    if (S.landMode) { S.landMode = null; S.lineFrom = null; S.crossFrom = null; S.doomed = null; S.mouse = null; say(''); openPanel(); redraw(); return; }
    if (S.countryMode) { S.countryMode = false; say(''); openPanel(); return; }
    // (Bases: an open base goes back to the list; only the list closes the window.)
    if (S.tool === 'bases' && S.selected && S.selected.kind === 'base') { S.selected = null; say(''); openPanel(); redraw(); return; }
    setTool(null);
  }
  if (e.key === 'Delete' && !typing() && S.tool === 'sectors' && S.seaMode === 'reshape' && S.hovered && S.hovered.kind === 'vertex') {
    removePoint(S.hovered.ref);
    return;
  }
  if (e.key === 'Delete' && !typing() && S.tool === 'traffic' && S.hovered && S.hovered.kind === 'trafficPoint') {
    removeTrafficPoint(S.hovered.ref);
    redraw();
    return;
  }
  if (e.key === 'Delete' && !typing() && shapeKind() && S.hovered && S.hovered.kind === 'shapePoint') {
    removeShapePoint(S.hovered.ref);
    redraw();
    return;
  }
  // ((P2d part 3) Delete on a point of the chosen front's part, on a mainland place, on a country's supply place.)
  if (e.key === 'Delete' && !typing() && S.tool === 'fronts' && S.hovered && (S.hovered.kind === 'frontPoint' || S.hovered.kind === 'mainlandPoint')) {
    if (S.hovered.kind === 'frontPoint') removeFrontPoint(S.hovered.ref); else removeMainland(S.hovered.ref);
    redraw();
    return;
  }
  if (e.key === 'Delete' && !typing() && S.tool === 'tables' && S.hovered && S.hovered.kind === 'tablePoint') {
    tablesWindow.removeGlobePoint(S.hovered.ref);
    redraw();
    return;
  }
  if (e.key === 'Delete' && !typing() && S.tool === 'patrols' && S.hovered && S.hovered.kind === 'routePoint') {
    removeRoutePoint(S.hovered.ref);
    redraw();
    return;
  }
  if (e.key === 'Delete' && !typing() && S.selected) {
    const k = S.selected.kind;
    if (k === 'base' && S.tool === 'bases') bases.click(null, { delete: '' });
    else if (k === 'force' && S.tool === 'forces') forces.click(null, { delete: '' });
    else if (k === 'division' && S.tool === 'land') landUnits.click(null, { act: 'deleteDivision' });
    else if (k === 'corps' && S.tool === 'land') landUnits.click(null, { act: 'deleteCorps' });
    else if (k === 'node' && S.tool === 'rail') removeNode(S.selected.ref);
  }
});

function undo() {
  if (model.undo()) say(`Undone: ${lastLabel.replace(/^Undo: /, '')}`);
}
function redo() {
  if (model.redo()) say(`Done again: ${lastLabel.replace(/^Redo: /, '')}`);
}
$('undo').onclick = undo;
$('redo').onclick = redo;
$('save').onclick = () => save().catch(() => {});      // (a failure is said in the status bar)

// ---- Selection and the tool windows ----
function select(kind, ref, flyTo) {
  // (Another force opened: the unit search starts empty.)
  if (kind === 'force' && ref && !(S.selected && S.selected.kind === 'force' && S.selected.ref === ref)) S.unitQuery = '';
  S.selected = kind && ref ? { kind, ref } : null;
  if (S.selected && HOME[kind] && S.tool !== HOME[kind] && S.tool !== 'front')
    setTool(HOME[kind]);
  if (flyTo && ref) {
    const at = kind === 'base' ? [ref.lat, ref.lon, 30]
      : kind === 'force' ? (ref.at ? [ref.at[0], ref.at[1], 24] : (() => { const h = model.base(ref.base); return h ? [h.lat, h.lon, 24] : null; })())
      : kind === 'division' ? (ref.at ? [ref.at[0], ref.at[1], 40] : null)
      : kind === 'node' || kind === 'place' ? [ref.lat, ref.lon, 34]
      : kind === 'patrol' ? (ref.points && ref.points[0] ? [ref.points[0][0], ref.points[0][1], 14] : null)
      // ((P2c part 2) A shipping lane or airway: its middle point.)
      : kind === 'traffic' ? (ref.points && ref.points.length ? [ref.points[Math.floor((ref.points.length - 1) / 2)][0], ref.points[Math.floor((ref.points.length - 1) / 2)][1], 0] : null)
      : kind === 'invasion' ? (() => { const f = model.force(ref.landing); return f && f.at ? [f.at[0], f.at[1], 14] : null; })()
      : kind === 'corps' ? (() => { const c = model.index().corps.get(ref.id); return c && c.at ? [c.at[0], c.at[1], 18] : null; })()
      : null;
    if (at) fly(at[0], model.cont(at[1]), at[2]);
  }
  openPanel();
  redraw();
}

function setTool(id) {
  if (painting()) strokeCancel();
  if (id !== 'setup') { S.setupAdd = null; if (S.theatreDraw && S.theatreDraw.for === 'setup') stopDrawing(); }
  if (id !== 'bases') S.placing = null;
  // ((P2c part 3) Leaving Territories or the Land tool: what was said of its shapes (a refusal held red) goes with it.)
  if (id !== S.tool && shapeKind() && shapeRefusal && S.message() === shapeRefusal) say('');
  if (id !== S.tool && S.tool === 'fronts' && frontRefusal && S.message() === frontRefusal) say('');
  if (id !== S.tool) {
    S.frontMode = null; S.frontDraft = null; S.frontPlace = null;
    S.landMode = null; S.lineFrom = null; S.doomed = null; S.countryMode = false; S.corpsForm = null;
    S.seaMode = null; S.sketch = []; S.fleetForm = null; S.chipAdd = false; S.chipOpen = null; S.crossFrom = null; S.crossForm = null;
    S.supplyAdd = null; S.makingDepot = false;
    S.trafficMode = null; S.trafficDraft = null; S.airlinerAdd = null; S.orderPick = false; S.shapeMode = null; S.shapeDraft = null;
    S.routeMode = null; S.route = null; S.landingForm = null; S.troopsAdd = false; S.captureForm = null; S.enemyForm = null; S.fromAdd = false; S.openPick = null;
  }
  S.tool = id;
  for (const b of $('rail').querySelectorAll('button')) b.classList.toggle('on', b.dataset.tool === id);
  Globe.brush.km = 0;
  Globe.setHover(0);
  // ((P2c part 3) Opened: asked again when the last answer lacks the five sea checks, the window's own.)
  if (id === 'check' && (S.check.stale || !S.check.sea) && !S.check.busy) runCheck();
  openPanel();
  redraw();
}
$('panelClose').onclick = () => setTool(null);
$('checkStat').onclick = () => { if (model.C) setTool(S.tool === 'check' ? null : 'check'); };

function openPanel() {
  const panel = $('panel'), was = panel.classList.contains('open');
  try { showPanel(); } finally { if (panel.classList.contains('open') !== was) forgetLayout(); }      // ((P2c part 2) the globe's free area changed
}
function showPanel() {
  const panel = $('panel'), body = $('panelBody');
  // (Texts is a wide window of its own over the dimmed page, not the side window: panels/texts.js draws it and hears the campaign's changes.)
  if (S.tool === 'texts' && model.C) {
    panel.classList.remove('open');
    tablesWindow.close();
    textsWindow.open(S.textsAt);
    S.textsAt = null;
    return;
  }
  textsWindow.close();
  // ((Campaign editor 1.1, P2b) Tables likewise: panels/tables.js draws it and hears the campaign's changes.)
  if (S.tool === 'tables' && model.C) {
    panel.classList.remove('open');
    // ((P2c) Setup's map labels open their own table.)
    tablesWindow.open(S.tablesAt);
    S.tablesAt = null;
    return;
  }
  tablesWindow.close();
  if (!S.tool || !PANELS[S.tool] || !model.C) { panel.classList.remove('open'); return; }
  const p = PANELS[S.tool], shown = S.selected ? S.selected.kind + ':' + (S.selected.ref.id || S.selected.ref.name) : '';
  const same = panel.dataset.tool === S.tool && panel.dataset.shown === shown;
  panel.dataset.tool = S.tool;
  panel.dataset.shown = shown;
  $('panelTitle').textContent = p.title;
  // (Laid over what is there, not drawn anew: the control in use keeps its focus, an open list stays open; morph.js.)
  morph(body, p.html());
  if (!same) body.scrollTop = 0;
  panel.classList.add('open');
}

const CLICKS = '[data-tick],[data-side],[data-base],[data-force],[data-division],[data-corps],[data-node],[data-patrol],[data-fly],[data-brush],[data-forces],[data-problem],'
  + '[data-place],[data-newforce],[data-delete],[data-addunit],[data-addground],[data-unitremove],[data-findforce],[data-fleet],[data-recheck],[data-act]';
$('panelBody').addEventListener('click', e => {
  if (e.target.closest('input,select,textarea') || !model.C)
    return;
  const t = e.target.closest(CLICKS);
  if (!t)
    return;
  const d = t.dataset, p = PANELS[S.tool], ix = model.index();
  if (p && p.click && p.click(t, d))
    return;
  if (d.side) { S.sideTab = +d.side; return openPanel(); }
  if (d.forces) { S.forceTab = d.forces; return openPanel(); }
  if ('recheck' in d) return runCheck();
  if (d.base) { const b = ix.bases.get(d.base); if (b) select('base', b, true); return; }
  if (d.force) { const f = ix.forces.get(d.force); if (f) select('force', f, true); return; }
  if (d.division) { const [id, i] = d.division.split(':'), c = ix.corps.get(id), x = c && c.divisions[+i]; if (x) select('division', x, true); return; }
  if (d.corps) { const c = ix.corps.get(d.corps); if (c) select('corps', c.corps, true); return; }
  if (d.node) { const n = ix.nodes.get(d.node); if (n) select('node', n, true); return; }
  if (d.patrol) { const p2 = (model.C.patrols || [])[+d.patrol]; if (p2) select('patrol', p2, true); return; }
  if (d.problem) { const pr = (S.problems || [])[+d.problem]; if (pr && pr.at) fly(pr.at[0], model.cont(pr.at[1]), 30); return; }
  if (d.fly) { const [lat, lon, ppd] = d.fly.split(',').map(Number); if (!isNaN(lat)) fly(lat, lon, ppd); }
});
$('panelBody').addEventListener('change', e => {
  const p = PANELS[S.tool];
  // (Committed: the window now shows what the campaign took of it, refused or not.)
  e.target._committed = true;
  try {
    if (model.C && p && p.change && p.change(e.target))
      openPanel();
  } finally {
    e.target._committed = false;
  }
});
$('panelBody').addEventListener('input', e => {
  const p = PANELS[S.tool];
  if (model.C && p && p.input) p.input(e.target);
});
// ((Campaign editor 1.1, P2c) A field shown on the globe only while it has the focus: Setup's front latitude.)
for (const [type, on] of [['focusin', true], ['focusout', false]])
  $('panelBody').addEventListener(type, e => {
    const p = PANELS[S.tool];
    if (model.C && p && p.focus) p.focus(e.target, on);
  });
// (A name cut short in a list shows whole as its tooltip.)
$('panelBody').addEventListener('mouseover', e => {
  const name = e.target.closest('.row span.name');
  if (!name) return;
  if (name.scrollWidth > name.clientWidth) name.title = name.textContent;
  else name.removeAttribute('title');      // (an empty title would hide the row's own)
});

// ---- Layers, notes, guide, the campaign chooser ----
function buildLayers() {
  $('layersBody').innerHTML = LAYERS.map(g => `<div><h4>${g[0]}</h4>${g.slice(1).map(l => `<div class="check${S.layers[l[0]] ? ' on' : ''}" data-layer="${l[0]}"><i></i>${l[1]}</div>`).join('')}</div>`).join('');
}
$('layersBody').onclick = e => {
  const t = e.target.closest('[data-layer]');
  if (!t) return;
  S.layers[t.dataset.layer] = !S.layers[t.dataset.layer];
  t.classList.toggle('on');
  redraw();
};
const toggle = (button, win) => { const open = $(win).classList.toggle('open'); $(button).classList.toggle('on', open); };
$('layersButton').onclick = () => { if (model.C) toggle('layersButton', 'layers'); };
$('layersClose').onclick = () => toggle('layersButton', 'layers');
// NOTES: while it is on, a click on the globe pins a note; a pin is read with a click whether it is on or not.
function setNoteMode(on) {
  S.noteMode = on;
  $('notesButton').classList.toggle('on', on);
  if (on && !S.layers.notes) { S.layers.notes = true; buildLayers(); }
  if (!on) closeNote();
  say(on ? 'Click the globe to pin a note, type it and press Enter. Click a note to read or remove it. Esc to stop.' : '');
  redraw();
}
$('notesButton').onclick = () => { if (model.C) setNoteMode(!S.noteMode); };
$('guideButton').onclick = () => say('Guide: how to make a campaign, step by step. ' + R.NEXT_PACKAGE + '.');

function showCampaigns() {
  const row = c => `<div class="row${c.folder === model.folder ? ' sel' : ''}${c.loads === false ? ' off' : ''}" ${c.loads === false ? `title="${esc(c.error || 'The game cannot load it')}"` : `data-open="${esc(c.folder)}"`}>`
    + `<span class="name">${esc(String(c.name || c.folder).replace(/^DCM /, ''))}</span><small>${c.folder === model.folder ? 'open' : c.loads === false ? 'does not load' : esc(String(c.start || '').slice(0, 4))}</small></div>`;
  const shipped = S.campaigns.filter(c => !c.mine), mine = S.campaigns.filter(c => c.mine);
  const held = model.C ? quick.slot() : null, ready = !!model.C;
  const orphans = S.orphans && S.orphans.lines.length
    ? `<h4>Left out of ${esc(S.orphans.file)} · ${S.orphans.lines.length}</h4><div class="note">These entries match nothing in this campaign, so they were not applied.</div>`
      + `<div class="list">${S.orphans.lines.map(l => `<div>${esc(l)}</div>`).join('')}</div>` : '';
  // (NEW first, whether a campaign is open or not; then this campaign's own (the quicksave slot in this browser, and
  // the flat page's edit files), only while one is open; then the lists.)
  $('campaignsBody').innerHTML = `<div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-act="newEmpty" title="Name it, give it two sides and draw its theatre on the globe">New, on an empty map</div>`
    + (ready ? `<div class="tile" data-act="newCopy" title="${esc(`A copy of ${String(model.C.name || model.folder).replace(/^DCM /, '')} with the work on the page, under your own campaigns`)}">New, from a copy</div>` : '<div class="tile off" title="No campaign is open">New, from a copy</div>') + '</div>'
    + (!ready ? '' : `<h4>This campaign</h4>
    <div class="tiles"><div class="tile" data-act="quicksave" title="Puts the campaign aside in this browser, one slot a campaign">Quicksave</div>`
    + (held && !held.broken ? `<div class="tile" data-act="quickload" title="Puts the campaign back as it was quicksaved: one undo step">Quickload</div>` : `<div class="tile off" title="${held ? 'The quicksave can\'t be read' : 'Nothing quicksaved yet'}">Quickload</div>`)
    + `<div class="tile" data-act="loadEdit" title="An edit file the flat editor exported, put onto this campaign">Load edit file</div></div>
    <div class="slot">Quicksave: ${esc(quick.slotText(held))}</div>${orphans}`)
    + '<h4>The mod\'s campaigns</h4>' + (shipped.map(row).join('') || '<div class="note">None.</div>')
    + '<h4>Yours</h4><div class="note">Campaigns you make are kept apart from the mod\'s own, so a mod update never touches them.</div>'
    + (mine.map(row).join('') || '');
}
S.showCampaigns = () => { showCampaigns(); $('campaigns').classList.add('open'); };
$('who').onclick = () => { showCampaigns(); $('campaigns').classList.toggle('open'); };
$('campaignsClose').onclick = () => $('campaigns').classList.remove('open');
$('campaignsBody').onclick = e => {
  const act = e.target.closest('[data-act]');
  if (act && act.dataset.act === 'newEmpty' && !model.C) { $('campaigns').classList.remove('open'); openNew(); return; }
  if (act && model.C) {
    if (act.dataset.act === 'newEmpty') { $('campaigns').classList.remove('open'); openNew(); }
    if (act.dataset.act === 'newCopy') { $('campaigns').classList.remove('open'); saveCopy().catch(() => {}); }
    if (act.dataset.act === 'quicksave') doQuicksave();
    if (act.dataset.act === 'quickload') doQuickload();
    if (act.dataset.act === 'loadEdit') { $('editFile').value = ''; $('editFile').click(); }
    return;
  }
  const t = e.target.closest('[data-open]');
  if (t && t.dataset.open !== model.folder)
    location.search = '?folder=' + encodeURIComponent(t.dataset.open);     // (the page asks first when there is unsaved work)
};

const yes = async (title, text, answer) => (await ask({ title, text, answers: [answer || 'GO ON', 'CANCEL'] })) === 0;

async function doQuicksave() {
  try { say(await quick.quicksave(text => yes('Quicksave', text, 'WRITE OVER IT'))); } catch (error) { say(error.message, true); }
  if ($('campaigns').classList.contains('open')) showCampaigns();
}
function doQuickload() {
  try { say(quick.quickload()); } catch (error) { say(error.message, true); }
  if ($('campaigns').classList.contains('open')) showCampaigns();
}

// An old edit file onto the open campaign: read, checked and brought up to today's version, asked about when it is another
// campaign's, then applied as one undo step; what matches nothing is listed and kept out.
$('editFile').onchange = async () => {
  const file = $('editFile').files[0];
  if (!file || !model.C) return;
  let e;
  try {
    e = edits.upgraded(JSON.parse(await file.text()));
  } catch (error) {
    return say(`${file.name} could not be used: ${error instanceof SyntaxError ? 'it is not JSON' : error.message}`, true);
  }
  if (model.C.landWar && !S.landReady) return say('The land map is still coming: load the edit file in a moment.', true);
  if (!edits.forThisCampaign(e) && !(await yes('Another campaign\'s edit',
    `${file.name} is an edit of ${e.campaign || 'no named campaign'}, and this is ${model.C.id || model.folder}. What matches nothing here is left out. Put it on this campaign anyway?`)))
    return;
  loadEdit(e, file.name);
};

function loadEdit(e, what) {
  const n = edits.count(e);
  let got;
  try {
    got = edits.apply(e, `Load ${what}`);
  } catch (error) {
    say(`${what} could not be applied, and nothing of it was: ${error.message}`, true);
    throw error;
  }
  const notes = mergeNotes(e.notes);
  S.orphans = { file: what, lines: got.lines, orphans: got.orphans };
  const lost = got.lines.length;
  const WORDS = { bases: 'bases', forces: 'forces', divisions: 'land units', corps: 'corps', railNodes: 'rail nodes', cities: 'key cities', fleets: 'fleets', startCells: 'painted hexes' };
  const parts = Object.entries(got.applied).map(([k, v]) => k === 'railLinks' ? 'the rail links' : `${v} ${WORDS[k] || k}`);
  say(`Loaded ${what} (${n} changes): ${parts.join(', ') || 'nothing applied'}${got.already ? `, ${got.already} already in the campaign` : ''}${notes ? `, ${notes} notes` : ''}.${lost ? ` ${lost} left out: the Campaigns window lists them.` : ' One undo takes it all back.'}`, lost > 0);
  if (lost) { showCampaigns(); $('campaigns').classList.add('open'); }
  else if ($('campaigns').classList.contains('open')) showCampaigns();
  return got;
}
addEventListener('beforeunload', e => {
  if (model.C && model.changes() > 0 && !S.leaving) { e.preventDefault(); e.returnValue = ''; }
});

// ---- The game's own fill of the sectors, and its own sea lanes, as they will be ----
// About a second after the last change that matters to them, the host works them out for the campaign as it is on the page, writing
// nothing; the sectors' outlines are drawn meanwhile. An answer that comes after a newer change is dropped for the next one's.
let previewTimer = 0, previewAsked = '', previewShown = '', previewSaved = '', lanesTimer = 0;
function seaChanged() {
  const pk = previewKey();
  if (pk !== previewShown && pk !== previewAsked) { clearTimeout(previewTimer); previewTimer = setTimeout(askPreview, 1000); }
  const lk = lanesKey();
  S.lanes.now = lk;
  if (S.lanes.status !== 501 && lk !== S.lanes.key) { clearTimeout(lanesTimer); lanesTimer = setTimeout(askLanes, 1000); }
}

async function askPreview() {
  const key = previewKey(), folder = model.folder;
  if (!model.regions) { previewShown = key; return; }
  previewAsked = key;
  S.preview.busy = true;
  S.preview.error = '';
  say('Working out the sectors…');
  if (S.tool === 'sectors') openPanel();
  try {
    const answer = await api.sectorsPreview(folder, JSON.stringify(model.C), model.regions);
    if (folder !== model.folder || previewKey() !== key) return;
    maps.setSectors(answer);
    sea.stale = key !== previewSaved;      // (the bake on disk keeps the old fill until saving makes it again)
    previewShown = key;
    if ($('where').textContent === 'Working out the sectors…') say('The sectors as the game will fill them.');
  } catch (error) {
    if (folder !== model.folder || previewKey() !== key || error.status === 409) return;     // (409: a newer request took its place)
    previewShown = key;
    // (A host that has no preview yet: the outlines are what the page shows. The game refusing the fill: its words.)
    if (error.status === 404 || error.status === 405 || error.status === 501) { if ($('where').textContent === 'Working out the sectors…') say('The outlines are the sectors\' areas: the game fills the water on saving.'); }
    else { S.preview.error = error.message; say(error.message, true); }
  } finally {
    if (previewAsked === key) previewAsked = '';
    S.preview.busy = false;
    stats();
    if (S.tool === 'sectors') openPanel();
    redraw();
  }
}

async function askLanes() {
  const key = lanesKey(), folder = model.folder;
  if (S.lanes.busy) { clearTimeout(lanesTimer); lanesTimer = setTimeout(askLanes, 500); return; }
  S.lanes.busy = true;
  try {
    const answer = await api.lanes(folder, JSON.stringify(model.C), model.regions);
    if (folder !== model.folder) return;
    S.lanes.list = answer.lanes || [];
    S.lanes.unreached = answer.unreached || [];
    S.lanes.key = key;
    S.lanes.off = '';
    S.lanes.status = 200;
  } catch (error) {
    if (folder !== model.folder || error.status === 409) return;     // (409: a newer request took its place)
    // (501: the host can't route them without a running campaign, and says why; the page keeps its straight lines. A 404: a host
    // without lanes yet; a 422: the campaign does not load as it is, in the game's words. Both asked again at the next change.)
    S.lanes.status = error.status || 0;
    S.lanes.off = error.status === 501 || error.status === 422 ? error.message : error.status === 404 || error.status === 405 ? 'the editor\'s host has no lanes yet' : `the host did not answer: ${error.message}`;
    S.lanes.unreached = [];
    S.lanes.list = null;
    S.lanes.key = key;
  } finally {
    S.lanes.busy = false;
    if (S.tool === 'supply') openPanel();
    tablesWindow.lanesCame();
    redraw();
  }
}

// ---- Check and save ----
let checkTimer = 0, saving = false;
// (The regions go with the campaign only when they changed: the host then checks and writes the pair. They go too when "seaRegions"
// no longer names the file the host last gave: an old name brought back (a Quickload, an undo) would otherwise point the campaign at
// another file's sectors while the page shows these.)
const regionsToSend = () => model.regionsChanged() || model.regions && (model.C.seaRegions || null) !== (model.regionsFile || null) ? model.regions : undefined;
// ((Campaign editor 1.1, P2b) hull_names.json goes with the campaign only when the Tables window changed it: the host checks the two together
// and writes both or neither (null takes the file away). Left out, the file stays as it is.)
const sidecarsToSend = () => model.hullNamesChanged() ? { hullNames: model.hullNames } : undefined;
function scheduleCheck() {
  clearTimeout(checkTimer);
  checkTimer = setTimeout(runCheck, 1500);
}

async function runCheck() {
  if (!model.C || S.check.busy) return;
  clearTimeout(checkTimer);
  const asked = revision, folder = model.folder;
  S.check.busy = true;
  S.check.error = '';
  stats();
  if (S.tool === 'check') openPanel();
  try {
    // ((Campaign editor 1.1, P2c part 3; the design page places.html, part G) The five sea checks only while the Check window is open: when
    // it opens, CHECK AGAIN, and the checks after an edit made while it shows; never the checks the page runs behind other windows.)
    const sea = S.tool === 'check';
    S.check.answer = await api.check(folder, JSON.stringify(model.C), regionsToSend(), sidecarsToSend(), sea);
    S.check.sea = sea;
    S.check.stale = asked !== revision;
  } catch (error) {
    S.check.error = error.message;
  }
  S.check.busy = false;
  stats();
  if (S.tool === 'check' || S.tool === 'opening') openPanel();      // (Opening moves marks what the game leaves out)
  if (S.check.stale && !S.check.error) scheduleCheck();
  // ((P2c part 3) The Check window opened while a check without the sea's ran: asked again, with them.)
  else if (S.tool === 'check' && !S.check.sea && !S.check.error) runCheck();
}

// Returns the host's answer (null when nothing was asked, or the person stepped back from a copy).
async function save() {
  if (!model.C || saving) return null;
  if (!model.mine && !S.info.writeShipped) return saveCopy();
  saving = true;
  buttons();
  say('Saving…');
  const mark = model.mark(), asked = revision, folder = model.folder;
  const regions = regionsToSend(), regionsText = JSON.stringify(model.regions), sentKey = previewKey(), sentLand = landKey(), sentAreas = areasKey();
  const sidecars = sidecarsToSend(), hullNamesText = JSON.stringify(model.hullNames);
  try {
    const answer = await api.save(folder, JSON.stringify(model.C), regions, sidecars);
    S.check.answer = answer;
    S.check.stale = asked !== revision;
    if (!answer.ok) {
      say('The game refused the campaign: nothing was written. The Check window says why.', true);
      setTool('check');
      return answer;
    }
    model.markSaved(mark);
    if (sidecars) model.hullNamesSavedAs(hullNamesText);
    previewSaved = sentKey;
    landSaved = sentLand;
    if (regions !== undefined) {
      model.regionsSavedAs(regionsText);
      // (A campaign that shared its sectors, or had none, now has its own file: the host named it in the text it wrote.)
      try {
        const now = await api.campaign(folder), theirs = JSON.parse(now.json);
        if (theirs.seaRegions !== undefined && theirs.seaRegions !== model.C.seaRegions) model.C.seaRegions = theirs.seaRegions;
        model.regionsFile = now.regionsFile;
        model.sharedWith = now.sharedWith || [];
      } catch { /* the page still holds what it sent */ }
    }
    const baked = answer.baked || {}, made = [baked.land && 'the land map', baked.sectors && 'the sea sectors'].filter(Boolean);
    say(`Saved${answer.ms != null ? ` in ${(answer.ms / 1000).toFixed(1)} s` : ''}${made.length ? `, and made ${made.join(' and ')} again` : ''}. The game plays it as it is now.`);
    // ((P2c part 3) The land war's start areas are read as the campaign starts, never baked (LandMap.CampaignInputsHash): the host's land
    // answer gives each hex's start owner from the file (EditorMaps.LandJson), so after a save that changed them it is asked again.)
    if (baked.land || sentAreas !== areasShown) { maps.setLand(await api.land(folder)); landAsked = true; areasShown = sentAreas; }
    if (baked.sectors) maps.setSectors(await api.sectors(folder));
    try { S.campaigns = await api.campaigns(); } catch { /* the list stays as it was */ }
    return answer;
  } catch (error) {
    say(error.message, true);
    throw error;
  } finally {
    saving = false;
    stats();
    openPanel();
    redraw();
  }
}

// A campaign the mod ships is read-only in the game: the player's copy is made under their own campaigns, takes from the host what
// makes it its own (its id, its name, its own sea regions file), and the work on the page is saved into it.
const folderTaken = f => S.campaigns.some(c => c.folder.toLowerCase() === f.toLowerCase());
// The folder a copy's name makes, and why it can't be used: the host's own rules (POST /api/copy) said first.
function copyFolder(name) {
  const folder = R.slug(String(name || '').trim()), shown = folder || '—';
  if (!String(name || '').trim()) return { folder, shown, refused: 'It needs a name.' };
  if (!folder) return { folder, shown, refused: 'The name needs a letter or a digit for its folder.' };
  if (folder.length > 40) return { folder, shown, refused: 'The folder is longer than 40 letters: make the name shorter.' };
  if (folder.includes('campaigns')) return { folder, shown, refused: 'The folder can\'t have "campaigns" in it: the game would lose its maps.' };
  if (folderTaken(folder)) return { folder, shown, refused: `A campaign already has the folder ${folder}: choose another name.` };
  return { folder, shown };
}

async function saveCopy() {
  const C = model.C, base = `${String(C.name || model.folder).replace(/^DCM /, '')} (my copy)`;
  const suggested = R.uniqueName(base, n => folderTaken(R.slug(n)));
  const name = await ask({ title: 'Save as my own copy', answers: ['SAVE MY COPY', 'CANCEL'],
    text: 'The mod\'s own campaigns stay as they are: your copy is saved beside them, under your own campaigns, ready to play. The work on the page goes into it.',
    name: { label: 'Its name', value: suggested, works: copyFolder } });
  if (!name) return null;
  const folder = copyFolder(name).folder;
  saving = true;
  buttons();
  say('Making your copy…');
  try {
    const made = await api.copy(model.folder, folder, name);
    const copied = await api.campaign(made.folder), theirs = JSON.parse(copied.json);
    for (const key of ['id', 'name', 'seaRegions'])
      if (theirs[key] !== undefined) C[key] = theirs[key];
    model.folder = made.folder;
    model.mine = true;
    model.regionsFile = copied.regionsFile;
    model.sharedWith = copied.sharedWith || [];
    keepNotes();      // (the notes go with the work into the copy)
    history.replaceState(null, '', '?folder=' + encodeURIComponent(made.folder));
  } catch (error) {
    say(error.message, true);
    saving = false;
    buttons();
    throw error;
  }
  saving = false;
  try { S.campaigns = await api.campaigns(); } catch { /* the list stays as it was */ }
  return save();
}

// ---- Listening to the model ----
let lastLabel = '';
model.on(({ kind, label }) => {
  if (kind === 'load') return;
  if (kind === 'change' || kind === 'rollback') {
    if (kind === 'change') {
      revision++;
      lastLabel = label || '';
      S.check.stale = true;
      // ((P2c) Whatever undid or redid it (a key in a window, the bridge), the status line says so: never what the step itself said. A
      // refusal still held stays: a window that takes back its own step after refusing it would hide why.)
      if (/^(Undo|Redo): /.test(lastLabel) && !($('where').classList.contains('stop') && performance.now() < heldUntil)) say(`${lastLabel.startsWith('Undo') ? 'Undone' : 'Done again'}: ${lastLabel.slice(6)}`);
    }
    const C = model.C, sel = S.selected;
    const ix = model.index();
    if (sel && ((sel.kind === 'base' && !C.bases.includes(sel.ref)) || (sel.kind === 'force' && !C.forces.includes(sel.ref)) || (sel.kind === 'fleet' && !(C.fleets || []).includes(sel.ref))
        || (sel.kind === 'division' && !ix.listOf.has(sel.ref)) || (sel.kind === 'corps' && !ix.corps.has(sel.ref.id)) || (sel.kind === 'node' && ix.nodes.get(sel.ref.id) !== sel.ref)
        || (sel.kind === 'place' && !L.unlinkedPlaces().some(p => p.name === sel.ref.name))
        || (sel.kind === 'sector' && !R.regionList().includes(sel.ref)) || (sel.kind === 'strait' && !(C.straits || []).includes(sel.ref))
        || (sel.kind === 'patrol' && !(C.patrols || []).includes(sel.ref)) || (sel.kind === 'invasion' && !(C.invasions || []).includes(sel.ref))
        || (sel.kind === 'traffic' && !trafficKindOf(sel.ref)) || ((sel.kind === 'territory' || sel.kind === 'startArea') && !shapeInCampaign(sel.kind, sel.ref))
        || (sel.kind === 'landRegion' && !frontRegions().includes(sel.ref))))
      S.selected = null;
    if (S.enemyForm && S.enemyForm.ref && !(C[S.enemyForm.list] || []).includes(S.enemyForm.ref)) { S.enemyForm = null; S.openPick = null; }
    if (S.routeMode === 'points' && S.route && !ix.forces.has(S.route.force)) { S.routeMode = null; S.route = null; }
    if (S.airlinerAdd && !chosenLine()) S.airlinerAdd = null;
    if (S.lineFrom && ix.nodes.get(S.lineFrom.id) !== S.lineFrom) S.lineFrom = null;
    if (S.crossFrom && ix.nodes.get(S.crossFrom.id) !== S.crossFrom) S.crossFrom = null;
    if (S.supplyAt && !(C.bases.includes(S.supplyAt) && S.supplyAt.depot)) S.supplyAt = null;
    scheduleCheck();
    seaChanged();
  }
  stats();
  openPanel();
  redraw();
});

// ---- Start ----
S.redraw = redraw;
S.forgetLayout = forgetLayout;
S.openPanel = openPanel;
S.say = say;
S.fly = fly;
S.select = select;
S.setTool = setTool;
// (For the bridge: the page's own steps, so the agent's commands go the way the person's clicks do.)
S.save = save;
S.runCheck = runCheck;
S.buildLayers = buildLayers;
S.quicksave = ask2 => quick.quicksave(ask2);
S.quickload = () => quick.quickload();
S.open = folder => { location.search = '?folder=' + encodeURIComponent(folder); };
S.stats = () => ({ start: $('sDate').textContent + ' ' + $('sSides').textContent, bases: $('sBases').textContent + ' · ' + $('sBases2').textContent,
  forces: $('sForces').textContent + ' · ' + $('sForces2').textContent, land: $('sLand').textContent + ' · ' + $('sLand2').textContent,
  fleets: $('sFleets').textContent + ' · ' + $('sFleets2').textContent, check: $('sCheck').textContent + ' · ' + $('sCheck2').textContent });
S.message = () => $('where').className.includes('said') ? $('where').textContent : '';

function failed(text) {
  const loading = $('loading');
  if (loading) loading.textContent = text;
  else say(text, true);
}

async function start() {
  buildRail();
  setupNotes();
  setCanvas($('over'));
  Globe.init(map);
  Globe.resize();
  addEventListener('resize', () => { Globe.resize(); forgetLayout(); redraw(); });
  redraw();
  try { S.info = await api.info(); } catch (error) { return failed(error.message); }
  // ((Campaign editor 1.1, P2a) The loader's closed lists, before any campaign opens: every window reads its choices from them (vocab.js).)
  try { setVocab(await api.vocab()); } catch (error) { return failed(`The game's lists did not come: ${error.message}`); }
  // (An agent works on the page through the developer's host: only there does the tooltip name one.)
  $('notesButton').title = S.info.host === 'dev' ? 'Pin notes on the globe, for yourself or for an agent' : 'Pin notes on the globe, for yourself';
  try { S.campaigns = await api.campaigns(); } catch (error) { return failed(error.message); }
  setupNew(copyFolder);
  const params = new URLSearchParams(location.search), made = params.has('made');
  let folder = params.get('folder');
  // ("mine.<folder>" always names the player's own, listed by its folder alone unless one of the mod's has the same.)
  if (folder && folder.startsWith('mine.') && !S.campaigns.some(c => c.folder === folder)) {
    const own = S.campaigns.find(c => c.mine && c.folder === folder.slice(5));
    if (own) folder = own.folder;
  }
  // (Opened without a campaign named (the Campaign menu's PLAY opens the address alone), or with one no longer
  // there: the campaign list, NEW first, nothing open.)
  if (!folder || !S.campaigns.some(c => c.folder === folder))
    return startScreen(folder);
  await open(folder);
  // (A campaign just made on an empty map opens on the Check window: the game's own words for what it still needs before it plays.)
  if (made && model.C) {
    setTool('check');
    say('Your new campaign. The Check window says what it still needs before the game can play it: start with a base in Bases.');
  }
  startBridge();
}

// (The start screen: no campaign open, the campaign list shown (NEW first), the globe with the game's terrain for a new
// campaign's theatre, the game's nations for its sides. `missing`: a campaign asked for that is no longer there.)
async function startScreen(missing) {
  $('loading').textContent = 'Reading the game\'s terrain…';
  model.freeMid = () => view.lon;
  if (location.search) history.replaceState(null, '', location.pathname);
  stats();
  S.showCampaigns();
  if (missing) say(`${missing} is no longer among the campaigns: choose one, or make a new one.`, true);
  api.nations().then(list => { S.nations = list || []; if (S.newForm) S.newRedraw(); }).catch(() => {});
  try {
    const h = await api.heightmap();
    Globe.setHeightmap(h);
    maps.setHeights(h);
  } catch (error) {
    return failed(`The game's terrain did not come: ${error.message}`);
  }
  const l = $('loading');
  if (l) l.remove();
  redraw();
}

async function open(folder) {
  $('loading').textContent = 'Reading the campaign…';
  let answer, C;
  try {
    answer = await api.campaign(folder);
    C = JSON.parse(answer.json);
  } catch (error) {
    return failed(`${folder} did not open: ${error.message}`);
  }
  if (!C || !Array.isArray(C.sides) || C.sides.length < 2 || !C.bounds)
    return failed(`${folder} has no sides or no bounds: this editor cannot open it yet.`);
  C.bases = C.bases || [];
  C.forces = C.forces || [];
  model.load(C, { folder, mine: answer.mine, regions: answer.regions, regionsFile: answer.regionsFile, sharedWith: answer.sharedWith, mapNames: answer.mapNames, hullNames: answer.hullNames, sealSpots: answer.sealSpots });
  S.landReady = !C.landWar;
  S.orphans = null;
  previewShown = previewSaved = previewKey();
  landSaved = landKey();
  areasShown = areasKey();
  Object.assign(S.lanes, { key: '', list: null, off: '', busy: false, status: 0, now: '' });
  history.replaceState(null, '', '?folder=' + encodeURIComponent(folder));
  Globe.setTheatre(C.bounds, null);
  Globe.show.redFirst = model.colourOfNo(1) === 2 ? 1 : 0;
  const v = C.view || { lat: (C.bounds.latMin + C.bounds.latMax) / 2, lon: (C.bounds.lonMin + C.bounds.lonMax) / 2, pixelsPerDegree: 20 };
  view.lat = v.lat;
  view.lon = ((v.lon + 540) % 360) - 180;
  view.ppd = Math.max(Globe.smallest(), (v.pixelsPerDegree || 20) * 0.62);
  buildLayers();
  stats();
  redraw();
  $('loading').textContent = 'Reading the game\'s terrain…';

  // (Each arrives when it arrives and is drawn then; one that fails says so and the rest still work.)
  const jobs = [
    api.units().then(list => { R.setUnits(list); if (S.tool === 'forces') openPanel(); }).catch(error => say(`The game's unit list did not come: ${error.message}`, true)),
    api.nations().then(list => { S.nations = list || []; }).catch(() => {}),
    api.land(folder).then(a => { maps.setLand(a); landAsked = true; stats(); tablesWindow.landCame(); redraw(); }).catch(error => say(`The land map did not come: ${error.message}`, true))
      .finally(() => { S.landReady = true; }),
    api.sectors(folder).then(a => { maps.setSectors(a); stats(); if (S.tool === 'sectors') openPanel(); redraw(); }).catch(error => say(`The sea sectors did not come: ${error.message}`, true)),
    api.heightmap().then(h => { Globe.setHeightmap(h); maps.setHeights(h); const l = $('loading'); if (l) l.remove(); stats(); redraw(); })
      .catch(error => failed(`The game's terrain did not come: ${error.message}`)),
  ];
  await Promise.all(jobs);
  runCheck();
  seaChanged();      // (the game's lanes for the campaign as it opened)
}

start().catch(error => { failed(String(error && error.message || error)); console.error(error); });
