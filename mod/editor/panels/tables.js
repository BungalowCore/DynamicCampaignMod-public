// ((Campaign editor 1.1, P2b) The Tables window (the design page is tools/GlobeEditor/tables.html):
// one wide window over the dimmed page holding every economy, Career and table-shaped key a campaign has, so a
// new campaign can be made playable in the editor alone. Its list has two parts: THIS CAMPAIGN (its own tables, every row its own) and RULE
// NUMBERS (the mod's values, grey, laid under the campaign's own: War will). The design page's tables whose data is still fixed in the mod's code
// (flight callsigns, nations, contact ranges) and its "step B/D" placeholders are not here: the editor shows only what the mod has,
// and they come when their data moves out of the code.
//
// What it writes, and only that: each table reads and writes the campaign's key exactly as CampaignDefinition loads it (named at each table),
// and hull_names.json beside the campaign (model.hullNames, sent with the save). Every edit is one undo step (model.set on the key, model.edit,
// insert and remove on the land war's own lists, which other windows hold on to), and undo gives the campaign back exactly, key order included.
// A key the campaign lacks is made by its first row and taken out with its last only where the loader reads a missing key as an empty one;
// fields of a row the window doesn't show are kept; no row is moved (a sort orders the view only). Every warning at a cell is the loader's own
// rule, named beside it; the window writes what was typed and says why the game would refuse it, as the Check does.
//
// It is drawn when it opens, when the table, the tab, the search or the campaign changes: never per frame, never per key.

import { model, clone } from '../model.js';
import { S, esc } from '../state.js';
import { api } from '../api.js';
import { morph } from '../morph.js';
import { vocab, choices } from '../vocab.js';
import * as R from '../rules.js';
import { nationLabel } from './kit.js';
import * as maps from '../maps.js';
import * as L from '../landwar.js';

const $ = id => document.getElementById(id);
const C = () => model.C;
const has = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
const empty = v => v == null || (Array.isArray(v) ? v.length === 0 : typeof v === 'object' && Object.keys(v).length === 0);
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
// (A base list as the game reads it: "pearl_harbor, yokosuka", CampaignDefinition.YardsOf.)
const idsOf = text => String(text == null ? '' : text).split(',').map(s => s.trim()).filter(Boolean);
// ("<class> named <ship>", AirWings.KeyOf: the ship null for a class's own key.)
function keyOf(key) {
  const k = String(key == null ? '' : key), at = k.indexOf(' named ');
  return at < 0 ? { unit: k.trim(), ship: null } : { unit: k.slice(0, at).trim(), ship: k.slice(at + 7).trim() };
}
const namedKey = (unit, ship) => ship ? `${unit} named ${ship}` : unit;
const unitName = id => (R.unitInfo(id) || {}).name || id;
const baseName = id => (model.base(id) || {}).name || id;
const sideName = id => model.sideName(id);
const sideIds = () => (C().sides || []).map(s => s.id);
const nations = () => [...new Set((C().sides || []).flatMap(s => s.nations || []))];
const sideNations = id => ((model.sideOf(id) || {}).nations || []);
const plural = (n, one, many) => `${n} ${n === 1 ? one : many || one + 's'}`;

// The page's words for the loader's ids (vocab.js gives the ids; a word missing shows the id itself).
const KIND_WORDS = { tf: 'Task force', sub: 'Submarine', air: 'Airfield' };
const DIFFICULTY_WORDS = { easy: 'Easy', medium: 'Medium', hard: 'Hard' };
const TYPE_WORDS = { infantry: 'Infantry', mechanised: 'Mechanised', armour: 'Armour', marines: 'Marines', airborne: 'Airborne' };
const TEMPLATE_WORDS = { capital: 'Capital ship group', surfaceAction: 'Surface action group', asw: 'Submarine hunters', patrol: 'Patrol group', submarine: 'Submarines' };
const MISSION_WORDS = { strike: 'Strike', asw: 'Submarine hunting', aaw: 'Air defence', escort: 'Escort', coastal: 'Coastal', patrol: 'Patrol', raid: 'Raid', hunt: 'Hunt',
                        blockade: 'Blockade', scout: 'Scouting', landing: 'Landing' };
const END_WORDS = { noLand: 'It holds none of these countries', allLand: 'The enemy holds all of these countries', capital: 'The enemy holds its capital' };
const USE_WORDS = { merchants: 'Merchant', escorts: 'Escort', airlifts: 'Airlift transport' };
const word = (words, id) => words[id] || id;

// ---- Writing ----
// One change of a top-level key: its new value worked out on a copy and put in one step (model.set keeps the key's place among the others,
// undo gives the old value back where it stood); undefined takes the key out.
function put(key, label, make) {
  const next = make(clone(C()[key]));
  return model.set(C(), key, next, label);
}
// A dictionary with one key renamed where it stands, its value replaced (the file's order kept).
function renamed(obj, from, to, value) {
  const out = {};
  for (const [k, v] of Object.entries(obj)) out[k === from ? to : k] = k === from ? value : v;
  return out;
}
// A row's field set or, given undefined, taken out; the row's other fields and their order kept.
function field(o, k, v) {
  if (v === undefined) delete o[k]; else o[k] = v;
  return o;
}

// hull_names.json beside the campaign (CampaignDefinition.hullNames): one step, the whole file before and after. ((The loader) A file with
// no class and no spare names reads as none: taken away with its last class; made with its first, for the campaign's year, ValidateHullNames.)
function hullChange(label, fn) {
  const before = model.hullNames, next = before ? clone(before) : { year: model.startYear(), classes: {} };
  next.classes = next.classes || {};
  fn(next);
  const left = Object.keys(next).filter(k => !(k === 'year' || (k === 'classes' && empty(next.classes)) || (k === 'extras' && empty(next.extras))));
  const after = left.length ? next : null;
  if (same(before, after)) return false;
  model.setHullNames(after, label);
  return true;
}

// ---- The columns ----
const col = (key, label, type, more) => Object.assign({ key, label, type }, more);
const sideOptions = () => (C().sides || []).map(s => [s.id, s.name]);
const nationOptions = () => nations().map(n => [n, nationLabel(n)]);

// ---- The tables, in the list's order ----
const CAREER = 'Career and renown', YARDS = 'Yards and prices', SHIPS = 'Ships and aircraft', LAND = 'The land war', WAR = 'The war';
const TABLES = [];
const table = def => TABLES.push(Object.assign({ part: 'own', bySide: false, keys: null, block: null, note: '', removable: true }, def));
let sideTab = 0;
const tabSide = () => (sideIds()[sideTab] || sideIds()[0]);

// (A row: its cells, the small line under a cell, the loader's reason a cell is refused, and how a value typed into it is written.)
const row = (id, cells, more) => Object.assign({ id, cells, under: {}, bad: {}, state: 'own' }, more);

// ======== Career and renown ========
// "ranks" { side: [{ name, renown }] }: a known side, a first rank at 0 renown (Validate); renown an int. A side with none is left out, and
// no ranks at all is the loader's default.
function putRanks(side, label, fn) {
  return put('ranks', label, r => {
    r = r || {};
    const list = r[side] || (r[side] = []);
    fn(list);
    if (!list.length) delete r[side];
    return empty(r) ? undefined : r;
  });
}
table({ id: 'ranks', group: CAREER, name: 'Ranks', bySide: true,
  where: 'The ranks a player climbs by renown, lowest first. A rank opens the classes of its number in "What can be bought".',
  cols: [col('name', 'Rank', 'text'), col('renown', 'Renown needed', 'whole')],
  count: () => Object.values(C().ranks || {}).reduce((n, l) => n + (Array.isArray(l) ? l.length : 0), 0),
  rows() {
    const side = tabSide(), list = ((C().ranks || {})[side]) || [];
    return list.map((r, i) => row(i, { name: r.name, renown: r.renown }, {
      bad: i === 0 && (r.renown || 0) !== 0 ? { renown: 'The first rank needs 0 renown.' } : {},
      set: (k, v) => putRanks(side, `${sideName(side)}'s rank ${r.name || i + 1}`, l => field(l[i], k, v)),
      drop: () => putRanks(side, `${sideName(side)}: no ${r.name || 'rank'}`, l => l.splice(i, 1)),
    }));
  },
  add() {
    const side = tabSide(), list = ((C().ranks || {})[side]) || [];
    putRanks(side, `${sideName(side)}: a new rank`, l => l.push({ name: '', renown: list.length ? list[list.length - 1].renown : 0 }));
  } });

// "careerStarts" { budget, subsMost, starts: [{ id, name, nations, kind, difficulty, lat, lon | base, firstOrder }] } (ValidateCareerStarts).
// A campaign without it has no Career start; one with it needs its budget: the window never makes one up, it says the game needs it. Its
// last start taken out leaves the block (its budget is the campaign's), with no start. ((P2b fix) A block left with no start and
// nothing else goes: ValidateCareerStarts passes a campaign without the block, and refuses one with no budget.)
const startsOf = () => (C().careerStarts && C().careerStarts.starts) || [];
function putStarts(label, fn) {
  return put('careerStarts', label, cs => {
    cs = cs || {}; cs.starts = cs.starts || []; fn(cs);
    return !cs.starts.length && Object.keys(cs).length === 1 ? undefined : cs;
  });
}
// (The playable side a start's first nation is of: ValidateCareerStarts.)
const startSide = s => (C().sides || []).filter(R.playable).find(p => (p.nations || []).includes(((s && s.nations) || [])[0]));
// ((P2c part 2) A place as the page says it: 43.2° N, 31.8° E (the longitude of the theatre's own run turned back to east and west).
export function placeWords(lat, lon) {
  const east = ((lon + 540) % 360) - 180, n = v => +Math.abs(v).toFixed(2);
  return `${n(lat)}° ${lat < 0 ? 'S' : 'N'}, ${n(east)}° ${east < 0 ? 'W' : 'E'}`;
}
// ((P2c part 2; the design page places.html, part D) A start's first order (CareerStartDefinition.firstOrder, FirstOrderDefinition): its
// kind in plain words, the order's row under the start opened by a click on its cell. The loader checks none of it (CD:827-868); what the
// game makes of it (Sim/AdmiraltyFirstOrder) is said, never refused (R.orderWarnings).
const ORDER_WORDS = { hold: 'Hold', intercept: 'Intercept', hunt: 'Hunt', coverLane: 'Cover a lane', defend: 'Defend', raid: 'Raid' };
// (What each kind does, from AdmiraltyFirstOrder.Written and FirstOrderOf; a kind the page has no words for: the order the game gives instead.
// What it gives when the object is missing is R.orderFallback: a hold of the area for a start at sea, for an air start the side's lane nearest
// its field to cover or none (:66, :76-79). A raid's area is LaneRaidOn's: a stretch of an enemy lane into the port, Lanes.CorridorNm wide.)
// (f: the fallback in words, or null when a warning below says it already: the row says it once.)
const or = (when, f, more = '') => f ? ` ${when}: ${f}${f.startsWith('a hold') ? more : ''}.` : '';
const ORDER_DOES = {
  hold: () => 'Keep a ship within the distance of the place for the hours, in all, within the days.',
  intercept: f => `Find the nearest enemy surface group within the distance of the place at the start, and hit it within the days.${or('None there', f, ', for the hours')}`,
  hunt: f => `Find the nearest enemy submarine within the distance of the place at the start, and hit it within the days.${or('None there', f, ', for the hours')}`,
  coverLane: f => `Cover the nearest stretch of the side's own sea lanes within the distance of the place for the hours, within the days.${or('None there', f)}`,
  defend: f => `Keep a ship within the distance of the base for the hours, in all, within the days.${or('Not the side\'s own base at the start', f)}`,
  // (As the game counts it: the tonnage the order asks (LaneRaidOn: a share of the enemy's supply, worked out as the game
  // starts) sunk anywhere on the enemy's lanes into the port (OnLaneAttack :56-57, OnLaneTrafficSunk :68); its circle on the map only marks the
  // stretch nearest your group, Lanes.CorridorNm round it. An air start commands no group of ships (LaneRaidOn: Mine, his command's task
  // forces), so its raid is never given.)
  raid: (f, air) => air
    ? `A raid is set by the groups of ships you command, and an air start commands none: the game never gives it${f ? `, but ${f}` : ''}.`
    : `Sink the tonnage the order asks on the enemy's lanes into the port within the days, anywhere along them; traffic met in battle there counts too. The order's circle marks the stretch nearest your group, ${vocab.laneCorridorNm} nm round it.${or('No enemy lane into it at the start', f, ', with the distance and the hours')}`,
};
export const orderWords = kind => word(ORDER_WORDS, kind) || 'An order';
export const startSideOf = s => startSide(s);
let orderOpen = null;     // ((P2c part 2) the id of the start whose order row is open
const openStartOf = () => startsOf().find(s => s && s.id === orderOpen) || null;
function putOrder(i, label, fn) {
  return putStarts(label, cs => { const s = cs.starts[i]; fn(s); if (s.firstOrder && !Object.keys(s.firstOrder).length) delete s.firstOrder; });
}
// The start's own place moved on the globe (a start at sea): inside the theatre (ValidateCareerStarts, CD:860-861), refused outside it. On land
// it is taken: the game moves it to open water near by (Sim/CareerStarts.Apply :560), and the page says so.
export function moveStart(id, lat, lon) {
  const i = startsOf().findIndex(s => s && s.id === id), s = startsOf()[i];
  if (!s || s.kind === 'air') return;
  if (!R.insideBounds(lat, lon)) return S.say('A start at sea needs a place inside the campaign\'s map.', true);
  putStarts(`Career start ${s.name || s.id}: its place`, cs => { cs.starts[i].lat = R.round(lat); cs.starts[i].lon = R.round(model.cont(lon)); });
  // (CareerStarts.Apply :560: within SnapNm only, to water deep enough for a submarine at a submarine start; none that near, it stays ashore.)
  // (Water shallower than that is moved too: tested as the game tests it, maps.openWater on the heightmap the page holds.)
  const snap = vocab.careerStartSnap || {}, sub = s.kind === 'sub', need = sub ? snap.subDepthM : snap.depthM, x = model.cont(lon);
  if (maps.isLand(lat, x))
    S.say(`On land: the game moves the start to open water within ${snap.nm} nm (at least ${need} m deep${sub ? ', for a submarine' : ''}); with none that near it stays ashore.`, true);
  else if (!maps.openWater(lat, x, need))
    S.say(`In water shallower than ${need} m${sub ? ' (a submarine\'s)' : ''}: the game moves the start to water that deep within ${snap.nm} nm; with none that near it stays where it is.`, true);
}
// The order's own point (AdmiraltyFirstOrder.PlaceOf: before its base's and the start's). The loader checks none: anywhere is taken.
export function moveOrder(id, lat, lon) {
  const i = startsOf().findIndex(s => s && s.id === id), s = startsOf()[i];
  if (!s || !s.firstOrder) return;
  putOrder(i, `${s.name || s.id}'s first order: its place`, x => { x.firstOrder.lat = R.round(lat); x.firstOrder.lon = R.round(model.cont(lon)); });
}
table({ id: 'careerStarts', group: CAREER, name: 'Career starts',
  where: 'The commands a Career can begin with. A click on a start\'s first order opens it under the start; a start at sea and its order\'s place are drawn on the globe beside the window and dragged there. Its title and briefing are written in the Texts window.',
  // (The name on two lines when it is long, so the shipped names read whole beside the globe at 1280 px: one line of text all the same.)
  cols: [col('name', 'Name', 'text', { wrap: true }), col('nations', 'Nations', 'chips', { options: () => (C().sides || []).filter(R.playable).flatMap(s => (s.nations || []).map(n => [n, nationLabel(n)])), word: nationLabel }),
         col('kind', 'Command', 'pick', { options: () => choices('careerStartKinds', KIND_WORDS) }), col('difficulty', 'Difficulty', 'pick', { options: () => choices('careerDifficulties', DIFFICULTY_WORDS) }),
         col('place', 'Starts at', 'startPlace'), col('order', 'First order', 'firstOrder')],
  after: (r, i, span) => r.start && r.start.id === orderOpen ? orderRow(r, i, span) : '',
  block: {
    fields: [col('budget', 'Points budget', 'whole'), col('subsMost', 'Most submarines in a submarine start', 'whole')],
    shown: () => !!C().careerStarts,
    value: k => (C().careerStarts || {})[k],
    under: k => k === 'subsMost' && !has(C().careerStarts, 'subsMost') ? 'the game\'s: 1' : '',
    bad(k) {
      const cs = C().careerStarts || {};
      if (k === 'budget' && !(cs.budget > 0)) return 'The game needs a budget above 0.';
      const most = has(cs, 'subsMost') ? cs.subsMost : 1;
      if (k === 'subsMost' && !(most >= 1 && most <= (vocab.careerSubsCap || 0))) return `1 to ${vocab.careerSubsCap}.`;
      return '';
    },
    set: (k, v) => put('careerStarts', k === 'budget' ? 'Career budget' : 'Career: most submarines', cs => field(cs || {}, k, v)),
  },
  count: () => startsOf().length,
  rows() {
    const sides = C().sides || [];
    return startsOf().map((s, i) => {
      const side = startSide(s), bad = {};
      if (!String(s.name || '').trim()) bad.name = 'It needs a name.';
      if (!(s.nations || []).length || !R.careerStartFits(s, sides)) bad.nations = 'Nations of one side a player plays.';
      const field2 = s.kind === 'air' ? model.base(s.base || '') : null;
      if (s.kind === 'air' && (!field2 || field2.kind !== 'AirBase' || !side || field2.side !== side.id)) bad.place = 'An air start is at an airfield of its side.';
      if (s.kind !== 'air' && (s.lat == null || s.lon == null || !R.insideBounds(s.lat, s.lon))) bad.place = 'A start at sea needs a place inside the campaign\'s map.';
      if (s.kind !== 'air' && s.base != null) bad.place = 'A start at sea has no base.';
      const o = s.firstOrder && typeof s.firstOrder === 'object' ? s.firstOrder : null, ob = o && o.base != null ? model.base(o.base) : null;
      const placeText = s.kind === 'air' ? baseName(s.base) : typeof s.lat === 'number' && typeof s.lon === 'number' ? placeWords(s.lat, s.lon) : '';
      return row(i, { name: s.name, nations: s.nations || [], kind: s.kind, difficulty: s.difficulty,
                      place: s.kind === 'air' ? s.base : placeText,
                      order: o ? `${word(ORDER_WORDS, o.kind) || 'No kind'}${o.base != null && (o.kind === 'defend' || o.kind === 'raid') ? ` · ${ob ? ob.name : o.base}` : ''}` : '' }, { bad, start: s, side, placeText,
        // ((P2c part 2) An air start's airfield, a pick of its side's (ValidateCareerStarts: an airfield of that side).)
        fields: s.kind === 'air' ? (C().bases || []).filter(b => b.kind === 'AirBase' && side && b.side === side.id).map(b => [b.id, b.name]) : null,
        setOrder(k, v) {
          const label = `${s.name || s.id}'s first order`;
          if (k === 'kind') {
            // (No order: the key goes, title and briefing with it. One chosen on a start with none: its kind alone, the rest the game's.)
            if (v === '') return o ? putOrder(i, `${label} taken off`, x => { delete x.firstOrder; }) : null;
            return putOrder(i, `${label}: ${word(ORDER_WORDS, v)}`, x => { if (x.firstOrder && typeof x.firstOrder === 'object') x.firstOrder.kind = v; else x.firstOrder = { kind: v }; });
          }
          if (!o) return null;
          if (k === 'place') return putOrder(i, `${label}: the start's own place`, x => { delete x.firstOrder.lat; delete x.firstOrder.lon; });
          if (k === 'base') return putOrder(i, `${label}: its base`, x => { if (v === '') delete x.firstOrder.base; else x.firstOrder.base = v; });
          // (A number emptied is left out: the game's own, FirstOrderDefinition's.)
          return putOrder(i, `${label}: ${k === 'radiusNm' ? 'its distance' : k === 'hours' ? 'its hours' : 'its days'}`, x => { if (v === undefined) delete x.firstOrder[k]; else x.firstOrder[k] = v; });
        },
        set(k, v) {
          if (k === 'place') {
            if (s.kind !== 'air' || !v) return null;
            return putStarts(`Career start ${s.name || s.id}: ${baseName(v)}`, cs => { cs.starts[i].base = v; });
          }
          if (k !== 'kind') return putStarts(`Career start ${s.name || s.id}`, cs => field(cs.starts[i], k, v));
          // (An air start takes its base's place, a start at sea a point and no base: ValidateCareerStarts. Made an air start, it takes
          // the first airfield of its side; made a start at sea, its airfield's own place.)
          if (v === 'air' && s.kind !== 'air') {
            const own = side && (C().bases || []).find(b => b.kind === 'AirBase' && b.side === side.id);
            if (!own) return 'An air start is at an airfield of its side, and its side has none.';
            return putStarts(`Career start ${s.name || s.id}: an airfield`, cs => { const x = cs.starts[i]; x.kind = v; delete x.lat; delete x.lon; x.base = own.id; });
          }
          if (v !== 'air' && s.kind === 'air') {
            const b = model.base(s.base || '');
            return putStarts(`Career start ${s.name || s.id}: at sea`, cs => { const x = cs.starts[i]; x.kind = v; delete x.base; if (b) { x.lat = b.lat; x.lon = b.lon; } });
          }
          return putStarts(`Career start ${s.name || s.id}`, cs => field(cs.starts[i], k, v));
        },
        drop: () => putStarts(`No Career start ${s.name || s.id}`, cs => cs.starts.splice(i, 1)) });
    });
  },
  add() {
    const side = (C().sides || []).find(R.playable), taken = id => startsOf().some(s => s && s.id === id), b = C().bounds;
    if (!side || !(side.nations || []).length) return 'A Career start is for a nation of a side a player plays: give one a nation first.';
    // (A start at sea, in the middle of the theatre: the game moves a point found on land to the nearest open water, Sim/CareerStarts.)
    putStarts('A new Career start', cs => cs.starts.push({ id: R.unique('start', taken), name: 'New start', nations: [side.nations[0]], kind: 'tf', difficulty: 'medium',
      lat: R.round((b.latMin + b.latMax) / 2), lon: R.round((b.lonMin + b.lonMax) / 2) }));
    return null;
  } });

