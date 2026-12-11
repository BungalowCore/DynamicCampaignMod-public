// The campaign as the page holds it: the very object campaign.json parses to, edited in place and saved whole, so every key the page
// does not know passes through untouched and the file keeps its key order. Every change is a command with a short label, kept for
// undo and redo; the page draws and checks again when a listener hears of it.
//
// The interface (for every tool, the next builder's too):
//   model.run({ label, do(), undo() }, done)   the one way in: do() runs now (unless done: the change is already made, a brush stroke)
//   model.edit(obj, label, mutate)             mutate(obj) changes one object's own fields; undo puts the object back as it was, same
//                                              identity and key order. Give it the smallest object that holds the change (a base, a
//                                              force), never one that holds objects someone keeps a reference to (landWar)
//   model.insert(list, item, label, at)        puts an item in a list (at the end unless at), undone by taking it out
//   model.list(owner, key, label)              owner[key], made as one step when missing (the same array again on redo); insert into it
//   model.set(owner, key, value, label)        one field of an object set (value undefined: taken out), the object and every other value
//                                              kept as they are, so it is the way to change a field of the campaign itself (model.C) or of
//                                              anything others hold on to; undo puts the field back where it stood among the keys
//   model.remove(list, item, label)            takes an item out of a list, undone by putting it back where it was
//   model.batch(label, fn)                     every command fn() runs is one undo step; a throw in fn() undoes what it did and rethrows
//   model.amend(command)                       replaces the step on top with command (typing on in one field is one step)
//   model.undo(), model.redo(), model.undoLabel(), model.redoLabel(), model.canUndo(), model.canRedo(), model.depth() (steps to undo)
//   model.changes()                            steps between the page and the file as last saved (0: nothing to save)
//   model.mark(), model.markSaved(mark)        where the history stands; the file now holds the campaign as it was at that mark
//   model.on(listener)                         listener({ kind: 'load' | 'change' | 'saved' | 'rollback', label }); returns the way to stop
//                                              (rollback: a batch that threw took back what it had done)
//   model.index()                              bases by id, forces by name, corps (with their divisions and a place), rail nodes by id,
//                                              every division and every key city with the list it lives in (landWar's own or a region's)
//   model.fresh                                the objects made on this page since it loaded (a new base's id and kind may still change)
//   model.regions                              the campaign's sea regions file as an object ({ name, regions: [{ id, name, areas }] }), or
//                                              null when it names none: edited with the same commands, under the same undo
//   model.setRegions(obj, label)               puts a regions object in place (or null), one step
//   model.regionsChanged()                     whether the regions differ from what the host last read or wrote
//   model.regionsSavedAs(text)                 the regions text the host now holds (after a save that sent them)
//   model.hullNames, setHullNames(obj, label), hullNamesChanged(), hullNamesSavedAs(text)
//                                              hull_names.json beside the campaign, the same way (null: none)

export const clone = o => o === undefined ? undefined : JSON.parse(JSON.stringify(o));

// Puts an object back as it was, keeping its identity (the indexes and the selection hold it) and the key order of the copy.
export function restore(obj, was) {
  for (const k of Object.keys(obj))
    delete obj[k];
  Object.assign(obj, clone(was));
}

let done = [], undone = [], batch = null, savedTop = null, index = null, regionsSaved = 'null', hullNamesSaved = 'null';
const listeners = new Set();

function notify(kind, label) {
  index = null;
  for (const listener of listeners)
    listener({ kind, label });
}

function push(command) {
  done.push(command);
  undone = [];
  notify('change', command.label);
}

