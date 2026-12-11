// Working on the editor with an agent (tools/EditorHost/AGENT-BRIDGE.md), as the flat page's bridge.js did: the page tells its host what is open
// and selected (POST /api/sync, nothing when nothing changed), runs the commands the agent queued there, and answers with what each did
// (POST /api/results). The agent's changes go through the same steps as a person's clicks, with the same refusals: each command is one undo
// step, and a command that stops halfway is rolled back entirely. The host keeps all of it in memory only (EditorBridge.cs).

import { model } from './model.js';
import { Globe } from './globe.js';
import { land } from './maps.js';
import * as L from './landwar.js';
import * as R from './rules.js';
import { S } from './state.js';
import { paint } from './draw.js';
import { moveBase, setSide, deleteBase } from './panels/bases.js';
import { dropForce, deleteForce } from './panels/forces.js';
import { routesFollow } from './panels/patrols.js';
import { dropDivision, addStation, setLinks, renameNode, removeNode, liftTrack } from './panels/land.js';
import { paintCells } from './panels/front.js';
import { notes, addNote, clearNotes } from './notes.js';
import { nodeFields } from './edits.js';
import { vocab } from './vocab.js';

const HEADERS = { 'X-DCM-Editor': '1', 'Content-Type': 'text/plain; charset=utf-8' };
const TOOLS = ['setup', 'texts', 'sectors', 'patrols', 'supply', 'bases', 'forces', 'land', 'front', 'rail', 'opening', 'check'];
// ((P2a) A rail node's kinds: the loader's own list, from the host (vocab.js).)
const NODE_KINDS = () => vocab.railNodeKinds || [];
const LAYER_NAMES = { forces: 'atSea' };      // (the flat page's name for one of the layers)
const round = v => Math.round(v * 100) / 100;
const sleep = ms => new Promise(r => setTimeout(r, ms));
const war = () => model.C.landWar;

// ---- What the page tells the agent ----
function where(lat, lon) {
  const c = L.cellOf(lat, lon), out = { lat: round(lat), lon: round(((lon + 540) % 360) - 180) };
  if (c >= 0) Object.assign(out, { cell: land.ids[c], country: land.countries[land.country[c]], owner: (model.C.sides[land.owner[c] - 1] || {}).id || '' });
  return out;
}

function placeOf(kind, o) {
  if (kind === 'base' || kind === 'node' || kind === 'place') return [o.lat, o.lon];
  if (kind === 'force') { const b = model.base(o.base); return o.at || (b ? [b.lat, b.lon] : null); }
  if (kind === 'division') return o.at || null;
  if (kind === 'corps') { const c = model.index().corps.get(o.id); return c && c.at; }
  if (kind === 'fleet') { const b = model.base(o.base); return b ? [b.lat, b.lon] : null; }
  if (kind === 'patrol') return o.points && o.points[0];
  return null;
}

export function snapshot() {
  const C = model.C, sel = S.selected, [w, h] = Globe.size(), v = Globe.view;
  const corner = Globe.unproject(0, 0), far = Globe.unproject(w, h), at = sel && placeOf(sel.kind, sel.ref);
  const a = S.check.answer;
  return {
    campaign: model.folder, id: C.id, name: C.name, mine: model.mine, tool: S.tool,
    mode: S.noteMode ? 'note' : S.countryMode ? 'country' : S.placing ? `new ${S.placing}` : S.landMode || null,
    view: { lat: round(v.lat), lon: round(v.lon), ppd: round(v.ppd), ...(corner && far ? { north: round(corner.lat), west: round(corner.lon), south: round(far.lat), east: round(far.lon) } : {}) },
    selected: sel ? { kind: sel.kind, name: sel.ref.name || sel.ref.force, id: sel.ref.id, side: sel.ref.side, base: sel.ref.base, ...(at ? where(at[0], at[1]) : {}) } : null,
    pointer: S.pointer ? where(S.pointer.lat, S.pointer.lon) : null,
    counts: S.stats(), message: S.message(), changes: model.changes(), undoDepth: model.depth(), undo: model.undoLabel(), redo: model.redoLabel(),
    problems: (S.problems || []).map(p => (p.stop ? 'STOP ' : '') + p.text),
    check: a ? { ok: a.ok, errors: (a.errors || []).length, warnings: (a.warnings || []).length, stale: S.check.stale } : null,
    notes,
  };
}

