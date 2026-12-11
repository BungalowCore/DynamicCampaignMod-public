// The flat page's edit files (tools/CampaignEditor, "Export edit"): a dcm-campaign-edit of version 1 or 2, the changes only, list by
// list, against the campaign as it was then. Loaded here onto the open campaign as one undo step, so the work done in the flat page is
// not lost. Its checks, its migration of version 1 and its orphans are the flat page's (editor.js, quicksave.js): an entry that matches
// nothing in the campaign any more is listed to the person and left out, never guessed at.

import { model, clone } from './model.js';
import { land, ownersChanged, cellsNow, cellsPut, cellsTidy } from './maps.js';
import { vocab } from './vocab.js';

export const EDIT_VERSION = 2;
const LISTS = ['bases', 'forces', 'divisions', 'corps', 'railNodes', 'cities', 'fleets'];
// (Forces and divisions were known by name, a second of a name as "Name #2", in the order the campaign lists them.)
const BY_NAME = new Set(['forces', 'divisions']);
const keyField = name => name === 'cities' ? 'name' : BY_NAME.has(name) ? '_key' : 'id';
const NAMES = { bases: 'base', forces: 'force', divisions: 'land unit', corps: 'corps', railNodes: 'rail node', cities: 'key city', fleets: 'fleet' };
const BLANK = { changed: {}, added: [], removed: [] };

const isRecord = v => !!v && typeof v === 'object' && !Array.isArray(v);
const isLink = l => Array.isArray(l) && l.length === 2 && l.every(id => typeof id === 'string');
const MIGRATIONS = { 1: e => ({ ...e, version: 2, bases: { ...BLANK, changed: e.bases || {} }, forces: { ...BLANK, changed: e.forces || {} }, railLinks: null, startCells: {} }) };

// (A base's weight is one of the game's three, BaseWeight: anything else is a damaged file, never put into the campaign.) ((P2a) The three
// from the host, vocab.js.)
const weightsSound = p => [...Object.values(p.changed ?? {}), ...(p.added ?? [])].every(b => b.weight == null || (vocab.baseWeights || []).includes(b.weight));

function partIsSound(p, name) {
  const names = keyField(name) === '_key' ? 'name' : keyField(name);
  return isRecord(p) && isRecord(p.changed ?? {}) && Array.isArray(p.added ?? []) && Array.isArray(p.removed ?? [])
    && Object.values(p.changed ?? {}).every(isRecord) && (p.added ?? []).every(i => isRecord(i) && typeof i[names] === 'string') && (p.removed ?? []).every(k => typeof k === 'string')
    && (name !== 'bases' || weightsSound(p));
}

function checked(e) {
  const broken = LISTS.find(name => (e[name] ?? null) !== null && !partIsSound(e[name], name));
  if (broken) throw new Error(`Its ${broken} part is damaged.`);
  const painted = e.startCells ?? {};
  if (!isRecord(painted) || !Object.values(painted).every(side => side === null || typeof side === 'string')) throw new Error('Its startCells part is damaged.');
  if ((e.railLinks ?? null) !== null && !(Array.isArray(e.railLinks) && e.railLinks.every(isLink))) throw new Error('Its railLinks part is damaged.');
  return e;
}

// The orphans a file carries (entries an earlier load could not place) are put back in, so each load tries them again: the campaign
// may have them by now. The file's own entries win.
function withOrphans(e) {
  const o = e.orphans;
  if (!isRecord(o)) return e;
  const out = { ...e, railLinks: e.railLinks ?? o.railLinks ?? null };
  if (o.startCells) out.startCells = { ...o.startCells, ...e.startCells };
  for (const name of LISTS) {
    if (!o[name]) continue;
    const mine = { ...BLANK, ...e[name] };
    out[name] = { changed: { ...o[name].changed, ...mine.changed }, added: [...(o[name].added || []), ...mine.added], removed: [...(o[name].removed || []), ...mine.removed] };
  }
  return out;
}

