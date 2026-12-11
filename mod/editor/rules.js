// What the game refuses, the page refuses: each rule returns its message when a change may not stand, else null. Carried over from
// the flat editor (tools/CampaignEditor/editor.js) with its words; the game's own loader (CampaignDefinition.Validate, asked through
// the host's Check) stays the last word, and these only stop a change before it is made.

import { model } from './model.js';
import { vocab } from './vocab.js';

export const OUTSIDE = 'That is outside the campaign\'s map.';
export const NEXT_PACKAGE = 'Comes with the next package';

let units = [], unitsById = new Map();
export function setUnits(list) {
  units = list || [];
  unitsById = new Map(units.map(u => [u.id, u]));
}
export const allUnits = () => units;
export const unitInfo = id => unitsById.get(id);

// ---- Names and numbers ----
export const noName = v => String(v).trim() ? null : 'It needs a name.';
export const badName = v => noName(v) || (/[;#[\]]|\/\//.test(v) ? 'A base\'s name can\'t have ; # // [ or ].' : null);
export const wholeNumber = v => Number.isInteger(+v) && +v >= 0 && String(v).trim() !== '' ? null : 'That is a whole number, 0 or more.';
export const round = v => Math.round(v * 100) / 100;
export const unique = (base, taken) => { let id = base, n = 1; while (taken(id)) id = `${base}_${++n}`; return id; };
export const uniqueName = (base, taken) => { let name = base, n = 1; while (taken(name)) name = `${base} ${++n}`; return name; };
export const slug = t => t.toLowerCase().normalize('NFD').replace(/[^a-z0-9]+/g, '_').replace(/^_|_$/g, '');

export function insideBounds(lat, lon) {
  const b = model.C.bounds, x = model.cont(lon);
  return lat >= b.latMin && lat <= b.latMax && x >= b.lonMin && x <= b.lonMax;
}

// ---- References ----
// What else in the campaign names a base or a force, which the game would refuse to load without it: `base` of a fleet, `port` of an
// airfield, `force` of a patrol, a yard, a land region's ports. Names and ids of other things that happen to read the same don't count.
const NOT_REFERENCES = new Set(['id', 'name', 'text', 'description', 'theatre', 'country', 'nation', 'links', 'a', 'b', 'hq', 'command', 'texts', 'labels', 'hullNames']);

export function usedBy(value, self) {
  const C = model.C, out = new Set();
  const walk = (v, where) => {
    if (typeof v === 'string') { if (v === value || (v.includes(',') && v.split(',').map(s => s.trim()).includes(value))) out.add(where); }
    else if (Array.isArray(v)) { for (const x of v) walk(x, where); }
    else if (v && typeof v === 'object' && v !== self) { for (const [k, x] of Object.entries(v)) if (!NOT_REFERENCES.has(k)) walk(x, where); }
  };
  for (const [k, v] of Object.entries(C)) {
    if (NOT_REFERENCES.has(k)) continue;
    if (Array.isArray(v)) { for (const x of v) if (x !== self) walk(x, x && (x.name || x.force || x.landing) ? `${k}: ${x.name || x.force || x.landing}` : k); }
    else walk(v, k);
  }
  return [...out].sort();
}

// ((Campaign editor 1.1, P1, review) A use said in plain words where its key would be a code word.)
const spoken = u => u === 'removedBases' ? 'the bases taken out of this campaign (saved games send their own there)'
  // ((P2c) The keys the new controls write, in their words.)
  : u === 'outposts' ? 'the outposts (Bases: Outpost of its side)' : u === 'ai' ? 'the enemy AI\'s crossings (Setup)' : u.startsWith('warPlan: ') ? `the war plan entry ${u.slice(9)}`
  : u === 'warPlan' ? 'the war plan' : u;
const some = uses => `${uses.slice(0, 5).map(spoken).join('; ')}${uses.length > 5 ? ` and ${uses.length - 5} more` : ''}`;

// Why an item can't go, or null. (The game refuses a campaign with a name left pointing at nothing.)
// (A force's patrol route is its own: it goes with the force, renamed or deleted with it, so it never holds a force back.)
const patrolUse = u => /^patrols(: |$)/.test(u);

export function whyNotRemoved(kind, item) {
  const uses = kind === 'base' ? usedBy(item.id, item) : kind === 'force' ? usedBy(item.name, item).filter(u => !patrolUse(u)) : [];
  if (uses.length) return `${item.name} is still named by ${some(uses)}.`;
  const ship = kind === 'force' ? (item.units || []).map(spokenIn).find(Boolean) : null;
  if (ship) return `${ship} is named by the campaign's air wings or stand-ins: keep her.`;
  if (kind === 'base' && (model.C.forces || []).some(f => f.base === item.id)) return `${item.name} has forces based there: move them first.`;
  return null;
}

// ---- Bases ----
// The weight the game gives a base that names none (BaseDefinition.Weight).
export const weightOf = b => b.weight || (b.depot ? 'key' : b.kind === 'NavalBase' ? 'major' : 'minor');
export const kindName = kind => kind === 'AirBase' ? 'Airfield' : kind === 'NavalBase' ? 'Naval base' : 'Port';

// A port and the airfields that name it change side together.
export function baseGroup(b) {
  const C = model.C, port = (b.port && C.bases.find(x => x.id === b.port)) || b;
  return [port, ...C.bases.filter(x => x.port === port.id)];
}

// (What the game master may try names its targets and ports whoever holds them: the game reads them as it goes, "once": "his"
// entries living only while the other side holds the place; EnemyLandingPlaces.Ports leaves whose a port is to the data. So they don't
// hold a base to its side.)
const enemyPlan = u => /^enemy(Landings|Distractions)(: |$)/.test(u);

// ((Campaign editor 1.1, P1, review) Nor does a "removedBases" entry: a base its side no longer holds sends the taken-out base's own to
// the side's nearest of its kind instead (SaveMigration.Replacement), and the loader asks only that the base be there.)
export function sideHeld(b) {
  const group = baseGroup(b), own = new Set(group.map(x => `bases: ${x.name}`));
  // ((P2c review) Nor the outposts: the side change takes the base out of its old side's, panels/bases.js setSide.)
  const uses = [...new Set(group.flatMap(x => usedBy(x.id, x)))].filter(u => u !== 'landWar' && u !== 'removedBases' && u !== 'outposts' && !own.has(u) && !enemyPlan(u)).concat(group.filter(x => x.topsUp && x.topsUp.length).map(x => `the top-ups of ${x.name}`));
  return uses.length ? `${b.name} is named by ${some(uses)}: move those first.` : null;
}

export function depotInUse(b) {
  const C = model.C;
  // ("convoys" and "escorts" are not among them: the game no longer reads them, and "No longer a depot" takes them away with it.)
  const own = ['airlifts', 'production'].filter(k => b[k]).concat(b.topsUp && b.topsUp.length ? ['topsUp'] : []);
  const others = [...(C.fleets || []).filter(f => f.depot === b.id).map(f => f.name), ...C.bases.filter(x => x.supplyFrom === b.id || (x.topsUp && x.topsUp.includes(b.id))).map(x => x.name), ...usedBy(b.id, b).filter(u => /^(aircraftYards|yards)/.test(u))];
  const all = [...own, ...others];
  return all.length ? `${b.name} stays a depot: ${some(all).replace(/; /g, ', ')} need it.` : null;
}

export function baseIdRefused(o, v) {
  if (!/^[A-Za-z0-9_-]+$/.test(v)) return 'An id has letters, digits, _ and - only.';
  if (model.C.bases.some(b => b !== o && b.id === v)) return `The id ${v} is taken.`;
  // ((Campaign editor 1.1, P1) CampaignDefinition.Validate: a "removedBases" base is "no longer in bases".)
  if (removedBase(v)) return `${v} was a base taken out of this campaign, and saved games still know it by that id: choose another.`;
  // ((P1) Named in the spoken words: a "removedBases" entry that sends a taken-out base's own here names it too, not only forces.)
  const uses = usedBy(o.id, o);
  return uses.length ? `${o.name} is named by ${some(uses)}: keep its id.` : null;
}

// ---- What left the campaign, for saved games (1.0.1's "removedBases" and "removedUnits", State/SaveMigration) ----
export const removedBase = id => Object.prototype.hasOwnProperty.call(model.C.removedBases || {}, id);
// Where a deleted base's own may go, the likeliest first: a base of its kind (an airfield's to an airfield, a port's to a port or naval
// base), its side's nearest first, then the other side's.
// ((Campaign editor 1.1, P1, review) Only its kind: SaveMigration puts the squadrons at the base named (or the airfield beside it) and the
// groups in port there, so a port named for an airfield would hold squadrons, an airfield named for a port groups in port.)
export function removedToChoices(b) {
  const field = b.kind === 'AirBase', cos = Math.cos(b.lat * Math.PI / 180);
  const far = x => (x.lat - b.lat) ** 2 + ((model.cont(x.lon) - model.cont(b.lon)) * cos) ** 2;
  const rank = x => x.side === b.side ? 0 : 1;
  return (model.C.bases || []).filter(x => x !== b && (x.kind === 'AirBase') === field).sort((x, y) => rank(x) - rank(y) || far(x) - far(y));
}
// A ship class no force starts with any more (but `row` of `force`, about to go; row -1: the whole force) and nothing sells: saved games
// still hold its ships.
// (SaveMigration takes off the map only the ships of a class in "removedUnits", whenever a save loads; a squadron's aircraft it leaves.)
// (A class first added on this page since it opened was never in a saved game: no question for it.)
let shipsAtLoad = new Set();
model.on(e => {
  if (e.kind === 'load') shipsAtLoad = new Set((model.C.forces || []).filter(f => f && f.type === 'Surface').flatMap(f => (f.units || []).map(u => parseUnit(u).id)));
});
export function classLeaving(id, force, row) {
  const C = model.C;
  if (!shipsAtLoad.has(id) || (C.removedUnits || []).includes(id) || !force || force.type !== 'Surface') return false;
  const named = (C.forces || []).some(f => (f.units || []).some((u, i) => !(f === force && (row < 0 || i === row)) && parseUnit(u).id === id));
  const sold = (C.catalogue || []).some(e => e && (e.unit === id || (e.poolAlso || []).includes(id)));
  return !named && !sold && !madeInPlay(id);
}
// ((Campaign editor 1.1, P1, review) A class the game still makes ships of in play, from the campaign's other lists: the convoys' merchants
// and escorts (Sim/Supply), the AI's group templates (AI/Cast), the yards' class choices, the traffic's merchants and fishing boats, the
// spy ships and the lesson's enemy pair (Lessons). "removedUnits" would take those off the map at every load of a saved game too.)
function madeInPlay(id) {
  const C = model.C, values = o => Object.values(o || {}), is = u => typeof u === 'string' && parseUnit(u).id === id;
  const convoys = C.convoys || {}, traffic = C.traffic || {};
  return values(convoys.merchants).some(l => (l || []).some(is)) || values(convoys.escorts).some(is)
    || (C.groupTemplates || []).some(t => t && (t.slots || []).some(s => s && s.classes && Object.prototype.hasOwnProperty.call(s.classes, id)))
    || Object.prototype.hasOwnProperty.call(C.yardChoices || {}, id)
    || (traffic.merchants || []).some(is) || values(traffic.fishing).some(l => (l || []).some(is))
    || ((C.spyShips || {}).units || []).some(is) || (((C.lessons || {}).contact || {}).units || []).some(is);
}
// (SaveMigration takes the ships of a "removedUnits" class off the map at every load of a saved game: a force can't start with one.)
export const removedUnitRefused = (force, id) => force && force.type === 'Surface' && (model.C.removedUnits || []).includes(id)
  ? `${(unitInfo(id) || {}).name || id} was taken out of this campaign: the game takes its ships off the map whenever a saved game loads.` : null;

// (A new base's kind, while nothing names it yet: what its forces and its fleet expect of it would change.)
export function kindRefused(o) {
  const uses = usedBy(o.id, o).filter(u => u !== 'landWar');
  return uses.length ? `${o.name} is named by ${some(uses)}: move those first.` : null;
}

// An airfield's port: a port or naval base of its side; a colocated field keeps one.
export function portRefused(o, portId) {
  if (!portId) return o.colocated ? `${o.name} shares its port's place ("colocated"): it keeps a port.` : null;
  const port = model.base(portId);
  return port && port.kind !== 'AirBase' && port.side === o.side ? null : 'An airfield\'s port is a port or naval base of its side.';
}

export function supplyFromRefused(o, id) {
  if (!id) return null;
  const from = model.base(id);
  return from && from.depot && from !== o ? null : 'A base is supplied from a depot.';
}

// ---- Forces ----
export const fitsBase = (f, b) => f.type === 'Ground' || (f.type === 'Air') === (b.kind === 'AirBase');
export const landsNow = f => (model.C.invasions || []).some(i => i.landing === f.name);

// A force's "units" entry: `usn_ff_knox_72 x2 named Knox DE-1052; Elmer Montgomery DE-1082`.
export function parseUnit(text) {
  const m = /^(\S+)(?: x(\d+))?(?: named (.*))?$/.exec(String(text).trim());
  return m ? { id: m[1], count: +(m[2] || 1), names: m[3] || '' } : { id: text, count: 1, names: '' };
}
export const unitText = u => u.id + (u.count > 1 ? ` x${u.count}` : '') + (u.names ? ` named ${u.names}` : '');
export const shipsOf = text => parseUnit(text).names.split(';').map(n => n.trim()).filter(Boolean);
export const inService = u => { const y = model.startYear(); return (!u.from || u.from <= y) && (!u.to || u.to >= y); };
export function unitWarning(id) {
  const info = unitInfo(id);
  if (!info) return units.length ? 'Not in the game\'s list' : '';
  return inService(info) ? '' : `Not in service in ${model.startYear()}`;
}

// (startingWingStrength and standIns name ships as "<class> named <ship>".)
// ((Campaign editor 1.1, P1) And "airWings", whose "<class> named <ship>" keys the loader never checks (a renamed ship would lose her wing
// with no word). Each read as the game reads it: AirWings.KeyOf's class and ship, the ship's name trimmed and in any case (HullNames.Equal,
// AirWings.Named by class). `unit`: the ship's class, when known.)
const namedKeys = () => [...Object.keys(model.C.startingWingStrength || {}), ...(model.C.standIns || []), ...Object.keys(model.C.airWings || {})];
export function shipSpoken(ship, unit) {
  const want = String(ship).trim().toLowerCase();
  return namedKeys().some(k => {
    const at = typeof k === 'string' ? k.indexOf(' named ') : -1;
    return at >= 0 && k.slice(at + 7).trim().toLowerCase() === want && (typeof unit !== 'string' || k.slice(0, at).trim() === unit);
  });
}
// The named ships of a force's row the campaign's air wings, starting wings or stand-ins name.
const spokenIn = text => { const u = parseUnit(text); return shipsOf(text).find(n => shipSpoken(n, u.id)); };

// A ship named twice would share one hull: within a side and class, whatever the case.
export function shipTwice(force, unit, list, row) {
  const low = list.map(n => n.toLowerCase()), again = list.find((n, i) => low.indexOf(n.toLowerCase()) !== i);
  if (again) return again;
  const others = (model.C.forces || []).filter(f => f.side === force.side && f.type === 'Surface')
    .flatMap(f => (f.units || []).filter((t, j) => !(f === force && j === row)).filter(t => parseUnit(t).id === unit).flatMap(shipsOf));
  return list.find(n => others.some(o => o.toLowerCase() === n.toLowerCase())) || null;
}

export function forceNameRefused(o, name) {
  const no = noName(name);
  if (no) return no;
  if (name === o.name) return null;
  if ((model.C.forces || []).some(f => f !== o && f.name === name)) return `Another force is called ${name}.`;
  const uses = usedBy(o.name, o).filter(u => !patrolUse(u));
  return uses.length ? `${o.name} is still named by ${uses.slice(0, 5).join('; ')}: keep its name.` : null;
}

export function countRefused(named, v) {
  return v < named ? `${named} of them are named: take names off first.` : null;
}

export function namesRefused(force, row, list) {
  const u = parseUnit(force.units[row]), named = shipsOf(force.units[row]);
  const kept = named.find(n => !list.includes(n) && shipSpoken(n, u.id));
  if (kept) return `${kept} is named by the campaign's air wings or stand-ins: keep her.`;
  const twice = shipTwice(force, u.id, list, row);
  return twice ? `${twice} is already named: two ships of a class and side can't share a name.` : null;
}

export function unitRemoveRefused(force, row) {
  const kept = spokenIn(force.units[row]);
  return kept ? `${kept} is named by the campaign's air wings or stand-ins: keep her.` : null;
}

// Where a force may be dropped: on a base it can use (base), else on the open sea (isLand tells the ground).
export function dropRefused(f, base, lat, lon, isLand) {
  if (base) {
    if (landsNow(f)) return `${f.name} is landing in an invasion: it starts at sea.`;
    if (base.side !== f.side) return `${f.name} can't dock at the other side's ${base.name}.`;
    if (!fitsBase(f, base)) return `${f.name} can't base at ${base.name}: ${f.type === 'Air' ? 'squadrons use airfields' : 'ships use ports'}.`;
    return null;
  }
  if (f.type === 'Air') return `${f.name} is a squadron: drop it on a base.`;
  if (f.type === 'Ground') return `${f.name} is a ground force: drop it on a base.`;
  if (!insideBounds(lat, lon)) return OUTSIDE;
  if (isLand(lat, lon)) return `${f.name} can't sit on land: drop it at sea or on a base.`;
  return null;
}

// ((Campaign editor 1.1, P1) A force given to the other side, as CampaignDefinition.Validate takes it: based at a base of its side that
// fits it ("is based at ..., which belongs to"), its own flag one of its side's nations, no ship named twice in a side and class; an
// invasion's landing group, escort and troops are its landing's side, so a force one names stays. Its new base: the nearest of the side's
// that fits it. Returns { refused } or { base, nation } (nation undefined: its flag goes).)
export function forceSide(f, side) {
  const C = model.C, s = model.sideOf(side);
  if (!s) return { refused: 'Choose a side.' };
  const uses = usedBy(f.name, f).filter(u => !patrolUse(u));
  if (uses.length) return { refused: `${f.name} is named by ${some(uses)}: it stays ${model.sideName(f.side)}'s.` };
  const home = model.base(f.base), from = f.at || (home ? [home.lat, home.lon] : null), cos = from ? Math.cos(from[0] * Math.PI / 180) : 1;
  const far = b => from ? (b.lat - from[0]) ** 2 + ((model.cont(b.lon) - model.cont(from[1])) * cos) ** 2 : 0;
  const base = (C.bases || []).filter(b => b.side === side && fitsBase(f, b)).sort((a, b) => far(a) - far(b))[0];
  if (!base) return { refused: `${s.name} has no ${f.type === 'Air' ? 'airfield' : 'port or naval base'} for ${f.name}.` };
  if (f.type === 'Surface')
    for (const text of f.units || []) {
      const u = parseUnit(text), mine = shipsOf(text).map(n => n.toLowerCase());
      const theirs = (C.forces || []).filter(o => o !== f && o.side === side && o.type === 'Surface').flatMap(o => (o.units || []).filter(t => parseUnit(t).id === u.id).flatMap(shipsOf));
      const twice = theirs.find(n => mine.includes(n.toLowerCase()));
      if (twice) return { refused: `${s.name} has a ${twice} of that class already: two ships of a class and side can't share a name.` };
    }
  return { base: base.id, nation: f.nation && (s.nations || []).includes(f.nation) ? f.nation : undefined };
}
// (Validate: "cargo" only "full", for a surface force with replenishment ships, "replenishment".)
export const replenishes = f => !!f && f.type === 'Surface' && (f.units || []).some(t => Object.prototype.hasOwnProperty.call(model.C.replenishment || {}, parseUnit(t).id));
// (StateFactory raises a ground force's battalions from "ground" "units" by id, whatever side the template says; Validate: "names a unit
// not in ground.units".)
export const groundTemplates = () => ((model.C.ground || {}).units || []).filter(t => t && t.id);

export function putInPortRefused(f) {
  return landsNow(f) ? `${f.name} is landing in an invasion: it starts at sea.` : null;
}

// ---- Land units and corps ----
export const NOT_IN_WAR = 'not the sea or neutral ground';
export const strengthRefused = v => +v > 0 && +v <= 100 ? null : 'Strength is above 0, at most 100.';
export const unitNameRefused = (o, v) => noName(v) || (model.index().divisions.some(d => d !== o && d.name === v.trim()) ? `Another unit is called ${v.trim()}.` : null);

// A land unit's type and nation stay a pair the campaign has a template for (the game refuses a division with none). Its nation is one
// of its side's that has templates, else the game nation of the country it stands in (landWar "countries", the game's NationOf): the
// loader asks a land unit for a template only, never for a nation of its side's.
export function fitTemplate(d, country) {
  const all = model.C.divisionTemplates || [], has = n => !!n && all.some(t => t.nation === n);
  const own = country && (((model.C.landWar || {}).countries || {})[country] || {}).nation;
  if (!has(d.nation)) d.nation = ((model.sideOf(d.side) || {}).nations || []).find(has) || (has(own) ? own : d.nation);
  if (!all.some(t => t.nation === d.nation && t.type === d.type)) d.type = (all.find(t => t.nation === d.nation) || {}).type || d.type;
}

// A land unit fitTemplate could give no template: the game refuses it (CampaignDefinition.Validate, "needs a template for its nation and
// type"), so the page says why and what gives it one (a nation added to a side with land brings its starting templates).
export function templateMissing(d, side, country) {
  if ((model.C.divisionTemplates || []).some(t => t.nation === d.nation && t.type === d.type)) return null;
  return `No land unit template for ${side.name}'s nations${country ? ` nor for ${country}` : ''}, and the game refuses a land unit without one. `
    + `Add a nation to ${side.name} in Campaign setup: it brings starting templates.`;
}

export function corpsRemoveRefused(c) {
  const n = model.index().divisions.filter(d => d.corps === c.id).length;
  return n ? `${c.name} still has ${n} unit${n === 1 ? '' : 's'}: move them to another corps first.` : null;
}

// ---- Key cities ----
// A key city a "capital" war end names stays, and keeps its name (CampaignDefinition.Validate: the end's "city" is a key city).
export function cityRemoveRefused(city) {
  const end = (((model.C.landWar || {}).ends) || []).find(e => e && e.rule === 'capital' && e.city === city.name);
  return end ? `${city.name} is the capital of the war end ${end.name}: keep it.` : null;
}
export const cityRenameRefused = (city, name) => name === city.name ? null : cityRemoveRefused(city);

// ---- Railways ----
export const nodeIdRefused = (o, v) => !/^[A-Za-z0-9_-]+$/.test(v) ? 'An id has letters, digits, _ and - only.'
  : ((model.C.landWar.rail || {}).nodes || []).some(n => n !== o && n.id === v) ? `The id ${v} is taken.` : null;
export function nodeRemoveRefused(n) {
  const c = (((model.C.landWar || {}).rail || {}).crossings || []).find(x => x.a === n.id || x.b === n.id);
  return c ? `${n.name} is an end of the crossing ${c.name}.` : null;
}

export function crossingRefused(a, b) {
  if (!a || !b) return 'A crossing joins two stations.';
  if (a === b) return 'A crossing joins two different stations.';
  // (ValidateRail: a link or crossing "joins two nodes already joined")
  const r = (model.C.landWar || {}).rail || {};
  const c = (r.crossings || []).find(x => (x.a === a.id && x.b === b.id) || (x.a === b.id && x.b === a.id));
  if (c) return `${a.name} and ${b.name} are already joined by ${c.name}.`;
  if ((r.links || []).some(l => l.includes(a.id) && l.includes(b.id))) return `${a.name} and ${b.name} are already joined by track.`;
  return null;
}
// ((P2a) A crossing's kinds: RailCrossingDefinition.Kinds, from the host.)
export const crossingKinds = () => vocab.crossingKinds || [];

// ---- Sea sectors, fleets and straits ----
export const MOST_SECTORS = 127;                                              // (SectorMap.MostSectors)
export const regionList = () => (model.regions && model.regions.regions) || [];
// A fleet's side: its own, else its fleet base's (CampaignDefinition.FleetSideOf).
export const fleetSide = f => f.side || ((model.base(f.base) || {}).side);
export const fleetsHolding = id => (model.C.fleets || []).filter(f => (f.regions || []).includes(id));

// The sectors with a place for their names: the game's fill's where it has one, else the middle of the first area.
export function sectorPlaces(baked) {
  const at = new Map((baked || []).map(s => [s.id, s]));
  return regionList().map(r => {
    const b = at.get(r.id), a = (r.areas || [])[0] || [];
    const mid = b ? [b.lat, b.lon] : a.length ? [a.reduce((s, p) => s + p[0], 0) / a.length, a.reduce((s, p) => s + p[1], 0) / a.length] : [null, null];
    return { id: r.id, name: r.name, lat: mid[0], lon: mid[1] };
  });
}

// A new sector's name, and the id it makes (letters, digits and _, once among the sectors: ValidateSectors' Id and "used twice").
export function sectorName(name) {
  const t = String(name || '').trim(), base = slug(t), id = base ? unique(base, i => regionList().some(r => r.id === i)) : '';
  if (!t) return { id, shown: '—', refused: 'It needs a name.' };
  if (!base) return { id, shown: '—', refused: 'The name needs a letter or a digit for its id.' };
  if (regionList().length >= MOST_SECTORS) return { id, shown: id, refused: `The game takes at most ${MOST_SECTORS} sectors.` };
  return { id, shown: id };
}
export function fleetName(name) {
  const t = String(name || '').trim(), base = slug(t), id = base ? unique(base, i => (model.C.fleets || []).some(f => f.id === i)) : '';
  if (!t) return { id, refused: 'It needs a name.' };
  if (!base) return { id, refused: 'The name needs a letter or a digit for its id.' };
  return { id };
}

// A point of an area or a strait taken away: an area keeps three, a strait two (the game's least).
export const pointRemoveRefused = (points, least) => points.length <= least ? `It keeps at least ${least} points.` : null;
// (Validate: a strait "needs at least two [lat, lon] points inside the campaign bounds")
export const straitPointRefused = (lat, lon) => insideBounds(lat, lon) ? null : 'A strait lies inside the campaign\'s map.';

export function fleetRemoveRefused(f) {
  const uses = usedBy(f.id, f).filter(u => u !== 'fleets');
  return uses.length ? `${f.name} is still named by ${some(uses)}.` : null;
}

// ---- Sea supply (Validate: only a depot has convoys, escorts, airlifts, production and top-ups, never below 0) ----
export const depotNumberRefused = (key, v) => key === 'production'
  ? (String(v).trim() !== '' && isFinite(+v) && +v >= 0 ? null : 'Production is a number, 0 or more.')
  : wholeNumber(v);
export function topsUpRefused(depot, other) {
  if (!other || !other.depot || other.side !== depot.side) return 'A depot tops up another depot of its side.';
  if (other === depot) return 'A depot can\'t top itself up.';
  if ((depot.topsUp || []).includes(other.id)) return `${depot.name} tops up ${other.name} already.`;
  return null;
}
// (LaneFlow.StartShareOf: the share of its lanes' need a side's merchants start with; 0 or left out: all of it. The game takes any
// share above 0 as given, more than 1 too, so only a number below 0 is refused.)
export const merchantPoolRefused = v => String(v).trim() !== '' && isFinite(+v) && +v >= 0 ? null : 'The merchant pool is a number, 0 or more; 0 means the default.';

// ---- Patrol routes (Validate: a patrol "for X, which is not a surface force"; one that "needs [lat, lon] points inside the campaign
// bounds"; Commander reads "hold") ----
export const patrolForceRefused = f => !f ? 'Choose a group of ships.' : f.type !== 'Surface' ? `${f.name} is not a group of ships: only ships patrol.` : null;
// (StateFactory.OpeningInvasions: a landing's escort joins its ships to the landing at the start and is gone, so Commander's
// AssignStandingPatrols never finds it, unless it is a side the AI plays and it holds a capital ship, which the page can't tell: a note,
// not a refusal.)
export function patrolForceNote(f) {
  const i = f && (model.C.invasions || []).find(x => x.escort === f.name);
  return i ? `${f.name} escorts the landing by ${i.landing}: its ships join that landing at the start, and the route is never sailed (unless the AI plays its side and it holds a capital ship, which then covers the landing as its own group).` : null;
}
export const patrolPointRefused = (lat, lon) => insideBounds(lat, lon) ? null : OUTSIDE;
export const routePointRemoveRefused = points => points.length <= 1 ? 'A route keeps at least one point.' : null;

// ---- Landings under way (Validate's "invasion by X" rules, in the same order) ----
// (self: the landing in the campaign that i is a draft of, left out of the others.)
export function landingRefused(i, self) {
  const C = model.C, find = n => (C.forces || []).find(f => f.name === n);
  const landing = find(i.landing), escort = i.escort == null ? null : find(i.escort), target = model.base(i.target);
  if (!landing || landing.type !== 'Surface') return 'The landing group is a group of ships.';
  if (!landing.at) return `${landing.name} is in port: a landing under way starts at sea (put it to sea in Naval and air forces).`;
  if (i.escort != null && (!escort || escort.type !== 'Surface' || escort.side !== landing.side)) return 'The escort is a group of ships of the landing\'s side.';
  // (StateFactory.OpeningInvasions works through the landings in order, joining an escort's ships to its landing and taking the escort
  // away: a group a second landing names, as its landing group or its escort, is gone by then, and that landing is skipped or sails
  // without it, with no word. Validate has no such rule, so the page keeps each group to one landing.)
  for (const name of [i.landing, i.escort].filter(n => n != null)) {
    const other = (C.invasions || []).find(o => o !== self && (o.landing === name || o.escort === name));
    if (other) return other.landing === name ? `${name} is the landing group of another landing already.` : `${name} escorts the landing by ${other.landing} already.`;
  }
  if (!target) return 'Choose the base it lands at.';
  if (target.side === landing.side) return `${target.name} belongs to ${model.sideName(landing.side)}: a landing goes for an enemy base.`;
  if ((i.troops || []).some(t => { const g = find(t); return !g || g.type !== 'Ground' || g.side !== landing.side; })) return 'Its troops are ground forces of its side.';
  if (!(+i.sailHours >= 0) || String(i.sailHours).trim() === '') return 'It lands in a number of hours, 0 or more.';
  return null;
}

// ---- Bases taken before the start (BaseDefinition.captured: held by the side that took it, with half a garrison and low stocks) ----
export function captureRefused(b, side) {
  if (!b) return 'Choose the base.';
  if (b.captured) return `${b.name} is taken at the start already.`;
  if (!model.sideOf(side)) return 'Choose the side that took it.';
  if (b.side === side) return `${b.name} belongs to ${model.sideName(side)} already: choose an enemy base.`;
  return sideHeld(b);
}

// ((P2c review) A base group going to another side is no outpost of the side it leaves: EnemyLandingPlaces.Check would leave the entry out
// with a load note (EnemyLandingPlaces.cs:63-66). Takes their ids out of every other side's "outposts" (the side's entry and an empty block
// with the last), a step of the caller's batch (Bases' side change, Opening's base taken before the start); returns whether any was.
export function dropOutposts(group, side, label) {
  const ids = group.map(x => x.id), all = model.C.outposts;
  if (!all || typeof all !== 'object' || !Object.entries(all).some(([s, l]) => s !== side && Array.isArray(l) && l.some(id => ids.includes(id)))) return false;
  const next = JSON.parse(JSON.stringify(all));
  for (const s of Object.keys(next)) {
    if (!Array.isArray(next[s]) || s === side) continue;
    next[s] = next[s].filter(id => !ids.includes(id));
    if (!next[s].length) delete next[s];
  }
  model.set(model.C, 'outposts', Object.keys(next).length ? next : undefined, label);
  return true;
}

// ---- What the enemy may try: the game master's lists, as EnemyLandingPlaces.Check reads them. An entry it can't use is left out of the
// campaign (never refused at load), so the page won't make one; what changes elsewhere may still leave one out: the host's Check says so.
const inPolygon = (poly, lat, lon) => {                       // (TerritoryDefinition.Contains: a box first, then ray casting)
  if (!poly || poly.length < 3) return false;
  let s = 90, n = -90, w = 1e9, e = -1e9;
  for (const p of poly) { s = Math.min(s, p[0]); n = Math.max(n, p[0]); w = Math.min(w, p[1]); e = Math.max(e, p[1]); }
  if (lat < s || lat > n || lon < w || lon > e) return false;
  let inside = false;
  for (let i = 0, j = poly.length - 1; i < poly.length; j = i++) {
    const yi = poly[i][0], xi = poly[i][1], yj = poly[j][0], xj = poly[j][1];
    if ((yi > lat) !== (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) inside = !inside;
  }
  return inside;
};
export const landRegions = () => ((model.C.landWar || {}).regions) || [];
export const regionContains = (r, lat, lon) => !!r && inPolygon(r.area, lat, lon);
// The side a landing of this side's goes against (Defender: the campaign's other side).
export const defenderOf = side => ((model.C.sides || []).find(s => s.id !== side) || {}).id;
const spared = side => { const o = (model.C.outposts || {})[side]; return !!side && Array.isArray(o) && o.length > 0; };
const homeOf = (side, lat, lon) => (((model.C.territories || {})[side]) || []).some(t => inPolygon(t.polygon, lat, model.cont(lon)));
const outpost = (side, b) => spared(side) && !!b && (model.C.outposts[side].includes(b.id) || (b.port != null && model.C.outposts[side].includes(b.port)));
// In the side's spared homeland: inside its territories and no outpost of it (EnemyLandingPlaces.Homeland).
export const inSparedHome = (side, b, lat, lon) => b ? spared(side) && homeOf(side, b.lat, b.lon) && !outpost(side, b) : spared(side) && homeOf(side, lat, lon);
const isYard = id => Object.values(model.C.yards || {}).some(list => String(list || '').split(',').map(y => y.trim()).includes(id));
// A minor place a small landing may take: a port that is no depot and no yard, or an airfield with no port (MinorPlace).
export const minorPlace = b => !!b && !b.depot && !isYard(b.id) && (b.kind === 'Port' || (b.kind === 'AirBase' && !b.port));
// ((P2a) A distraction's kinds: EnemyDistractionDefinition.Kinds, from the host.)
export const distractionKinds = () => vocab.distractionKinds || [];

function beachWhy(beach) {
  if (!String(beach.name || '').trim()) return 'The beach needs a name.';
  const r = landRegions().find(x => x.id === beach.region);
  if (!r) return 'Choose the land region the beach lies in.';
  if (beach.lat == null || beach.lon == null) return 'Click the beach on the globe.';
  if (!insideBounds(beach.lat, beach.lon) || !regionContains(r, beach.lat, model.cont(beach.lon))) return `The beach lies outside ${r.name}: click it inside the region.`;
  return null;
}
const exempt = (b, side) => (b.notObjectiveFor || []).includes(side);

// Why the game would leave this "enemyLandings" entry out, in plain words, or null (EnemyLandingPlaces.Refusal).
export function enemyLandingWhy(e) {
  const C = model.C;
  if (!model.sideOf(e.side)) return 'Choose the side that lands.';
  if (e.target == null && e.beach == null) return 'It needs a target base or a beach.';
  const target = e.target == null ? null : model.base(e.target);
  if (e.target != null && !target) return 'Its target is no base.';
  if (target && exempt(target, e.side)) return `${target.name} is no objective of ${model.sideName(e.side)}'s ("notObjectiveFor").`;
  if (e.beach) { const no = beachWhy(e.beach); if (no) return no; }
  const defender = defenderOf(e.side);
  if (!e.opening && (inSparedHome(defender, target) || (e.beach && inSparedHome(defender, null, e.beach.lat, e.beach.lon))))
    return `That is in ${model.sideName(defender)}'s homeland, which this campaign spares: no big landing there.`;
  if (e.opening && (!target || !(C.invasions || []).some(i => i.target === e.target && ((C.forces || []).find(f => f.name === i.landing) || {}).side === e.side)))
    return `An opening landing's retry needs a landing of ${model.sideName(e.side)}'s under way on its target.`;
  return null;
}

// The same for an "enemyDistractions" entry. (Its "homeland" must say whether the place lies in the other side's spared homeland: the
// page works that out and sets it.)
export function distractionWhy(e) {
  if (!model.sideOf(e.side)) return 'Choose the side that tries it.';
  if (!distractionKinds().includes(e.kind)) return 'Choose a kind.'; // ((P2a fix) The kinds are the host's list: the sentence names none.)
  const target = e.target == null ? null : model.base(e.target);
  if (e.target != null && !target) return 'Its target is no base.';
  if (target && exempt(target, e.side)) return `${target.name} is no objective of ${model.sideName(e.side)}'s ("notObjectiveFor").`;
  const defender = defenderOf(e.side);
  if (e.kind === 'landing') {
    if (!target === !e.beach) return 'A small landing goes for a target base or a beach: one of them.';
    if (target && !minorPlace(target)) return `${target.name} is no minor place: a small landing takes a port that is no depot or yard, or an airfield with no port.`;
    if (e.beach) { const no = beachWhy(e.beach); if (no) return no; }
    const home = target ? inSparedHome(defender, target) : inSparedHome(defender, null, e.beach.lat, e.beach.lon);
    if (home !== !!e.homeland) return home ? 'It lies in the other side\'s spared homeland: it must say so.' : 'It says it lies in the other side\'s spared homeland, and does not.';
    return null;
  }
  if (e.kind === 'feint')
    return !target || e.beach || e.point ? 'A feint turns back from a target base: it needs one, and nothing else.' : e.homeland ? '"Homeland" is for a small landing only.' : null;
  if (!e.point || e.point.length !== 2 || !insideBounds(e.point[0], e.point[1]) || target || e.beach) return 'A demonstration shows itself off a coast: click its place at sea, inside the campaign\'s map.';
  return e.homeland ? '"Homeland" is for a small landing only.' : null;
}

// The host's Check names the entries the game leaves out: "\"enemyLandings\" entry \"<name>\": <why>: left out." (and a starting port
// dropped: "... \"from\" \"<id>\" is no port: dropped."). By list and name: { 'enemyLandings:<name>': [why, ...] }.
export function droppedEntries(warnings) {
  const out = {};
  for (const w of warnings || []) {
    const m = /"(enemyLandings|enemyDistractions)" entry "(.*?)": (.*?): (?:left out|dropped)\.$/.exec(String(w.text || ''));
    if (m) (out[m[1] + ':' + m[2]] = out[m[1] + ':' + m[2]] || []).push(m[3]);
  }
  return out;
}
// The name the game knows an entry by in its notes (EnemyLandingPlaces.Name).
export const entryName = e => e.name != null ? e.name : e.target != null ? e.target : e.beach && e.beach.name != null ? e.beach.name : '?';

// ---- Setup: the campaign, its theatre and its sides ----
// (The campaign's name is a line of the game's campaign files, "Name=...": nothing its ini reader takes for a comment or a section,
// IniText; the same words as a base's. The host's new campaign refuses the same.)
export const campaignNameRefused = v => noName(v) || (/[;#[\]]|\/\//.test(v) ? 'The campaign\'s name can\'t have ; # // [ or ] (the game\'s files would read it wrong).' : null);
export const FIRST_YEAR = 1900;
export const NEUTRAL = 'neutral';          // ("landNations": ground closed to both, CampaignDefinition.NeutralLand)
// A start typed in the page's date box (the time is UTC, as the game reads a start with no offset): its ISO text, or why not.
export function startOf(v) {
  const m = /^(\d{4})-(\d\d)-(\d\d)(?:T(\d\d):(\d\d))?/.exec(String(v || '').trim());
  if (!m) return { refused: 'Give it a start date.' };
  if (+m[1] < FIRST_YEAR) return { refused: `The war starts in ${FIRST_YEAR} or later.` };
  const d = new Date(Date.UTC(+m[1], +m[2] - 1, +m[3], +(m[4] || 0), +(m[5] || 0)));
  return isNaN(d) ? { refused: 'That is no date.' } : { iso: d.toISOString().replace('.000Z', 'Z') };
}
// (Validate: "needs at least one playable side"; Playable is neither "aiOnly" nor "comingSoon".)
export const playable = s => !!s && !s.aiOnly && !s.comingSoon;
// Whether the campaign has any country on land: with none the host makes no land map (it bakes only for "landNations") and the game
// plays the theatre as a war at sea, however its "landWar" reads.
export const hasLand = () => Object.keys((model.C && model.C.landNations) || {}).length > 0;
export const NO_LAND = 'No side has land in this theatre: a war at sea.';
export function sideNameRefused(side, v) {
  const no = noName(v);
  if (no) return no;
  return (model.C.sides || []).some(s => s !== side && String(s.name).trim().toLowerCase() === v.trim().toLowerCase()) ? 'The two sides need different names.' : null;
}

// The theatre: whole half degrees when drawn, at least this many degrees each way, never past a pole, less than the world round.
export const THEATRE_LEAST = 3;
export const snapHalf = v => Math.round(v * 2) / 2;
// (GeoBounds.Contains, as the game's loader asks it: the longitude as the file has it, not turned onto the theatre's run.)
const holds = (b, lat, lon) => lat >= b.latMin && lat <= b.latMax && lon >= b.lonMin && lon <= b.lonMax;
const pointOut = (b, p) => !Array.isArray(p) || p.length !== 2 || !holds(b, p[0], p[1]);

// What the game's loader wants inside the bounds and would find outside these ones, in plain names (Validate: a base, a force at sea,
// a patrol's points, a rail station, a strait, a land unit, a key city, a land region's area, a start area, the land war's mainland,
// a country's supply points, a Career start, the hex grid's origin). A sector only when none of its areas reaches into them: the game's
// fill refuses a sector with no sea of its own, and an area may run past the edge (its sea outside is never filled).
export function outsideTheatre(b) {
  const C = model.C, war = C.landWar || {}, out = [];
  const add = what => { if (!out.includes(what)) out.push(what); };
  for (const x of C.bases || []) {
    if (!holds(b, x.lat, x.lon)) add(x.name);
    else if (x.field && x.field.lat != null && x.field.lon != null && !holds(b, x.field.lat, x.field.lon)) add(`the runway of ${x.name}`);
  }
  for (const f of C.forces || []) if (f.at && pointOut(b, f.at)) add(f.name);
  for (const p of C.patrols || []) if ((p.points || []).some(pt => pointOut(b, pt))) add(`the patrol route of ${p.force}`);
  for (const n of (war.rail && war.rail.nodes) || []) if (!holds(b, n.lat, n.lon)) add(`the station ${n.name}`);
  for (const s of C.straits || []) if ((s.points || []).some(pt => pointOut(b, pt))) add(`the strait ${s.name}`);
  for (const d of model.index().divisions) if (d.at && pointOut(b, d.at)) add(d.name);
  for (const k of model.index().cities) if (!holds(b, k.lat, k.lon)) add(k.name);
  for (const r of war.regions || []) if ((r.area || []).some(pt => pointOut(b, pt))) add(`the land region ${r.name}`);
  for (const a of war.startAreas || []) if ((a.polygon || []).some(pt => pointOut(b, pt))) add(`the start area ${a.name || ''}`.trim());
  if ((war.mainland || []).some(pt => pointOut(b, pt))) add('the land war\'s mainland points');
  for (const [name, c] of Object.entries(war.countries || {})) if (c && (c.supplyFrom || []).some(pt => pointOut(b, pt))) add(`the supply points of ${name}`);
  for (const s of (C.careerStarts && C.careerStarts.starts) || []) if (s && s.lat != null && s.lon != null && !holds(b, s.lat, s.lon)) add(`the Career start ${s.name || s.id}`);
  for (const r of regionList()) {
    const areas = (r.areas || []).filter(a => a && a.length);
    const reaches = a => !(Math.max(...a.map(p => p[0])) < b.latMin || Math.min(...a.map(p => p[0])) > b.latMax || Math.max(...a.map(p => p[1])) < b.lonMin || Math.min(...a.map(p => p[1])) > b.lonMax);
    if (areas.length && !areas.some(reaches)) add(`the sea sector ${r.name}`);
  }
  return out;
}

// Why these bounds can't be the theatre, or null.
export function theatreRefused(b) {
  if (![b.latMin, b.latMax, b.lonMin, b.lonMax].every(v => typeof v === 'number' && isFinite(v))) return 'Each edge is a number of degrees.';
  if (b.latMin < -90 || b.latMax > 90) return 'The theatre can\'t reach past a pole.';
  if (b.latMax - b.latMin < THEATRE_LEAST || b.lonMax - b.lonMin < THEATRE_LEAST) return `The theatre is at least ${THEATRE_LEAST} degrees each way.`;
  if (b.lonMax - b.lonMin >= 360) return 'The theatre is less than the whole way round the world.';
  const o = model.C.landGridOrigin;
  if (Array.isArray(o) && o.length === 2 && !holds(b, o[0], o[1]))
    return `The land war's hex grid is centred at ${o[0]}°, ${o[1]}°, which never moves: the theatre keeps it inside.`;
  const out = outsideTheatre(b);
  return out.length ? `${some(out)} would fall outside the theatre: move ${out.length === 1 ? 'it' : 'them'} first.` : null;
}

// A Career start as the loader takes it (ValidateCareerStarts): every one of its nations a nation of one playable side, the first
// playable side that has its first nation.
export function careerStartFits(start, sides) {
  const ns = (start && start.nations) || [], side = sides.filter(playable).find(s => (s.nations || []).includes(ns[0]));
  return !!side && ns.every(n => side.nations.includes(n));
}
// The Career starts that fit the sides as they are and would no longer fit them changed so.
function startsBroken(after) {
  const C = model.C, starts = ((C.careerStarts && C.careerStarts.starts) || []).filter(Boolean);
  return starts.filter(s => careerStartFits(s, C.sides) && !careerStartFits(s, after)).map(s => `the Career start ${s.name || s.id}`);
}

// Who plays a side ("ai", "soon" or the player), or why the game would then refuse the campaign: one side at least is played; a war
// plan is a played side's (Validate: "warPlan" entries for an "aiOnly" side; a "comingSoon" one is let be); a Career start's nations
// are one playable side's (ValidateCareerStarts).
export function playedRefused(side, v) {
  const C = model.C, after = C.sides.map(x => x === side ? { ...x, aiOnly: v === 'ai', comingSoon: v === 'soon' } : x);
  if (!after.some(playable)) return 'One side at least is played: the game starts no campaign with none.';
  const uses = [];
  if (v === 'ai') {
    const plan = (C.warPlan || []).filter(e => e && e.side === side.id);
    if (plan.length) uses.push(`its war plan (${plan.length} entr${plan.length === 1 ? 'y' : 'ies'})`);
  }
  uses.push(...startsBroken(after));
  return uses.length ? `${side.name} stays played: ${some(uses)} ${uses.length === 1 ? 'is' : 'are'} for a side someone plays.` : null;
}

// A nation a side can't give up while the game's loader ties it to the side (Validate: a force's own "nation" is one of its side's;
// a nation's aircraft yards are the first side's that has it; a group template's nations are its side's; a Career start's are one
// playable side's). A base, a land unit, a corps, the shipyards and the catalogue name a nation without the loader asking the side for
// it, so they don't stand in the way. ((Campaign editor 1.1, P1) The hull names file's classes and extra names, read from the host:
// ValidateHullNames wants each one's navy a nation of the campaign's, so the last side to have it keeps it.)
export function nationRemoveRefused(side, nation) {
  const C = model.C, uses = [];
  if (!C.sides.some(s => s !== side && (s.nations || []).includes(nation))) {
    const hulls = hullNamesOf(nation);
    if (hulls) uses.push(hulls);
  }
  for (const f of C.forces || []) if (f && f.side === side.id && f.nation === nation) uses.push(f.name);
  if ((C.aircraftYards || {})[nation] != null && C.sides.find(s => (s.nations || []).includes(nation)) === side) uses.push(`the aircraft yards of ${nationWords(nation)}`);
  for (const t of C.groupTemplates || []) if (t && t.side === side.id && (t.nations || []).includes(nation)) uses.push(`the group template ${t.name || t.id}`);
  uses.push(...startsBroken(C.sides.map(s => s === side ? { ...s, nations: (s.nations || []).filter(n => n !== nation) } : s)));
  return uses.length ? `${nationWords(nation)} stays: ${some(uses)} ${uses.length === 1 ? 'flies' : 'fly'} its flag.` : null;
}
export const nationWords = n => String(n).replace(/_/g, ' ');

// ---- The hull names file (hull_names.json beside the campaign, CampaignDefinition.ValidateHullNames) ----
// What of it names a nation, in words, or null.
export function hullNamesOf(nation) {
  const h = model.hullNames;
  if (!h || typeof h !== 'object') return null;
  const classes = Object.values(h.classes || {}).filter(c => c && c.nation === nation).length;
  const extras = Object.prototype.hasOwnProperty.call(h.extras || {}, nation);
  if (!classes && !extras) return null;
  return classes ? `the new ships' names of ${classes} class${classes === 1 ? '' : 'es'}${extras ? ' and its spare names' : ''}` : 'its spare names for new ships';
}
// ((Campaign editor 1.1, P2b) A start year the hull names file is not for is no longer refused: Setup carries the file's year with the start,
// panels/campaign.js, now that the page saves the file.)

// The five kinds of land unit a nation starts with, plain numbers for the designer to change (EditorNew.StarterKinds, the old box's
// MakeDraft): without a template of its nation and type the game refuses a land unit. ((P2a) The host's one table, "divisionStarters".)
export const starterTemplates = nation => (vocab.divisionStarters || []).map(s => ({ nation, type: s.type, attack: s.attack, defence: s.defence, armour: s.armour, organisation: s.organisation }));

// A country taken from its side: what the game's loader would then refuse (a war end on it), or null. Its own land war settings
// ("landWar" "countries") go with it instead: takeCountry takes them out in the same step.
// ((Campaign editor 1.1, P1) And so do the "landWar" "pools" raised there (poolsOf): the game makes nothing from a pool
// (LandBattle.Production: one standard rate for every side; only a region's "wave" entries act), but its loader still wants a pool's
// "country" its side's land and its "front" a region or a side's country. They no longer hold the country to its side.)
export function countryRemoveRefused(country) {
  const war = model.C.landWar || {}, uses = [];
  for (const e of war.ends || []) if (e && ((e.countries || []).includes(country) || e.country === country)) uses.push(`the war end ${e.name}`);
  return uses.length ? `${country} stays its side's: ${some(uses)} need${uses.length === 1 ? 's' : ''} it.` : null;
}
export function poolsOf(country) {
  const war = model.C.landWar || {}, region = id => (war.regions || []).some(r => r && r.id === id);
  return (war.pools || []).filter(p => p && (p.country === country || (p.front === country && !region(p.front))));
}

// ---- (Campaign editor 1.1, P2c) Places and per-object fields: each refusal the loader's, named beside it (CD: CampaignDefinition.cs) ----
// Great-circle distance in nm, as the loader measures a runway's place (GeoPoint.DistanceNm, its Earth radius from the host).
export function nmBetween(lat1, lon1, lat2, lon2) {
  const r = Math.PI / 180, a = lat1 * r, b = lat2 * r, dLat = b - a, dLon = (lon2 - lon1) * r;
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(a) * Math.cos(b) * Math.sin(dLon / 2) ** 2;
  return 2 * vocab.earthRadiusNm * Math.asin(Math.min(1, Math.sqrt(h)));
}
// A base's stocks at the start, typed as a % of its target: blank takes "startShare" out (the game draws it), else 0 to 100 written as a share
// of 1 (CD:610-611: "a startShare outside 0-1").
export function startShareOf(v) {
  const s = String(v == null ? '' : v).trim();
  if (s === '') return { value: undefined };
  const n = Number(s);
  if (!isFinite(n) || n < 0 || n > 100) return { refused: 'Stocks at the start are 0 to 100 % of its target.' };
  return { value: Math.round(n * 1e6) / 1e8 };
}
// A share of 1 as the % the page shows (0.9: 90), without a float's tail.
export const sharePercent = v => Math.round(v * 1e6) / 1e4;
// A store's count: a whole number above 0 (CD:612-614: "a count above 0", read as an int).
export const storeCountRefused = v => { const s = String(v == null ? '' : v).trim(), n = Number(s); return s !== '' && Number.isInteger(n) && n > 0 && n <= 2147483647 ? null : 'A store is a whole number above 0.'; };
// "colocated": only an airfield with a port (CD:604-605).
export const colocatedRefused = b => b.kind === 'AirBase' && b.port != null ? null : 'Only an airfield with a port can share its port\'s marker.';
// "notObjectiveFor": a known side, never the base's own (CD:617-618).
export const notObjectiveRefused = (b, side) => !model.sideOf(side) ? 'Choose a side of this campaign.' : side === b.side ? `${b.name} is ${model.sideName(side)}'s own: it can't be spared from it.` : null;
// "outposts": a base of that side's at the start, else the loader leaves it out (EnemyLandingPlaces.cs:54-67).
export const outpostRefused = (b, side) => b.side === side ? null : `${b.name} is not ${model.sideName(side)}'s: an outpost is a base of the side's own.`;
// A field's runway heading: its true bearing, 0 to 360 (CD:1296-1299).
export function headingOf(v) {
  const s = String(v == null ? '' : v).trim();
  if (s === '') return { value: undefined };
  const n = Number(s);
  return isFinite(n) && n >= 0 && n <= 360 ? { value: n } : { refused: 'The runway\'s heading is its true bearing, 0 to 360.' };
}
// A field's model: one of the game's airbases (CD:1291-1293, FieldDefinition.Airbases).
export const fieldModelRefused = v => !v || (vocab.airbaseModels || []).some(a => a.unit === v) ? null : `${v} is none of the game's airbases.`;
// The runway's middle: inside the bounds and within MostOffNm of the base (CD:1300-1302).
export function runwayPlaceRefused(b, lat, lon) {
  if (!insideBounds(lat, lon)) return OUTSIDE;
  const most = vocab.fieldMostOffNm;
  return nmBetween(lat, model.cont(lon), b.lat, model.cont(b.lon)) > most ? `The runway stays within ${most} nm of ${b.name}.` : null;
}
// A map label's text is a section name in the game's files: no ; # // [ or ] (CD:597-599).
export const labelTextRefused = v => /[;#[\]]|\/\//.test(String(v == null ? '' : v)) ? 'A map label can\'t have ; # // [ or ] (the game\'s files would read it wrong).' : null;

// The war plan's problems as the loader finds them (CD:761-779), one each: { i (the entry), col (where it shows), text }. A known side, a base
// of another side to take, hours 0 or more, days above 0, no points, renown or penalty below 0; not for a side nobody plays; a side's hours
// never fewer than its entry before; never two of a side with the same base and name (WarPlanEntry.Key: the name trimmed, none the same as "").
export function warPlanProblems(list) {
  const out = [], seen = new Map(), last = new Map();
  (list || []).forEach((e, i) => {
    if (!e || typeof e !== 'object') { out.push({ i, col: 'side', text: 'An empty entry.' }); return; }
    const side = model.sideOf(e.side), target = model.base(e.target || '');
    if (!side) out.push({ i, col: 'side', text: 'A side of this campaign.' });
    else if (side.aiOnly) out.push({ i, col: 'side', text: `${side.name} is played by the AI only: nobody would be given it.` });
    if (!target) out.push({ i, col: 'target', text: 'A base of the other side\'s to take.' });
    else if (target.side === e.side) out.push({ i, col: 'target', text: `${target.name} is ${model.sideName(e.side)}'s own: choose an enemy base.` });
    const n = (k, d) => e[k] == null ? d : e[k];
    if (!(n('hours', 0) >= 0)) out.push({ i, col: 'hours', text: 'From hour 0 or more.' });
    if (!(n('days', vocab.warPlanDays) > 0)) out.push({ i, col: 'days', text: `Days above 0 (blank: ${vocab.warPlanDays}).` });
    for (const k of ['points', 'renown', 'penalty']) if (!(n(k, 0) >= 0)) out.push({ i, col: k, text: `${k === 'points' ? 'Points' : k === 'renown' ? 'Renown' : 'The penalty'} not below 0.` });
    if (last.has(e.side) && n('hours', 0) < last.get(e.side)) out.push({ i, col: 'hours', text: 'Earlier than the entry before it of its side: each comes at the same hour or later.' });
    last.set(e.side, n('hours', 0));
    const key = `${e.side}/${e.target}/${e.name == null ? '' : String(e.name).trim()}`;
    if (seen.has(key)) out.push({ i, col: 'name', text: 'Another entry of its side takes this base under the same name: give them different names.' });
    seen.set(key, i);
  });
  return out;
}

// ((Campaign editor 1.1, P2d part 1; the design page tools/GlobeEditor/landwar.html, part A) The enemy's groups ("groupTemplates").
// The classes a group of `side` may draw from, as the loader takes them (CD:979-980): the side's catalogue entries that are neither aircraft
// nor a landing force, and every class of the side's surface forces (ForceDefinition.ParseUnit's unit).
export function groupClasses(side) {
  const C = model.C, out = new Set();
  for (const e of C.catalogue || []) if (e && e.side === side && !e.aircraft && !e.ground && e.unit) out.add(e.unit);
  for (const f of C.forces || []) if (f && f.side === side && f.type === 'Surface') for (const u of f.units || []) out.add(parseUnit(u).id);
  return out;
}
const own = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
const unitWords = id => (unitInfo(id) || {}).name || id;
// A slot's count as the loader takes it (CD:982-983): [least, most], 0 <= least <= most, most 1 or more.
export const groupCount = s => !!s && Array.isArray(s.count) && s.count.length === 2 && s.count[0] >= 0 && s.count[0] <= s.count[1] && s.count[1] >= 1;
// A group template's problems as the loader finds them (ValidateGroupTemplates, CD:954-997), every one (the loader stops at its first): { i
// (the group), at (where it shows: name, leader, side, nations, kind, least, most, weight, missions, slots, "slot<k>.count", "slot<k>.classes"),
// key (what it is, without the slot's place: a change is refused when it brings more of a key than the group had), text }.
export function groupProblems(list) {
  const out = [], ids = new Map();
  (list || []).forEach((t, i) => {
    const add = (at, key, text) => out.push({ i, at, key, text });
    if (!t || typeof t !== 'object') return add('name', 'empty', 'An empty entry.');
    if (!String(t.id == null ? '' : t.id).trim()) add('name', 'id', 'It needs an id.');                                                 // CD:959-960
    else { if (ids.has(t.id)) add('name', 'id', `Another group has its id (${t.id}).`); ids.set(t.id, i); }                          // CD:994-995
    const side = model.sideOf(t.side || '');
    if (!side) add('side', 'side', 'A side of this campaign.');                                                                          // CD:961-962
    else if (!Array.isArray(t.nations) || !t.nations.length || t.nations.some(n => !(side.nations || []).includes(n)))
      add('nations', 'nations', `At least one nation, each one of ${side.name}'s.`);                                                    // CD:963-964
    if (!(vocab.templateKinds || []).includes(t.kind)) add('kind', 'kind', 'A kind of the game\'s.');                                    // CD:965-966
    const name = t.name == null ? '' : String(t.name);
    if (!name.trim() || (!name.includes('{n}') && !name.includes('{nth}'))) add('name', 'name', 'Its number in the name: {n} or {nth}.'); // CD:968-969
    if (t.leader != null && !String(t.leader).includes('{leader}')) add('leader', 'leader', 'A leader\'s name holds {leader}, or is left blank.'); // CD:968-969
    const size = t.size, sized = Array.isArray(size) && size.length === 2 && size[0] >= 1 && size[0] <= size[1];
    if (!sized) add('least', 'size', 'At least 1 ship, and no more than the most.');                                                     // CD:970-971
    if (!((own(t, 'weight') ? t.weight : vocab.groupWeight) > 0)) add('weight', 'weight', `Above 0 (blank: the game's ${vocab.groupWeight}).`); // CD:972-973
    if ((t.missions || []).some(m => !(vocab.missionTags || []).includes(m))) add('missions', 'missions', 'Missions of the game\'s.');   // CD:974-975
    const slots = Array.isArray(t.slots) ? t.slots : [];
    if (!slots.length) return add('slots', 'slots', 'It needs a slot.');                                                                 // CD:976-977
    const classes = side ? groupClasses(side.id) : new Set();
    slots.forEach((s, k) => {
      if (!groupCount(s)) add(`slot${k}.count`, 'count', 'At least 0, no more than the most, and a most of 1 or more.');                   // CD:982-983
      const w = s && s.classes && typeof s.classes === 'object' && !Array.isArray(s.classes) ? s.classes : null;
      if (!w || !Object.keys(w).length || Object.values(w).some(v => !(v > 0))) add(`slot${k}.classes`, 'classes', 'At least one class, each weighted above 0.'); // CD:984-985
      else for (const u of Object.keys(w).filter(u => !classes.has(u)))                                                                  // CD:986-987
        add(`slot${k}.classes`, `unknown|${u}`, `${unitWords(u)} is not a class ${side ? side.name : 'its side'} has: in neither its catalogue nor its surface forces.`);
    });
    if (!slots.every(groupCount)) return;
    if (slots[0].count[0] < 1) add('slot0.count', 'core', 'The first slot is the group\'s core and leader: at least 1 ship.');            // CD:989-990
    const least = slots.reduce((a, s) => a + s.count[0], 0), most = slots.reduce((a, s) => a + s.count[1], 0);
    if (sized && (least > size[1] || most < size[0])) add('most', 'sums', 'Its slots can\'t make its number of ships.');                  // CD:991-992
  });
  return out;
}

// ---- What the page can tell by itself (the host's Check adds the game's own words) ----
// look: { isLand(lat, lon), ownerAt(lat, lon) -> side number or 0 or -1 off the land, sectors: [{ id, name, lat, lon }] or null,
// landStale, sectorsStale, landMissing }
// Each mirrors a rule of the game's, named beside it (CampaignDefinition.Validate unless said).
export function problems(look) {
  const C = model.C, out = [], ix = model.index();
  const add = (stop, text, more, at) => out.push({ stop, text, more, at });
  for (const f of C.forces || []) {
    const home = ix.bases.get(f.base);
    if (!home)                                              // (force "is based at unknown base")
      add(true, `${f.name} starts at a base that does not exist`, f.base);
    if (!(f.units || []).length)                            // (force "has no units")
      add(true, `${f.name} has no ships or aircraft`, 'The game refuses a force with no units', f.at || (home ? [home.lat, home.lon] : null));
    if (f.at && look.isLand(f.at[0], model.cont(f.at[1])))  // (ships sail the sea: NavGrid's routes run over water only)
      add(false, `${f.name} sits on land`, 'The game will still load this; drag it out to sea, or onto a port', f.at);
  }
  for (const p of C.patrols || [])                          // (patrol "for X, which is not a surface force")
    if (!ix.forces.has(p.force))
      add(true, 'A patrol route names no force', p.force, p.points && p.points[0]);
  for (const i of C.invasions || []) {                      // (invasion "of X, which must be an enemy base")
    const landing = ix.forces.get(i.landing), target = ix.bases.get(i.target);
    if (!landing || !target || landing.side === target.side)
      add(true, `The landing by ${i.landing} has no enemy base to take`, i.target);
  }
  // (ValidateSectors: "every region in exactly one [fleet] a side"; the page's own regions when it holds them, as they will be saved)
  const sectors = model.regions ? sectorPlaces(look.sectors) : look.sectors;
  if (sectors && C.fleets)
    for (const side of C.sides) {
      const fleets = C.fleets.filter(f => fleetSide(f) === side.id);
      if (fleets.length)
        for (const s of sectors) {
          const n = fleets.filter(f => (f.regions || []).includes(s.id)).length;
          if (n !== 1)
            add(true, `${s.name}: ${n ? 'in ' + n + ' fleets' : 'in no fleet'} of ${side.name}`, 'Every sector belongs to exactly one fleet a side', s.lat != null ? [s.lat, s.lon] : null);
        }
    }
  if ((C.fleets || []).length && !model.regions)              // ("fleets" without "seaRegions")
    add(true, 'The fleets have no sea sectors', 'Draw the sectors: the game refuses fleets without them');
  if (sectors) {
    const known = new Set(sectors.map(s => s.id));
    for (const f of C.fleets || []) {
      const unknown = (f.regions || []).find(r => !known.has(r));
      if (unknown)                                            // (fleet "has unknown sea region")
        add(true, `${f.name} names a sector that does not exist`, unknown);
      else if (!(f.regions || []).length)                     // (fleet "has no sector")
        add(true, `${f.name} has no sector`, 'Give it one with + sector: the game refuses a fleet with none');
    }
  }
  if (model.regions) {
    const list = regionList();
    if (list.length > MOST_SECTORS)                           // (SectorMap.MostSectors)
      add(true, `${list.length} sea sectors`, `The game takes at most ${MOST_SECTORS}`);
    for (const r of list)                                     // (sector "needs areas: polygons of three [lat, lon] points or more")
      if (!(r.areas || []).length || r.areas.some(a => !a || a.length < 3))
        add(true, `${r.name} has no area`, 'A sector needs an area of three points or more');
  }
  if (C.landWar) {
    let behind = 0, nowhere = 0, first = null;
    for (const d of ix.divisions) {
      if (!d.at) { nowhere++; continue; }
      if (look.onEnemyLand(d)) { behind++; first = first || d.at; }
    }
    // (LandFronts' start puts a unit on the hex under its place, whoever holds it: on the enemy's ground it is in a pocket, CutOff.)
    if (behind)
      add(false, `${behind} land unit${behind > 1 ? 's stand' : ' stands'} behind the enemy's front`, 'The game will still load this, with them cut off; move them, or paint the front around them', first);
    if (nowhere)                                            // (division "needs an \"at\" [lat, lon] inside the campaign bounds")
      add(true, `${nowhere} land unit${nowhere > 1 ? 's have' : ' has'} no place`, 'The game refuses a land unit with no place: put it on the land');
    // (LandRail.AddTrack: a link whose ends no land joins has no hexes, LandRail.HexPath null)
    const noRoute = look.linksWithNoRoute ? look.linksWithNoRoute() : [];
    if (noRoute.length) {
      const n = ix.nodes.get(noRoute[0][0]);
      add(false, `${noRoute.length} rail link${noRoute.length > 1 ? 's have' : ' has'} no land route`, 'Drawn dashed: no hexes of land join the two stations', n ? [n.lat, n.lon] : null);
    }
    // (LandMap.For: a missing bake means no land war, a stale one is used with a warning; SectorMap.For the same for the sectors. With
    // no country on land no save makes one: the game plays a war at sea, nothing to look at.)
    if (look.landMissing && hasLand())
      add(false, 'The land map has not been made yet', 'Saving makes it');
    else if (look.landStale)
      add(false, 'The land map is older than the campaign', 'Saving makes it again');
  }
  if (look.sectorsStale)
    add(false, 'The sea sectors are older than the campaign', 'Saving makes them again');
  return out;
}

// ---- (Campaign editor 1.1, P2c part 2) A Career start's first order, as the game reads it ----
// The loader checks nothing of "firstOrder" (CampaignDefinition.ValidateCareerStarts, CD:827-868, reads none of it); Sim/AdmiraltyFirstOrder
// reads it when a Career starts. So nothing here is refused: each line says what the game will do with what is written.
// Where the order is (AdmiraltyFirstOrder.PlaceOf, :97-106): its own point, else its base's place, else the start's point or airfield.
export function orderPlace(start, o) {
  if (o && typeof o.lat === 'number' && typeof o.lon === 'number') return { lat: o.lat, lon: o.lon, from: 'own' };
  const b = o && o.base != null ? model.base(o.base) : null;
  if (b) return { lat: b.lat, lon: b.lon, from: 'base' };
  if (start && typeof start.lat === 'number' && typeof start.lon === 'number') return { lat: start.lat, lon: start.lon, from: 'start' };
  const f = start && start.base != null ? model.base(start.base) : null;
  return f ? { lat: f.lat, lon: f.lon, from: 'start' } : null;
}
// A number of the order as the game takes it: written, else FirstOrderDefinition's own (the host's vocab.firstOrderDefaults).
export const orderNumber = (o, k) => o && typeof o[k] === 'number' ? o[k] : (vocab.firstOrderDefaults || {})[k];
// What the game gives when the order's object is missing or out of the command's reach (AdmiraltyFirstOrder.FirstOrderOf :59-86): a start at
// sea a hold of the area (the order's place, else the start's own); an air start never a hold (its aircraft hold nothing, :66) but the side's
// lane nearest its airfield to cover, at any distance, else no order yet (:76-84).
export const orderFallback = air => air ? 'the side\'s sea lane nearest the airfield to cover, at any distance, or no order yet' : 'a hold of the area instead';
// Whether the enemy has a supply lane into the base (AdmiraltyLanes.LaneInto: a lane of another side whose end is that base), by the lanes the
// host routed for the campaign as it is (POST /api/lanes); null when they are not known.
export function laneInto(lanes, side, baseId) {
  if (!Array.isArray(lanes)) return null;
  return lanes.some(l => l && l.side !== side && l.to === baseId);
}
// What the game makes of the order: warnings only (AdmiraltyFirstOrder.Written :109-155, FirstOrderOf :59-86). air: an air start's;
// lanes: the host's routed lanes, or null.
export function orderWarnings(o, side, air, lanes) {
  const out = [];
  if (!o) return out;
  const instead = orderFallback(air);
  if (!(vocab.firstOrderKinds || []).includes(o.kind)) out.push(`The game knows no such order: it gives ${instead}.`);
  const b = o.base != null ? model.base(o.base) : null;
  if (o.base != null && !b) out.push(`No base "${o.base}" in this campaign: the game finds none.`);
  // (Its owner at the start (State.OwnerOf): the base's side as written; one taken before the start is the taker's already.)
  if (o.kind === 'defend' && !(b && side && b.side === side)) out.push(`Defend needs a base of its own side: without one the game gives ${instead}.`);
  if (o.kind === 'raid' && !(b && side && b.side !== side)) out.push(`Raid needs an enemy port: without one the game gives ${instead}.`);
  // (LaneRaidOn: no enemy lane into the port, no raid.)
  else if (o.kind === 'raid' && laneInto(lanes, side, b.id) === false) out.push(`No enemy lane runs into ${b.name}: the game gives ${instead}.`);
  // (Required = (int)Math.Max(1, hours): whole hours, at least 1; DurationHours = Math.Max(1, days * 24); nothing lies within a radius of 0 or less.)
  if (typeof o.radiusNm === 'number' && o.radiusNm <= 0) out.push('Within 0 nm or less: nothing can be found or held there.');
  if (typeof o.hours === 'number' && o.hours < 1) out.push('Under 1 hour: the game asks 1 hour.');
  else if (typeof o.hours === 'number' && !Number.isInteger(o.hours)) out.push(`The game counts whole hours: ${o.hours} counts as ${Math.floor(o.hours)}.`);
  if (typeof o.days === 'number' && o.days * 24 < 1) out.push('Under an hour to do it: the game gives it 1 hour.');
  return out;
}

// ---- (P2c part 2) Traffic: shipping lanes and airways (campaign.json "traffic", TrafficDefinition, ShippingLane) ----
// A lane needs two [lat, lon] points or more (CD:675-679); an airway's points the loader does not check, and one with fewer than two has no
// leg for an airliner to fly (AirTraffic: its points zipped into legs, :39-41): said, never refused.
export const lanePointRemoveRefused = (kind, points) => kind === 'lanes' && points.length <= 2 ? 'A shipping lane keeps at least two points (the game refuses fewer).' : null;
export const laneDoneRefused = (kind, points) => !points.length ? 'Click its points on the globe first.'
  : kind === 'lanes' && points.length < 2 ? 'A shipping lane needs two points or more (the game refuses fewer).' : null;
// An airliner entry "unit/SquadronN" (AirTraffic.Unit): its unit and its squadron (none: the aircraft's own livery).
export function airlinerOf(entry) {
  const s = String(entry == null ? '' : entry), at = s.indexOf('/');
  return at > 0 ? { unit: s.slice(0, at).trim(), squadron: s.slice(at + 1).trim() } : { unit: s.trim(), squadron: null };
}
// The aircraft an airliner may be: the game's civilian aircraft (its "civ_" units, the rule of Ratings.Merchant), from the host's list.
export const airlinerUnits = () => units.filter(u => u.kind === 'air' && String(u.id).startsWith('civ_'));