// ---- Finding what a command names ----
const KINDS = {
  force: () => model.C.forces,
  fleet: () => model.C.fleets || [],
  base: () => model.C.bases,
  unit: () => model.index().divisions,
  corps: () => (war() && war().corps) || [],
  rail: () => L.nodes(),
  city: () => model.index().cities,
};

function pick(kind, name) {
  if (!KINDS[kind]) throw new Error(`No kind "${kind}": ${Object.keys(KINDS).join(', ')}.`);
  const list = KINDS[kind](), exact = list.filter(i => i.id === name || i.name === name);
  if (exact.length === 1) return exact[0];
  const near = exact.length ? exact : list.filter(i => String(i.name).toLowerCase().includes(String(name).toLowerCase()));
  if (near.length === 1) return near[0];
  throw new Error(near.length ? `"${name}" matches ${near.length}: ${near.slice(0, 8).map(i => i.name).join('; ')}` : `No ${kind} "${name}".`);
}

function inPolygon(lat, lon, polygon) {
  let inside = false;
  for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
    const [ay, ax] = polygon[i], [by, bx] = polygon[j];
    if ((ay > lat) !== (by > lat) && lon < (bx - ax) * (lat - ay) / (by - ay) + ax) inside = !inside;
  }
  return inside;
}
const contPolygon = p => p.map(([la, lo]) => [la, model.cont(lo)]);
const needLand = () => { if (!war() || land.none) throw new Error(!war() ? 'This campaign has no land war.' : R.hasLand() ? 'The land map has not been made yet: save the campaign once.' : R.NO_LAND); };
const sideOf = id => { const n = model.sideNo(id); if (!n) throw new Error(`No side "${id}": ${model.C.sides.map(s => s.id).join(', ')}.`); return n; };
const setFields = (o, fields) => x => { for (const [k, v] of Object.entries(fields)) if (v === null) delete x[k]; else x[k] = v; };

// ---- The commands. inside: a campaign change, run as one undo step; else page state or the host's answer. ----
let after = null;       // what the page does once the results are sent (open another campaign, reload)