export const model = {
  C: null,               // the campaign object
  folder: '',            // its folder, as the host knows it
  mine: false,           // a player's own campaign (else one the mod ships)
  fresh: new WeakSet(),
  regions: null,         // the sea regions object (its own file beside the campaign folders), or null
  regionsFile: null,     // that file's name, as the host gave it
  sharedWith: [],        // the other campaigns naming the same file
  mapNames: { files: [], own: false },   // the map names files the campaign may name, and whether it has its own
  hullNames: null,       // its hull_names.json, or null: ((P2b) edited by the Tables window, setHullNames; saved with the campaign)
  sealSpots: null,       // ((P2a) its seal_spots.json (read only, no window edits it yet), or null

  load(campaign, meta) {
    model.C = campaign;
    model.folder = meta.folder;
    model.mine = !!meta.mine;
    model.regions = meta.regions || null;
    model.regionsFile = meta.regionsFile || null;
    model.sharedWith = meta.sharedWith || [];
    // ((Campaign editor 1.1, P1) The map names files the host found ({ files: [id], own: whether it has its own map_names.json }).)
    model.mapNames = meta.mapNames || { files: [], own: false };
    // ((Campaign editor 1.1, P1) The campaign's hull_names.json as the host read it, or null: read only, for the rules it is tied by.)
    model.hullNames = meta.hullNames || null;
    hullNamesSaved = JSON.stringify(model.hullNames);
    // ((Campaign editor 1.1, P2a) Its seal_spots.json as the host read it, likewise: the host's save takes both back (api.save's sidecars).)
    model.sealSpots = meta.sealSpots || null;
    regionsSaved = JSON.stringify(model.regions);
    model.fresh = new WeakSet();
    done = [];
    undone = [];
    batch = null;
    savedTop = null;
    notify('load');
  },

  run(command, already) {
    if (!already)
      command.do();
    if (batch)
      batch.push(command);
    else
      push(command);
  },

  edit(obj, label, mutate) {
    const before = clone(obj);
    mutate(obj);
    const after = clone(obj);
    if (JSON.stringify(before) === JSON.stringify(after))
      return false;
    model.run({ label, do: () => restore(obj, after), undo: () => restore(obj, before) }, true);
    return true;
  },

  insert(list, item, label, at) {
    const where = at == null ? list.length : at;
    model.run({ label, do: () => list.splice(where, 0, item), undo: () => list.splice(list.indexOf(item), 1) });
  },

  // The list owner[key], made (as one step, taken out again by undo) when the campaign has none yet. The new array is made once and
  // the same one put back on redo: an insert that follows holds this very array, and a fresh one on redo would leave the item in
  // the old one, out of the campaign, so a redo would save an empty list.
  list(owner, key, label) {
    if (owner[key])
      return owner[key];
    const list = [];
    model.run({ label: label || key, do: () => { owner[key] = list; }, undo: () => { delete owner[key]; } });
    return list;
  },

  // (A field taken out and put back by undo would come back last, and the file's key order with it: so undo puts it back in its old
  // place, the keys after it taken out and put back after it with the very values they hold.)
  set(owner, key, value, label) {
    const had = Object.prototype.hasOwnProperty.call(owner, key), was = owner[key];
    if (had ? value !== undefined && JSON.stringify(was) === JSON.stringify(value) : value === undefined)
      return false;
    const at = Object.keys(owner).indexOf(key);
    const put = v => { if (v === undefined) delete owner[key]; else owner[key] = v; };
    const back = () => {
      if (!had) { delete owner[key]; return; }
      if (key in owner) { owner[key] = was; return; }
      const after = Object.keys(owner).slice(at).map(k => [k, owner[k]]);
      for (const [k] of after) delete owner[k];
      owner[key] = was;
      for (const [k, v] of after) owner[k] = v;
    };
    model.run({ label, do: () => put(value), undo: back });
    return true;
  },

  remove(list, item, label) {
    const at = list.indexOf(item);
    if (at < 0)
      return;
    model.run({ label, do: () => list.splice(list.indexOf(item), 1), undo: () => list.splice(at, 0, item) });
  },

  batch(label, fn) {
    const outer = batch, steps = [];
    batch = steps;
    try {
      fn();
    } catch (error) {
      for (let i = steps.length - 1; i >= 0; i--)
        steps[i].undo();
      batch = outer;
      // (What was looked up halfway through may hold what was just taken back; the page draws what is there again.)
      if (steps.length && !outer) notify('rollback');
      else index = null;
      throw error;
    }
    batch = outer;
    if (!steps.length)
      return;
    const command = {
      label,
      do: () => { for (const s of steps) s.do(); },
      undo: () => { for (let i = steps.length - 1; i >= 0; i--) steps[i].undo(); },
    };
    if (batch)
      batch.push(command);
    else
      push(command);
  },

  // The step on top taken a little further (typing on in one field: the Texts window). It is replaced by one going from where the old one
  // started to where things are now, so undo still takes it back whole, and a save that began before it still counts it as not saved.
  amend(command) {
    if (batch || !done.length) return model.run(command, true);
    done[done.length - 1] = command;
    undone = [];
    notify('change', command.label);
  },

  undo() {
    const command = done.pop();
    if (!command)
      return false;
    command.undo();
    undone.push(command);
    notify('change', 'Undo: ' + command.label);
    return true;
  },

  redo() {
    const command = undone.pop();
    if (!command)
      return false;
    command.do();
    done.push(command);
    notify('change', 'Redo: ' + command.label);
    return true;
  },

  depth: () => done.length,
  canUndo: () => done.length > 0,
  canRedo: () => undone.length > 0,
  undoLabel: () => done.length ? done[done.length - 1].label : '',
  redoLabel: () => undone.length ? undone[undone.length - 1].label : '',

  changes() {
    if (savedTop === null)
      return done.length;
    const k = done.indexOf(savedTop);
    if (k >= 0)
      return done.length - 1 - k;
    const j = undone.indexOf(savedTop);
    if (j >= 0)
      return undone.length - j;
    return done.length + 1;            // (the saved state was undone and then written over: whatever is here differs from it)
  },

  // Where the history stands: taken when a save starts, so a change made while the host writes still counts as unsaved.
  mark: () => done.length ? done[done.length - 1] : null,
  markSaved(mark) {
    savedTop = mark === undefined ? model.mark() : mark;
    notify('saved');
  },

  setRegions(obj, label) {
    const before = model.regions;
    model.run({ label, do: () => { model.regions = obj; }, undo: () => { model.regions = before; } });
  },
  // (By their text: undo may bring back what was saved after all, and then nothing about them needs writing.)
  regionsChanged: () => JSON.stringify(model.regions) !== regionsSaved,
  regionsSavedAs(text) { regionsSaved = text; },

  // ((Campaign editor 1.1, P2b) hull_names.json likewise: the Tables window edits it, a whole new object a step (null: the file taken away),
  // and the page sends it with the check and the save only when it differs from what the host last read or wrote.)
  setHullNames(obj, label) {
    const before = model.hullNames;
    model.run({ label, do: () => { model.hullNames = obj; }, undo: () => { model.hullNames = before; } });
  },
  hullNamesChanged: () => JSON.stringify(model.hullNames) !== hullNamesSaved,
  hullNamesSavedAs(text) { hullNamesSaved = text; },

  on(listener) {
    listeners.add(listener);
    return () => listeners.delete(listener);
  },

  // ---- What the page looks things up by. Rebuilt after any change: a few hundred entries, cheaper than keeping them right. ----
  index() {
    if (index)
      return index;
    const C = model.C, war = C.landWar || {};
    index = { bases: new Map(), forces: new Map(), corps: new Map(), nodes: new Map(), divisions: [], listOf: new Map(), cities: [] };
    for (const b of C.bases || []) index.bases.set(b.id, b);
    for (const f of C.forces || []) if (!index.forces.has(f.name)) index.forces.set(f.name, f);
    for (const n of (war.rail && war.rail.nodes) || []) index.nodes.set(n.id, n);
    // (The game reads a front's own divisions and key cities as well as landWar's and the campaign's: OrderOfBattle, AllKeyCities.)
    for (const list of [war.divisions || [], ...(war.regions || []).map(r => r.divisions || [])])
      for (const d of list) { index.divisions.push(d); index.listOf.set(d, list); }
    for (const list of [C.keyCities || [], ...(war.regions || []).map(r => r.cities || [])])
      for (const k of list) { index.cities.push(k); index.listOf.set(k, list); }
    for (const c of war.corps || []) index.corps.set(c.id, { corps: c, id: c.id, name: c.name, side: c.side, nation: c.nation, echelon: c.echelon, parent: c.parent, divisions: [], at: null });
    for (const d of index.divisions) if (index.corps.has(d.corps)) index.corps.get(d.corps).divisions.push(d);
    for (const c of index.corps.values()) {
      const placed = c.divisions.filter(d => d.at);
      if (placed.length)
        c.at = [placed.reduce((s, d) => s + d.at[0], 0) / placed.length, placed.reduce((s, d) => s + model.cont(d.at[1]), 0) / placed.length];
    }
    return index;
  },

  base: id => model.index().bases.get(id),
  force: name => model.index().forces.get(name),

  // A longitude on the theatre's own run (continuous past 180, near the middle of its bounds).
  // (No campaign open (the start screen): near the middle of the globe's view, `freeMid` (app.js).)
  cont(lon) {
    const b = model.C && model.C.bounds, mid = b ? (b.lonMin + b.lonMax) / 2 : model.freeMid ? model.freeMid() : 0;
    return mid + ((((lon - mid + 180) % 360) + 360) % 360) - 180;
  },
  sideNo(id) {
    const s = model.C.sides || [];
    return s[0] && id === s[0].id ? 1 : s[1] && id === s[1].id ? 2 : 0;
  },
  // A side's colour, 1 blue or 2 red, by its id where it says ("blue", "red"), else by its place: the Pacific campaigns list red first,
  // and side numbers (sideNo) count the list.
  colourOfNo(n) {
    const s = (model.C.sides || [])[n - 1];
    return !s ? 0 : s.id === 'red' ? 2 : s.id === 'blue' ? 1 : n;
  },
  tint: id => model.colourOfNo(model.sideNo(id)),
  sideOf: id => (model.C.sides || []).find(s => s.id === id),
  sideName: id => (model.sideOf(id) || {}).name || id,
  startYear: () => new Date(model.C.start).getUTCFullYear(),
};