// The edit in today's version and shape, or an Error saying why it can't be read. (Whose campaign it is, is asked apart: the person may
// go on with another's.)
export function upgraded(e) {
  if (!isRecord(e) || e.format !== 'dcm-campaign-edit') throw new Error('That file is not an edit file of the campaign editor.');
  if (!Number.isInteger(e.version)) throw new Error('That edit says no version.');
  let out = e;
  while (out.version < EDIT_VERSION) {
    if (!MIGRATIONS[out.version]) throw new Error(`There is no way to read version ${out.version} of an edit.`);
    out = MIGRATIONS[out.version](out);
  }
  if (out.version !== EDIT_VERSION) throw new Error(`That edit is from a newer version of the editor (version ${out.version}).`);
  return checked(withOrphans(checked(out)));
}

// Whether a file names the open campaign: the flat page knew a campaign by its folder; the game knows it by its id ("bungalow.<folder>").
export function forThisCampaign(e) {
  const id = String(model.C.id || ''), names = [model.folder, id, id.replace(/^[^.]*\./, '')];
  return names.includes(e.campaign);
}

export function count(e) {
  let n = LISTS.reduce((sum, name) => { const p = { ...BLANK, ...e[name] }; return sum + Object.keys(p.changed).length + p.added.length + p.removed.length; }, 0);
  if (e.railLinks) n++;
  return n + (Object.keys(e.startCells || {}).length ? 1 : 0);
}

// A rail node's fields from a flat-page file, which carried tags: they become the one kind the game reads, port when they held port;
// a junction or a depot stays one unless the port tick was set; a waypoint's tags just go (as the flat page does today, oldNode).
export function nodeFields(fields, node) {
  const out = { ...fields };
  delete out._key;
  delete out._new;
  if (!('tags' in out)) return out;
  const tags = Array.isArray(out.tags) ? out.tags : [], bend = 'bend' in out ? !!out.bend : !!(node && node.bend);
  delete out.tags;
  if (!bend) {
    const kind = out.kind !== undefined ? out.kind : node && node.kind;
    if (tags.includes('port')) out.kind = 'port';
    else if (!kind || kind === 'port') out.kind = 'city';
  }
  return out;
}

// Each list as the file means it: where its items are, and what each is known by.
function lists() {
  const C = model.C, war = C.landWar, ix = model.index();
  const named = items => { const seen = {}, keys = new Map(); for (const i of items) { seen[i.name] = (seen[i.name] || 0) + 1; keys.set(i, seen[i.name] > 1 ? `${i.name} #${seen[i.name]}` : i.name); } return keys; };
  const out = {};
  out.bases = { items: C.bases, home: () => C.bases };
  out.forces = { items: C.forces, keys: named(C.forces), home: () => C.forces };
  out.divisions = war ? { items: ix.divisions.slice(), keys: named(ix.divisions), home: () => war.divisions, made: () => !war.divisions && { at: war, key: 'divisions' } } : null;
  out.corps = war ? { items: war.corps || [], home: () => war.corps, made: () => !war.corps && { at: war, key: 'corps' } } : null;
  out.railNodes = war && war.rail ? { items: war.rail.nodes || [], home: () => war.rail.nodes, made: () => !war.rail.nodes && { at: war.rail, key: 'nodes' } } : null;
  out.cities = { items: ix.cities.slice(), home: () => C.keyCities, made: () => !C.keyCities && { at: C, key: 'keyCities' } };
  out.fleets = { items: C.fleets || [], home: () => C.fleets, made: () => !C.fleets && { at: C, key: 'fleets' } };
  for (const [name, l] of Object.entries(out))
    if (l) l.keyOf = i => keyField(name) === '_key' ? l.keys.get(i) : i[keyField(name)];
  return out;
}

const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);