const OPS = {
  open: { async run(c) {
    const want = S.campaigns.find(x => x.folder === c.campaign || x.id === c.campaign);
    if (!want) throw new Error(`No campaign ${c.campaign}: ${S.campaigns.map(x => x.folder).join(', ')}.`);
    if (want.folder === model.folder) return want.folder;
    if (model.changes()) throw new Error(`${model.C.name} has ${model.changes()} changes not saved: save them (or undo them) first, the person decides.`);
    after = () => S.open(want.folder);
    return `${want.folder}: the page opens it now; read the state again in a few seconds.`;
  } },
  reload: { run() {
    if (model.changes()) throw new Error(`${model.C.name} has ${model.changes()} changes not saved: save them (or undo them) first, the person decides.`);
    after = () => location.reload();
    return 'The page reloads now.';
  } },
  view: { run(c) {
    const v = Globe.view;
    if (Number.isFinite(c.lat)) v.lat = Math.max(-89, Math.min(89, c.lat));
    if (Number.isFinite(c.lon)) v.lon = ((c.lon + 540) % 360) - 180;
    const ppd = Number.isFinite(c.ppd) ? c.ppd : c.zoom;
    if (Number.isFinite(ppd)) v.ppd = Math.max(Globe.smallest(), Math.min(220, ppd));
    S.redraw();
    return { lat: round(v.lat), lon: round(v.lon), ppd: round(v.ppd) };
  } },
  tab: { run(c) {
    const t = c.tab || null;
    if (t && !TOOLS.includes(t)) throw new Error(`No tool "${t}": ${TOOLS.join(', ')}, or null.`);
    S.setTool(t);
    return t;
  } },
  layers: { run(c) {
    for (const [k, v] of Object.entries(c.layers || {})) {
      const name = LAYER_NAMES[k] || k;
      if (!(name in S.layers)) throw new Error(`No layer ${k}: ${Object.keys(S.layers).join(', ')}.`);
      S.layers[name] = !!v;
    }
    S.buildLayers();
    S.redraw();
    return S.layers;
  } },
  select: { run(c) {
    const o = pick(c.kind, c.name);
    if (c.kind === 'city') { S.fly(o.lat, model.cont(o.lon), 34); return o.name; }
    S.select({ unit: 'division', rail: 'node' }[c.kind] || c.kind, o, true);
    return o.name;
  } },
  find: { run(c) {
    const q = String(c.text || '').toLowerCase(), out = [];
    for (const [kind, list] of Object.entries(KINDS)) {
      if (c.kind && c.kind !== kind) continue;
      for (const i of list())
        if (`${i.name} ${i.id || ''} ${i.nation || ''} ${i.base || ''}`.toLowerCase().includes(q) && out.length < 40)
          out.push({ kind, name: i.name, id: i.id, side: i.side, nation: i.nation, base: i.base, at: i.at || (i.lat !== undefined ? [i.lat, i.lon] : undefined), units: i.units });
    }
    return out;
  } },
  cells: { run(c) {
    needLand();
    const out = {}, poly = c.polygon && contPolygon(c.polygon);
    for (let i = 0; i < land.n; i++) {
      if (poly && !inPolygon(land.centres[i * 2], land.centres[i * 2 + 1], poly)) continue;
      const k = `${land.countries[land.country[i]]}: ${(model.C.sides[land.owner[i] - 1] || {}).id || 'nobody'}`;
      out[k] = (out[k] || 0) + 1;
    }
    return out;
  } },
  moveBase: { inside: true, run(c) { moveBase(pick('base', c.name), c.lat, model.cont(c.lon)); } },
  moveForce: { inside: true, run(c) {
    const f = pick('force', c.name);
    if (c.base) dropForce(f, pick('base', c.base), null, null);
    else dropForce(f, null, c.lat, model.cont(c.lon));
  } },
  moveUnit: { inside: true, run(c) { dropDivision(pick('unit', c.name), c.lat, c.lon); } },
  set: { inside: true, run(c) {
    const o = pick(c.kind, c.name);
    let fields = Object.assign({}, c.fields);
    if (c.kind === 'rail') {
      fields = nodeFields(fields, o);
      if (fields.kind != null && !NODE_KINDS().includes(fields.kind)) throw new Error(`No kind "${fields.kind}": ${NODE_KINDS().join(', ')}.`);
      if (fields.id != null && fields.id !== o.id) { const no = R.nodeIdRefused(o, fields.id); if (no) throw new Error(no); renameNode(o, fields.id); }
      delete fields.id;
    }
    if (c.kind === 'base') {
      if (fields.side != null && fields.side !== o.side) { sideOf(fields.side); setSide(o, fields.side); }
      delete fields.side;
      if ('depot' in fields && !fields.depot) { const no = R.depotInUse(o); if (no) throw new Error(no); }
      if (fields.name != null) { const no = R.badName(fields.name); if (no) throw new Error(no); }
      if (fields.id != null && fields.id !== o.id) { const no = R.baseIdRefused(o, fields.id); if (no) throw new Error(no); }
    }
    if (c.kind === 'force') {
      if (fields.base != null) {
        const home = pick('base', fields.base);
        if (home.side !== o.side || !R.fitsBase(o, home)) throw new Error(`${o.name} can't base at ${home.name}.`);
        fields.base = home.id;
      }
      if (fields.name != null) { const no = R.forceNameRefused(o, String(fields.name).trim()); if (no) throw new Error(no); }
    }
    if (c.kind === 'city' && fields.name != null) { const no = R.cityRenameRefused(o, String(fields.name)); if (no) throw new Error(no); }
    if (c.kind === 'unit') {
      if (fields.name != null) { const no = R.unitNameRefused(o, String(fields.name)); if (no) throw new Error(no); }
      if (fields.strength != null) { const no = R.strengthRefused(fields.strength); if (no) throw new Error(no); }
    }
    const was = o.name;
    model.edit(o, `${o.name}: ${Object.keys(c.fields || {}).join(', ')}`, setFields(o, fields));
    if (c.kind === 'force' && o.name !== was) routesFollow(was, o.name);      // (its patrol route goes with it)
  } },
  addForce: { inside: true, run(c) {
    const base = pick('base', c.base), name = R.uniqueName(String(c.name || 'New force').trim(), n => model.C.forces.some(f => f.name === n));
    const force = { name, side: base.side, base: base.id, type: c.type || (base.kind === 'AirBase' ? 'Air' : 'Surface'), units: c.units || [] };
    if (!R.fitsBase(force, base)) throw new Error(`${name} can't base at ${base.name}: ${force.type === 'Air' ? 'squadrons use airfields' : 'ships use ports'}.`);
    if (c.nation) force.nation = c.nation;
    if (c.at) force.at = c.at;
    model.insert(model.C.forces, force, `New force ${name}`);
    return name;
  } },
  addUnit: { inside: true, run(c) {
    needLand();
    const cell = L.cellOf(c.lat, c.lon);
    if (cell < 0) throw new Error(`Not on land in the war: ${R.NOT_IN_WAR}.`);
    const side = c.side ? model.C.sides[sideOf(c.side) - 1] : model.C.sides[land.owner[cell] - 1];
    if (!side) throw new Error('Nobody holds that hex: give the unit a side.');
    const ix = model.index(), name = R.uniqueName(String(c.name || 'New division').trim(), n => ix.divisions.some(d => d.name === n));
    const item = { name, side: side.id, nation: c.nation || (side.nations || [])[0], type: c.type || 'infantry' };
    if (c.corps) item.corps = c.corps;
    item.strength = c.strength || 100;
    if (c.brigade) item.brigade = true;
    item.at = L.written(cell);
    if (!c.nation || !c.type) R.fitTemplate(item);
    const w = war();
    model.insert(model.list(w, 'divisions', 'Divisions'), item, `New division ${name}`);
    return name;
  } },
  remove: { inside: true, run(c) {
    const o = pick(c.kind, c.name), C = model.C, ix = model.index();
    if (c.kind === 'base' || c.kind === 'force') {
      const no = R.whyNotRemoved(c.kind, o);
      if (no) throw new Error(no);
      if (S.selected && S.selected.ref === o) S.selected = null;
      // ((Campaign editor 1.1, P1) A base's "goesTo": the base its own go to in saved games (a "removedBases" entry, bases.js deleteBase);
      // none: no entry, as the page's DELETE ONLY. One the page offers: of its kind, R.removedToChoices.)
      if (c.kind === 'base') {
        if (c.goesTo != null && !R.removedToChoices(o).some(x => x.id === c.goesTo)) throw new Error(`No base "${c.goesTo}" of its kind for its own to go to.`);
        deleteBase(o, c.goesTo != null ? c.goesTo : null);
      }
      else deleteForce(o, false);
    } else if (c.kind === 'unit' || c.kind === 'city') {
      if (c.kind === 'city') { const no = R.cityRemoveRefused(o); if (no) throw new Error(no); }
      model.remove(ix.listOf.get(o), o, `Delete ${o.name}`);
    }
    else if (c.kind === 'corps') { const no = R.corpsRemoveRefused(o); if (no) throw new Error(no); model.remove(war().corps, o, `Delete ${o.name}`); }
    else if (c.kind === 'rail') removeNode(o);
    else if (c.kind === 'fleet') model.remove(C.fleets, o, `Delete ${o.name}`);
  } },
  paint: { inside: true, run(c) {
    needLand();
    const side = c.side === 'default' ? 0 : sideOf(c.side), chosen = [];
    if (c.cells) for (const id of c.cells) { const i = land.byId.get(id); if (i !== undefined) chosen.push(i); }
    else if (c.polygon) { const poly = contPolygon(c.polygon); for (let i = 0; i < land.n; i++) if (inPolygon(land.centres[i * 2], land.centres[i * 2 + 1], poly)) chosen.push(i); }
    else if (c.country) {
      const k = land.countries.indexOf(c.country);
      if (k < 0) throw new Error(`No country "${c.country}" on the land map.`);
      for (let i = 0; i < land.n; i++) if (land.country[i] === k) chosen.push(i);
    } else {
      const km = (c.radius || 2) * 25, lon = model.cont(c.lon);
      for (let i = 0; i < land.n; i++) if (L.nm(c.lat, lon, land.centres[i * 2], land.centres[i * 2 + 1]) * 1.852 <= km) chosen.push(i);
    }
    return paintCells(side, chosen, `Paint ${side ? model.C.sides[side - 1].name : 'as at the start'} (${chosen.length} hexes)`);
  } },
  addNode: { inside: true, run(c) {
    needLand();
    if (!war().rail) throw new Error('This campaign has no railway.');
    if (c.kind != null && !NODE_KINDS().includes(c.kind)) throw new Error(`No kind "${c.kind}": ${NODE_KINDS().join(', ')}.`);
    const n = addStation(String(c.name || 'New station').trim(), c.lat, c.lon, c.kind === 'port');
    if (c.kind && n.kind !== c.kind) model.edit(n, `${n.name}: ${c.kind}`, o => { o.kind = c.kind; });
    return n.id;
  } },
  railLine: { inside: true, run(c) {
    needLand();
    const r = war().rail;
    if (!r) throw new Error('This campaign has no railway.');
    let last = null;
    for (const p of c.points || []) {
      let n;
      if (typeof p === 'string') n = pick('rail', p);
      else {
        const cell = L.cellOf(p[0], p[1]);
        if (cell < 0) throw new Error(`${p}: not on land in the war.`);
        // (As a click does: the node on the hex, a key city's station, else a waypoint.)
        n = r.nodes.find(m => L.nodeCell(m) === cell);
        const city = !n || n.bend ? model.index().cities.find(k => L.cellOf(k.lat, k.lon) === cell) : null;
        if (city) n = addStation(city.name, city.lat, city.lon);
        if (!n) {
          const at = L.written(cell), id = R.unique('bend', i => r.nodes.some(m => m.id === i));
          n = { id, name: 'Waypoint', lat: at[0], lon: at[1], kind: 'city', bend: true, country: land.countries[land.country[cell]] };
          const theatre = (last && last.theatre) || (r.nodes[0] || {}).theatre;
          if (theatre) n.theatre = theatre;
          model.insert(r.nodes, n, 'New waypoint');
        }
      }
      if (last && last !== n && !L.crossingOf(last.id, n.id) && !L.linked(last.id, n.id)) setLinks(L.links().concat([[last.id, n.id]]), `Track ${last.name} – ${n.name}`);
      last = n;
    }
  } },
  eraseLine: { inside: true, run(c) {
    needLand();
    const a = pick('rail', c.a).id, b = pick('rail', c.b).id;
    const line = L.drawnLines().segments.find(s => { const ids = s.pairs.flat(); return ids.includes(a) && ids.includes(b); });
    if (!line) throw new Error(`No line from ${c.a} to ${c.b}.`);
    liftTrack(line);
  } },
  // The globe and what is drawn over it, as the person sees them: the two canvases in one picture.
  shot: { run(c) {
    paint();
    const map = document.getElementById('map'), over = document.getElementById('over'), k = Math.min(1, (c.width || 1600) / map.width);
    const out = document.createElement('canvas');
    out.width = Math.round(map.width * k);
    out.height = Math.round(map.height * k);
    const ctx = out.getContext('2d');
    ctx.drawImage(map, 0, 0, out.width, out.height);         // (read in the same task as it was drawn: WebGL's picture is still there)
    ctx.drawImage(over, 0, 0, out.width, out.height);
    return out.toDataURL('image/jpeg', 0.85);
  } },
  audit: { run() {
    const a = S.check.answer;
    return {
      problems: (S.problems || []).map(p => ({ stop: !!p.stop, text: p.text, more: p.more, at: p.at })),
      game: a ? { ok: a.ok, stale: S.check.stale, errors: (a.errors || []).map(e => e.text), warnings: (a.warnings || []).map(w => w.text) } : null,
      orphans: S.orphans ? S.orphans.lines : [],
    };
  } },
  note: { run(c) {
    if (!Number.isFinite(c.lat) || !Number.isFinite(c.lon) || !String(c.text || '').trim()) throw new Error('A note needs lat, lon and text.');
    addNote('agent', c.lat, c.lon, c.text);
    return notes.length;
  } },
  clearNotes: { run(c) { return clearNotes(c.from); } },
  undo: { run() { const label = model.undoLabel(); if (!model.undo()) throw new Error('Nothing to undo.'); return label; } },
  redo: { run() { const label = model.redoLabel(); if (!model.redo()) throw new Error('Nothing to redo.'); return label; } },
  check: { async run() {
    while (S.check.busy) await sleep(100);
    await S.runCheck();
    while (S.check.busy) await sleep(100);
    if (S.check.error) throw new Error(S.check.error);
    const a = S.check.answer;
    return { ok: a.ok, errors: (a.errors || []).map(e => e.text), warnings: (a.warnings || []).map(w => w.text) };
  } },
  save: { async run() {
    if (!model.mine && !S.info.writeShipped) throw new Error('This is the mod\'s own campaign: the person saves it as their own copy (SAVE AS MY OWN COPY).');
    const a = await S.save();
    if (!a) throw new Error('Nothing was saved.');
    if (!a.ok) throw new Error(`The game refused the campaign: ${(a.errors || []).map(e => e.text).join(' | ')}`);
    return { ok: true, warnings: (a.warnings || []).map(w => w.text), baked: a.baked, ms: a.ms };
  } },
  // (The agent can't answer the page's question: a slot the page did not make stays as it is.)
  quicksave: { async run() { return S.quicksave(async () => false); } },
  quickload: { inside: true, run() { return S.quickload(); } },
};