// ((P2c part 2) The open start's first order, a row under the start (the design page's part D): its kind, place, base, distance, hours and days,
// only those its kind reads (a place written for a defence, or a base for a hold, still shown: the game reads them as its place), what a blank
// means in one grey line with the game's own numbers (from the host), what the game will make of it as warnings, and its texts in Texts.
// (The supply lanes the host routed for the campaign as it is now (app.js askLanes), or null while they are not known.)
const lanesNow = () => S.lanes && S.lanes.list && S.lanes.key === S.lanes.now ? S.lanes.list : null;
function orderRow(r, i, span) {
  const s = r.start, o = s.firstOrder && typeof s.firstOrder === 'object' ? s.firstOrder : null, D = vocab.firstOrderDefaults || {};
  const at = `data-r="${i}"`, kinds = choices('firstOrderKinds', ORDER_WORDS);
  const here = o ? String(o.kind == null ? '' : o.kind) : '';
  const kindOpts = [['', 'None']].concat(o && !kinds.some(([k]) => k === here) ? [[here, here || '(no kind)']] : []).concat(kinds);
  let html = `<label>Order</label><select data-order="kind" ${at} data-key="order|${esc(s.id)}|kind">${kindOpts.map(([k, l]) => `<option value="${esc(k)}"${k === here ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  if (!o) {
    html += `<span class="full">No first order: none is written. The Career's orders follow as the war goes.</span>`;
    return `<tr class="orderrow"><td colspan="${span}"><div class="order">${html}</div></td></tr>`;
  }
  const byBase = o.kind === 'defend' || o.kind === 'raid', own = typeof o.lat === 'number' && typeof o.lon === 'number';
  if (o.kind !== 'defend' || own) {
    const where = R.orderPlace(s, o);
    html += `<label>Place</label><span class="v">${own ? `${esc(placeWords(o.lat, o.lon))} <small>· drag it on the globe</small> <button class="lnk" data-orderx="${i}" title="Back to the start's own place">×</button>`
      : `<small>${where && where.from === 'base' ? 'its base\'s' : 'the start\'s own'}</small> `
        + (S.orderPick ? `<button class="lnk on" data-orderpick="${i}" title="Esc to stop">CLICK THE GLOBE · ESC TO STOP</button>` : `<button class="lnk" data-orderpick="${i}">PICK ON THE GLOBE</button>`)}</span>`;
  }
  if (byBase || o.base != null) {
    // (A raid's port: one the enemy has a lane into (LaneRaidOn, LaneInto), by the lanes the host routed for the campaign as it is; until they
    // come, every enemy base.)
    const side = r.side && r.side.id, lanes = lanesNow();
    const list = (C().bases || []).filter(b => o.kind === 'defend' ? b.side === side : o.kind === 'raid' ? b.side !== side && R.laneInto(lanes, side, b.id) !== false : true)
      .slice().sort((a, b) => String(a.name).localeCompare(String(b.name)));
    const cur = o.base == null ? '' : String(o.base), opts = [['', 'None']].concat(cur && !list.some(b => b.id === cur) ? [[cur, baseName(cur)]] : []).concat(list.map(b => [b.id, b.name]));
    html += `<label>Base</label><select data-order="base" ${at} data-key="order|${esc(s.id)}|base">${opts.map(([k, l]) => `<option value="${esc(k)}"${k === cur ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>`;
  }
  const num = (k, label, unit) => `<label>${label}</label><span class="v"><input type="number" step="any" data-order="${k}" ${at} data-key="order|${esc(s.id)}|${k}" value="${typeof o[k] === 'number' ? o[k] : ''}" placeholder="${esc(D[k])}"> <small>${unit}</small></span>`;
  html += num('radiusNm', 'Within', 'nm') + num('hours', 'Hours', 'in all') + num('days', 'Days', 'to do it');
  // (The fallback said once in the row: by a warning when one applies, else in the kind's own line; for an air start's hold
  // (whose line has none) in the air start's sentence.)
  const air = s.kind === 'air', fb = R.orderFallback(air), warnings = R.orderWarnings(o, r.side && r.side.id, air, lanesNow());
  const warned = warnings.some(w => w.includes(fb)), does = (ORDER_DOES[o.kind] || ORDER_DOES.hold)(warned ? null : fb, air);
  const airLine = !air || o.kind === 'raid' ? '' : (o.kind === 'hold' || !ORDER_DOES[o.kind]) && !warned ? ` An air start's squadrons are given only an order they can carry out: else ${fb}.`
    : ' An air start\'s squadrons are given only an order they can carry out.';
  html += `<span class="full">${esc(does)} Blank: ${D.radiusNm} nm, ${D.hours} hours, ${D.days} days (the game's)${o.kind !== 'defend' ? '; no place: its base\'s, else the start\'s own' : ''}.`
    + esc(airLine)
    + ` Its title${o.title ? ` "${esc(String(o.title).trim())}"` : ' (none: the game\'s own)'} and briefing: <button class="lnk" data-ordertexts="${i}">EDIT IN TEXTS</button></span>`;
  for (const w of warnings) html += `<span class="full warn">${esc(w)}</span>`;
  return `<tr class="orderrow"><td colspan="${span}"><div class="order">${html}</div></td></tr>`;
}

// ======== Yards and prices ========
// "catalogue" [{ unit, side, nation, tier, aircraft, ground, cost, buildCost, days, limit, pool, poolAlso, max }] (Validate, ValidateLimits).
const catalogue = () => C().catalogue || [];
const limitOf = e => e.limit != null ? e.limit : e.max > 0 ? e.max : null;      // (CatalogueEntry.Limit)
const kindOfEntry = e => e.ground ? 'ground' : e.aircraft ? 'aircraft' : 'ship';
function catalogueBad(e) {
  const b = {}, list = catalogue();
  if (!e.unit) b.unit = 'It needs a class.';
  if (!model.sideOf(e.side)) b.side = 'A side of this campaign.';
  if (!e.nation) b.nation = 'It needs a nation.';
  if (e.max < 0) b.max = 'Not below 0.';
  if (e.limit != null && e.limit < 0) b.limit = 'Not below 0.';
  if (e.limit != null && e.max > 0) b.max = 'Give the limit alone: the old cap goes.';
  const limit = limitOf(e);
  if (limit != null && (e.aircraft || e.ground)) b.limit = 'Only a ship class has a limit.';
  if (e.pool != null && (!String(e.pool).trim() || limit == null)) b.pool = 'A shared pool needs the limit: the pool\'s total.';
  if (e.poolAlso != null && (e.pool == null || e.poolAlso.some(u => !String(u || '').trim()))) b.poolAlso = 'Only with a shared pool.';
  if (e.pool != null) {
    const mates = list.filter(x => x && x.side === e.side && x.pool === e.pool);
    if (mates.some(x => limitOf(x) !== limit || x.nation !== e.nation)) b.pool = 'Every class of a pool has the same limit and nation.';
    const sold = (e.poolAlso || []).find(u => list.some(x => x && x.side === e.side && x.unit === u));
    if (sold) b.poolAlso = `${unitName(sold)} is sold itself: give it the pool instead.`;
    const twice = (e.poolAlso || []).find(u => list.some(x => x && x !== e && x.side === e.side && x.pool != null && x.pool !== e.pool && (x.poolAlso || []).includes(u)));
    if (twice) b.poolAlso = `${unitName(twice)} is in two pools of the side.`;
  }
  return b;
}
const putCatalogue = (label, fn) => put('catalogue', label, l => { l = l || []; fn(l); return l.length ? l : undefined; });
table({ id: 'catalogue', group: YARDS, name: 'What can be bought',
  where: 'The classes a side can buy, from which rank on, and how many. A class not listed here cannot be bought.',
  cols: [col('unit', 'Class', 'unit', { kind: r => r.kindOf }), col('kind', 'Kind', 'pick', { options: () => [['ship', 'Ship'], ['aircraft', 'Aircraft'], ['ground', 'Landing force']] }),
         col('side', 'Side', 'pick', { options: sideOptions }), col('nation', 'Nation', 'pick', { options: nationOptions }),
         col('tier', 'From rank', 'pick', { number: true, options: r => ((C().ranks || {})[r.cells.side] || []).map((x, k) => [k, x.name || `Rank ${k + 1}`]) }),
         col('cost', 'Cost', 'whole', { ph: 'the game\'s' }), col('buildCost', 'Build cost', 'whole', { ph: 'its cost' }), col('days', 'Days', 'whole', { ph: 'the game\'s' }),
         col('limit', 'At most', 'whole', { ph: 'no limit' }), col('pool', 'Shared pool', 'text'), col('poolAlso', 'Pool also counts', 'unitchips'), col('max', 'Old cap', 'whole', { ph: 'none' })],
  shownCols: cols => cols.filter(c => c.key !== 'max' || catalogue().some(e => e && e.max)),
  count: () => catalogue().length,
  rows() {
    return catalogue().map((e, i) => row(i, { unit: e.unit, kind: kindOfEntry(e), side: e.side, nation: e.nation, tier: e.tier || 0, cost: e.cost || undefined, buildCost: e.buildCost || undefined,
      days: e.days || undefined, limit: e.limit, pool: e.pool, poolAlso: e.poolAlso || [], max: e.max || undefined }, {
      kindOf: e.ground ? 'ground' : e.aircraft ? 'air' : 'ship', bad: catalogueBad(e),
      set(k, v) {
        const label = `${unitName(e.unit) || 'A class'} for sale`;
        if (k === 'kind') return putCatalogue(label, l => { const x = l[i]; delete x.aircraft; delete x.ground; if (v === 'aircraft') x.aircraft = true; if (v === 'ground') x.ground = true; });
        if (k === 'poolAlso') return putCatalogue(label, l => field(l[i], k, v.length ? v : undefined));
        // (0 is the game's own cost and days: CatalogueEntry's default, left out.)
        if (k === 'tier') return putCatalogue(label, l => field(l[i], k, +v));
        // ((P2b fix) An emptied pool is no pool: ValidateLimits refuses a blank "pool".)
        if (k === 'pool') return putCatalogue(label, l => field(l[i], k, v === '' ? undefined : v));
        return putCatalogue(label, l => field(l[i], k, v));
      },
      drop: () => putCatalogue(`${unitName(e.unit) || 'A class'} no longer for sale`, l => l.splice(i, 1)) }));
  },
  add() {
    const side = (C().sides || [])[0];
    putCatalogue('A class for sale', l => l.push({ unit: '', side: side.id, nation: (side.nations || [])[0] || '', tier: 0 }));
    return null;
  } });

// "values" { unit: points } (Validate: above 0). A class the campaign sells or starts with and doesn't price takes the game's own value
// (Scoring.ShipValue, AircraftValue: the host's "price"): shown greyed, for a price typed over it.
const values = () => C().values || {};
const putValues = (label, fn) => put('values', label, v => { v = v || {}; v = fn(v) || v; return empty(v) ? undefined : v; });
const gamePrice = id => { const u = R.unitInfo(id); return u && u.price != null ? R.round(u.price) : null; };
function unpriced() {
  const out = new Set();
  for (const e of catalogue()) if (e && e.unit && !e.ground) out.add(e.unit);
  for (const f of C().forces || []) if (f && f.type !== 'Ground') for (const u of f.units || []) out.add(R.parseUnit(u).id);
  return [...out].filter(id => id && !has(values(), id));
}
table({ id: 'values', group: YARDS, name: 'Prices',
  where: 'What a class costs in points, and what sinking it is worth. A class not listed takes the game\'s own worked-out price, shown greyed.',
  cols: [col('unit', 'Class', 'unit', { kind: 'any' }), col('points', 'Points', 'num')],
  keys: [col('unit', 'Class', 'unit', { kind: 'any' }), col('points', 'Points', 'num')],
  create: k => has(values(), k.unit) ? `${unitName(k.unit)} has its price already.` : (putValues(`${unitName(k.unit)}'s price`, v => { v[k.unit] = k.points; }), null),
  count: () => Object.keys(values()).length,
  rows() {
    const own = Object.entries(values()).map(([id, points]) => row(id, { unit: id, points }, {
      under: { points: gamePrice(id) != null ? `the game's: ${gamePrice(id)}` : '' }, bad: !(points > 0) ? { points: 'A price is above 0.' } : {},
      set(k, v) {
        if (k === 'unit') return has(values(), v) && v !== id ? `${unitName(v)} has its price already.` : putValues(`${unitName(v)}'s price`, o => renamed(o, id, v, points));
        if (v === undefined) return putValues(`${unitName(id)}: the game's price`, o => { delete o[id]; });
        return putValues(`${unitName(id)}'s price`, o => { o[id] = v; });
      },
      drop: () => putValues(`${unitName(id)}: the game's price`, o => { delete o[id]; }) }));
    // (Greyed: the game's own, for a price typed over it.)
    const theirs = unpriced().map(id => row('game:' + id, { unit: id, points: undefined }, { state: 'mod', fixedKey: true, ph: { points: gamePrice(id) != null ? String(gamePrice(id)) : '' },
      under: { points: 'the game\'s own price' },
      set: (k, v) => k === 'points' && v !== undefined ? putValues(`${unitName(id)}'s price`, o => { o[id] = v; }) : null }));
    return own.concat(theirs);
  } });

// "yards" { nation: "base, base" } (Validate: each a base). None: the loader's default.
const dictTable = (key, label) => ({
  of: () => C()[key] || {},
  put: (l, fn) => put(key, l || label, d => { d = d || {}; d = fn(d) || d; return empty(d) ? undefined : d; }),
});
const yardsT = dictTable('yards', 'Shipyards');
table({ id: 'yards', group: YARDS, name: 'Shipyards',
  where: 'Where each nation\'s new ships are built and delivered: at the safest of its yards that its side holds.',
  cols: [col('nation', 'Nation', 'pick', { options: nationOptions }), col('bases', 'Built at', 'bases', { options: () => (C().bases || []).map(b => [b.id, b.name]) })],
  keys: [col('nation', 'Nation', 'pick', { options: () => nationOptions().filter(([n]) => !has(yardsT.of(), n)) })],
  create: k => (yardsT.put(`${nationLabel(k.nation)}'s yards`, d => { d[k.nation] = ''; }), null),
  count: () => Object.keys(yardsT.of()).length,
  rows: () => Object.entries(yardsT.of()).map(([n, list]) => row(n, { nation: n, bases: idsOf(list) }, {
    bad: idsOf(list).some(id => !model.base(id)) ? { bases: 'Each yard is a base of this campaign.' } : {},
    set: (k, v) => k === 'nation' ? (has(yardsT.of(), v) && v !== n ? `${nationLabel(v)} has its yards already.` : yardsT.put(`${nationLabel(v)}'s yards`, d => renamed(d, n, v, list)))
      : yardsT.put(`${nationLabel(n)}'s yards`, d => { d[n] = v.join(', '); }),
    drop: () => yardsT.put(`${nationLabel(n)}: no yards`, d => { delete d[n]; }) })) });

// "yardChoices" { unit: "base, base" }: the yards the player picks from for a class (Sim/Shipyards.ChoiceYards; the loader checks none).
const choicesT = dictTable('yardChoices', 'Yards for one class');
table({ id: 'yardChoices', group: YARDS, name: 'Yards for one class',
  where: 'A class whose yard the player picks when ordering it, from these (those its side holds). A class not listed is built at its nation\'s yards.',
  cols: [col('unit', 'Class', 'unit', { kind: 'ship' }), col('bases', 'Built at', 'bases', { options: () => (C().bases || []).map(b => [b.id, b.name]) })],
  keys: [col('unit', 'Class', 'unit', { kind: 'ship' })],
  create: k => has(choicesT.of(), k.unit) ? `${unitName(k.unit)} is listed already.` : (choicesT.put(`Yards for ${unitName(k.unit)}`, d => { d[k.unit] = ''; }), null),
  count: () => Object.keys(choicesT.of()).length,
  rows: () => Object.entries(choicesT.of()).map(([u, list]) => row(u, { unit: u, bases: idsOf(list) }, {
    set: (k, v) => k === 'unit' ? (has(choicesT.of(), v) && v !== u ? `${unitName(v)} is listed already.` : choicesT.put(`Yards for ${unitName(v)}`, d => renamed(d, u, v, list)))
      : choicesT.put(`Yards for ${unitName(u)}`, d => { d[u] = v.join(', '); }),
    drop: () => choicesT.put(`${unitName(u)}: its nation's yards`, d => { delete d[u]; }) })) });

// "aircraftYards" { nation: "base, base" } (Validate: a nation of a side; each a depot, a port or naval base, of that side).
const airYardsT = dictTable('aircraftYards', 'Aircraft delivered at');
const nationSide = n => (C().sides || []).find(s => (s.nations || []).includes(n));
table({ id: 'aircraftYards', group: YARDS, name: 'Aircraft delivered at',
  where: 'The yards a nation\'s bought aircraft can be ordered for: they arrive at the airfield by the yard picked. A nation not listed: at the field by its yard.',
  cols: [col('nation', 'Nation', 'pick', { options: nationOptions }),
         col('bases', 'Delivered at', 'bases', { options: r => (C().bases || []).filter(b => b.depot && b.kind !== 'AirBase' && nationSide(r.cells.nation) && b.side === nationSide(r.cells.nation).id).map(b => [b.id, b.name]) })],
  keys: [col('nation', 'Nation', 'pick', { options: () => nationOptions().filter(([n]) => !has(airYardsT.of(), n)) })],
  create: k => (airYardsT.put(`${nationLabel(k.nation)}'s aircraft yards`, d => { d[k.nation] = ''; }), null),
  count: () => Object.keys(airYardsT.of()).length,
  rows: () => Object.entries(airYardsT.of()).map(([n, list]) => {
    const side = nationSide(n), ids = idsOf(list), bad = {};
    if (!side) bad.nation = 'A nation of one of the sides.';
    if (!ids.length || ids.some(id => { const b = model.base(id); return !b || !b.depot || b.kind === 'AirBase' || !side || b.side !== side.id; }))
      bad.bases = 'Depots of its side: ports or naval bases.';
    return row(n, { nation: n, bases: ids }, { bad,
      set: (k, v) => k === 'nation' ? (has(airYardsT.of(), v) && v !== n ? `${nationLabel(v)} is listed already.` : airYardsT.put(`${nationLabel(v)}'s aircraft yards`, d => renamed(d, n, v, list)))
        : airYardsT.put(`${nationLabel(n)}'s aircraft yards`, d => { d[n] = v.join(', '); }),
      drop: () => airYardsT.put(`${nationLabel(n)}: no aircraft yards`, d => { delete d[n]; }) });
  }) });

// ======== Ships and aircraft ========
// "airWings" { "<class>" or "<class> named <ship>": { aircraft: "Squadron1,12|Squadron2,10" or "" } } (Validate: AirWings.Valid). A row a
// line; the game's own line of the class shown under it (its Default variant's, else its [AirGroup]: AirWings.Named).
const wingsT = dictTable('airWings', 'Carrier air wings');
// (AirWings.Valid: empty takes the aircraft off; else "<squadron>,<count>" parts, each count a whole number above 0 that int.TryParse
// reads, so at most MOST_COUNT.)
const wingValid = line => !String(line || '').trim() || String(line).split('|').every(p => { const f = p.split(','); return f.length >= 2 && f[0].trim() && /^[+-]?\d+$/.test(f[1].trim()) && +f[1] > 0 && +f[1] <= MOST_COUNT; });
// ((P2b: squadron chips) A line's squadrons as chips: each "Squadron<N>,<count>", in the line's order. The
// game names an aircraft's squadrons so (FlightDeck.LoadAircraftData: its <aircraft>_squadrons.ini's [Default], then [Squadron1] to
// [Squadron<NumberOfSquadrons>]) and reads a line's "|" parts as "<squadron>,<count>[,<crew skill>]" (FlightDeck.LoadAirgroupFromIni). A line
// the loader takes that is not such parts alone ("Default,12", a crew skill, spaces, a count written "+12") gives null: it is shown as
// written, and no chip rewrites it. "" is no squadron: the aircraft taken off the carrier.
const SQUADRON_PART = /^Squadron([1-9]\d*),([1-9]\d*)$/, MOST_COUNT = 2147483647;     // (the count an int: AirWings.Valid's int.TryParse)
function squadronsOf(line) {
  const s = line == null ? '' : String(line);
  if (s === '') return [];
  const parts = s.split('|').map(p => SQUADRON_PART.exec(p));
  return parts.every(m => m && +m[2] <= MOST_COUNT) ? parts.map(m => ({ n: +m[1], count: +m[2] })) : null;
}
const squadronLine = list => list.map(s => `Squadron${s.n},${s.count}`).join('|');
// (AirWings.Count: the count after each squadron.)
const wingCounts = line => String(line || '').split('|').map(p => +(p.split(',')[1] || 0) || 0);
const wingWords = line => {
  if (!String(line || '').trim()) return 'taken off';
  const parts = wingCounts(line);
  return `${plural(parts.length, 'squadron')}, ${plural(parts.reduce((a, b) => a + b, 0), 'aircraft', 'aircraft')}`;
};
// (The game's own line in words: "Squadron 9: 10 aircraft", "Squadrons 5 and 7: 10 aircraft each", "Squadrons 4 and 14: 11 and 10
// aircraft"; the colon so that one squadron's count can't read as a second squadron. One it writes otherwise, as written.)
const andList = l => l.length > 1 ? `${l.slice(0, -1).join(', ')} and ${l[l.length - 1]}` : l.join('');
function gameWords(line) {
  const sq = squadronsOf(line);
  if (!sq) return line;
  if (!sq.length) return 'none';
  const counts = sq.map(s => s.count);
  const same = counts.every(n => n === counts[0]);
  return `${sq.length > 1 ? 'Squadrons' : 'Squadron'} ${andList(sq.map(s => s.n))}: ${same ? counts[0] : andList(counts)} aircraft${same && sq.length > 1 ? ' each' : ''}`;
}
const gameWing = (unit, aircraft) => { const w = (R.unitInfo(unit) || {}).wings || {}, own = w.Default || w[''] || {}; return has(own, aircraft) ? own[aircraft] : null; };
// (Whether the host read the class's wings: a class it knows none of says nothing of the game's.)
const wingsKnown = unit => !!(R.unitInfo(unit) || {}).wings;
table({ id: 'airWings', group: SHIPS, name: 'Carrier air wings',
  where: 'The squadrons a carrier class flies, or one named ship of it, in place of the game\'s own: each squadron of the aircraft and how many it has. No squadron left takes the aircraft off the carrier.',
  cols: [col('unit', 'Carrier', 'unit', { kind: 'ship' }), col('ship', 'Only the ship named', 'text', { ph: 'every ship of the class' }), col('aircraft', 'Aircraft', 'unit', { kind: 'air' }),
         col('line', 'Squadrons', 'wing')],
  keys: [col('unit', 'Carrier', 'unit', { kind: 'ship' }), col('aircraft', 'Aircraft', 'unit', { kind: 'air' })],
  create(k) {
    if (has(wingsT.of()[k.unit], k.aircraft)) return `${unitName(k.unit)} has a line for ${unitName(k.aircraft)} already.`;
    // (Its line starts as the game's own: a row that changes nothing until it is typed over.)
    wingsT.put(`${unitName(k.unit)}'s air wing`, d => { d[k.unit] = Object.assign(d[k.unit] || {}, { [k.aircraft]: gameWing(k.unit, k.aircraft) || '' }); });
    return null;
  },
  count: () => Object.values(wingsT.of()).reduce((n, w) => n + Object.keys(w || {}).length, 0),
  rows: () => Object.entries(wingsT.of()).flatMap(([key, lines]) => Object.entries(lines || {}).map(([air, line]) => {
    const { unit, ship } = keyOf(key), game = gameWing(unit, air), sq = squadronsOf(line);
    const theirs = game != null ? `the game's: ${gameWords(game)}` : wingsKnown(unit) ? 'the game\'s: none' : '';
    return row(key + '|' + air, { unit, ship: ship || '', aircraft: air, line }, {
      under: { line: sq && !sq.length ? theirs : [wingWords(line), theirs].filter(Boolean).join(' · ') },
      bad: wingValid(line) ? {} : { line: 'The game can\'t read this line: each squadron needs its aircraft, a whole number above 0.' },
      squadrons: sq,
      // ((P2b fix) + squadron: the lowest Squadron<N> of the aircraft's own not on the line yet, N up to the squadrons the game
      // names for it (FlightDeck.LoadAircraftData: Squadron1 to NumberOfSquadrons, served as the unit's "squadrons"); none when every one
      // is on the line or the host doesn't know them. As many aircraft as the line's last squadron, else the first of the game's own line
      // for it here, else 1.)
      nextSquadron: () => {
        const most = (R.unitInfo(air) || {}).squadrons;
        if (!sq || !Number.isInteger(most)) return null;
        let n = 1;
        while (n <= most && sq.some(s => s.n === n)) n++;
        return n > most ? null : { n, count: sq.length ? sq[sq.length - 1].count : (game ? wingCounts(game)[0] : 0) || 1 };
      },
      // (No squadron to add, the aircraft's squadrons known: why, in one plain line.)
      noSquadron: () => !sq || !Number.isInteger((R.unitInfo(air) || {}).squadrons) ? '' : sq.length ? 'the game has no other squadron of it' : 'the game has no squadron of it',
      set(k, v) {
        const label = `${ship || unitName(unit)}'s air wing`;
        if (k === 'line') return wingsT.put(label, d => { d[key][air] = v == null ? '' : v; });
        if (k === 'aircraft') return has(lines, v) && v !== air ? `${unitName(v)} has its line already.` : wingsT.put(label, d => { d[key] = renamed(d[key], air, v, line); });
        // (Another carrier or ship: the line moves to that key, made at the end if new; the old key goes with its last line.)
        const to = k === 'unit' ? namedKey(v, ship) : namedKey(unit, String(v || '').trim());
        if (to === key) return null;
        if (has(wingsT.of()[to], air)) return `That carrier has a line for ${unitName(air)} already.`;
        return wingsT.put(label, d => { delete d[key][air]; if (empty(d[key])) delete d[key]; d[to] = Object.assign(d[to] || {}, { [air]: line }); });
      },
      drop: () => wingsT.put(`${ship || unitName(unit)}: the game's ${unitName(air)}`, d => { delete d[key][air]; if (empty(d[key])) delete d[key]; }) });
  })) });

// "startingWingStrength" { "<class> named <ship>": share } (Validate: above 0, at most 1; a ship a surface force names, in any case).
const strengthT = dictTable('startingWingStrength', 'Wing strength at the start');
const forceNames = (unit, ship) => (C().forces || []).some(f => f && f.type === 'Surface' && (f.units || []).some(u => { const p = R.parseUnit(u); return p.id === unit && R.shipsOf(u).some(n => n.toLowerCase() === String(ship).trim().toLowerCase()); }));
table({ id: 'startingWingStrength', group: SHIPS, name: 'Wing strength at the start',
  where: 'A named carrier that starts with part of her wing only (1 is the whole wing); the rest is made good at a depot.',
  cols: [col('unit', 'Carrier', 'unit', { kind: 'ship' }), col('ship', 'Ship', 'text'), col('share', 'Share of the wing', 'num')],
  keys: [col('unit', 'Carrier', 'unit', { kind: 'ship' }), col('ship', 'Ship', 'text')],
  create: k => has(strengthT.of(), namedKey(k.unit, k.ship)) ? `${k.ship} is listed already.` : (strengthT.put(`${k.ship}'s wing at the start`, d => { d[namedKey(k.unit, k.ship)] = 1; }), null),
  count: () => Object.keys(strengthT.of()).length,
  rows: () => Object.entries(strengthT.of()).map(([key, share]) => {
    const { unit, ship } = keyOf(key), bad = {};
    if (!ship) bad.ship = 'It names a ship.';
    else if (!forceNames(unit, ship)) bad.ship = 'No surface force names this ship of the class.';
    if (!(share > 0 && share <= 1)) bad.share = 'Above 0, at most 1.';
    return row(key, { unit, ship: ship || '', share }, { bad,
      set(k, v) {
        // ((P2b fix) An emptied share is refused, as the year of "Weapons a class gets later": Validate needs one above 0.)
        if (k === 'share') return v === undefined ? 'Above 0, at most 1.' : strengthT.put(`${ship}'s wing at the start`, d => { d[key] = v; });
        const to = k === 'unit' ? namedKey(v, ship) : namedKey(unit, String(v || '').trim());
        return to !== key && has(strengthT.of(), to) ? 'That ship is listed already.' : strengthT.put(`${ship}'s wing at the start`, d => renamed(d, key, to, share));
      },
      drop: () => strengthT.put(`${ship}: her whole wing`, d => { delete d[key]; }) });
  }) });

// "standIns" ["<class> named <ship>"] (Validate: a ship a surface force names). None: the loader's default.
const standIns = () => C().standIns || [];
const putStandIns = (label, fn) => put('standIns', label, l => { l = l || []; fn(l); return l.length ? l : undefined; });
table({ id: 'standIns', group: SHIPS, name: 'Stand-ins',
  where: 'A ship the game has no model for, played by another class under her own name. She never counts as one of that class.',
  cols: [col('unit', 'Played by', 'unit', { kind: 'ship' }), col('ship', 'Her name', 'text')],
  keys: [col('unit', 'Played by', 'unit', { kind: 'ship' }), col('ship', 'Her name', 'text')],
  create: k => standIns().includes(namedKey(k.unit, k.ship)) ? `${k.ship} is listed already.` : (putStandIns(`${k.ship} a stand-in`, l => l.push(namedKey(k.unit, k.ship))), null),
  count: () => standIns().length,
  rows: () => standIns().map((key, i) => {
    const { unit, ship } = keyOf(key);
    return row(i, { unit, ship: ship || '' }, { bad: ship && forceNames(unit, ship) ? {} : { ship: 'It names a ship a surface force has, of this class.' },
      set: (k, v) => putStandIns(`${ship} a stand-in`, l => { l[i] = k === 'unit' ? namedKey(v, ship) : namedKey(unit, String(v || '').trim()); }),
      drop: () => putStandIns(`${ship} no stand-in`, l => l.splice(i, 1)) });
  }) });

// "replenishment" { unit: { fuelT, ammoT } } (Validate: neither below 0, together above 0) and "tankers" { unit: { fuelT } } (above 0).
const replenT = dictTable('replenishment', 'Replenishment ships'), tankersT = dictTable('tankers', 'Tanker aircraft');
table({ id: 'replenishment', group: SHIPS, name: 'Replenishment ships',
  where: 'What each replenishment class carries for the groups it meets: fuel for their bunkers and weapons by weight. A class not listed is no replenishment ship.',
  cols: [col('unit', 'Class', 'unit', { kind: 'ship' }), col('fuelT', 'Fuel (t)', 'num'), col('ammoT', 'Weapons (t)', 'num')],
  keys: [col('unit', 'Class', 'unit', { kind: 'ship' })],
  create: k => has(replenT.of(), k.unit) ? `${unitName(k.unit)} is listed already.` : (replenT.put(`${unitName(k.unit)} a replenishment ship`, d => { d[k.unit] = { fuelT: 0, ammoT: 0 }; }), null),
  count: () => Object.keys(replenT.of()).length,
  rows: () => Object.entries(replenT.of()).map(([u, v]) => {
    const o = v || {}, f = o.fuelT || 0, a = o.ammoT || 0;
    return row(u, { unit: u, fuelT: o.fuelT, ammoT: o.ammoT }, { bad: f < 0 || a < 0 ? { fuelT: 'Neither below 0.' } : f + a <= 0 ? { fuelT: 'Fuel or weapons above 0.' } : {},
      set: (k, x) => k === 'unit' ? (has(replenT.of(), x) && x !== u ? `${unitName(x)} is listed already.` : replenT.put(`${unitName(x)}'s load`, d => renamed(d, u, x, v)))
        : replenT.put(`${unitName(u)}'s load`, d => { field(d[u] = d[u] || {}, k, x); }),
      drop: () => replenT.put(`${unitName(u)} no replenishment ship`, d => { delete d[u]; }) });
  }) });
table({ id: 'tankers', group: SHIPS, name: 'Tanker aircraft',
  where: 'The fuel each tanker class gives away in the air, on top of its own tanks. A type not listed is no tanker.',
  cols: [col('unit', 'Class', 'unit', { kind: 'air' }), col('fuelT', 'Fuel (t)', 'num')],
  keys: [col('unit', 'Class', 'unit', { kind: 'air' })],
  create: k => has(tankersT.of(), k.unit) ? `${unitName(k.unit)} is listed already.` : (tankersT.put(`${unitName(k.unit)} a tanker`, d => { d[k.unit] = { fuelT: 0 }; }), null),
  count: () => Object.keys(tankersT.of()).length,
  rows: () => Object.entries(tankersT.of()).map(([u, v]) => row(u, { unit: u, fuelT: (v || {}).fuelT }, { bad: ((v || {}).fuelT || 0) > 0 ? {} : { fuelT: 'Above 0.' },
    set: (k, x) => k === 'unit' ? (has(tankersT.of(), x) && x !== u ? `${unitName(x)} is listed already.` : tankersT.put(`${unitName(x)}'s fuel`, d => renamed(d, u, x, v)))
      : tankersT.put(`${unitName(u)}'s fuel`, d => { field(d[u] = d[u] || {}, k, x); }),
    drop: () => tankersT.put(`${unitName(u)} no tanker`, d => { delete d[u]; }) })) });

// "convoys" { merchants: { nation: [unit] }, escorts: { nation: unit }, airlifts: { nation: unit } } (ConvoyDefinition; Sim/Supply reads a
// nation with an empty list as one with none, so an emptied list goes, and an emptied part, and the block). An escort and an airlift
// transport are one a nation.
const convoys = () => C().convoys || {};
const putConvoys = (label, fn) => put('convoys', label, c => {
  c = c || {};
  fn(c);
  for (const use of Object.keys(USE_WORDS)) {
    if (!has(c, use) || !c[use] || typeof c[use] !== 'object') continue;
    for (const n of Object.keys(c[use])) if (empty(c[use][n])) delete c[use][n];
    if (empty(c[use])) delete c[use];
  }
  return empty(c) ? undefined : c;
});
function convoyRows() {
  const out = [], c = convoys();
  for (const [n, list] of Object.entries(c.merchants || {})) (Array.isArray(list) ? list : []).forEach((u, i) => out.push({ use: 'merchants', nation: n, unit: u, i }));
  for (const use of ['escorts', 'airlifts']) for (const [n, u] of Object.entries(c[use] || {})) out.push({ use, nation: n, unit: u, i: -1 });
  return out;
}
const takeConvoy = (c, x) => { if (x.use === 'merchants') c.merchants[x.nation].splice(x.i, 1); else delete c[x.use][x.nation]; };
const giveConvoy = (c, use, nation, unit) => {
  c[use] = c[use] || {};
  if (use === 'merchants') (c.merchants[nation] = c.merchants[nation] || []).push(unit); else c[use][nation] = unit;
};
table({ id: 'convoys', group: SHIPS, name: 'Convoy ships',
  where: 'The merchant ships, escorts and airlift transports each nation\'s convoys and airlifts are made of. A nation with none uses the first of its side\'s that has some.',
  cols: [col('nation', 'Nation', 'pick', { options: nationOptions }), col('use', 'Used as', 'pick', { options: () => Object.entries(USE_WORDS) }), col('unit', 'Class', 'unit', { kind: r => r.cells.use === 'airlifts' ? 'air' : 'ship' })],
  keys: [col('nation', 'Nation', 'pick', { options: nationOptions }), col('use', 'Used as', 'pick', { options: () => Object.entries(USE_WORDS) }), col('unit', 'Class', 'unit', { kind: 'any' })],
  create(k) {
    if (k.use !== 'merchants' && has(convoys()[k.use], k.nation)) return `${nationLabel(k.nation)} has its ${USE_WORDS[k.use].toLowerCase()} already: one a nation.`;
    putConvoys(`${nationLabel(k.nation)}'s convoys`, c => giveConvoy(c, k.use, k.nation, k.unit));
    return null;
  },
  count: () => convoyRows().length,
  rows: () => convoyRows().map(x => row(`${x.use}|${x.nation}|${x.i}`, { nation: x.nation, use: x.use, unit: x.unit }, {
    set(k, v) {
      const label = `${nationLabel(x.nation)}'s convoys`;
      if (k === 'unit' && x.use === 'merchants') return putConvoys(label, c => { c.merchants[x.nation][x.i] = v; });
      if (k === 'unit') return putConvoys(label, c => { c[x.use][x.nation] = v; });
      const use = k === 'use' ? v : x.use, nation = k === 'nation' ? v : x.nation;
      if (use !== 'merchants' && has(convoys()[use], nation)) return `${nationLabel(nation)} has its ${USE_WORDS[use].toLowerCase()} already: one a nation.`;
      return putConvoys(label, c => { takeConvoy(c, x); giveConvoy(c, use, nation, x.unit); });
    },
    drop: () => putConvoys(`${nationLabel(x.nation)}: no ${unitName(x.unit)}`, c => takeConvoy(c, x)) })) });

// hull_names.json { year, classes: { unit: { nation, names } }, extras } (ValidateHullNames: a nation of the campaign's, names given, none
// empty, none twice). Its year follows the campaign's start (Setup carries it); its spare names ("extras") are kept as they are.
const hullClasses = () => (model.hullNames && model.hullNames.classes) || {};
// (A line break in the names' box parts two names as ";" does: no name holds one.)
const NAMES_SPLIT = /\s*[;\n]\s*/;
// ((P2b fix) ValidateHullNames: no spare name ("extras", any navy, any kind) is a real name of the lists, compared trimmed, in any
// case, and also without its hull number (Hull.ShortName: a last word with a "-" and a digit).)
const shortName = n => { const w = String(n == null ? '' : n).split(' '), last = w[w.length - 1]; return w.length > 1 && last.includes('-') && /\d/.test(last) ? w.slice(0, -1).join(' ') : String(n == null ? '' : n); };
function spare(list) {
  const extras = Object.values((model.hullNames && model.hullNames.extras) || {}).flatMap(k => Object.values(k || {}).flatMap(l => Array.isArray(l) ? l : []));
  const taken = new Set(extras.flatMap(n => [String(n).trim().toLowerCase(), shortName(String(n).trim()).toLowerCase()]));
  return list.find(n => taken.has(shortName(n).trim().toLowerCase()));
}
table({ id: 'hullNames', group: SHIPS, name: 'Ship names for new hulls',
  where: 'The names new ships of a class take, in order, when they fly its navy\'s flag; the game\'s own named hulls first. Names are separated by ";". Kept beside the campaign, for its start year.',
  cols: [col('unit', 'Class', 'unit', { kind: 'ship' }), col('nation', 'Navy', 'pick', { options: nationOptions }), col('names', 'Names, in order', 'text', { long: true })],
  keys: [col('unit', 'Class', 'unit', { kind: 'ship' }), col('nation', 'Navy', 'pick', { options: nationOptions })],
  create: k => has(hullClasses(), k.unit) ? `${unitName(k.unit)} has its names already.` : (hullChange(`Names for ${unitName(k.unit)}`, h => { h.classes[k.unit] = { nation: k.nation, names: [] }; }), null),
  count: () => Object.keys(hullClasses()).length,
  rows: () => Object.entries(hullClasses()).map(([u, c]) => {
    const o = c || {}, list = Array.isArray(o.names) ? o.names : [], bad = {};
    if (!o.nation || !nations().includes(o.nation)) bad.nation = 'A nation of this campaign.';
    const seen = new Set(), twice = list.find(n => { const k = String(n).trim().toLowerCase(); if (seen.has(k)) return true; seen.add(k); return false; });
    if (!list.length || list.some(n => !String(n || '').trim())) bad.names = 'Its names, none empty.';
    else if (twice) bad.names = `${twice} is there twice.`;
    else if (spare(list)) bad.names = `${spare(list)} is a spare name of a navy too.`;
    return row(u, { unit: u, nation: o.nation, names: list.join('; ') }, { bad, under: { names: plural(list.length, 'name') },
      set(k, v) {
        if (k === 'unit') return has(hullClasses(), v) && v !== u ? `${unitName(v)} has its names already.` : hullChange(`Names for ${unitName(v)}`, h => { h.classes = renamed(h.classes, u, v, c); });
        if (k === 'names') return hullChange(`Names for ${unitName(u)}`, h => { h.classes[u].names = String(v || '').split(NAMES_SPLIT).map(s => s.trim()).filter(Boolean); });
        return hullChange(`Names for ${unitName(u)}`, h => { field(h.classes[u], k, v); });
      },
      drop: () => hullChange(`No names for ${unitName(u)}`, h => { delete h.classes[u]; }) });
  }) });

// "loadoutDates" { aircraft: { loadout: year } } (Validate: an aircraft, a loadout and a year 1900-2100) and "loadouts" { class: loadout }
// (both given). The loadouts are the game's, with their years, from the host (/api/units "loadouts").
const loadoutOptions = unit => ((R.unitInfo(unit) || {}).loadouts || []).map(l => [l.name, l.year ? `${l.name} (the game's: ${l.year})` : l.name]);
const datesT = dictTable('loadoutDates', 'Weapons a class gets later'), shipLoadT = dictTable('loadouts', 'Weapons a ship class sails with');
table({ id: 'loadoutDates', group: SHIPS, name: 'Weapons a class gets later',
  where: 'The year an aircraft may fly a loadout from in this campaign, in place of the game\'s own year for it.',
  cols: [col('unit', 'Aircraft', 'unit', { kind: 'air' }), col('loadout', 'Loadout', 'pick', { options: r => loadoutOptions(r.cells.unit) }), col('year', 'From the year', 'whole')],
  keys: [col('unit', 'Aircraft', 'unit', { kind: 'air' }), col('loadout', 'Loadout', 'pick', { options: k => loadoutOptions(k.unit) })],
  create(k) {
    if (has(datesT.of()[k.unit], k.loadout)) return `${unitName(k.unit)}'s ${k.loadout} is listed already.`;
    const game = ((R.unitInfo(k.unit) || {}).loadouts || []).find(l => l.name === k.loadout);
    // (Its year starts as the game's own, else the campaign's: a row that changes nothing until it is typed over.)
    datesT.put(`${unitName(k.unit)}'s ${k.loadout}`, d => { d[k.unit] = Object.assign(d[k.unit] || {}, { [k.loadout]: game && game.year ? game.year : model.startYear() }); });
    return null;
  },
  count: () => Object.values(datesT.of()).reduce((n, o) => n + Object.keys(o || {}).length, 0),
  rows: () => Object.entries(datesT.of()).flatMap(([u, dates]) => Object.entries(dates || {}).map(([l, y]) => row(u + '|' + l, { unit: u, loadout: l, year: y }, {
    bad: Number.isInteger(y) && y >= 1900 && y <= 2100 ? {} : { year: 'A year, 1900 to 2100.' },
    set(k, v) {
      const label = `${unitName(u)}'s ${l}`;
      if (k === 'year') return v === undefined ? 'A year, 1900 to 2100.' : datesT.put(label, d => { d[u][l] = v; });
      if (k === 'loadout') return has(dates, v) && v !== l ? `${v} is listed already.` : datesT.put(label, d => { d[u] = renamed(d[u], l, v, y); });
      if (has(datesT.of()[v], l)) return `${unitName(v)}'s ${l} is listed already.`;
      return datesT.put(label, d => { delete d[u][l]; if (empty(d[u])) delete d[u]; d[v] = Object.assign(d[v] || {}, { [l]: y }); });
    },
    drop: () => datesT.put(`${unitName(u)}'s ${l}: the game's year`, d => { delete d[u][l]; if (empty(d[u])) delete d[u]; }) }))) });
table({ id: 'loadouts', group: SHIPS, name: 'Weapons a ship class sails with',
  where: 'A ship class\'s loadout in this campaign where nothing else is asked for, in place of the one of the year.',
  cols: [col('unit', 'Class', 'unit', { kind: 'ship' }), col('loadout', 'Loadout', 'pick', { options: r => loadoutOptions(r.cells.unit) })],
  keys: [col('unit', 'Class', 'unit', { kind: 'ship' }), col('loadout', 'Loadout', 'pick', { options: k => loadoutOptions(k.unit) })],
  create: k => has(shipLoadT.of(), k.unit) ? `${unitName(k.unit)} is listed already.` : (shipLoadT.put(`${unitName(k.unit)}'s loadout`, d => { d[k.unit] = k.loadout; }), null),
  count: () => Object.keys(shipLoadT.of()).length,
  rows: () => Object.entries(shipLoadT.of()).map(([u, l]) => row(u, { unit: u, loadout: l }, {
    bad: String(l || '').trim() ? {} : { loadout: 'A loadout of the class.' },
    set: (k, v) => k === 'unit' ? (has(shipLoadT.of(), v) && v !== u ? `${unitName(v)} is listed already.` : shipLoadT.put(`${unitName(v)}'s loadout`, d => renamed(d, u, v, l)))
      : shipLoadT.put(`${unitName(u)}'s loadout`, d => { d[u] = v || ''; }),
    drop: () => shipLoadT.put(`${unitName(u)}: the year's loadout`, d => { delete d[u]; }) })) });

// "removedUnits" [unit]: classes taken out, whose ships a saved game drops (State/SaveMigration). Shown, not edited: made when a class leaves
// every force; an entry may go (the loader asks nothing of the list).
table({ id: 'removedUnits', group: SHIPS, name: 'Classes taken out',
  where: 'Classes taken out of this campaign: a saved game that still holds their ships drops them as it loads. Made when the last of a class leaves the forces.',
  cols: [col('unit', 'Class', 'label')], fixed: true,
  count: () => (C().removedUnits || []).length,
  rows: () => (C().removedUnits || []).map((u, i) => row(i, { unit: `${unitName(u)} · ${u}` }, {
    drop: () => put('removedUnits', `${unitName(u)} kept in saved games`, l => { l.splice(i, 1); return l.length ? l : undefined; }) })) });

// ======== The bases ========
// ((P2d part 2; the design page tools/GlobeEditor/landwar.html, part B) The campaign's "ground" block (GroundDefinition, CD:2015-2045) in
// four tables: who defends a base, by nation; the Defences shop; the garrison's size by kind of base; the landing ships' battalions. Its
// "units" and "garrisonStrength" have no control: kept as they are. The loader checks nothing of these four keys
// (Validate, CD:544-: its only "ground" rule is the ground forces' units, CD:647-648), so nothing here is refused; a unit name the game lacks
// is the host's warning (EditorCampaigns.cs:151-153), marked on its chip. A nation's list or a dictionary emptied goes: the game reads a
// nation with an empty list as one with none (Invasions.NationWith, :556-561) and a missing key as GroundDefinition's own empty one.
const BASES = 'The bases';
const ground = () => C().ground || {};
const shortSide = id => String(sideName(id)).split(/[ /]/)[0];      // (as the tabs say a side: "NATO", "Soviet")
const daysWord = d => `${d} day${d === 1 ? '' : 's'}`;
// One key of the block in one step: model.set on the block, so its other keys (the landing forces other windows hold) stay as they are; the
// block made with its first key, and taken out with its last (a campaign without one reads GroundDefinition's own, CD:231).
function putGround(key, label, make) {
  const g = C().ground, next = make(clone(g ? g[key] : undefined));
  if (!g || typeof g !== 'object') return next === undefined ? false : model.set(C(), 'ground', { [key]: next }, label);
  if (next === undefined && has(g, key) && Object.keys(g).length === 1) return model.set(C(), 'ground', undefined, label);
  return model.set(g, key, next, label);
}

// "garrisons", "airDefence", "troops" { nation: ["unit" or "unit xN"] } (Invasions.First, :521-528: the first n of the list, round again when
// shorter; a base's nation while its side holds it, else the holder's first nation with a list, NationWith). One row a nation of any of the
// three. A nation added by + ADD A ROW is written with its first unit (an empty list would count in Invasions.MostDefenders, :253 and :258).
const DEFENDS = [['garrisons', 'Coast guns and missile sites', 'coast guns and missile sites'], ['airDefence', 'SAM sites', 'SAM sites'], ['troops', 'Troops', 'troops']];
const defenderNations = () => { const g = ground(), out = []; for (const [k] of DEFENDS) for (const n of Object.keys((g[k] && typeof g[k] === 'object') ? g[k] : {})) if (!out.includes(n)) out.push(n); return out; };
let pendingNation = null;       // (a nation row picked, not written until its first unit)
const defenderChoices = () => nationOptions().filter(([n]) => !defenderNations().includes(n) && n !== pendingNation);
const landWord = spec => { const p = R.parseUnit(spec); return `${unitName(p.id)}${p.count > 1 ? ` ×${p.count}` : ''}`; };
// (The host's warning, EditorCampaigns.cs:151-153: a land unit not in the game's list. Said only once the list has come.)
const landUnknown = spec => R.allUnits().length > 0 && !R.unitInfo(R.parseUnit(spec).id) ? 'Not in the game\'s list of units: the Check warns of it too.' : '';
table({ id: 'defenders', group: BASES, name: 'Defenders',
  // ((Part 2) As the game uses them: the guns, missile sites and SAM sites go into each base's store once, when the campaign is made
  // (Invasions.Defences.cs:88-114 from StateFactory.cs:252; a base new since a save, StateFactory.cs:285); then only purchases and losses
  // change it, and a base taken has none (StoredAt, Invasions.Defences.cs:46-47). The troops are drawn from the list in every battle
  // (Invasions.Standing, Invasions.cs:190).)
  where: 'Who fights for a base: the lists of the base\'s own nation while its side holds it, else of the holding side\'s first nation that has one, each taken from its start (round again when short). Coast guns, missile sites and SAM sites: each base\'s set, made once when the campaign starts (guns and missile sites as many as its stocks allow, up to 4; SAM sites as many as Garrison size gives its kind); after that only purchases and losses change it, and a base taken has none. Troops: as many as Garrison size gives its kind, in every battle.',
  cols: [col('nation', 'Nation', 'label'), ...DEFENDS.map(([k, l]) => col(k, l, 'unitchips', { kind: 'land', addPh: '+', plusChip: true, word: landWord, chipBad: landUnknown }))],
  keys: [col('nation', 'Nation', 'pick', { options: () => defenderChoices() })],
  // (Every nation of the sides has its row: no + ADD A ROW.)
  noAdd: () => !defenderChoices().length,
  create: k => { pendingNation = k.nation; return null; },
  count: () => defenderNations().length,
  rows() {
    const g = ground(), own = defenderNations(), list = own.concat(pendingNation && !own.includes(pendingNation) ? [pendingNation] : []);
    return list.map(n => {
      const cells = { nation: nationLabel(n) }, waiting = !own.includes(n);
      for (const [k] of DEFENDS) cells[k] = (g[k] && Array.isArray(g[k][n])) ? g[k][n] : [];
      return row(n, cells, { under: waiting ? { nation: 'written with its first unit' } : {},
        set: (k, v) => putGround(k, `${nationLabel(n)}'s ${DEFENDS.find(d => d[0] === k)[2]}`, d => {
          d = d && typeof d === 'object' ? d : {};
          if (v.length) d[n] = v; else delete d[n];
          return empty(d) ? undefined : d;
        }),
        // (Its row out: the nation out of all three lists, one step; a row not yet written just goes.)
        drop() {
          if (waiting) { pendingNation = null; return null; }
          model.batch(`${nationLabel(n)}: no defenders`, () => {
            for (const [k] of DEFENDS) if (g[k] && has(g[k], n)) putGround(k, '', d => { delete d[n]; return empty(d) ? undefined : d; });
          });
          return null;
        } });
    });
  } });

// "defences" { nation: [{ unit, name, tier }] } (DefenceOffer, CD:2047-2054; Invasions.OffersAt :306-307: the base's nation while its side
// holds it, else its holder's first nation with offers). One nation's offers at a time, chosen beside the title. A tier is one of the seven
// Invasions.PriceOf prices (vocab "defenceTiers"); the game takes any other word and prices it at its default (vocab "defenceTierElse"), so a
// tier written otherwise is shown as written, with that price, and kept until another is chosen.
let shopAt = null;
const defencesOf = () => (ground().defences && typeof ground().defences === 'object') ? ground().defences : {};
const offersOf = n => Array.isArray(defencesOf()[n]) ? defencesOf()[n] : [];
const shopNations = () => { const own = Object.keys(defencesOf()); return own.concat(nations().filter(n => !own.includes(n))); };
const shopNation = () => shopNations().includes(shopAt) ? shopAt : shopNations()[0];
function tierWords(id) {
  const t = (vocab.defenceTiers || []).find(x => x.id === id), p = t || vocab.defenceTierElse || {};
  return `${t ? id : id == null || id === '' ? 'no tier' : id} · ${p.points} pts, ${daysWord(p.days)}`;
}
const tierOptions = here => {
  const list = (vocab.defenceTiers || []).map(x => [x.id, tierWords(x.id)]);
  return here == null || list.some(([x]) => x === here) ? list : [[here, tierWords(here)]].concat(list);
};
function putOffers(n, label, fn) {
  return putGround('defences', label, d => {
    d = d && typeof d === 'object' ? d : {};
    const l = Array.isArray(d[n]) ? d[n] : [];
    fn(l);
    if (l.length) d[n] = l; else delete d[n];
    return empty(d) ? undefined : d;
  });
}
table({ id: 'defences', group: BASES, name: 'Defences shop',
  where: 'What a base can buy in its Defences tab: the offers of its own nation while its side holds it, else of the holding side\'s first nation that has some. Each a land unit, the name it goes by in the shop, and its tier, which sets its price and build time.',
  note() {
    const e = vocab.defenceTierElse || {};
    return `Tiers are the game's seven: ${(vocab.defenceTiers || []).map(x => x.id).join(', ')}. The game takes any tier word and prices an unknown one at ${e.points} points, ${daysWord(e.days)}: the editor offers only the seven.`;
  },
  titlePick: { options: () => shopNations().map(n => [n, nationLabel(n)]), value: () => shopNation(), set: v => { shopAt = v; }, note: () => plural(offersOf(shopNation()).length, 'offer') },
  cols: [col('unit', 'Unit', 'unit', { kind: 'land' }), col('name', 'Name in the shop', 'text'), col('tier', 'Tier', 'pick', { options: r => tierOptions(r.cells.tier) })],
  keys: [col('unit', 'Unit', 'unit', { kind: 'land' }), col('tier', 'Tier', 'pick', { options: () => [['', '(choose)']].concat(tierOptions()) })],
  addText: '+ ADD AN OFFER',
  // (A new offer goes by the unit's own name in the game until it is typed over.)
  create(k) {
    const n = shopNation();
    if (!n) return 'This campaign has no nation to sell for.';
    putOffers(n, `${nationLabel(n)}: ${unitName(k.unit)} for sale`, l => l.push({ unit: k.unit, name: unitName(k.unit), tier: k.tier }));
    return null;
  },
  count: () => Object.values(defencesOf()).filter(l => Array.isArray(l) && l.length).length,
  rows() {
    const n = shopNation();
    // ((Part 2) An offer with no name goes by the unit's shop name in the game: the last offer of that unit with one, else the unit's own
    // name (BaseDefencesPanel.cs:281, Invasions.DefenceName, Invasions.Defences.cs:312-323), shown grey in its blank. The order's message
    // prints the name as written (BaseDefencesPanel.cs:308); the loader takes a missing name: kept emptiable.)
    const named = {};
    for (const l of Object.values(defencesOf())) if (Array.isArray(l)) for (const o of l) if (o && o.unit != null && o.name != null) named[o.unit] = o.name;
    return offersOf(n).map((o, i) => row(i, { unit: (o || {}).unit, name: (o || {}).name, tier: o && o.tier != null ? o.tier : '' }, {
      ph: { name: o && o.unit != null ? (has(named, o.unit) ? named[o.unit] : unitName(o.unit)) : '' },
      // (A name emptied takes its key out: the game then gives the offer its name; an empty "" would show a blank row, :281.)
      set: (k, v) => putOffers(n, `${nationLabel(n)}'s ${(o && o.name) || unitName((o || {}).unit) || 'offer'}`, l => field(l[i], k, k === 'name' && v === '' ? undefined : v)),
      drop: () => putOffers(n, `${nationLabel(n)}: no ${(o && o.name) || unitName((o || {}).unit) || 'offer'}`, l => l.splice(i, 1)) }));
  } });

// "garrisonSize" { "NavalBase" | "Port" | "AirBase" | "Depot" | "Depot:<side>": { airDefence, troops } } (GarrisonSize, CD:2037-2042, 2056-
// 2061). Read over GroundDefinition's own three kinds key by key (vocab "garrisonSizes"): a kind the campaign doesn't write is the game's,
// shown grey; a field an entry leaves out is 0 (GarrisonSize's int). A base takes "Depot:<the side holding it>", else "Depot", for a depot
// working for its side, else its kind's (Invasions.GarrisonOf, :506-517; an airfield beside a port, the port's). Typed into a grey row, the
// kind is written with the game's other number beside it; its last number emptied, or ×, gives the game's back.
const GARRISON_WORDS = { NavalBase: 'Naval base', Port: 'Port', AirBase: 'Air base' };
const garrisonsOf = () => (ground().garrisonSize && typeof ground().garrisonSize === 'object') ? ground().garrisonSize : {};
const gameSizes = () => vocab.garrisonSizes || {};
const garrisonWords = key => has(GARRISON_WORDS, key) ? GARRISON_WORDS[key] : key === 'Depot' ? 'Depot' : key.startsWith('Depot:') ? `Depot, ${shortSide(key.slice(6))} side's` : key;
const depotKeys = () => ['Depot'].concat(sideIds().map(s => `Depot:${s}`)).filter(k => !has(garrisonsOf(), k)).map(k => [k, garrisonWords(k)]);
function putGarrison(label, fn) {
  return putGround('garrisonSize', label, d => { d = d && typeof d === 'object' ? d : {}; fn(d); return empty(d) ? undefined : d; });
}
table({ id: 'garrisonSize', group: BASES, name: 'Garrison size',
  // ((Part 2) The SAM sites only into the base's set made when the campaign starts (Invasions.Defences.cs:112); the troops in every
  // battle (Invasions.cs:190), both by Invasions.GarrisonOf, :506-517.)
  where: 'How many SAM sites and troops a base of each kind has: the SAM sites once, in its set made when the campaign starts; the troops in every battle. A grey row is the game\'s own, for a number typed over it; a depot row may name the side holding the depot.',
  note() {
    const g = gameSizes();
    return `The game's: ${Object.entries(g).map(([k, s]) => `${garrisonWords(k).toLowerCase()} ${s.airDefence} and ${s.troops}`).join(', ')}. A depot uses the row of the side holding it, else a plain depot row, else its base kind's; an airfield beside a port uses the port's.`;
  },
  cols: [col('kind', 'Base kind', 'label'), col('airDefence', 'SAM sites', 'whole', { narrow: true }), col('troops', 'Troops', 'whole', { narrow: true })],
  keys: [col('kind', 'Base kind', 'pick', { options: () => [['', '(choose)']].concat(depotKeys()) }), col('airDefence', 'SAM sites', 'whole'), col('troops', 'Troops', 'whole')],
  create: k => has(garrisonsOf(), k.kind) ? `${garrisonWords(k.kind)} has its row already.` : (putGarrison(`${garrisonWords(k.kind)}: its garrison`, d => { d[k.kind] = { airDefence: k.airDefence, troops: k.troops }; }), null),
  count: () => Object.keys(garrisonsOf()).length,
  rows() {
    const own = garrisonsOf(), game = gameSizes(), keys = Object.keys(game).concat(Object.keys(own).filter(k => !has(game, k)));
    return keys.map(key => {
      const e = own[key] && typeof own[key] === 'object' ? own[key] : null, def = game[key], words = garrisonWords(key);
      return row(key, { kind: words, airDefence: e ? e.airDefence : undefined, troops: e ? e.troops : undefined }, {
        state: e ? 'own' : 'mod',
        ph: e ? { airDefence: has(e, 'airDefence') ? '' : '0', troops: has(e, 'troops') ? '' : '0' } : { airDefence: String(def.airDefence), troops: String(def.troops) },
        dropTitle: def ? 'The game\'s again' : 'Take this row out',
        set(k, v) {
          if (!e && v === undefined) return null;
          return putGarrison(`${words}: its garrison`, d => {
            if (!e) { d[key] = { airDefence: def.airDefence, troops: def.troops }; d[key][k] = v; return; }
            field(d[key], k, v);
            if (empty(d[key])) delete d[key];
          });
        },
        drop: e ? () => putGarrison(`${words}: ${def ? 'the game\'s garrison' : 'no row'}`, d => { delete d[key]; }) : null });
    });
  } });

// "lift" { ship class: battalions } (Dictionary<string, int>, CD:2044): what a landing ship carries, read by class wherever a landing's size
// or its ships are counted (Sim/StateFactory.cs:29, AI/AiFronts.cs:62, Sim/Shipyards.cs:584); a class not listed carries none. The loader
// checks none; a number is a whole one (the file's int), and a blank can't be written.
const liftOf = () => (ground().lift && typeof ground().lift === 'object') ? ground().lift : {};
const putLift = (label, fn) => putGround('lift', label, d => { d = d && typeof d === 'object' ? d : {}; d = fn(d) || d; return empty(d) ? undefined : d; });
table({ id: 'lift', group: BASES, name: 'Landing ships',
  where: 'How many battalions each class of landing ship carries: a landing\'s size is counted from its ships. A class not listed carries none.',
  cols: [col('unit', 'Ship class', 'unit', { kind: 'ship' }), col('battalions', 'Battalions', 'whole')],
  keys: [col('unit', 'Ship class', 'unit', { kind: 'ship' }), col('battalions', 'Battalions', 'whole')],
  create: k => has(liftOf(), k.unit) ? `${unitName(k.unit)} is listed already.` : (putLift(`${unitName(k.unit)} a landing ship`, d => { d[k.unit] = k.battalions; }), null),
  count: () => Object.keys(liftOf()).length,
  rows: () => Object.entries(liftOf()).map(([u, n]) => row(u, { unit: u, battalions: n }, {
    set(k, v) {
      if (k === 'unit') return has(liftOf(), v) && v !== u ? `${unitName(v)} is listed already.` : putLift(`${unitName(v)} a landing ship`, d => renamed(d, u, v, n));
      if (v === undefined) return 'It needs its battalions: a whole number.';
      return putLift(`${unitName(u)}'s battalions`, d => { d[u] = v; });
    },
    drop: () => putLift(`${unitName(u)} no landing ship`, d => { delete d[u]; }) })) });

// ======== The land war ========
// ((P2d part 2; the design page tools/GlobeEditor/landwar.html, part C) The land war's settings, its countries' own numbers and its key
// cities. Every refusal is the loader's (ValidateFronts, CD:1094-1137, and the key cities, CD:1272-1277), named at it; a change that would
// bring one is not written, and one the file has already is shown at its cell.
const war = () => C().landWar || {};
const LW = () => vocab.landWarSettings || {};

// "landWar" "pocketKm", "garrison" (LandWarDefinition, CD:1359-1361; Validate :1110-1111: pocketKm 0-300, garrison 0 or more) and "landSupply"
// { side: share } (:1112-1114: a known side, 0-1). Left out: the game's (vocab "landWarSettings"); a side with no share has none (LandSupplyOf,
// :1389-1390). Numbers of the land war itself, set with model.set on it (its regions and lists are held by other windows).
const landSupplyOf = () => (war().landSupply && typeof war().landSupply === 'object') ? war().landSupply : {};
const shareRefused = v => v !== undefined && !(v >= 0 && v <= 1) ? 'A share, 0 to 1.' : '';
table({ id: 'landSettings', group: LAND, name: 'Settings',
  where: 'The pocket round each base taken at the start, the light garrison in every cell away from where the war starts, and each side\'s land supply from its rear. A blank takes the game\'s number.',
  cols: [col('label', 'Number', 'label'), col('value', 'Value', 'num')],
  fixed: true,
  available: () => !!C().landWar,
  missing: 'This campaign has no land war.',
  count: () => ['pocketKm', 'garrison'].filter(k => has(war(), k)).length + Object.keys(landSupplyOf()).length,
  rows() {
    const w = war(), s = LW(), out = [];
    const refuse = (key, v) => key === 'pocketKm' ? (v !== undefined && !(v >= 0 && v <= s.pocketKmMost) ? `0 to ${s.pocketKmMost} km.` : '')
      : key === 'garrison' ? (v !== undefined && !(v >= 0) ? '0 or more.' : '') : shareRefused(v);
    const own = (key, label, under, value, set, extra = {}) => out.push(row(key, { label, value }, Object.assign({ under: { label: under }, bad: { label: refuse(key.startsWith('supply.') ? 'supply' : key, value) },
      set: (k, v) => refuse(key.startsWith('supply.') ? 'supply' : key, v) || set(v) }, extra)));
    own('pocketKm', 'Pocket round a base taken at the start', `km · 0-${s.pocketKmMost} · the game's: ${s.pocketKm}`, w.pocketKm,
      v => (model.set(C().landWar, 'pocketKm', v, 'The land war: its pockets'), null), { ph: { value: String(s.pocketKm) } });
    own('garrison', 'Garrison in each cell', `defence · 0 or more · the game's: ${s.garrison}`, w.garrison,
      v => (model.set(C().landWar, 'garrison', v, 'The land war: its garrison'), null), { ph: { value: String(s.garrison) } });
    const supply = landSupplyOf(), ids = sideIds().concat(Object.keys(supply).filter(id => !sideIds().includes(id)));
    for (const id of ids) {
      const known = !!model.sideOf(id);
      own(`supply.${id}`, `Land supply, ${known ? `${shortSide(id)} side` : id}`, 'share 0-1 of full supply', supply[id], v => {
        const next = clone(supply);
        if (v === undefined) delete next[id]; else next[id] = v;
        model.set(C().landWar, 'landSupply', empty(next) ? undefined : next, `The land war: ${known ? shortSide(id) : id} land supply`);
        return null;
      }, { ph: { value: '0' }, bad: { label: known ? shareRefused(supply[id]) : 'A side of this campaign.' } });       // (CD:1112-1114)
    }
    return out;
  } });

// "landWar" "countries" { country: { nation, startOwner, landSupply, islandSupply, garrison, tempo, territorials, territorialNames,
// supplyFrom } } (LandCountryDefinition, CD:1407-1428; Validate :1115-1137). A row for every land of a side (landNations, :318-319); one the
// file has no entry for is grey, its blanks the settings' and the game's, and gets its entry with its first value; every value emptied takes
// the entry out again. Its units' nation blank: NationOf's (:1403-1404), its pool's, else the country's own name. A row opens under itself
// with its territorial names. Its supply places are counted here and set on the globe by "⌖ on the globe" (startGlobe, below).
let countryOpen = null;     // (the country whose territorial names are open under its row)
const countriesOf = () => (war().countries && typeof war().countries === 'object') ? war().countries : {};
const nationOfCountry = (name, e) => e && e.nation != null ? e.nation : ((war().pools || []).find(p => p && p.country === name) || {}).nation || name;
const templateNations = () => [...new Set((C().divisionTemplates || []).filter(t => t && t.nation).map(t => t.nation))];
const landSideOf = name => { const s = (C().landNations || {})[name]; return s && s !== R.NEUTRAL ? s : null; };
// ((Part 2) The countries with a source of land supply at a capital: a key city (the campaign's or a front's, AllKeyCities) of tier
// capital standing in a cell of the country (LandFronts.cs:222-224; a tier not written goes by its weight, CD:1511, 1518). Its cell as the
// page has it, L.countryAt.)
const isCapital = k => k && (k.tier === 'capital' || (!(vocab.cityTiers || []).includes(k.tier) && k.weight >= 4));
function capitalCountries() {
  const out = new Set();
  for (const k of model.index().cities) if (isCapital(k) && typeof k.lat === 'number' && typeof k.lon === 'number') { const c = L.countryAt(k.lat, k.lon); if (c) out.add(c); }
  return out;
}
// The loader's reasons, each at its cell (CD:1117-1136).
function countryProblems(name, e) {
  const p = {}, s = LW(), there = k => has(e, k) && e[k] != null;
  if (!landSideOf(name) || e == null) p.country = 'Not a side\'s land in Setup › land nations.';                                   // (:1117-1118)
  if (there('landSupply') && !(e.landSupply >= 0 && e.landSupply <= 1)) p.landSupply = 'A share, 0 to 1.';                          // (:1119-1122)
  if (there('garrison') && !(e.garrison >= 0)) p.garrison = '0 or more.';                                                           // (:1119-1122)
  const tempo = has(e, 'tempo') ? e.tempo : s.tempo;
  if (!(tempo >= s.tempoLeast && tempo <= s.tempoMost)) p.tempo = `${s.tempoLeast} to ${s.tempoMost} days.`;                       // (:1119-1122)
  if (there('islandSupply') && !(e.islandSupply >= 0 && e.islandSupply <= 1)) p.islandSupply = 'A share, 0 to 1.';                  // (:1123-1124)
  if (there('startOwner') && !model.sideOf(e.startOwner)) p.startOwner = 'A side of this campaign.';                                // (:1125-1126)
  if ((Array.isArray(e && e.supplyFrom) ? e.supplyFrom : []).some(pt => !Array.isArray(pt) || pt.length !== 2 || !R.insideBounds(pt[0], pt[1])))
    p.supply = 'Its supply places lie inside the campaign\'s map.';                                                                       // (:1127-1128)
  const t = has(e, 'territorials') ? e.territorials : 0, nation = nationOfCountry(name, e);
  if (!(t >= 0 && t <= s.territorialsMost)) p.territorials = `0 to ${s.territorialsMost}.`;                                         // (:1131-1132)
  else if (t > 0 && !templateNations().includes(nation))                                                                           // (:1133-1134, TerritorialType)
    p.territorials = `Territorials need a land unit type of ${nationLabel(nation)}, their units' nation.`;
  if ((Array.isArray(e && e.territorialNames) ? e.territorialNames : []).some(n => n == null || !String(n).trim())) p.names = 'No blank territorial name.';   // (:1135-1136)
  return p;
}
// One change of a country's entry, one step (model.set of the land war's "countries": the key made with its first entry, taken out with its
// last; a missing key loads as none, :1097). Refused with the loader's reason when it brings a problem the entry did not have.
function putCountry(name, label, fn) {
  const before = countriesOf(), next = clone(before), had = has(next, name), e = had && next[name] && typeof next[name] === 'object' ? next[name] : {};
  fn(e);
  if (Object.keys(e).length) next[name] = e; else delete next[name];
  const was = countryProblems(name, had ? before[name] : {}), now = countryProblems(name, has(next, name) ? next[name] : {});
  const fresh = Object.keys(now).find(k => now[k] !== was[k]);
  if (fresh) return now[fresh];
  if (same(before, next) && had === has(next, name)) return null;
  model.set(C().landWar, 'countries', empty(next) ? undefined : next, label);
  return null;
}
table({ id: 'countries', group: LAND, name: 'Countries',
  where: 'A country\'s own numbers over the settings (a blank takes the setting, or the game\'s), who holds it at the start, its territorial reserve with their names (▸ on its row), and the places its land supply comes from besides its capital (a key city of tier capital on its ground; none without one). A country is a land of a side (Setup › land nations); a neutral one has no row.',
  note: () => `The game's rules, mirrored as refusals: supplies 0-1, garrison 0 or more, tempo ${LW().tempoLeast}-${LW().tempoMost} days (the days a clearly superior side takes to overrun it), territorials 0-${LW().territorialsMost} and only with a land unit type for its units' nation, no blank territorial name. Island supply: the land supply of the country's island cells (an island has none otherwise).`,
  cols: [col('country', 'Country', 'opener', { named: true }),
         // (The two picks slim, so Supply from reads on one line at 1280 px; a long name is cut, whole in its list.)
         col('nation', 'Its units', 'pick', { blankGrey: true, slim: true, options: r => [['', nationLabel(nationOfCountry(r.cells.country, r.entry))]].concat(templateNations().map(n => [n, nationLabel(n)])) }),
         col('startOwner', 'Held at start', 'pick', { slim: true, options: () => [['', 'its side']].concat(sideIds().map(s => [s, `${shortSide(s)} side`])) }),
         col('landSupply', 'Land sup.', 'num', { narrow: true }), col('islandSupply', 'Island sup.', 'num', { narrow: true }), col('garrison', 'Garrison', 'num', { narrow: true }),
         col('tempo', 'Tempo', 'num', { narrow: true }), col('territorials', 'Territ.', 'whole', { narrow: true }),
         // ((P2d part 3) Its places set on the globe: "⌖ on the globe" where it has some (only "⌖" after "capital, n places", to keep the
         // line short), "⌖" where it has none yet. One line, as the design page's "1 place · ⌖ on the globe".)
         col('supply', 'Supply from', 'label', { oneLine: true, dim: r => !r.sources, globe: r => ({ words: r.places && !r.capital ? '⌖ on the globe' : '⌖', tip: `On the globe: add, drag or delete ${r.cells.country}'s supply places` }) })],
  greyWords: 'with no numbers of its own',
  available: () => !!C().landWar,
  missing: 'This campaign has no land war.',
  after: (r, i, span) => r.open ? countryRow(r, i, span) : '',
  count: () => Object.keys(countriesOf()).length,
  rows() {
    const own = countriesOf(), lands = Object.keys(C().landNations || {}).filter(landSideOf);
    const names = lands.concat(Object.keys(own).filter(n => !lands.includes(n)));
    const settings = war(), s = LW(), capitalsIn = capitalCountries();
    return names.map(name => {
      const e = has(own, name) && own[name] && typeof own[name] === 'object' ? own[name] : null, x = e || {}, side = landSideOf(name);
      const places = Array.isArray(x.supplyFrom) ? x.supplyFrom.length : 0, supply = landSupplyOf()[side], capital = capitalsIn.has(name);
      const value = k => has(x, k) && x[k] != null ? x[k] : undefined;
      return row(name, { country: name, nation: x.nation == null ? '' : x.nation, startOwner: x.startOwner == null ? '' : x.startOwner,
                         landSupply: value('landSupply'), islandSupply: value('islandSupply'), garrison: value('garrison'), tempo: value('tempo'), territorials: value('territorials'),
                         supply: capital && places ? `capital, ${plural(places, 'place')}` : capital ? 'its capital' : places ? plural(places, 'place') : 'none' }, {
        state: e ? 'own' : 'mod', entry: x, places, capital, sources: capital || places > 0, open: name === countryOpen, bad: countryProblems(name, e ? x : (has(own, name) ? null : {})),
        ph: { landSupply: String(typeof supply === 'number' ? supply : 0), islandSupply: 'none', garrison: String(has(settings, 'garrison') ? settings.garrison : s.garrison),
              tempo: String(s.tempo), territorials: '0' },
        toggle: () => { countryOpen = name === countryOpen ? null : name; },
        globe: () => startGlobe({ kind: 'supply', country: name }),
        set(k, v) {
          const what = { nation: 'its units\' nation', startOwner: 'held at the start', landSupply: 'its land supply', islandSupply: 'its island supply', garrison: 'its garrison',
                         tempo: 'its tempo', territorials: 'its territorials' }[k] || k;
          return putCountry(name, `${name}: ${what}`, o => field(o, k, v === '' ? undefined : v));
        },
        // (Its territorial names under its row: a name added at the end, trimmed, never blank; × takes one out, the key with the last.)
        afterChange(el) {
          const raw = String(el.value), name2 = raw.trim();
          el.value = '';
          if (!raw) return null;
          if (!name2) return 'A territorial name can\'t be blank.';                                                             // (CD:1135-1136)
          return putCountry(name, `${name}: the territorial ${name2}`, o => { o.territorialNames = (Array.isArray(o.territorialNames) ? o.territorialNames : []).concat([name2]); });
        },
        afterClick(el) {
          const k = +el.dataset.k, list = Array.isArray(x.territorialNames) ? x.territorialNames : [];
          if (!(k >= 0 && k < list.length)) return null;
          return putCountry(name, `${name}: no territorial ${list[k]}`, o => { o.territorialNames.splice(k, 1); if (!o.territorialNames.length) delete o.territorialNames; });
        } });
    });
  } });
// (The open country's row: its territorial names as chips, taken in turn by the territorials it raises; none: the country's own name.)
function countryRow(r, i, span) {
  const list = Array.isArray(r.entry.territorialNames) ? r.entry.territorialNames : [], at = `data-r="${i}"`;
  const chips = list.map((n, k) => `<span class="chip${n != null && String(n).trim() ? '' : ' badchip'}">${esc(n == null ? '' : n)}<i data-after="x" data-k="${k}" ${at} title="Take it out">×</i></span>`).join('');
  const add = `<input type="text" class="chipadd" data-after="add" ${at} data-key="${esc(`terr|${r.cells.country}`)}" placeholder="+ name">`;
  return `<tr class="terrrow"><td colspan="${span}"><div class="terr"><small>Territorial names, taken in turn${list.length ? '' : ' · none: the country\'s own name'}</small>`
    + `<div class="chips">${chips}${add}</div>${r.bad.names ? `<small class="bad">${esc(r.bad.names)}</small>` : ''}</div></td></tr>`;
}

// "keyCities" [{ name, lat, lon, tier }] (KeyCityDefinition, CD:1508-1523; CD:1272-1277: a name, a place inside the bounds, a tier of the three;
// a name once among these and the fronts' own cities). The very objects the Railways window's Key city tick makes and takes (a minor one),
// edited in place (model.edit, insert, remove). A new one is placed by a click on the globe; its station is the node of its hex whose Key city tick it is
// (L.stationOfCity, as land.js's cityTag links them by L.cityOfHex), whatever the two are named.
const keyCities = () => Array.isArray(C().keyCities) ? C().keyCities : [];
let cityPick = false;       // (+ ADD A CITY: the window stands aside and the next click on the globe places the new city)
const twoPlaces = (lat, lon) => { const east = ((lon + 540) % 360) - 180; return `${Math.abs(lat).toFixed(2)}° ${lat < 0 ? 'S' : 'N'}, ${Math.abs(east).toFixed(2)}° ${east < 0 ? 'W' : 'E'}`; };
const TIER_WORDS = { capital: 'capital', major: 'major', minor: 'minor' };
table({ id: 'keyCities', group: LAND, name: 'Key cities',
  where: 'Every key city by name and tier, also those with no railway station. A city\'s tier sets what losing or taking it does to war will; a capital is also a source of its country\'s land supply. A name is once among the key cities and the fronts\' own cities.',
  // ((P2d part 3) One with no station is dragged on the globe: "none · ⌖ on the globe". One with a station has no such control.)
  cols: [col('name', 'Name', 'text'), col('tier', 'Tier', 'pick', { options: () => choices('cityTiers', TIER_WORDS) }), col('place', 'Place', 'label'),
         col('station', 'Station', 'label', { dim: r => !r.station, globe: r => (r.station ? null : { words: '⌖ on the globe', tip: `On the globe: drag ${r.cells.name || 'it'} to move it` }) })],
  addText: '+ ADD A CITY', addNote: 'placed by a click on the globe',
  count: () => keyCities().length,
  rows() {
    const all = model.index().cities;
    return keyCities().map((k, i) => {
      const city = k || {}, bad = {}, st = L.stationOfCity(k);
      if (!String(city.name == null ? '' : city.name).trim()) bad.name = 'It needs a name.';                                       // (CD:1274)
      else if (all.filter(c => c && c.name === city.name).length > 1) bad.name = 'Another key city has this name.';                  // (CD:1276-1277)
      if (!(typeof city.lat === 'number' && typeof city.lon === 'number' && R.insideBounds(city.lat, city.lon))) bad.place = 'A place inside the campaign\'s map.';   // (CD:1274)
      if (!(vocab.cityTiers || []).includes(city.tier)) bad.tier = 'Capital, major or minor.';                                     // (CD:1274-1275)
      return row(i, { name: city.name, tier: city.tier, place: typeof city.lat === 'number' && typeof city.lon === 'number' ? twoPlaces(city.lat, city.lon) : '', station: st ? st.name : 'none' }, {
        bad, station: st,
        globe: () => startGlobe({ kind: 'city', city: k }),
        set(f, v) {
          if (f === 'name') {
            if (!v) return 'It needs a name.';                                                                                       // (CD:1274)
            if (v !== city.name && all.some(c => c && c !== k && c.name === v)) return `${v} is a key city already: the game takes one city of a name.`;   // (CD:1276-1277)
            const no = R.cityRenameRefused(city, v);
            if (no) return no;
          }
          model.edit(k, `Key city ${city.name || i + 1}: its ${f === 'name' ? 'name' : 'tier'}`, o => { o[f] = v; });
          return null;
        },
        drop() {
          const no = R.cityRemoveRefused(city);
          if (no) return no;
          model.remove(C().keyCities, k, `No key city ${city.name || i + 1}`);
          return null;
        } });
    });
  },
  add() {
    cityPick = true;
    S.say('Click the globe where the new key city stands. Esc to stop.');
    return null;
  } });
// The globe clicked while + ADD A CITY waits: a minor city there (the Railways window's tick makes one so), named to be typed over; refused
// outside the theatre (CD:1274).
function placeCity(g) {
  cityPick = false;
  if (!R.insideBounds(g.lat, g.lon)) { S.say('A key city needs a place inside the campaign\'s map.', true); return; }
  const name = R.uniqueName('New city', n => model.index().cities.some(c => c && c.name === n));
  model.batch(`${name}: a key city`, () => model.insert(model.list(C(), 'keyCities', 'Key cities'), { name, lat: R.round(g.lat), lon: R.round(model.cont(g.lon)), tier: 'minor' }, `${name}: a key city`));
  S.say(`${name} placed: give it its name and tier.`);
}

// ((P2d part 3; the design page landwar.html, part C) "⌖ on the globe": the window and the dimming step away, as for + ADD A CITY, and the
// globe shows what the row places, as squares to drag: a country's supply places (a click on the globe adds one, Delete on one takes it out;
// each inside the bounds, CD:1127-1128: putCountry refuses with countryProblems' words), or a key city with no station (inside the bounds,
// CD:1274-1276). Esc brings the window back. A city with a station gets no such control.
let globeAt = null;          // { kind: 'supply', country } | { kind: 'city', city }, or null
function startGlobe(what) {
  globeAt = what;
  cityPick = false;
  if ($('tables').contains(document.activeElement)) document.activeElement.blur();
  let at = null;
  if (what.kind === 'supply') {
    const list = supplyPlaces(what.country);
    at = list[0] || null;
    if (!at) { const k = model.index().cities.find(c => c && typeof c.lat === 'number' && L.countryAt(c.lat, c.lon) === what.country); if (k) at = [k.lat, k.lon]; }
    S.say(`${what.country}'s supply places: click the globe to add one, drag one to move it, Delete on one takes it out. Esc goes back to the table.`);
  } else {
    if (typeof what.city.lat === 'number') at = [what.city.lat, what.city.lon];
    S.say(`${what.city.name}: drag it on the globe to move it. Esc goes back to the table.`);
  }
  if (at) S.fly(at[0], model.cont(at[1]), 24);
  return null;
}
const supplyPlaces = country => { const e = countriesOf()[country]; return e && Array.isArray(e.supplyFrom) ? e.supplyFrom : []; };
// (Still there: the country still a row, the city still a key city with no station.)
function globeLive() {
  if (!globeAt || !isOpen) return null;
  if (globeAt.kind === 'city' && (!keyCities().includes(globeAt.city) || L.stationOfCity(globeAt.city))) return null;
  if (globeAt.kind === 'supply' && !C().landWar) return null;
  return globeAt;
}
function globePointsNow() {
  const g = globeLive();
  if (!g) return null;
  if (g.kind === 'city') return { kind: 'city', points: [{ lat: g.city.lat, lon: g.city.lon, name: g.city.name || '(no name)', more: 'Key city · drag it to move it' }] };
  return { kind: 'supply', points: supplyPlaces(g.country).filter(p => Array.isArray(p) && p.length >= 2).map((p, i) => ({ lat: p[0], lon: p[1], name: `${g.country}: supply ${i + 1}`, more: 'Drag it to move it; Delete takes it out' })) };
}
function globeMove(i, lat, lon) {
  const g = globeLive(), p = [R.round(lat), R.round(model.cont(lon))];
  if (!g) return;
  if (g.kind === 'city') {
    if (!R.insideBounds(p[0], p[1])) return said('A key city needs a place inside the campaign\'s map.');                       // (CD:1274-1276)
    model.edit(g.city, `Key city ${g.city.name}: moved`, o => { o.lat = p[0]; o.lon = p[1]; });
    return;
  }
  if (!supplyPlaces(g.country)[i]) return;
  said(putCountry(g.country, `${g.country}: a supply place moved`, o => { o.supplyFrom = o.supplyFrom.map((q, k) => (k === i ? p : q)); }));
}
function globeAdd(g0) {
  const g = globeLive(), p = [R.round(g0.lat), R.round(model.cont(g0.lon))];
  if (!g || g.kind !== 'supply') return;
  said(putCountry(g.country, `${g.country}: a supply place`, o => { o.supplyFrom = (Array.isArray(o.supplyFrom) ? o.supplyFrom : []).concat([p]); }));
}
function globeRemove(i) {
  const g = globeLive();
  if (!g || g.kind !== 'supply' || !supplyPlaces(g.country)[i]) return;
  said(putCountry(g.country, `${g.country}: a supply place taken out`, o => { o.supplyFrom.splice(i, 1); if (!o.supplyFrom.length) delete o.supplyFrom; }));
}

// "divisionTemplates" [{ nation, type, attack, defence, armour, organisation }] (ValidateFronts: a type of the loader's, attack and defence 0
// or more and not both 0, armour 0-1, organisation above 0 and at most MostOrganisation, once a nation and type). A new one starts with the
// host's starting numbers of its type (vocab "divisionStarters", the new campaign's). One a land unit or a wave names stays.
const templates = () => C().divisionTemplates || [];
const putTemplates = (label, fn) => put('divisionTemplates', label, l => { l = l || []; fn(l); return l.length ? l : undefined; });
function templateUses(t, keep) {
  const war = C().landWar || {}, ix = model.index(), uses = [];
  const units = ix.divisions.filter(d => d.nation === t.nation && d.type === t.type).length;
  if (units) uses.push(plural(units, 'land unit'));
  for (const r of [...(war.pools || []), ...(war.regions || []).flatMap(x => x.reinforcements || [])]) if (r && r.nation === t.nation && (r.types || []).includes(t.type)) uses.push(r.name);
  // ((P2b fix) A country with territorials needs a template of its nation (ValidateFronts, TerritorialType): the nation's last one
  // stays while one has them. Its nation: its own, else its first pool's, else its name (LandWarDefinition.NationOf).)
  if (keep !== 'type' && !templates().some(x => x && x !== t && x.nation === t.nation))
    for (const [country, c] of Object.entries(war.countries || {})) {
      const nation = (c && c.nation) || ((war.pools || []).find(p => p && p.country === country) || {}).nation || country;
      if (c && c.territorials > 0 && nation === t.nation) uses.push(`${country}'s territorials`);
    }
  return uses;
}
table({ id: 'divisionTemplates', group: LAND, name: 'Land unit types',
  where: 'How strong each nation\'s land units are, by type. A land unit needs a row for its nation and type.',
  cols: [col('nation', 'Nation', 'pick', { options: nationOptions }), col('type', 'Type', 'pick', { options: () => choices('divisionTypes', TYPE_WORDS) }),
         col('attack', 'Attack', 'num'), col('defence', 'Defence', 'num'), col('armour', 'Armour (0 to 1)', 'num'), col('organisation', 'Organisation', 'num')],
  keys: [col('nation', 'Nation', 'pick', { options: nationOptions }), col('type', 'Type', 'pick', { options: () => choices('divisionTypes', TYPE_WORDS) })],
  create(k) {
    if (templates().some(t => t && t.nation === k.nation && t.type === k.type)) return `${nationLabel(k.nation)} has its ${word(TYPE_WORDS, k.type).toLowerCase()} already.`;
    const s = (vocab.divisionStarters || []).find(x => x.type === k.type);
    if (!s) return 'The game has no starting numbers for that type.';
    putTemplates(`${nationLabel(k.nation)} ${word(TYPE_WORDS, k.type).toLowerCase()}`, l => l.push({ nation: k.nation, type: k.type, attack: s.attack, defence: s.defence, armour: s.armour, organisation: s.organisation }));
    return null;
  },
  count: () => templates().length,
  rows: () => templates().map((t, i) => {
    const bad = {}, most = vocab.divisionMostOrganisation;
    if (!t.nation) bad.nation = 'It needs a nation.';
    if (!(vocab.divisionTypes || []).includes(t.type)) bad.type = 'A type of the game\'s.';
    // ((P2b fix) A number left out loads as 0: DivisionTemplateDefinition's doubles have no default of their own.)
    const attack = has(t, 'attack') ? t.attack : 0, defence = has(t, 'defence') ? t.defence : 0, armour = has(t, 'armour') ? t.armour : 0;
    if (!(attack >= 0)) bad.attack = '0 or more.';
    if (!(defence >= 0)) bad.defence = '0 or more.';
    if (attack >= 0 && defence >= 0 && !(attack + defence > 0)) bad.defence = 'Attack and defence are not both 0.';
    if (!(armour >= 0 && armour <= 1)) bad.armour = '0 to 1.';
    const org = has(t, 'organisation') ? t.organisation : 60;
    if (!(org > 0 && org <= most)) bad.organisation = `Above 0, at most ${most}.`;
    if (templates().some((x, j) => j !== i && x && x.nation === t.nation && x.type === t.type)) bad.type = 'Given twice for this nation.';
    return row(i, { nation: t.nation, type: t.type, attack: t.attack, defence: t.defence, armour: t.armour, organisation: t.organisation }, { bad,
      set(k, v) {
        const uses = (k === 'nation' || k === 'type') && v !== t[k] ? templateUses(t, k) : [];
        if (uses.length) return `${uses.slice(0, 3).join(', ')}${uses.length > 3 ? ' and more' : ''} need this type: change them first.`;
        return putTemplates(`${nationLabel(t.nation)} ${word(TYPE_WORDS, t.type).toLowerCase()}`, l => field(l[i], k, v));
      },
      drop() {
        const uses = templateUses(t);
        if (uses.length) return `${uses.slice(0, 3).join(', ')}${uses.length > 3 ? ' and more' : ''} need this type: it stays.`;
        return putTemplates(`No ${nationLabel(t.nation)} ${word(TYPE_WORDS, t.type).toLowerCase()}`, l => l.splice(i, 1));
      } });
  }) });

// The land war's reinforcement waves: "landWar" "regions"[].reinforcements entries with "wave" (Sim/Fronts/LandBattle.Production:
// every other entry, and "landWar" "pools", is read by nothing; they stay as they are, unshown). Checked as the loader's Pool and
// the wave's own rule: a name once among all, a known side, types with a template of its nation, a count of 1 or more, days above 0. Edited
// where they live (the regions are the land war's own objects, which other windows hold on to: model.edit, insert and remove).
const regions = () => ((C().landWar || {}).regions) || [];
function waves() {
  const out = [];
  regions().forEach(r => (r.reinforcements || []).forEach(e => { if (e && e.wave) out.push({ region: r, e }); }));
  return out;
}
const allReinforcementNames = () => [...(((C().landWar || {}).pools) || []), ...regions().flatMap(r => r.reinforcements || [])].map(e => e && e.name);
table({ id: 'waves', group: LAND, name: 'Reinforcements',
  where: 'Divisions that come in a wave: their count over the first days from their front\'s opening, straight into its theatre. All other land units come at the game\'s own steady rate.',
  note: 'Older entries without a wave are no longer read by the game: they are left as they are.',
  cols: [col('front', 'Front', 'pick', { options: () => regions().map(r => [r.id, r.name || r.id]) }), col('name', 'Name', 'text'), col('side', 'Side', 'pick', { options: sideOptions }),
         col('nation', 'Nation', 'pick', { options: nationOptions }), col('types', 'Types', 'chips', { options: () => choices('divisionTypes', TYPE_WORDS), word: t => word(TYPE_WORDS, t) }),
         col('count', 'Divisions', 'whole'), col('days', 'Over (days)', 'num')],
  available: () => !!C().landWar && regions().length > 0,
  missing: 'This campaign has no land war fronts.',
  count: () => waves().length,
  rows: () => waves().map(({ region, e }, n) => {
    const bad = {};
    if (!String(e.name || '').trim()) bad.name = 'It needs a name.';
    else if (allReinforcementNames().filter(x => x === e.name).length > 1) bad.name = 'Another entry has this name.';
    if (!model.sideOf(e.side)) bad.side = 'A side of this campaign.';
    const missing = (e.types || []).find(t => !templates().some(x => x && x.nation === e.nation && x.type === t));
    if (!(e.types || []).length) bad.types = 'It needs a type.';
    else if (missing) bad.types = `${nationLabel(e.nation)} has no ${word(TYPE_WORDS, missing).toLowerCase()} in "Land unit types".`;
    if (!(e.count >= 1)) bad.count = '1 or more.';
    if (!(e.days > 0)) bad.days = 'Above 0.';
    if (has(e, 'everyDays') && !(e.everyDays > 0)) bad.days = 'Its old schedule\'s days are above 0.';
    return row(n, { front: region.id, name: e.name, side: e.side, nation: e.nation, types: e.types || [], count: e.count, days: e.days }, { bad,
      set(k, v) {
        if (k !== 'front') return model.edit(e, `Reinforcements ${e.name || ''}`.trim(), o => field(o, k, v)), null;
        const to = regions().find(r => r.id === v);
        if (!to || to === region) return null;
        model.batch(`${e.name || 'Reinforcements'} to ${to.name || to.id}`, () => {
          model.remove(region.reinforcements, e, 'out');
          model.insert(model.list(to, 'reinforcements', 'reinforcements'), e, 'in');
        });
        return null;
      },
      drop: () => { model.remove(region.reinforcements, e, `No reinforcements ${e.name || ''}`.trim()); return null; } });
  }),
  add() {
    // (Into the first front that lists its reinforcements, as the shipped files write them all; else the first front, its list made.)
    const region = regions().find(r => Array.isArray(r.reinforcements)) || regions()[0], side = (C().sides || [])[0], taken = name => allReinforcementNames().includes(name);
    // (Its count and days are the designer's: left out, the window says the game needs them.)
    const e = { name: R.uniqueName('Reinforcements', taken), side: side.id, nation: (side.nations || [])[0] || '', types: [], wave: true };
    model.batch('New reinforcements', () => model.insert(model.list(region, 'reinforcements', 'reinforcements'), e, 'New reinforcements'));
    return null;
  } });

// "landWar" "ends" [{ loser, rule, name, countries | country, city, share | territory, minPieceCells }] (ValidateFronts).
const ends = () => ((C().landWar || {}).ends) || [];
const landCountries = () => Object.entries(C().landNations || {}).filter(([, s]) => s !== R.NEUTRAL).map(([c]) => [c, c]);
const keyCityNames = () => [...((C().landWar || {}).regions || []).flatMap(r => r.cities || []), ...(C().keyCities || [])].map(c => c && c.name).filter(Boolean);
table({ id: 'ends', group: LAND, name: 'How it ends',
  where: 'What ends the war ashore for a side: holding none of some countries, losing all of them, or its capital and a share of its country.',
  cols: [col('loser', 'Loses', 'pick', { options: sideOptions }), col('rule', 'When', 'pick', { options: () => choices('landEndRules', END_WORDS) }), col('name', 'Called', 'text'),
         col('countries', 'Countries', 'chips', { options: landCountries, word: c => c, off: r => r.cells.rule === 'capital' }),
         col('country', 'Its country', 'pick', { options: landCountries, off: r => r.cells.rule !== 'capital' }),
         col('city', 'Key city', 'pick', { options: () => keyCityNames().map(c => [c, c]), off: r => r.cells.rule !== 'capital' }),
         col('share', 'Share of it', 'num', { off: r => r.cells.rule !== 'capital', ph: '0.5' }),
         col('minPieceCells', 'Pieces of at least (hexes)', 'whole', { off: r => r.cells.rule !== 'noLand', ph: 'any' }),
         col('territory', 'With the bases of', 'pick', { off: r => r.cells.rule !== 'allLand', options: r => [['', 'none']].concat(((C().territories || {})[r.cells.loser] || []).map(t => [t.name, t.name])) })],
  available: () => !!C().landWar,
  missing: 'This campaign has no land war.',
  count: () => ends().length,
  rows: () => ends().map((e, i) => {
    const bad = {}, sideOfLand = c => { const s = (C().landNations || {})[c]; return s && s !== R.NEUTRAL ? s : null; };
    if (!model.sideOf(e.loser)) bad.loser = 'A side of this campaign.';
    if (!String(e.name || '').trim()) bad.name = 'It needs a name.';
    if (!(vocab.landEndRules || []).includes(e.rule)) bad.rule = 'A rule of the game\'s.';
    if (e.rule !== 'capital' && (!(e.countries || []).length || (e.countries || []).some(c => !sideOfLand(c)))) bad.countries = 'Countries, each a side\'s land.';
    if (e.rule === 'capital') {
      if (!sideOfLand(e.country || '')) bad.country = 'A side\'s land.';
      if (!keyCityNames().includes(e.city)) bad.city = 'A key city.';
      const share = has(e, 'share') ? e.share : 0.5;
      if (!(share >= 0 && share <= 1)) bad.share = '0 to 1.';
    }
    return row(i, { loser: e.loser, rule: e.rule, name: e.name, countries: e.countries || [], country: e.country, city: e.city, share: e.share, minPieceCells: e.minPieceCells, territory: e.territory || '' }, { bad,
      set: (k, v) => (model.edit(e, `How the war ends: ${e.name || ''}`.trim(), o => field(o, k, k === 'territory' && !v ? undefined : v)), null),
      drop: () => { model.remove(C().landWar.ends, e, `No war end ${e.name || ''}`.trim()); return null; } });
  }),
  add() {
    const side = (C().sides || [])[0];
    model.batch('A new war end', () => model.insert(model.list(C().landWar, 'ends', 'ends'), { loser: side.id, rule: 'noLand', name: '', countries: [] }, 'A new war end'));
    return null;
  } });

// ======== The war ========
// "groupTemplates" [{ id, side, nations, kind, name, leader, size, coastal, missions, weight, slots }] (ValidateGroupTemplates, CD:954-997).
// ((P2d part 1; the design page tools/GlobeEditor/landwar.html, part A) The simple fields in the row; a click on a row opens the group
// under it: its leader's name, nations, how often it is picked, the coastal tick and its ships slot by slot (a role, how many, the classes
// it draws from with their weights). + ADD A GROUP copies the open one. A change that brings a loader problem the group did not have is
// refused with the loader's reason (R.groupProblems names each rule); one it had already is shown at its place.
const groupTemplates = () => C().groupTemplates || [];
const putGroups = (label, fn) => put('groupTemplates', label, l => { l = l || []; fn(l); return l.length ? l : undefined; });
// (How many of each problem a group has: a change may not raise one.)
const tally = (problems, i) => problems.filter(p => p.i === i).reduce((m, p) => m.set(p.key, (m.get(p.key) || 0) + 1), new Map());
function putGroup(i, label, fn) {
  const before = groupTemplates(), next = clone(before);
  fn(next);
  const had = tally(R.groupProblems(before), i), now = R.groupProblems(next), mine = tally(now, i);
  const fresh = [...mine].find(([k, n]) => n > (had.get(k) || 0));
  if (fresh) return now.find(p => p.i === i && p.key === fresh[0]).text;
  if (same(before, next)) return null;
  put('groupTemplates', label, () => next.length ? next : undefined);
  return null;
}
const sizeOf = t => Array.isArray(t.size) ? t.size : [];
const slotText = s => s ? `${s.role || '?'} ${Array.isArray(s.count) ? (s.count[0] === s.count[1] ? s.count[0] : `${s.count[0]}-${s.count[1]}`) : '?'}` : '?';
let groupOpen = null;     // ((P2d part 1) the id of the group whose ships are open under its row
// (A group's classes to pick from, by the game's name: those the loader takes for its side, CD:979-980.)
const classChoices = side => [...R.groupClasses(side)].map(u => [u, unitName(u)]).sort((a, b) => String(a[1]).localeCompare(String(b[1])));
table({ id: 'groupTemplates', group: WAR, name: 'The enemy\'s groups',
  where: 'How the AI\'s admirals make up their task groups: what each is called, its kind, how many ships and for which missions.',
  // ((P2b fix) Its side shown, not edited: ValidateGroupTemplates wants its nations and its slots' classes the side's, so another
  // side would leave a group the game refuses.)
  cols: [col('open', '', 'opener'), col('name', 'Group', 'text'), col('side', 'Side', 'label'), col('kind', 'Kind', 'pick', { options: () => choices('templateKinds', TEMPLATE_WORDS) }),
         col('least', 'Ships from', 'whole'), col('most', 'to', 'whole'), col('missions', 'Missions', 'chips', { options: () => choices('missionTags', MISSION_WORDS), word: m => word(MISSION_WORDS, m) }),
         col('slots', 'Made of', 'label')],
  addText: '+ ADD A GROUP', addNote: 'a copy of the open group, named "… (copy)"',
  after: (r, i, span) => r.open ? groupRow(r, i, span) : '',
  count: () => groupTemplates().length,
  rows() {
    const problems = R.groupProblems(groupTemplates());
    return groupTemplates().map((t, i) => {
      const bad = {}, size = sizeOf(t), slots = Array.isArray(t.slots) ? t.slots : [], mine = problems.filter(p => p.i === i);
      for (const p of mine) {
        const at = ['name', 'side', 'kind', 'least', 'most', 'missions'].includes(p.at) ? p.at : 'slots';
        if (!bad[at]) bad[at] = p.text;
      }
      const edit = (label, fn) => putGroup(i, `The group ${t.name || t.id}${label ? `: ${label}` : ''}`, l => fn(l[i]));
      return row(i, { open: t.id === groupOpen, name: t.name, side: model.sideOf(t.side) ? sideName(t.side) : t.side, kind: t.kind, least: size[0], most: size[1], missions: t.missions || [], slots: slots.map(slotText).join(', ') }, {
        bad, group: t, open: t.id === groupOpen, problems: mine, edit,
        toggle: () => { groupOpen = t.id === groupOpen ? null : t.id; },
        set(k, v) {
          if (k === 'least' || k === 'most') {
            if (v === undefined) return 'It needs its number of ships.';
            return edit('its number of ships', g => { const s = Array.isArray(g.size) ? g.size.slice() : [1, 1]; s[k === 'least' ? 0 : 1] = v; g.size = s; });
          }
          return edit('', g => field(g, k, v));
        },
        drop: () => putGroups(`No group ${t.name || t.id}`, l => l.splice(i, 1)) });
    });
  },
  add() {
    const list = groupTemplates(), i = list.findIndex(t => t && t.id === groupOpen);
    if (i < 0) return list.length ? 'Open a group first: the new one is a copy of it.' : 'A new group is a copy of another, and this campaign has none.';
    // (A new id the loader takes once (CD:994-995), the name its own with "(copy)": its number stays in it.)
    const src = list[i], id = R.unique(String(src.id), x => list.some(t => t && t.id === x)), copy = clone(src);
    copy.id = id;
    copy.name = `${src.name == null ? '' : src.name} (copy)`;
    const no = putGroup(list.length, `A copy of the group ${src.name || src.id}`, l => l.push(copy));
    if (!no) groupOpen = id;
    return no;
  } });

// ((P2d part 1) The open group's row (the design page's part A): what the game reads of it beyond the row, each change one step, refused as
// putGroup refuses. Its words: the loader's rules (CD:954-997) and how the AI reads a group (AI/GroupTemplates: Pick by weight, an "aaw" slot's
// escorts in WeightIn; AI/Cast: a coastal group stays near its own coast as a patrol group does).
function groupRow(r, i, span) {
  const t = r.group, side = model.sideOf(t.side || ''), at = `data-r="${i}"`, key = k => `data-key="${esc(`grp|${t.id}|${k}`)}"`;
  const badAt = a => r.problems.filter(p => p.at === a).map(p => `<small class="bad">${esc(p.text)}</small>`).join('');
  const nations = Array.isArray(t.nations) ? t.nations : [], offered = ((side && side.nations) || []).filter(n => !nations.includes(n));
  let html = `<label>Leader's name</label><span class="v"><input type="text" data-grp="leader" ${at} ${key('leader')} value="${esc(t.leader == null ? '' : t.leader)}" placeholder="none: always numbered">${badAt('leader')}</span>`;
  html += `<label>Nations</label><span class="v"><span class="chips">${nations.map(n => `<span class="chip${side && (side.nations || []).includes(n) ? '' : ' badchip'}">${esc(nationLabel(n))}<i data-grpx="nation" data-v="${esc(n)}" ${at} title="Take it out">×</i></span>`).join('')}`
    + (offered.length ? `<select class="chipadd" data-grp="nation" ${at} ${key('nation')}><option value="">+</option>${offered.map(n => `<option value="${esc(n)}">${esc(nationLabel(n))}</option>`).join('')}</select>` : '') + `</span>${badAt('nations')}</span>`;
  html += `<label>How often</label><span class="v"><input type="number" step="any" data-grp="weight" ${at} ${key('weight')} value="${has(t, 'weight') ? esc(t.weight) : ''}" placeholder="${esc(vocab.groupWeight)}"> <small>× · the game's: ${esc(vocab.groupWeight)}</small>${badAt('weight')}</span>`;
  html += `<span class="pair"><span class="check${t.coastal ? ' on' : ''}" data-grptick="coastal" ${at}><i></i>Coastal: kept near its own coast, as a patrol group</span></span>`;
  const slots = Array.isArray(t.slots) ? t.slots : [], counted = slots.filter(R.groupCount);
  const least = counted.reduce((a, s) => a + s.count[0], 0), most = counted.reduce((a, s) => a + s.count[1], 0), size = sizeOf(t);
  let ships = `<h5>SHIPS · ${plural(slots.length, 'SLOT', 'SLOTS')} · ${least} TO ${most} SHIPS</h5>`;
  const choicesNow = side ? classChoices(side.id) : [];
  slots.forEach((s, k) => {
    const c = s && Array.isArray(s.count) ? s.count : [], w = s && s.classes && typeof s.classes === 'object' && !Array.isArray(s.classes) ? s.classes : {};
    const sk = `data-slot="${k}"`, chips = Object.entries(w).map(([u, n]) =>
      `<span class="sq"><span title="${esc(u)}">${esc(unitName(u))}</span><input type="number" step="any" data-grp="w" ${at} ${sk} data-cls="${esc(u)}" ${key(`s${k}w${u}`)} value="${esc(n)}" title="How often ${esc(unitName(u))} is drawn against the others in the slot"><i data-grpx="class" ${at} ${sk} data-cls="${esc(u)}" title="Take this class out">×</i></span>`).join('');
    const left = choicesNow.filter(([u]) => !has(w, u));
    const add = left.length ? `<select class="chipadd" data-grp="class" ${at} ${sk} ${key(`s${k}add`)}><option value="">+ class</option>${left.map(([u, l]) => `<option value="${esc(u)}">${esc(l)}</option>`).join('')}</select>` : '';
    ships += `<div class="slot"><input type="text" data-grp="role" ${at} ${sk} ${key(`s${k}role`)} value="${esc(s && s.role != null ? s.role : '')}" placeholder="role">`
      + `<span class="cnt"><input type="number" step="1" data-grp="least" ${at} ${sk} ${key(`s${k}least`)} value="${esc(c[0] == null ? '' : c[0])}">to<input type="number" step="1" data-grp="most" ${at} ${sk} ${key(`s${k}most`)} value="${esc(c[1] == null ? '' : c[1])}"></span>`
      + `<span class="chips">${chips}${add}</span>`
      + (k ? `<button type="button" class="lnk" data-grpx="slot" ${at} ${sk} title="Take this slot out">×</button>` : '<span title="The first slot is the core: it stays"></span>')
      + `</div>${badAt(`slot${k}.count`)}${badAt(`slot${k}.classes`)}`;
  });
  ships += `<div class="slotadd"><button type="button" class="btn" data-grpadd ${at}>+ SLOT</button></div>${badAt('slots')}`;
  ships += `<div class="hint"><b>The game's rules, mirrored as refusals:</b> the name holds {n} or {nth}, a leader's name holds {leader}; at least one nation, each the side's; `
    + `1 ≤ least ≤ most ships; every slot has a class, weights above 0; the first slot is the core and the leader, so at least 1; the slots must be able to make the size `
    + `(here ${least} to ${most} ships, least to most, against a size of ${size[0] == null ? '?' : size[0]} to ${size[1] == null ? '?' : size[1]}). `
    + `"aaw" as a role also takes the side's escorts rated AAW ${esc(vocab.groupAawLeast)} or more. A weight is how often a class is drawn against the others in its slot.</div>`;
  html += `<div class="full">${ships}</div>`;
  return `<tr class="grprow"><td colspan="${span}"><div class="grp">${html}</div></td></tr>`;
}
// (A change in the open group's row: the field, from the control's data; one step, or refused with the loader's reason.)
function groupChanged(r, el) {
  const d = el.dataset, k = d.grp, s = d.slot != null ? +d.slot : -1, raw = String(el.value).trim(), t = r.group;
  const num = () => raw === '' ? undefined : Number(raw);
  if (k === 'leader') return r.edit('its leader\'s name', g => field(g, 'leader', raw === '' ? undefined : raw));
  if (k === 'nation') return raw ? r.edit(`${nationLabel(raw)} may lead it`, g => { g.nations = (Array.isArray(g.nations) ? g.nations : []).concat([raw]); }) : null;
  if (k === 'weight') {
    const v = num();
    if (v !== undefined && !isFinite(v)) return 'That is a number.';
    return r.edit('how often', g => field(g, 'weight', v));
  }
  const slotOf = g => g.slots[s];
  if (k === 'role') return r.edit('a slot\'s role', g => { slotOf(g).role = raw; });
  if (k === 'least' || k === 'most') {
    const v = num();
    if (v === undefined) return 'A slot needs its number of ships.';
    if (!Number.isInteger(v)) return 'That is a whole number.';
    return r.edit(`the slot ${(t.slots[s] || {}).role || s + 1}`, g => { const c = Array.isArray(slotOf(g).count) ? slotOf(g).count.slice() : [0, 1]; c[k === 'least' ? 0 : 1] = v; slotOf(g).count = c; });
  }
  if (k === 'w') {
    const v = num();
    if (v === undefined || !isFinite(v)) return 'A class\'s weight is a number above 0.';
    return r.edit(`${unitName(d.cls)}'s weight`, g => { slotOf(g).classes[d.cls] = v; });
  }
  // (A class added with the weight 1, to be typed over.)
  if (k === 'class') return raw ? r.edit(`${unitName(raw)} in the slot ${(t.slots[s] || {}).role || s + 1}`, g => { slotOf(g).classes = Object.assign({}, slotOf(g).classes, { [raw]: 1 }); }) : null;
  return null;
}
// (A click in the open group's row: × on a nation, a class or a slot (never the first: the core), + SLOT, the coastal tick (left out when off).)
function groupClicked(r, el) {
  const d = el.dataset, s = d.slot != null ? +d.slot : -1, t = r.group, slotName = k => ((t.slots || [])[k] || {}).role || `slot ${k + 1}`;
  if (d.grptick === 'coastal') return r.edit(t.coastal ? 'not coastal' : 'coastal', g => field(g, 'coastal', g.coastal ? undefined : true));
  if (d.grpx === 'nation') return r.edit(`${nationLabel(d.v)} no longer leads it`, g => { g.nations = (Array.isArray(g.nations) ? g.nations : []).filter(n => n !== d.v); });
  if (d.grpx === 'class') return r.edit(`no ${unitName(d.cls)} in ${slotName(s)}`, g => { delete g.slots[s].classes[d.cls]; });
  if (d.grpx === 'slot') return s > 0 ? r.edit(`no ${slotName(s)}`, g => { g.slots.splice(s, 1); }) : null;
  if ('grpadd' in d) {
    // (A new slot of 0 to 1 ship, so the slots still make the size, drawing from the last slot's first class its side has (CD:986-987), else
    // the side's first by name; its role typed after.)
    const mine = R.groupClasses(t.side || ''), last = (t.slots || [])[(t.slots || []).length - 1];
    const from = Object.keys((last && last.classes) || {}).find(u => mine.has(u)) || (classChoices(t.side || '')[0] || [])[0];
    if (!from) return `${model.sideOf(t.side || '') ? sideName(t.side) : 'Its side'} has no ship class to draw from: none in its catalogue or its surface forces.`;
    return r.edit('a new slot', g => { g.slots = (Array.isArray(g.slots) ? g.slots : []).concat([{ role: '', count: [0, 1], classes: { [from]: 1 } }]); });
  }
  return null;
}

// "spyShips" { units, side, nation, chance, laneNm, minNm, maxNm } (Validate: units, a known side, a nation, chance 0-1, laneNm above 0,
// 0 <= minNm <= maxNm). A campaign without it has none; one with no class is refused, so the block goes with its last class.
const spy = () => C().spyShips;
const putSpy = (label, fn) => put('spyShips', label, s => { s = s || {}; fn(s); return (s.units || []).length ? s : undefined; });
table({ id: 'spyShips', group: WAR, name: 'Spy ships',
  where: 'The trawlers that may be shadowing a battle near a shipping lane: their classes, whose they are, and how likely one is there.',
  cols: [col('unit', 'Class', 'unit', { kind: 'ship' })],
  keys: [col('unit', 'Class', 'unit', { kind: 'ship' })],
  block: {
    fields: [col('side', 'Side', 'pick', { options: () => [['', '(choose)']].concat(sideOptions()) }), col('nation', 'Flag', 'pick', { options: () => [['', '(choose)']].concat(sideNations((spy() || {}).side).map(n => [n, nationLabel(n)])) }),
             col('chance', 'Chance at a battle', 'num', { ph: '0.25' }), col('laneNm', 'Within (nm) of a lane', 'num', { ph: '60' }), col('minNm', 'From (nm)', 'num', { ph: '10' }), col('maxNm', 'To (nm)', 'num', { ph: '25' })],
    shown: () => !!spy(),
    value: k => (spy() || {})[k],
    bad(k) {
      const s = spy() || {}, v = (key, d) => has(s, key) ? s[key] : d;
      if (k === 'side' && !model.sideOf(s.side || '')) return 'A side of this campaign.';
      if (k === 'nation' && !s.nation) return 'It needs a flag.';
      if (k === 'chance' && !(v('chance', 0.25) >= 0 && v('chance', 0.25) <= 1)) return '0 to 1.';
      if (k === 'laneNm' && !(v('laneNm', 60) > 0)) return 'Above 0.';
      if (k === 'minNm' && !(v('minNm', 10) >= 0)) return '0 or more.';
      if (k === 'maxNm' && !(v('maxNm', 25) >= v('minNm', 10))) return 'At least the nearest.';
      return '';
    },
    set: (k, v) => putSpy('Spy ships', s => field(s, k, v === '' ? undefined : v)),
  },
  create: k => ((spy() || {}).units || []).includes(k.unit) ? `${unitName(k.unit)} is listed already.` : (putSpy(`${unitName(k.unit)} a spy ship`, s => { s.units = (s.units || []).concat([k.unit]); }), null),
  count: () => ((spy() || {}).units || []).length,
  rows: () => ((spy() || {}).units || []).map((u, i) => row(i, { unit: u }, {
    set: (k, v) => putSpy(`${unitName(v)} a spy ship`, s => { s.units[i] = v; }),
    drop: () => putSpy(`${unitName(u)} no spy ship`, s => s.units.splice(i, 1)) })) });

// "removedBases" { old: new }: bases taken out, and where a saved game sends their own (State/SaveMigration). Shown, not edited: made when a
// base is deleted; an entry may go (the loader asks only that the base be gone and the other there).
table({ id: 'removedBases', group: WAR, name: 'Bases taken out',
  where: 'Bases taken out of this campaign, and where a saved game sends what was there. Made when a base is deleted. Without its entry, a saved game that knows the base no longer loads.',
  cols: [col('old', 'Base', 'label'), col('to', 'Its own go to', 'label')], fixed: true,
  count: () => Object.keys(C().removedBases || {}).length,
  rows: () => Object.entries(C().removedBases || {}).map(([old, to]) => row(old, { old, to: baseName(to) }, {
    bad: model.base(old) ? { old: 'It is a base of this campaign again.' } : !model.base(to || '') ? { to: 'No such base.' } : {},
    drop: () => put('removedBases', `${old}: forgotten by saved games`, d => { delete d[old]; return empty(d) ? undefined : d; }) })) });

// ((Campaign editor 1.1, P2c; the design page tools/GlobeEditor/places.html, part G) "warPlan" [{ side, name, target, hours, days, points,
// renown, penalty }] (WarPlanEntry; CD:761-779): the orders a side's staff gives its player in turn, in the file's order, which is the order the
// game gives them. A change the loader would refuse is refused (R.warPlanProblems names each rule); one that leaves a problem the plan had
// already is let through, the problem shown at its cell. Left out: hours 0, days 10, no points, renown or penalty, the base's name.
const warPlan = () => Array.isArray(C().warPlan) ? C().warPlan : [];
const enemyBases = side => (C().bases || []).filter(b => b.side !== side).sort((a, b) => String(a.name).localeCompare(String(b.name)));
const planKey = e => `${e.side}/${e.target}/${e.name == null ? '' : String(e.name).trim()}`;
function putPlan(label, fn, check = true) {
  const before = warPlan(), next = clone(before);
  fn(next);
  if (check) {
    const had = new Set(R.warPlanProblems(before).map(p => `${p.i}|${p.col}|${p.text}`));
    const fresh = R.warPlanProblems(next).find(p => !had.has(`${p.i}|${p.col}|${p.text}`));
    if (fresh) return fresh.text;
  }
  put('warPlan', label, () => next.length ? next : undefined);
  return null;
}
table({ id: 'warPlan', group: WAR, name: 'War plan',
  where: 'The orders a side\'s staff gives its player in turn, each to take one enemy base. "From hour": the earliest hour after the start it is given; "Days": the time to take it once accepted; points and renown what it pays; "Penalty" the renown a failure costs.',
  note: 'The game\'s rules, mirrored as refusals: an enemy base; hours never earlier than the entry before of its side; days above 0; not for a side only the AI plays. Blank days: 10.',
  cols: [col('side', 'Side', 'pick', { options: sideOptions }), col('name', 'Name', 'text', { ph: 'the base\'s', narrow: true }),
         col('target', 'Base to take', 'pick', { options: r => enemyBases(r.cells.side).map(b => [b.id, b.name]) }),
         col('hours', 'From hour', 'num', { ph: '0', narrow: true }), col('days', 'Days', 'num', { narrow: true }),
         col('points', 'Points', 'whole', { ph: '0', narrow: true }), col('renown', 'Renown', 'whole', { ph: '0', narrow: true }), col('penalty', 'Penalty', 'whole', { ph: '0', narrow: true })],
  count: () => warPlan().length,
  rows() {
    const bad = new Map();
    for (const p of R.warPlanProblems(warPlan())) { const b = bad.get(p.i) || bad.set(p.i, {}).get(p.i); if (!b[p.col]) b[p.col] = p.text; }
    return warPlan().map((e, i) => row(i, { side: e.side, name: e.name, target: e.target, hours: e.hours, days: e.days, points: e.points, renown: e.renown, penalty: e.penalty }, {
      bad: bad.get(i) || {}, ph: { days: String(vocab.warPlanDays) },      // (WarPlanEntry.days, from the host: read when drawn)
      set(k, v) {
        const label = `War plan: ${e.name || baseName(e.target) || 'an entry'}`;
        if (k === 'side') {
          // (A base to take is the other side's: the side changed, the entry takes the new side's first enemy base it has no entry for.)
          const taken = new Set(warPlan().filter((x, j) => j !== i).map(planKey));
          const to = enemyBases(v).find(b => !taken.has(planKey({ side: v, target: b.id, name: e.name })));
          if (!to) return `${sideName(v)} has an entry for every enemy base under this name already.`;
          const no = putPlan(label, l => { l[i].side = v; l[i].target = to.id; });
          if (!no && to.id !== e.target) S.say(`It now takes ${to.name}, a base of the other side's.`);
          return no;
        }
        // (A number emptied, or a name: left out, the game's own.)
        return putPlan(label, l => field(l[i], k, v === '' ? undefined : v));
      },
      drop: () => putPlan(`War plan: no ${e.name || baseName(e.target) || 'entry'}`, l => l.splice(i, 1), false) }));
  },
  add() {
    const list = warPlan(), last = list[list.length - 1];
    const side = (last && model.sideOf(last.side) && R.playable(model.sideOf(last.side)) ? model.sideOf(last.side) : (C().sides || []).find(R.playable));
    if (!side) return 'A war plan is for a side someone plays.';
    const taken = new Set(list.map(planKey)), to = enemyBases(side.id).find(b => !taken.has(planKey({ side: side.id, target: b.id })));
    if (!to) return `${side.name} has an entry for every enemy base already.`;
    const hours = list.filter(x => x && x.side === side.id).reduce((h, x) => Math.max(h, typeof x.hours === 'number' ? x.hours : 0), 0);
    return putPlan(`War plan: ${to.name}`, l => l.push({ side: side.id, target: to.id, hours }));
  } });

// ((P2c) "labels" [{ text, lat, lon, fontSize }] (MapLabelDefinition): the theatre's names the game draws when no map names file applies
// (CampaignDefinition.mapNames). A text can't have ; # // [ or ] (CD:597-599); left out, a place is 0 and the size 28.
const labels = () => Array.isArray(C().labels) ? C().labels : [];
const putLabels = (label, fn) => put('labels', label, l => { l = Array.isArray(l) ? l : []; fn(l); return l.length ? l : undefined; });
table({ id: 'labels', group: 'The map', name: 'Map labels',
  where: 'Names written on the map: text, place, size. The game shows these only when no map names file applies (Setup\'s Map names, or the campaign\'s own file).',
  cols: [col('text', 'Text', 'text'), col('lat', 'Lat', 'num', { ph: '0' }), col('lon', 'Lon', 'num', { ph: '0' }), col('fontSize', 'Size', 'whole', { narrow: true })],
  count: () => labels().length,
  rows: () => labels().map((l, i) => row(i, { text: l.text, lat: l.lat, lon: l.lon, fontSize: l.fontSize }, {
    bad: R.labelTextRefused(l.text) ? { text: R.labelTextRefused(l.text) } : {}, ph: { fontSize: String(vocab.labelFontSize) },
    set(k, v) {
      if (k === 'text') { const no = R.labelTextRefused(v); if (no) return no; }
      putLabels(`Map label ${l.text || i + 1}`, x => field(x[i], k, v === undefined || (k !== 'text' && v === '') ? undefined : v));
      return null;
    },
    drop: () => putLabels(`No map label ${l.text || i + 1}`, x => x.splice(i, 1)) })),
  add() {
    const b = C().bounds;
    putLabels('A map label', l => l.push({ text: 'New label', lat: R.round((b.latMin + b.latMax) / 2), lon: R.round((b.lonMin + b.lonMax) / 2) }));
    return null;
  } });

// ======== RULE NUMBERS ========
// "warWill" (WarWillDefinition): the mod's numbers from the host (/api/warwill: the class's own, never retyped), the campaign's laid over
// them key by key. A number typed back to the mod's goes out of the block, which goes with its last number (an empty block loads as none).
// A campaign that writes the mod's own number keeps it written, shown grey with no dot. Checked as WarWillDefinition.Refused.
let will = null, willAsked = false;
function askWill() {
  if (will || willAsked) return;
  willAsked = true;
  api.warWill().then(w => { will = w; if (isOpen) refresh(); }).catch(() => { willAsked = false; });
}
const willBlock = () => C().warWill || {};
const putWill = (label, fn) => put('warWill', label, w => { w = w || {}; fn(w); if (has(w, 'starts') && empty(w.starts)) delete w.starts; return empty(w) ? undefined : w; });
const willNumber = key => (will.numbers.find(n => n.key === key) || {}).value;
// (The block as the loader reads it: each number the campaign's, else the mod's.)
function willNow() {
  const b = willBlock(), out = {};
  for (const n of will.numbers) out[n.key] = n.bySide ? (b.starts || {}) : has(b, n.key) ? b[n.key] : n.value;
  return out;
}
// The loader's own reasons (WarWillDefinition.Refused), each at its number: starts above 0 and at most the top, a side of the campaign; the
// points 0 to 100; pressure at most the top; aircraft for a point 1 or more; a convoy's share above 0, at most 1; the weariness factor 1 to
// 10; talks above 0, below pressure, pressure below every start; an offer every 0-30 days; 0-240 hours to change the answer.
const POINTS = ['keyBase', 'majorBase', 'minorBase', 'keyRetaken', 'majorRetaken', 'minorRetaken', 'carrier', 'capitalShip', 'warship', 'nuclearSubmarine', 'submarine',
                'convoy', 'operation', 'aiLanding', 'airliner', 'wearinessPerDay', 'behindBy', 'messageAt', 'termsLead'];
function willRefused(key, side) {
  const w = willNow(), most = will.most, ok = v => typeof v === 'number' && isFinite(v);
  const start = v => ok(v) && v > 0 && v <= most ? '' : `Above 0, at most ${most}.`;
  if (key === 'start') return start(w.start);
  // ((P2b fix) Refused loops over the written "starts" entries only: a side without one takes "start" (StartOf), checked on its row.)
  if (key === 'starts') return !model.sideOf(side) ? 'No side of this campaign.' : has(w.starts, side) ? start(w.starts[side]) : '';
  if (POINTS.includes(key) && !(ok(w[key]) && w[key] >= 0 && w[key] <= 100)) return '0 to 100.';
  if (key === 'aircraftPerPoint' && !(w[key] >= 1)) return '1 or more.';
  if (key === 'convoyLostShare' && !(w[key] > 0 && w[key] <= 1)) return 'Above 0, at most 1.';
  if (key === 'behindFactor' && !(w[key] >= 1 && w[key] <= 10)) return '1 to 10.';
  if (key === 'offerEveryDays' && !(w[key] > 0 && w[key] <= 30)) return 'Above 0, at most 30.';
  if (key === 'switchHours' && !(w[key] >= 0 && w[key] <= 240)) return '0 to 240.';
  if (key === 'pressureAt' || key === 'talksAt') {
    if (!ok(w.pressureAt) || !ok(w.talksAt) || w.pressureAt > most) return `At most ${most}.`;
    const lowest = Math.min(w.start, ...Object.values(w.starts).filter(ok));
    if (!(w.talksAt > 0 && w.talksAt < w.pressureAt && w.pressureAt < lowest))
      return 'Talks open above 0 and below the pressure to talk, which is below every side\'s war will at the start.';
  }
  return '';
}
table({ id: 'warWill', part: 'rule', group: WAR, name: 'War will',
  where: 'What each loss costs a side\'s will to fight, and when talks begin.',
  cols: [col('label', 'What', 'label'), col('value', 'Points', 'num')],
  fixed: true,
  available: () => !!will,
  missing: 'The game\'s own numbers have not come from the host yet.',
  count: () => will ? TABLES.find(t => t.id === 'warWill').rows().filter(r => r.state !== 'mod').length : 0,
  rows() {
    if (!will) return [];
    const b = willBlock(), out = [];
    for (const n of will.numbers) {
      if (n.bySide) {
        const fallback = has(b, 'start') ? b.start : willNumber('start'), written = b.starts || {};
        const sides = sideIds().concat(Object.keys(written).filter(id => !sideIds().includes(id)));
        // ((P2b fix) A side's start falls back to the campaign's own "start" where one is written (StartOf): named as that, not
        // as the mod's.)
        const from = has(b, 'start') ? 'every side\'s start here' : 'the mod\'s';
        for (const id of sides) out.push(willRow(n, `${n.name}: ${model.sideOf(id) ? sideName(id) : id}`, has(written, id), written[id], fallback, id, from));
      } else out.push(willRow(n, n.name, has(b, n.key), b[n.key], n.value, null));
    }
    return out;
  } });
function willRow(n, label, written, value, mod, side, from = 'the mod\'s') {
  const shown = written ? value : mod, own = written && !same(value, mod), id = side ? `starts.${side}` : n.key;
  const take = w => { if (side) { if (w.starts) delete w.starts[side]; } else delete w[n.key]; };
  return row(id, { label, value: shown }, {
    // ((P2b fix) The loader's reason is shown under the wide "What" label: in the narrow Points cell it wrapped to several lines.)
    state: own ? 'changed' : 'mod', under: { value: own ? `${from}: ${mod}` : '' }, bad: { label: willRefused(n.key, side) },
    set(k, v) {
      if (v === undefined || same(v, mod)) return written ? putWill(`${label}: the mod's`, take) : null;
      if (n.whole && !Number.isInteger(v)) return 'That is a whole number.';
      return putWill(`${label}: ${v}`, w => { if (side) (w.starts = w.starts || {})[side] = v; else w[n.key] = v; });
    },
    back: own ? () => putWill(`${label}: the mod's`, take) : null });
}

// ---- The window ----
let isOpen = false, at = 'ranks', sort = null, find = '', only = false, draft = null, unitsShown = -1;
const tableOf = id => TABLES.find(t => t.id === id);
const current = () => tableOf(at) || TABLES[0];
const PARTS = { own: ['THIS CAMPAIGN', 'Its own tables. Every row is this campaign\'s.'], rule: ['RULE NUMBERS', 'The same for every campaign. A change is saved in this campaign only.'] };
const countOf = t => t.count();
const changedOf = t => t.part === 'rule' ? countOf(t) : 0;

function drawList() {
  let html = '', group = null, part = null;
  for (const t of TABLES) {
    if (t.part !== part) { part = t.part; group = null; html += `<div class="part"><b>${PARTS[part][0]}</b><small>${esc(PARTS[part][1])}</small></div>`; }
    if (t.group !== group) { group = t.group; html += `<h4>${esc(group)}</h4>`; }
    const n = countOf(t);
    html += `<div class="row${t.id === at ? ' sel' : ''}" data-t="${t.id}" title="${esc(t.name)}"><span>${esc(t.name)}</span><small class="${t.part === 'rule' && n ? 'own' : ''}">${t.part === 'own' ? n : n ? `${n} changed` : 'the mod\'s'}</small></div>`;
  }
  html += '<div class="part link" data-texts><b>TEXTS</b><small>Orders, papers, messages and reports are written and reworded in the Texts window.</small></div>';
  $('tbList').innerHTML = html;
  const changed = TABLES.reduce((n, t) => n + changedOf(t), 0);
  $('tbTotal').textContent = `${TABLES.length} tables · ${changed} of the mod's values changed by this campaign`;
}

// ---- Cells ----
const display = (c, r) => {
  const v = r.cells[c.key];
  if (c.type === 'opener') return c.named ? v : '';
  if (c.type === 'unit') return [v, unitName(v)].join(' ');
  if (c.type === 'pick') { const o = optionsOf(c, r).find(([x]) => String(x) === String(v)); return o ? o[1] : v; }
  if (c.type === 'bases') return (v || []).map(baseName).join(' ');
  if (c.type === 'chips' || c.type === 'unitchips') return (v || []).map(x => (c.word ? c.word(x) : unitName(x))).join(' ');
  if (c.type === 'startPlace') return r.placeText;
  if (c.type === 'wing' && r.squadrons) return r.squadrons.length ? r.squadrons.map(s => `Squadron ${s.n} ${s.count}`).join(' ') : 'taken off the carrier';
  return v;
};
const optionsOf = (c, r) => (c.options ? c.options(r) : []).map(o => Array.isArray(o) ? o : [o, o]);
const unitKind = (c, r) => typeof c.kind === 'function' ? c.kind(r) : c.kind;
const listFor = kind => kind === 'air' ? 'tbAir' : kind === 'ground' ? 'tbGround' : kind === 'ship' ? 'tbShips' : kind === 'land' ? 'tbLand' : 'tbAll';
const groundWords = id => { const g = R.groundTemplates().find(x => x.id === id); return g ? `${g.name || id} · a landing force` : 'not in this campaign\'s landing forces'; };

function cell(t, c, r, i, keyPrefix) {
  const v = r.cells[c.key], bad = r.bad[c.key], k = `${keyPrefix}|${c.key}`, attrs = `data-r="${i}" data-c="${esc(c.key)}" data-key="${esc(k)}"`;
  const tail = (r.under[c.key] ? `<small>${esc(r.under[c.key])}</small>` : '') + (bad ? `<small class="bad">${esc(bad)}</small>` : '');
  const ph = (r.ph && r.ph[c.key]) || c.ph || '';
  if (c.off && c.off(r)) return '<td class="off">—</td>';
  // ((P2d part 2) A label may be grey: Key cities' "none", Countries' "its capital".)
  // ((P2d part 3) And may end with "⌖ on the globe" (c.globe: its words and tooltip, or null), on the one line.)
  if (c.type === 'label') {
    const gl = c.globe && r.globe ? c.globe(r) : null;
    const more = gl ? ` · <button type="button" class="lnk globe" data-globe="${i}" title="${esc(gl.tip)}">${esc(gl.words)}</button>` : '';
    return `<td class="lab${c.dim && c.dim(r) ? ' dim' : ''}${c.oneLine ? ' oneline' : ''}">${esc(v == null ? '' : v)}${more}${tail}</td>`;
  }
  // ((P2d part 1) A row that opens under itself (the enemy's groups): ▸ closed, ▾ open; a click anywhere on the row but its controls does the same.
  // ((P2d part 2) Countries: the arrow after the row's name, as the design page draws "Norway ▾".)
  if (c.type === 'opener') {
    const open = c.named ? r.open : v;
    return `<td class="opener${c.named ? ' named' : ''}"><button type="button" class="lnk" data-rowopen="${i}" title="${open ? 'Close it' : 'Open it under the row'}">${c.named ? `${esc(v == null ? '' : v)} ` : ''}<b>${open ? '▾' : '▸'}</b></button>${tail}</td>`;
  }
  // ((P2c part 2) Career starts: an air start's airfield a pick of its side's; a start at sea's place, dragged on the globe. Its first order:
  // a button opening its row.)
  if (c.type === 'startPlace') {
    if (r.fields) {
      const here = v == null ? '' : String(v), opts = r.fields.some(([x]) => x === here) ? r.fields : [[here, here ? baseName(here) : '(choose)']].concat(r.fields);
      return `<td class="pick"><select ${attrs}>${opts.map(([x, l]) => `<option value="${esc(x)}"${x === here ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select><small>its airfield</small>${tail}</td>`;
    }
    return `<td class="lab">${esc(v || '')}${r.start && r.start.id === orderOpen ? '<small>drag it on the globe</small>' : ''}${tail}</td>`;
  }
  if (c.type === 'firstOrder') {
    const open = r.start && r.start.id === orderOpen;
    return `<td class="ord"><button type="button" class="ordbtn${open ? ' on' : ''}${v ? '' : ' none'}" data-orderopen="${i}" title="${open ? 'Close the order' : 'Open the order under the start'}">${esc(v || 'None')} ${open ? '▴' : '▾'}</button>${tail}</td>`;
  }
  if (c.type === 'unit') {
    const kind = unitKind(c, r), u = R.unitInfo(v);
    const under = !v ? 'needed' : kind === 'ground' ? groundWords(v) : u ? `${v} · ${u.type || u.kind}` : `${v} · not in the game's list`;
    const shown = kind === 'ground' ? v : u ? u.name : v;
    // ((P2b fix) A long class name is cut in its box: the whole name shows when the pointer rests on it.)
    return `<td class="unit"><input type="text" list="${listFor(kind)}" ${attrs} value="${esc(shown == null ? '' : shown)}" title="${esc(shown == null ? '' : shown)}" placeholder="Pick a class"${r.fixedKey ? ' readonly' : ''}><small>${esc(under)}</small>${tail}</td>`;
  }
  if (c.type === 'num' || c.type === 'whole')
    return `<td class="num${c.narrow ? ' narrow' : ''}"><input type="number" step="${c.type === 'whole' ? 1 : 'any'}" ${attrs} value="${esc(v == null ? '' : v)}" placeholder="${esc(ph)}">${tail}</td>`;
  if (c.type === 'pick') {
    const opts = optionsOf(c, r), here = v == null ? '' : String(v);
    const all = opts.some(([x]) => String(x) === here) ? opts : [[here, here === '' ? '(choose)' : here]].concat(opts);
    // ((P2d part 2) A blank that shows what the game takes in its place, grey: Countries' "Its units".)
    return `<td class="pick${c.blankGrey && here === '' ? ' blank' : ''}${c.slim ? ' slim' : ''}"><select ${attrs}>${all.map(([x, l]) => `<option value="${esc(x)}"${String(x) === here ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>${tail}</td>`;
  }
  if (c.type === 'bases' || c.type === 'chips' || c.type === 'unitchips') {
    const list = v || [], name = c.type === 'bases' ? baseName : c.word || unitName;
    // ((P2d part 2) A chip the host warns of (a land unit the game lacks): marked, its reason as its tooltip.)
    const chipBad = x => c.type === 'bases' ? (model.base(x) ? '' : 'No such base') : c.chipBad ? c.chipBad(x) : '';
    const chips = list.map(x => { const no = chipBad(x); return `<span class="chip${no ? ' badchip' : ''}"${no ? ` title="${esc(no)}"` : ''}>${esc(name(x))}<i data-chipx="${esc(x)}" data-r="${i}" data-c="${esc(c.key)}" title="Take it out">×</i></span>`; }).join('');
    const more = c.type === 'unitchips'
      ? `<input type="text" class="chipadd${c.plusChip ? ' plus' : ''}" list="${listFor(c.kind || 'ship')}" data-addchip ${attrs} placeholder="${esc(c.addPh || '+ class')}"${c.plusChip ? ' title="Add a unit"' : ''}>`
      : (() => { const opts = optionsOf(c, r).filter(([x]) => !list.includes(x)); return opts.length ? `<select class="chipadd" data-addchip ${attrs}><option value="">+</option>${opts.map(([x, l]) => `<option value="${esc(x)}">${esc(l)}</option>`).join('')}</select>` : ''; })();
    return `<td><div class="chips">${chips}${more}</div>${tail}</td>`;
  }
  // (A carrier's squadrons: a chip each, its aircraft typed in it; a line the chips can't hold shown as written, saying so.)
  if (c.type === 'wing') {
    const sq = r.squadrons, at = `data-r="${i}" data-c="${esc(c.key)}"`;
    if (!sq) return `<td class="wing"><div class="wingtext">${esc(v == null ? '' : v)}</div><small>Kept as written: the chips hold only squadrons and their aircraft.</small>${tail}</td>`;
    const chips = sq.map((s, n) => `<span class="sq"><span>Squadron ${s.n}</span><input type="number" step="1" min="1" ${at} data-sq="${n}" data-key="${esc(k)}|${n}" value="${s.count}" title="Squadron ${s.n}'s aircraft"><i data-sqx="${n}" ${at} title="Take this squadron off">×</i></span>`).join('');
    const add = r.nextSquadron() ? `<button type="button" class="sq add" data-sqadd ${at}>+ squadron</button>` : r.noSquadron() ? `<span class="sqoff">${esc(r.noSquadron())}</span>` : '';
    return `<td class="wing"><div class="chips">${chips || '<span class="sqoff">taken off the carrier</span>'}${add}</div>${tail}</td>`;
  }
  if (c.wrap) return `<td class="txt wrapname"><textarea rows="2" ${attrs} title="${esc(v == null ? '' : v)}" placeholder="${esc(ph)}">${esc(v == null ? '' : v)}</textarea>${tail}</td>`;
  // ((P2b fix) A long list of names wraps in a box of its own, every name in sight.)
  if (c.long) return `<td class="txt long"><textarea rows="${Math.min(6, Math.max(2, Math.ceil(String(v == null ? '' : v).length / 60)))}" ${attrs} placeholder="${esc(ph)}">${esc(v == null ? '' : v)}</textarea>${tail}</td>`;
  // ((P2c part 2) A text cut short in its box shows whole as its tooltip.)
  return `<td class="txt${c.narrow ? ' narrow' : ''}"><input type="text" ${attrs} value="${esc(v == null ? '' : v)}" title="${esc(v == null ? '' : v)}" placeholder="${esc(ph)}">${tail}</td>`;
}

function rowsNow() { const t = current(); return t.available && !t.available() ? [] : t.rows(); }
function shownCols(t) { return t.shownCols ? t.shownCols(t.cols) : t.cols; }

function drawGrid(fresh) {
  const t = current(), rule = t.part === 'rule', cols = shownCols(t), all = rowsNow();
  let list = all.map((r, i) => [r, i]);
  if (only) list = list.filter(([r]) => r.state !== 'mod');
  if (find) list = list.filter(([r]) => cols.some(c => String(display(c, r) == null ? '' : display(c, r)).toLowerCase().includes(find)));
  if (sort) {
    const c = cols.find(x => x.key === sort.key);
    if (c) list.sort((a, b) => { const x = a[0].cells[c.key], y = b[0].cells[c.key]; return (typeof x === 'number' && typeof y === 'number' ? x - y : String(display(c, a[0]) || '').localeCompare(String(display(c, b[0]) || ''))) * sort.dir; });
  }
  const head = `<tr>${rule ? '<th class="dot"></th>' : ''}${cols.map(c => `<th data-k="${esc(c.key)}" class="${[sort && sort.key === c.key ? 'sorted' : '', c.type === 'unit' ? 'unit' : '', c.globe || c.slim ? 'wrap' : ''].filter(Boolean).join(' ')}">${esc(c.label)}${sort && sort.key === c.key ? (sort.dir > 0 ? ' ▲' : ' ▼') : ''}</th>`).join('')}<th></th></tr>`;
  const action = (r, i) => r.back ? `<button data-back="${i}" title="The mod's value again">↺</button>` : r.drop && !(rule && r.state === 'mod') ? `<button data-x="${i}" title="${esc(r.dropTitle || (t.fixed ? 'Take this entry out' : 'Take this row out'))}">×</button>` : '';
  let body = '';
  if (draft && draft.table === t.id) body += draftRow(t, cols, rule);
  // ((P2c part 2) A table may put a row of its own under a row: Career starts' open first order.)
  const span = cols.length + (rule ? 2 : 1);
  body += list.map(([r, i]) => `<tr class="${[rule && r.state === 'mod' || r.state === 'mod' ? 'mod' : '', t.after && (r.open || (r.start && r.start.id === orderOpen)) ? 'open' : '', r.toggle ? 'opens' : ''].filter(Boolean).join(' ')}" data-row="${esc(String(r.id))}">${rule ? `<td class="dot">${r.state === 'mod' ? '' : '●'}</td>` : ''}${cols.map(c => cell(t, c, r, i, `${t.id}|${r.id}`)).join('')}<td class="x">${action(r, i)}</td></tr>`
    + (t.after ? t.after(r, i, span) : '')).join('');
  const html = `<table><thead>${head}</thead><tbody>${body}</tbody></table>`
    + (t.available && !t.available() ? `<div class="none">${esc(t.missing || '')}</div>` : !all.length && !draft ? '<div class="none">No rows yet.</div>' : '');
  const grid = $('tbGrid');
  if (fresh) grid.innerHTML = html; else morph(grid, html);
  // ((P2b fix) Own rows shown of own rows: the greyed rows are counted apart.)
  const own = all.filter(r => r.state !== 'mod').length, ownShown = list.filter(([r]) => r.state !== 'mod').length;
  $('tbCount').textContent = rule ? `${countOf(t)} of ${all.length} changed by this campaign · the rest is the mod's` : `${ownShown} of ${own} rows${all.length > own ? ` · ${all.length - own} ${t.greyWords || 'greyed: the game\'s own'}` : ''}`;
}

// A new row of a keyed table, not in the campaign yet: what it is keyed by is picked first, then it is made.
function draftRow(t, cols, rule) {
  const r = row('draft', Object.assign({}, draft.values), {});
  return `<tr class="draft">${rule ? '<td></td>' : ''}${cols.map(c => {
    const keyCol = t.keys.find(k => k.key === c.key);
    if (!keyCol) return '<td class="off"></td>';
    return cell(t, Object.assign({}, keyCol, { options: keyCol.options ? () => keyCol.options(draft.values) : null }), r, -1, `${t.id}|draft`).replace(/data-r="-1"/g, 'data-draft="1"');
  }).join('')}<td class="x"><button data-undraft title="Not this row">×</button></td></tr>`;
}

function drawBlock() {
  const t = current(), b = t.block, box = $('tbBlock');
  if (!b || !b.shown()) { box.innerHTML = ''; box.style.display = 'none'; return; }
  box.style.display = '';
  morph(box, b.fields.map(f => {
    const v = b.value(f.key), bad = b.bad(f.key), under = b.under ? b.under(f.key) : '', k = `block|${t.id}|${f.key}`;
    const control = f.type === 'pick'
      ? `<select data-block="${esc(f.key)}" data-key="${esc(k)}">${optionsOf(f, null).map(([x, l]) => `<option value="${esc(x)}"${String(x) === String(v == null ? '' : v) ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>`
      : `<input type="number" step="${f.type === 'whole' ? 1 : 'any'}" data-block="${esc(f.key)}" data-key="${esc(k)}" value="${esc(v == null ? '' : v)}" placeholder="${esc(f.ph || '')}">`;
    return `<label class="bf"><span>${esc(f.label)}</span>${control}${under ? `<small>${esc(under)}</small>` : ''}${bad ? `<small class="bad">${esc(bad)}</small>` : ''}</label>`;
  }).join(''));
}

function drawHead() {
  const t = current(), rule = t.part === 'rule';
  $('tbTitle').textContent = t.name;
  $('tbKind').textContent = rule ? 'RULE NUMBERS' : 'THIS CAMPAIGN\'S';
  const note = typeof t.note === 'function' ? t.note() : t.note;
  $('tbWhere').textContent = t.where + (note ? ' ' + note : '') + (rule ? ' Grey rows are the mod\'s and the same in every campaign. Type over one and the change is saved in this campaign only; the mod\'s own value stays under it, and ↺ gives it back.' : '');
  // ((P2d part 2) A table shown one part at a time picks it beside its title: the Defences shop's nation, with its count.)
  const p = t.titlePick, pick = $('tbPick');
  pick.style.display = p ? '' : 'none';
  $('tbPickNote').textContent = p ? p.note() : '';
  if (p) pick.innerHTML = p.options().map(([v, l]) => `<option value="${esc(v)}"${v === p.value() ? ' selected' : ''}>${esc(l)}</option>`).join('');
  $('tbTabs').innerHTML = t.bySide ? (C().sides || []).map((s, k) => `<button data-side="${k}" class="${k === sideTab ? 'on' : ''}">${esc(String(s.name).split(/[ /]/)[0])}</button>`).join('') : '';
  $('tbOnly').style.display = rule ? '' : 'none';
  $('tbOnly').classList.toggle('on', only);
  $('tbKey').style.display = rule ? '' : 'none';
  const add = $('tbAdd'), can = !t.fixed && !(typeof t.noAdd === 'function' ? t.noAdd() : t.noAdd) && (!t.available || t.available()) && (t.add || t.keys);
  add.style.display = can ? '' : 'none';
  add.textContent = t.addText || '+ ADD A ROW';
  add.title = t.addTitle || '';
  // ((P2d part 1) What the button makes, in grey beside it where a table says (the enemy's groups: a copy of the open one).)
  $('tbAddNote').textContent = can && t.addNote ? t.addNote : '';
}

// The datalists the class cells pick from: the game's list (/api/units), and the campaign's own landing forces. Filled once the units come.
function fillUnits() {
  const units = R.allUnits();
  if (units.length === unitsShown) return;
  unitsShown = units.length;
  const opt = u => `<option value="${esc(u.id)}">${esc(u.name || u.id)}</option>`;
  $('tbShips').innerHTML = units.filter(u => u.kind === 'ship').map(opt).join('');
  $('tbAir').innerHTML = units.filter(u => u.kind === 'air').map(opt).join('');
  $('tbAll').innerHTML = units.filter(u => u.kind !== 'land').map(opt).join('');
  $('tbLand').innerHTML = units.filter(u => u.kind === 'land').map(opt).join('');      // ((P2d part 2) the bases' defenders and the Defences shop
}
function fillGround() { $('tbGround').innerHTML = R.groundTemplates().map(g => `<option value="${esc(g.id)}">${esc(g.name || g.id)}</option>`).join(''); }

// ((P2c part 2) A start's order row opened (id) or closed (null): the globe beside the window flies to the start's place.)
function openOrder(id, flyTo) {
  orderOpen = id;
  S.orderPick = false;
  refresh(false);
  // (The order's row in sight: opened from the globe, it may be below the rows shown.)
  const tr = $('tbGrid').querySelector('tr.orderrow');
  if (tr && tr.previousElementSibling) {
    const g = $('tbGrid'), box = g.getBoundingClientRect(), head = tr.previousElementSibling.getBoundingClientRect(), end = tr.getBoundingClientRect();
    if (head.top < box.top + 32 || end.bottom > box.bottom) g.scrollTop += head.top - box.top - 34;      // (under the sticky header row)
  }
  const s = openStartOf();
  if (s && flyTo) {
    const f = s.kind === 'air' ? model.base(s.base || '') : null, at = f ? [f.lat, f.lon] : typeof s.lat === 'number' ? [s.lat, s.lon] : null;
    if (at) S.fly(at[0], model.cont(at[1]), 18);
  }
  S.redraw();
}
// ((P2c part 2) While Career starts is shown the window stands aside, on the left, with the page not dimmed: the starts and the open order are
// drawn on the globe to the right of it, and dragged there.)
function dock() {
  const on = isOpen && at === 'careerStarts';
  if ($('tables').classList.contains('docked') !== on && S.forgetLayout) S.forgetLayout();      // (the globe's free area changed)
  $('tables').classList.toggle('docked', on);
  if (!on) $('tables').classList.remove('listed');
  // ((P2d part 2) + ADD A CITY: the window and the dimming step away while the next click on the globe places the city; Esc brings them back.)
  // ((P2d part 3) And while "⌖ on the globe" shows a row's places there.)
  if (globeAt && !(globeLive() && at === (globeAt.kind === 'supply' ? 'countries' : 'keyCities'))) globeAt = null;
  const picking = isOpen && (cityPick && at === 'keyCities' || !!globeAt);
  if (!(cityPick && at === 'keyCities')) cityPick = false;
  $('tables').classList.toggle('picking', picking);
  $('tablesDim').classList.toggle('open', isOpen && !on && !picking);
  if (!on) S.orderPick = false;
}

function refresh(fresh) {
  dock();
  fillUnits();
  fillGround();
  drawList();
  drawHead();
  drawBlock();
  drawGrid(fresh);
}

function show(id) {
  if (!tableOf(id)) return;
  at = id;
  sort = null; find = ''; only = false; draft = null; pendingNation = null;
  $('tbFind').value = '';
  refresh(true);
  S.redraw();
  // ((P2b fix) A table opens at its top left: the sideways scroll of the table before would hide its first columns.)
  $('tbGrid').scrollTop = 0;
  $('tbGrid').scrollLeft = 0;
}

// ---- Reading what was typed ----
// The value a control holds, as the table writes it, or { refused }. An emptied number takes its field out (the game's own then).
function valueOf(el, c, r) {
  const raw = el.value;
  if (c.type === 'num' || c.type === 'whole') {
    if (String(raw).trim() === '') return undefined;
    const n = Number(raw);
    if (!isFinite(n)) return { refused: 'That is a number.' };
    if (c.type === 'whole' && !Number.isInteger(n)) return { refused: 'That is a whole number.' };
    return n;
  }
  if (c.type === 'unit') {
    const s = String(raw).trim(), kind = r ? unitKind(c, r) : unitKind(c, {});
    if (!s) return { refused: kind === 'land' ? 'It needs a unit.' : 'It needs a class.' };
    if (kind === 'ground') return s;
    if (R.unitInfo(s)) return s;
    const low = s.toLowerCase(), hit = R.allUnits().find(u => (u.name || '').toLowerCase() === low && (kind === 'any' || !kind || u.kind === kind));
    return hit ? hit.id : s;
  }
  if (c.type === 'pick') return c.number ? +raw : raw;
  if (c.type === 'text') return c.wrap ? String(raw).replace(/\s*\n\s*/g, ' ').trim() : String(raw).trim();
  return raw;
}

function said(answer) {
  if (typeof answer === 'string' && answer) S.say(answer, true);
}

function changed(el) {
  const t = current();
  el._committed = true;
  try {
    if (el.dataset.block != null) {
      const f = t.block.fields.find(x => x.key === el.dataset.block), v = valueOf(el, f, null);
      if (v && v.refused) return said(v.refused);
      return said(t.block.set(f.key, v));
    }
    if (el.dataset.draft != null) return draftChanged(t, el);
    const all = rowsNow(), r = all[+el.dataset.r];
    if (!r || !r.set) return;
    // ((P2c part 2) The open first order's fields: a number typed is a number or blank (the game's own), nothing else.)
    if (el.dataset.order) {
      const k = el.dataset.order;
      if (k === 'radiusNm' || k === 'hours' || k === 'days') {
        const raw = String(el.value).trim();
        if (raw !== '' && !isFinite(Number(raw))) return said('That is a number.');
        return said(r.setOrder(k, raw === '' ? undefined : Number(raw)));
      }
      return said(r.setOrder(k, el.value));
    }
    // ((P2d part 1) The open group's own fields.)
    if (el.dataset.grp != null) return r.group ? said(groupChanged(r, el)) : undefined;
    // ((P2d part 2) A row opened under its row with controls of its own (Countries' territorial names).)
    if (el.dataset.after != null) return r.afterChange ? said(r.afterChange(el)) : undefined;
    const c = shownCols(t).find(x => x.key === el.dataset.c);
    if (el.dataset.sq != null) {
      // (A squadron's aircraft: a whole number above 0, as AirWings.Valid reads the count; anything else refused, the chip as it was.)
      const raw = String(el.value).trim(), n = Number(raw), sq = r.squadrons;
      if (!sq || !sq[+el.dataset.sq]) return;
      if (raw === '' || !Number.isInteger(n) || n <= 0 || n > MOST_COUNT) return said('A squadron\'s aircraft are a whole number above 0.');
      if (n === sq[+el.dataset.sq].count) return;
      return said(r.set(c.key, squadronLine(sq.map((s, k) => k === +el.dataset.sq ? { n: s.n, count: n } : s))));
    }
    if ('addchip' in el.dataset) {
      const v = c.type === 'unitchips' ? valueOf(el, Object.assign({}, c, { type: 'unit', kind: c.kind || 'ship' }), r) : el.value;
      if (!v || (v && v.refused)) return;
      const list = r.cells[c.key] || [];
      if (list.includes(v)) return;
      return said(r.set(c.key, list.concat([v])));
    }
    const v = valueOf(el, c, r);
    if (v && v.refused) return said(v.refused);
    if (same(v, r.cells[c.key])) return;
    said(r.set(c.key, v));
  } finally {
    if (isOpen) refresh(false);
    el._committed = false;
  }
}

function draftChanged(t, el) {
  const c = t.keys.find(x => x.key === el.dataset.c), v = valueOf(el, c, { cells: draft.values });
  if (v && v.refused) return said(v.refused);
  draft.values[c.key] = v;
  if (t.keys.some(k => draft.values[k.key] == null || draft.values[k.key] === '')) return;
  const answer = t.create(draft.values);
  if (answer) return said(answer);
  draft = null;
}

function clicked(e) {
  const t = current(), th = e.target.closest('th[data-k]'), x = e.target.closest('[data-x]'), back = e.target.closest('[data-back]');
  const chip = e.target.closest('[data-chipx]'), undraft = e.target.closest('[data-undraft]');
  if (th) { sort = sort && sort.key === th.dataset.k ? { key: sort.key, dir: -sort.dir } : { key: th.dataset.k, dir: 1 }; return drawGrid(false); }
  if (undraft) { draft = null; return drawGrid(false); }
  const all = rowsNow();
  // ((P2d part 1) The open group's ×s, + SLOT and coastal tick; a row opened under itself by its ▸ or a click on the row away from its controls.)
  const gx = e.target.closest('[data-grpx],[data-grpadd],[data-grptick]');
  if (gx) { const r = all[+gx.dataset.r]; if (r && r.group) said(groupClicked(r, gx)); return refresh(false); }
  // ((P2d part 2) A × in a row opened under its row (Countries' territorial names).)
  const ax = e.target.closest('i[data-after],button[data-after]');
  if (ax) { const r = all[+ax.dataset.r]; if (r && r.afterClick) said(r.afterClick(ax)); return refresh(false); }
  // ((P2d part 3) "⌖ on the globe": the row's places shown on the globe to drag, the window aside.)
  const gb = e.target.closest('[data-globe]');
  if (gb) { const r = all[+gb.dataset.globe]; if (r && r.globe) r.globe(); refresh(false); return S.redraw(); }
  const ro = e.target.closest('[data-rowopen]'), tr = e.target.closest('#tbGrid tbody tr[data-row]');
  const rowAt = ro ? all[+ro.dataset.rowopen] : tr && !e.target.closest('input,select,textarea,button,.chip,.sq,.check') ? all.find(r => String(r.id) === tr.dataset.row) : null;
  if (rowAt && rowAt.toggle) { rowAt.toggle(); return refresh(false); }
  // ((P2c part 2) Career starts: a start's first order opened under it (or closed); its place taken back to the start's own; picked on the
  // globe with the next click; its title and briefing in the Texts window.)
  const oo = e.target.closest('[data-orderopen]'), ox = e.target.closest('[data-orderx]'), op = e.target.closest('[data-orderpick]'), ot = e.target.closest('[data-ordertexts]');
  if (oo) { const r = all[+oo.dataset.orderopen]; if (r && r.start) openOrder(r.start.id === orderOpen ? null : r.start.id, true); return; }
  if (ox) { const r = all[+ox.dataset.orderx]; if (r) said(r.setOrder('place')); return refresh(false); }
  if (op) {
    S.orderPick = !S.orderPick;
    S.say(S.orderPick ? 'Click the globe for the order\'s place. Esc to stop.' : '');
    return refresh(false);
  }
  if (ot) { const r = all[+ot.dataset.ordertexts]; if (r && r.start) { S.textsAt = 'order:' + (r.start.id || +ot.dataset.ordertexts); S.setTool('texts'); } return; }
  if (x) { const r = all[+x.dataset.x]; if (r && r.drop) said(r.drop()); return refresh(false); }
  if (back) { const r = all[+back.dataset.back]; if (r && r.back) said(r.back()); return refresh(false); }
  if (chip) {
    const r = all[+chip.dataset.r];
    if (r && r.set) said(r.set(chip.dataset.c, (r.cells[chip.dataset.c] || []).filter(v => v !== chip.dataset.chipx)));
    return refresh(false);
  }
  // (A carrier's squadron taken off, or the next one added: the line written again, one step. The last one off writes "", the aircraft
  // taken off the carrier.)
  const sqx = e.target.closest('[data-sqx]'), sqadd = e.target.closest('[data-sqadd]');
  if (sqx || sqadd) {
    const el = sqx || sqadd, r = all[+el.dataset.r];
    if (!r || !r.set || !r.squadrons || sqadd && !r.nextSquadron()) return;
    const next = sqx ? r.squadrons.filter((s, k) => k !== +sqx.dataset.sqx) : r.squadrons.concat([r.nextSquadron()]);
    said(r.set(el.dataset.c, squadronLine(next)));
    return refresh(false);
  }
}

function addRow() {
  const t = current();
  if (t.keys) {
    // (A keyed table: the new row waits at the top for what it is keyed by.)
    draft = { table: t.id, values: {} };
    sort = null;
    drawGrid(false);
    $('tbGrid').scrollTop = 0;
    $('tbGrid').scrollLeft = 0;
    const first = $('tbGrid').querySelector('tr.draft input, tr.draft select');
    if (first) first.focus();
    return;
  }
  said(t.add());
  sort = null;
  refresh(false);
  const grid = $('tbGrid');
  grid.scrollTop = grid.scrollHeight;
  const last = grid.querySelector('tbody tr:last-child input, tbody tr:last-child select');
  if (last) last.focus();
}

function wire() {
  $('tbClose').onclick = () => S.setTool(null);
  // (Beside the globe the list folds away below 1500 px: TABLES ▾ lays it over the table, a choice in it folds it again.
  // ((P2c part 3) A click on the button while the list is open closes it.)
  $('tbFold').onclick = () => { const t = $('tables'); if (t.classList.contains('listed')) t.classList.remove('listed'); else t.classList.add('listed'); };
  // (A press on the table beside it folds it too.)
  $('tbMid').addEventListener('mousedown', e => { if (!e.target.closest('#tbFold')) $('tables').classList.remove('listed'); });
  $('tbList').onclick = e => {
    $('tables').classList.remove('listed');
    if (e.target.closest('[data-texts]')) return S.setTool('texts');
    const r = e.target.closest('.row[data-t]');
    if (r && r.dataset.t !== at) show(r.dataset.t);
  };
  $('tbTabs').onclick = e => { const b = e.target.closest('[data-side]'); if (b) { sideTab = +b.dataset.side; draft = null; refresh(false); } };
  $('tbOnly').onclick = () => { only = !only; drawHead(); drawGrid(false); };
  $('tbPick').onchange = () => { const p = current().titlePick; if (p) { p.set($('tbPick').value); draft = null; sort = null; refresh(false); $('tbGrid').scrollTop = 0; } };
  $('tbFind').oninput = () => { find = $('tbFind').value.trim().toLowerCase(); drawGrid(false); };
  $('tbGrid').addEventListener('change', e => { if (e.target.matches('input,select,textarea')) changed(e.target); });
  $('tbBlock').addEventListener('change', e => { if (e.target.matches('input,select')) changed(e.target); });
  $('tbGrid').addEventListener('click', clicked);
  $('tbAdd').onclick = addRow;
  $('tables').addEventListener('keydown', e => {
    const k = e.key.toLowerCase();
    // (Enter in a start's two-line name box commits it, as in any other text cell: no line break.)
    if (e.key === 'Enter' && e.target.matches && e.target.matches('td.wrapname textarea')) { e.preventDefault(); e.target.blur(); return; }
    if (e.key === 'Escape') {
      e.stopPropagation();
      if (S.orderPick) { S.orderPick = false; S.say(''); refresh(false); } else if (draft) { draft = null; drawGrid(false); } else S.setTool(null);
    } else if (e.ctrlKey && (k === 'z' || k === 'y')) {
      // (The page's undo, in a field too: the browser's own would keep a history apart from the campaign's.)
      e.preventDefault(); e.stopPropagation();
      const redo = k === 'y' || e.shiftKey;
      if (redo ? model.redo() : model.undo()) S.say(`${redo ? 'Done again' : 'Undone'}: ${redo ? model.undoLabel() : model.redoLabel()}`);
    }
  });
}

// (After any change of the campaign, an undo, the agent's: the window shows what the campaign holds now. A load starts it afresh.)
model.on(({ kind }) => {
  if (!isOpen) return;
  if (kind === 'load') { draft = null; sideTab = 0; orderOpen = null; groupOpen = null; pendingNation = null; countryOpen = null; cityPick = false; globeAt = null; shopAt = null; return refresh(true); }
  if (kind === 'change' || kind === 'rollback') refresh(false);
});

// ---- Open and close (app.js: the rail's "Tables" tool, and Setup's OPEN THE TABLES) ----
let wired = false;
export const tablesWindow = {
  get isOpen() { return isOpen; },
  open(id) {
    if (!wired) { wire(); wired = true; }
    askWill();
    if (id && tableOf(id)) { at = id; draft = null; }
    if (isOpen) { if (id) show(id); return; }
    isOpen = true;
    $('tables').classList.add('open');
    $('tablesDim').classList.add('open');
    show(at);
  },
  close() {
    if (!isOpen) return;
    isOpen = false;
    draft = null;
    S.orderPick = false;
    cityPick = false;
    globeAt = null;
    $('tables').classList.remove('picking');
    if (S.forgetLayout) S.forgetLayout();
    $('tables').classList.remove('open', 'docked', 'listed');
    $('tablesDim').classList.remove('open');
    S.redraw();
    if ($('tables').contains(document.activeElement)) document.activeElement.blur();
  },
  // (For the tests and the bridge: the tables, one table's rows as the window has them, and the one shown.)
  tables: () => TABLES.map(t => ({ id: t.id, part: t.part, group: t.group, name: t.name })),
  rows: id => { const t = tableOf(id); return !t || (t.available && !t.available()) ? [] : t.rows(); },
  show: id => show(id),
  side: k => { sideTab = k; if (isOpen) refresh(false); },
  current: () => at,
  warWill: () => will,
  // ((P2c part 2) Career starts beside the globe: whether they are shown, the start whose order is open, opening one, the order's place picked.)
  startsShown: () => isOpen && at === 'careerStarts',
  openStart: () => (isOpen && at === 'careerStarts' ? openStartOf() : null),
  openOrder: (id, flyTo) => openOrder(id, flyTo),
  // ((P2c part 2) Drawn again when the host's sea lanes come: a raid's ports and warnings read them.)
  lanesCame() { if (isOpen && at === 'careerStarts') refresh(false); },
  // ((P2d part 2) Drawn again when the land map comes: Countries' Supply from and Key cities' Station read its cells.)
  landCame() { if (isOpen && (at === 'countries' || at === 'keyCities')) refresh(false); },
  // ((P2d part 2) Key cities' + ADD A CITY: whether the next click on the globe places a city, that click, and Esc.)
  cityPicking: () => isOpen && cityPick && at === 'keyCities',
  pickCity(g) {
    placeCity(g);
    if (isOpen) refresh(false);
    // (The new city's name in the window, ready to be typed over.)
    const rows = $('tbGrid').querySelectorAll('tbody tr[data-row] td.txt input');
    const last = rows[rows.length - 1];
    if (last && keyCities().length && last.value === keyCities()[keyCities().length - 1].name) { $('tbGrid').scrollTop = $('tbGrid').scrollHeight; last.focus(); last.select(); }
  },
  stopCityPick() { cityPick = false; S.say(''); if (isOpen) refresh(false); },
  // ((P2d part 3) "⌖ on the globe": whether a row's places are on the globe, those places (draw.js), a click adding one, one dragged or
  // taken out, and Esc bringing the window back.)
  globeEdit: () => globeLive(),
  globePoints: () => globePointsNow(),
  globeClick(g) { globeAdd(g); },
  moveGlobePoint(i, lat, lon) { globeMove(i, lat, lon); },
  removeGlobePoint(i) { globeRemove(i); },
  stopGlobe() { globeAt = null; S.say(''); if (isOpen) refresh(false); S.redraw(); },
  pickOrderPlace(g) {
    const s = openStartOf();
    S.orderPick = false;
    S.say('');
    if (s) moveOrder(s.id, g.lat, g.lon);
    if (isOpen) refresh(false);
  },
};