// Applies an edit (upgraded) onto the open campaign as one undo step. What matches nothing is not applied: returned as orphans, in the
// edit's own shape, with a line for the person each. Returns { applied: { list: n }, orphans, lines, already }.
export function apply(e, label) {
  const ix = model.index(), L = lists(), left = {}, lines = [], applied = {};
  let already = 0;
  const leftOf = name => (left[name] = left[name] || { changed: {}, added: [], removed: [] });
  const done = name => { applied[name] = (applied[name] || 0) + 1; };
  model.batch(label, () => {
    for (const name of LISTS) {
      const part = { ...BLANK, ...e[name] }, l = L[name];
      if (!count({ [name]: part })) continue;
      if (!l) {
        left[name] = part;
        lines.push(`${name}: ${count({ [name]: part })} entries, and this campaign has no ${name === 'railNodes' ? 'railway' : 'land war'}`);
        continue;
      }
      const byKey = new Map();
      for (const item of l.items) if (!byKey.has(l.keyOf(item))) byKey.set(l.keyOf(item), item);
      for (const [k, fields] of Object.entries(part.changed)) {
        const item = byKey.get(k);
        if (!item) { leftOf(name).changed[k] = fields; lines.push(`${NAMES[name]} ${k}: changed (${Object.keys(fields).join(', ')}), and there is no such ${NAMES[name]}`); continue; }
        const values = name === 'railNodes' ? nodeFields(fields, item) : fields;
        model.edit(item, `${item.name || k}`, o => { for (const [f, v] of Object.entries(values)) if (v === null) delete o[f]; else o[f] = clone(v); });
        done(name);
      }
      const removed = new Set();
      for (const k of part.removed) {
        const item = byKey.get(k);
        if (!item) { leftOf(name).removed.push(k); lines.push(`${NAMES[name]} ${k}: deleted, and there is no such ${NAMES[name]}`); continue; }
        // (A front's own divisions and key cities are taken from where they live.)
        model.remove(ix.listOf.get(item) || l.home(), item, `Delete ${item.name || k}`);
        removed.add(k);
        done(name);
      }
      for (const raw of part.added) {
        const item = name === 'railNodes' ? nodeFields(raw, null) : clone(raw);
        delete item._key;
        delete item._new;
        const k = keyField(name) === '_key' ? item.name : item[keyField(name)], there = removed.has(k) ? null : byKey.get(k);
        if (there) {
          // (Made since in the campaign itself, as the file has it: nothing to do. Anything else of that name stays: the game takes one.)
          const mine = clone(there);
          delete mine._key;
          if (same(mine, item)) { already++; continue; }
          leftOf(name).added.push(raw);
          lines.push(`${NAMES[name]} ${k}: added, and the campaign has another of that ${keyField(name) === 'id' ? 'id' : 'name'}`);
          continue;
        }
        const made = l.made && l.made();
        model.insert(made ? model.list(made.at, made.key, name) : l.home(), item, `New ${item.name || k}`);
        byKey.set(k, item);
        done(name);
      }
    }
    const war = model.C.landWar;
    if (e.railLinks) {
      if (war && war.rail) {
        const r = war.rail, before = r.links, after = clone(e.railLinks);
        if (!same(before, after)) model.run({ label: 'Rail links', do: () => { r.links = after; }, undo: () => { r.links = before; } });
        done('railLinks');
      } else {
        left.railLinks = e.railLinks;
        lines.push('rail: the whole list of lines, and this campaign has no railway');
      }
    }
    const painted = Object.entries(e.startCells || {});
    if (painted.length) {
      const fits = war && !land.none ? painted.filter(([id]) => land.byId.has(id)) : [];
      const lost = painted.filter(p => !fits.includes(p));
      if (lost.length) {
        left.startCells = Object.fromEntries(lost);
        lines.push(`front: ${lost.length} painted ${lost.length === 1 ? 'hex' : 'hexes'} ${war ? 'not on this campaign\'s land map' : 'and this campaign has no land war'}`);
      }
      if (fits.length) {
        // ((Campaign editor 1.1, P1) startCells kept whole before and after: the undo gives the campaign's own hexes back exactly, in
        // their order (maps.js cellsNow).)
        const before = cellsNow(), ids = fits.map(([id]) => id);
        war.startCells = war.startCells || {};
        for (const [id, v] of fits) if (v == null) delete war.startCells[id]; else war.startCells[id] = v;
        cellsTidy();
        const after = cellsNow();
        cellsPut(before);
        model.run({ label: 'Front', do: () => { cellsPut(after); ownersChanged(ids); }, undo: () => { cellsPut(before); ownersChanged(ids); } });
        applied.startCells = fits.length;
      }
    }
  });
  return { applied, orphans: left, lines, already };
}