// One command, one undo step: a refusal said on the way (the status bar's red line) stops it, and what it did is taken back.
async function run(c) {
  const op = c && OPS[c.op];
  if (!op) return { op: c && c.op, ok: false, error: `No command "${c && c.op}": ${Object.keys(OPS).join(', ')}.` };
  if (!model.C) return { op: c.op, ok: false, error: 'The page is still loading.' };
  const said = [], real = S.say;
  S.say = (text, stop) => { if (stop && text) said.push(text); real(text, stop); };
  try {
    let value;
    if (op.inside)
      model.batch(`Agent: ${c.op}${c.name ? ' ' + c.name : ''}`, () => {
        value = op.run(c);
        if (said.length) throw new Error(said[said.length - 1]);
      });
    else
      value = await op.run(c);
    return { op: c.op, ok: true, value };
  } catch (error) {
    return { op: c.op, ok: false, error: error.message };
  } finally {
    S.say = real;
  }
}

// ---- The link: polled, 700 ms while idle, 100 ms after commands, 3 s after a failure, not at all while the tab is hidden (two tabs
// would take each other's commands; the one in front has them) ----
let synced = '', timer = 0, busy = false;
export const link = { up: false };

async function sync() {
  timer = 0;
  if (busy || document.hidden) return;
  busy = true;
  let wait = 700;
  try {
    const state = JSON.stringify(snapshot());
    const reply = await fetch('/api/sync', { method: 'POST', headers: HEADERS, body: state === synced ? '' : state, cache: 'no-store' });
    if (!reply.ok) throw new Error(reply.statusText);
    synced = state;
    const { commands, needState } = await reply.json();
    if (needState) synced = '';     // (a host started since: it has nothing of this page yet)
    link.up = true;
    for (const message of commands || []) {
      const results = [];
      for (const c of Array.isArray(message.commands) ? message.commands : []) results.push(await run(c));
      await fetch('/api/results', { method: 'POST', headers: HEADERS, body: JSON.stringify({ id: message.id, results, page: snapshot() }), cache: 'no-store' });
      wait = 100;
    }
  } catch {
    link.up = false;
    wait = 3000;
  }
  busy = false;
  if (after) { const go = after; after = null; go(); return; }
  if (!document.hidden) timer = setTimeout(sync, wait);
}

export function startBridge() {
  if (timer || busy) return;
  document.addEventListener('visibilitychange', () => { if (!document.hidden && !timer && !busy) timer = setTimeout(sync, 0); });
  sync();
}
