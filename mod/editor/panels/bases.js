// Bases: select one on the globe or in the list, drag it to move it (an airfield's runway moves with it), make a new port, naval base
// or airfield where you click (its side and nation from the ground there), edit every field with the flat editor's rules, delete one
// nothing names any more.

import { model, clone } from '../model.js';
import { land, landCellNear } from '../maps.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { esc, field, text, number, pick, tick, dot, byName, nationLabel } from './kit.js';
import { ask } from '../dialog.js';
import { choices, vocab } from '../vocab.js';

// ((P2a) A base's kinds and weights are the loader's (BaseKind, BaseWeight: from the host, vocab.js); the page keeps the words it shows, in
// the order it shows them.)
const KIND_WORDS = { NavalBase: 'Naval base', Port: 'Port', AirBase: 'Airfield' };
const NEW_WORDS = { Port: 'New port', AirBase: 'New airfield', NavalBase: 'New naval base' };
const WEIGHT_WORDS = { key: 'key', major: 'major', minor: 'minor' };
const uniques = values => [...new Set(values.filter(Boolean))];

export const bases = {
  title: 'Bases',
  html() {
    const C = model.C, b = S.selected && S.selected.kind === 'base' ? S.selected.ref : null;
    const all = (C.bases || []).slice().sort(byName), q = (S.baseQuery || '').toLowerCase();
    const list = all.map(x => `<div class="row${x === b ? ' sel' : ''}" data-base="${esc(x.id)}" data-drag="base" style="${q && !rowText(x).includes(q) ? 'display:none' : ''}">${dot(x.side)}<span class="name" title="${esc(x.name)}">${esc(x.name)}</span><small>${x.kind === 'AirBase' ? 'airfield' : x.depot ? 'depot' : esc(R.weightOf(x))}</small></div>`).join('');
    const search = `<input class="search" type="text" placeholder="Search" data-search value="${esc(S.baseQuery || '')}">`;
    const placing = k => S.placing === k ? ' on' : '';
    if (!b)
      return `
        <div class="note">Drag a base to move it. New bases take their side and nation from the ground under them: choose one, then click the globe.</div>
        <div class="tiles">${choices('baseKinds', NEW_WORDS).map(([k, word]) => `<div class="tile${placing(k)}" data-place="${esc(k)}">${esc(word)}</div>`).join('')}</div>
        <h4>All bases · ${all.length}</h4>${search}${list}`;
    const side = model.sideOf(b.side) || { nations: [] }, fresh = model.fresh.has(b);
    const here = (C.forces || []).filter(f => f.base === b.id).sort(byName);
    const nations = uniques([...C.sides.flatMap(s => s.nations || []), b.nation]);
    const ports = C.bases.filter(p => p.kind !== 'AirBase' && p.side === b.side).sort(byName);
    const depots = C.bases.filter(p => p.depot && p.side === b.side && p !== b).sort(byName);
    const fleetsHere = (C.fleets || []).filter(f => f.base === b.id).map(f => f.name);
    const why = R.whyNotRemoved('base', b);
    // ((Campaign editor 1.1, P1) No Shipyard tick: the loader sets every base's "shipyard" from "yards" (CampaignDefinition.Load,
    // b.shipyard = IsYard), so a tick here changed nothing in the game. The yards get their own table.)
    return `
      <h4>${esc(R.kindName(b.kind))}${fleetsHere.length ? ' · fleet base of ' + esc(fleetsHere.join(', ')) : ''}</h4>
      ${field('Name', text('name', b.name))}
      ${fresh ? field('Id', text('id', b.id)) + field('Kind', pick('kind', choices('baseKinds', KIND_WORDS), b.kind)) : ''}
      ${field('Side', pick('side', C.sides.map(s => [s.id, s.name]), b.side))}
      ${field('Nation', pick('nation', nations.map(n => [n, nationLabel(n)]), b.nation))}
      ${field('Weight', pick('weight', choices('baseWeights', WEIGHT_WORDS), R.weightOf(b)))}
      ${field('Income', number('income', b.income || 0))}
      ${b.kind === 'AirBase'
        ? field('Port', pick('port', [['', 'None']].concat(ports.map(p => [p.id, p.name])), b.port || ''))
        : field('Supplied from', pick('supplyFrom', [['', 'the nearest depot']].concat(depots.map(p => [p.id, p.name])), b.supplyFrom || ''))}
      <div class="two" style="margin:6px 0">${tick('depot', 'Depot', !!b.depot)}${tick('homeland', 'Homeland', !!b.homeland)}${tick('captured', 'Taken at the start', !!b.captured)}</div>
      ${b.kind === 'AirBase' && b.port ? tick('colocated', 'One marker with its port, at any distance', b.colocated === true) : ''}
      ${supplyBlock(b)}
      ${b.kind === 'AirBase' ? fieldBlock(b) : ''}
      <h4>Forces here · ${here.length}</h4>
      ${here.map(f => `<div class="row" data-force="${esc(f.name)}" data-drag="force"><span class="name">${esc(f.name)}</span><small>${f.type === 'Air' ? 'squadron' : (f.units || []).length + ' classes'}</small></div>`).join('') || '<div class="note">None.</div>'}
      <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px"><div class="tile" data-newforce>New force here</div><div class="tile${why ? ' off' : ''}" data-delete ${why ? `title="${esc(why)}"` : ''}>Delete base</div>${R.groundTemplates().length ? '<div class="tile" data-newforce="Ground">New ground force here</div>' : ''}</div>
      <h4>All bases</h4>${search}${list}`;
  },

  click(t, d) {
    const C = model.C, b = S.selected && S.selected.kind === 'base' ? S.selected.ref : null;
    if (d.place) {
      S.placing = S.placing === d.place ? null : d.place;
      S.say(S.placing ? `Click the globe where the new ${R.kindName(S.placing).toLowerCase()} stands. Esc to stop.` : '');
      S.openPanel();
      return true;
    }
    if (b && placesClick(b, d)) return true;
    if ('tick' in d && b) {
      const key = d.tick, on = !b[key];
      if (key === 'depot' && !on) { const no = R.depotInUse(b); if (no) return S.say(no, true), true; }
      const words = { depot: on ? 'a depot' : 'no depot', homeland: on ? 'homeland' : 'not homeland', captured: on ? 'taken at the start' : 'not taken at the start' };
      // (No longer a depot: its old "convoys" and "escorts", which Validate refuses on any other base, go with it in the same step.)
      model.edit(b, `${b.name}: ${words[key] || key}`, o => { if (on) o[key] = true; else delete o[key]; if (key === 'depot' && !on) { delete o.convoys; delete o.escorts; } });
      return true;
    }
    if ('newforce' in d && b) {
      // ((Campaign editor 1.1, P1) A ground force stands at any base of its side (Validate asks a base's kind only of ships and squadrons),
      // its battalions the campaign's "ground" "units".)
      const ground = d.newforce === 'Ground';
      const name = R.uniqueName(ground ? 'New ground force' : 'New force', n => C.forces.some(f => f.name === n));
      const force = { name, side: b.side, base: b.id, type: ground ? 'Ground' : b.kind === 'AirBase' ? 'Air' : 'Surface', units: [] };
      model.insert(C.forces, force, `New force at ${b.name}`);
      model.fresh.add(force);
      S.setTool('forces');
      S.select('force', force, false);
      S.say(ground ? 'A ground force needs battalions: add them from the campaign\'s ground units below.' : 'A force needs ships or aircraft: add them from the game\'s list below.');
      return true;
    }
    if ('delete' in d && b) {
      deleteBase(b);
      return true;
    }
    return false;
  },

  change(t) {
    const b = S.selected && S.selected.kind === 'base' ? S.selected.ref : null, key = t.dataset.key;
    if (!b || !key) return false;
    const v = t.value, refuse = no => (S.say(no, true), true);
    if (key === 'startShare' || key === 'addStore' || key.startsWith('store.') || key.startsWith('field.') || key === 'aircraftCapacity') return placesChange(b, key, v, refuse);
    switch (key) {
      case 'name': {
        const no = R.badName(v);
        if (no) return refuse(no);
        // (A base made this session whose id wasn't typed follows its name, while nothing names it yet: the
        // name's own letters, made unique, under the id rule (R.baseIdRefused).)
        const follow = model.fresh.has(b) && !idTyped.has(b) ? followId(b, v.trim()) : null;
        model.edit(b, `Rename ${b.name}`, o => { o.name = v.trim(); if (follow) o.id = follow; });
        return true;
      }
      case 'id': {
        const no = R.baseIdRefused(b, v);
        if (no) return refuse(no);
        model.edit(b, `${b.name}: id ${v}`, o => { o.id = v; });
        idTyped.add(b);
        return true;
      }
      case 'kind': {
        const no = R.kindRefused(b);
        if (no) return refuse(no);
        model.edit(b, `${b.name}: ${R.kindName(v).toLowerCase()}`, o => {
          o.kind = v;
          if (v !== 'AirBase') { delete o.port; delete o.colocated; delete o.field; }
        });
        return true;
      }
      case 'side': return setSide(b, v), true;
      case 'nation': model.edit(b, `${b.name}: ${v}`, o => { o.nation = v; }); return true;
      case 'weight': model.edit(b, `${b.name}: ${v}`, o => { o.weight = v; }); return true;
      case 'income': {
        const no = R.wholeNumber(v);
        if (no) return refuse(no);
        model.edit(b, `${b.name}: income ${+v}`, o => { o.income = +v; });
        return true;
      }
      case 'port': {
        const no = R.portRefused(b, v);
        if (no) return refuse(no);
        model.edit(b, v ? `${b.name}: port ${model.base(v).name}` : `${b.name}: no port`, o => { if (v) o.port = v; else delete o.port; });
        return true;
      }
      case 'supplyFrom': {
        const no = R.supplyFromRefused(b, v);
        if (no) return refuse(no);
        model.edit(b, v ? `${b.name}: supplied from ${model.base(v).name}` : `${b.name}: supplied from the nearest depot`, o => { if (v) o.supplyFrom = v; else delete o.supplyFrom; });
        return true;
      }
    }
    return false;
  },

  input(t) {
    if (!('search' in t.dataset)) return false;
    S.baseQuery = t.value;
    const q = t.value.toLowerCase();
    for (const row of t.parentElement.querySelectorAll('.row[data-base]')) {
      const x = model.base(row.dataset.base);
      row.style.display = !q || (x && rowText(x).includes(q)) ? '' : 'none';
    }
    return true;
  },
};

const rowText = x => `${x.name} ${x.id} ${x.nation || ''} ${R.kindName(x.kind)}`.toLowerCase();

// ======== (Campaign editor 1.1, P2c) A base's supply and war aims, an airfield's field in battle ========
// (tools/GlobeEditor/places.html, P2c.) Each key as CampaignDefinition loads it (CD: CampaignDefinition.cs), each
// refusal the loader's, named beside it; a key the base lacks is written only when one is set; every change is one undo step (model.edit of
// the base, or model.set of the campaign's "outposts"), and undo gives the base back exactly.
// (The supply classes are the host's, vocab "supplyClasses"; the page keeps only the words it shows.)
const STORE_WORDS = { AirToAir: 'Air-to-air', SurfaceToAir: 'Surface-to-air', AntiShip: 'Anti-ship', LandAttack: 'Land attack', AirToGround: 'Air-to-ground', Torpedo: 'Torpedo',
  AntiSubmarine: 'Anti-submarine', Bomb: 'Bomb', Rocket: 'Rocket', LightShell: 'Light shell', HeavyShell: 'Heavy shell', Sonobuoy: 'Sonobuoy', Countermeasure: 'Countermeasure' };
const storeWord = k => STORE_WORDS[k] || k;
const pct = v => `${Math.round(v * 100)}`;
const own = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
const fieldOf = b => (b.field && typeof b.field === 'object' ? b.field : {});
const outpostsOf = side => { const o = model.C.outposts; return o && typeof o === 'object' && Array.isArray(o[side]) ? o[side] : []; };
const degrees = (v, pos, neg) => `${Math.abs(v).toFixed(4)}° ${v < 0 ? neg : pos}`;
const placeText = (lat, lon) => { const e = ((model.cont(lon) + 540) % 360) - 180; return `${degrees(lat, 'N', 'S')}, ${degrees(e, 'E', 'W')}`; };

function supplyBlock(b) {
  const stores = b.stores && typeof b.stores === 'object' ? b.stores : {}, classes = (vocab.supplyClasses || []).filter(k => !own(stores, k));
  const share = typeof b.startShare === 'number' && b.startShare !== 0 ? R.sharePercent(b.startShare) : own(b, 'startShare') ? b.startShare : '';
  const s = vocab.startShare || {}, others = model.C.sides.filter(x => x.id !== b.side), not = Array.isArray(b.notObjectiveFor) ? b.notObjectiveFor : [];
  // (Supply.StartShareOf: "startShare" above 0, else 55 % for a base taken before the start, else a draw of 30 to 60 % by the campaign's seed.)
  const blank = `Blank or 0: the game draws ${pct(s.min)} to ${pct(s.max)} %, or ${pct(s.taken)} % if the base was taken before the start.${b.captured ? ` This one was: ${pct(s.taken)} %.` : ''}`;
  return `
      <h4>Supply and war aims</h4>
      ${field('Stocks at the start', `<span class="withUnit"><input type="number" step="any" min="0" max="100" data-key="startShare" value="${esc(share)}" placeholder="drawn"><small>% of its target</small></span>`)}
      <div class="note sub">${esc(blank)}</div>
      <div class="field"><label>Extra stores</label><span></span></div>
      <div class="chips stores">${Object.entries(stores).map(([k, n]) => `<span class="st" title="${esc(storeWord(k))}"><span>${esc(storeWord(k))}</span><input type="number" step="1" min="1" data-key="store.${esc(k)}" value="${esc(n)}"><i class="x" data-act="unStore" data-arg="${esc(k)}" title="Take it out">×</i></span>`).join('')}`
        + (classes.length ? `<select class="chipadd" data-key="addStore"><option value="">+ class</option>${classes.map(k => `<option value="${esc(k)}">${esc(storeWord(k))}</option>`).join('')}</select>` : '') + `</div>
      <div class="note sub">Each adds to the base's stock target, so supply keeps it filled to the higher total. A whole number above 0.</div>
      ${others.length ? field('Not a target for', others.map(x => tick('nof.' + x.id, x.name, not.includes(x.id))).join('')) : ''}
      ${outpostTick(b)}
      <div class="note sub">Not a target: never a victory objective or a landing target of that side. Outposts: a side with any has its homeland spared big landings, but on these.</div>`;
}

// ((P2c review) The outpost tick. An airfield whose port is an outpost is one through it (EnemyLandingPlaces.Outpost, EnemyLandingPlaces.cs:35-36):
// shown ticked and greyed, and its own id never written beside its port's.)
const viaPort = b => b.port && outpostsOf(b.side).includes(b.port) && !outpostsOf(b.side).includes(b.id) ? model.base(b.port) : null;
function outpostTick(b) {
  const port = viaPort(b), side = model.sideName(b.side);
  if (port) return `<div class="check on off" title="Untick its port to change it"><i></i>${esc(`Outpost of ${side}, through its port ${port.name}`)}</div>`;
  return tick('outpost', `Outpost of ${side}`, outpostsOf(b.side).includes(b.id));
}

// The model and variant a field with none of its own stands as, by its base's nation (BattleFields.ModelOf, BattleFields.cs:52-99), in words.
function byNation(b) {
  switch (b.nation) {
    case 'Japan': return { unit: 'airfield_small_1', variant: 'Variant5', words: 'airfield_small_1, Variant5' };
    case 'China': return { unit: 'airfield_small_1', variant: 'Variant3', words: 'airfield_small_1, Variant3 (Variant4 with naval aviation there)' };
    case 'Soviet': return { unit: 'wp_airbase_4', variant: 'Default', words: 'wp_airbase_4 (wp_airbase_3 when every aircraft there is small)' };
    default: return { unit: 'airfield_small_1', variant: 'Default', words: 'airfield_small_1' };
  }
}

function fieldBlock(b) {
  const f = fieldOf(b), models = vocab.airbaseModels || [], nation = byNation(b);
  const unit = typeof f.unit === 'string' && f.unit.trim() ? f.unit.trim() : '';
  const shown = unit || nation.unit, known = models.find(m => m.unit === unit), facts = (R.unitInfo(shown) || {}).airbase;
  const modelOptions = [['', `By nation: ${nation.unit}`]].concat(models.map(m => [m.unit, m.unit]));
  if (unit && !known) modelOptions.push([unit, `${unit} (not the game's)`]);
  // (Variant: left out, Default for a model of the campaign's, the nation's own for none, BattleFields.ModelOf.)
  const variant = f.variant == null ? '' : String(f.variant), blankVariant = unit ? 'Default' : nation.variant;
  let variantControl;
  if (facts && facts.variants && facts.variants.length) {
    const opts = [['', `The game's: ${blankVariant}`]].concat(facts.variants.map(x => [x.id, x.nation ? `${x.id} · ${x.nation}` : x.id]));
    if (variant && !facts.variants.some(x => x.id === variant)) opts.push([variant, `${variant} (not the model's)`]);
    variantControl = pick('field.variant', opts, variant);
  } else variantControl = `<input type="text" data-key="field.variant" value="${esc(variant)}" placeholder="${esc(blankVariant)}">`;
  const heading = typeof f.heading === 'number' ? f.heading : '';
  const placed = typeof f.lat === 'number' && typeof f.lon === 'number';
  // (FieldLimits.Of: "aircraftCapacity" above 0, else two thirds of its model's room, of 48 with no model of its own; the nation's default
  // model does not count there.)
  const room = unit ? (R.unitInfo(unit) || {}).airbase : null, noModel = vocab.fieldNoModelRoom;
  const limit = unit ? (room && room.room > 0 ? Math.floor(room.room * 2 / 3) : room ? Math.floor(noModel * 2 / 3) : null) : Math.floor(noModel * 2 / 3);
  const roomWords = unit ? (room ? (room.room > 0 ? `two thirds of ${unit}'s ${room.room}: ${limit}.` : `${unit} has no room of its own: two thirds of ${noModel}, ${limit}.`) : `two thirds of ${unit}'s own room.`)
    : `two thirds of ${noModel}, as for every field with no model of its own: ${limit}.`;
  const small = known && !known.takesLarge ? ` ${unit} takes no large aircraft: with one based there the game puts wp_airbase_4 in its place.` : '';
  return `
      <h4>The field in battle</h4>
      ${field('Airbase model', pick('field.unit', modelOptions, unit))}
      ${field('Variant', variantControl)}
      ${field('Runway heading', `<span class="withUnit"><input type="number" step="any" min="0" max="360" data-key="field.heading" value="${esc(heading)}" placeholder="0"><small>° · 0 to 360, true</small></span>`)}
      ${field('Runway middle', `<span class="value">${esc(placeText(placed ? f.lat : b.lat, placed ? f.lon : b.lon))}${placed ? `<br><small class="dim link" data-act="runwayHome" title="The runway's middle at the base's own place">PUT IT AT THE BASE</small>` : ' <small class="dim">· the base\'s own</small>'}</span>`)}
      <div class="note sub">Blank model: the game picks one by nation, here ${esc(nation.words)}.${esc(small)} Blank place: the base's own. On the globe: drag the square to move the runway (at most ${esc(vocab.fieldMostOffNm)} nm from the base), the ring to turn it.</div>
      ${field('Aircraft room', `<span class="withUnit"><input type="number" step="1" data-key="aircraftCapacity" value="${esc(own(b, 'aircraftCapacity') ? b.aircraftCapacity : '')}" placeholder="${esc(limit == null ? '' : limit)}"><small>aircraft</small></span>`)}
      ${own(b, 'aircraftCapacity') && !(b.aircraftCapacity > 0) ? `<div class="note sub warn">${esc(`${b.aircraftCapacity}: the game reads this as blank: ${limit == null ? `two thirds of ${unit}'s own room` : limit}.`)}</div>` : ''}
      <div class="note sub">How many of the player's aircraft the field is meant for. Blank: ${esc(roomWords)}</div>`;
}

// A base's field changed in one step: made with its first key, taken away with its last when the page emptied it (BaseDefinition.field: none
// is every default).
function editField(b, label, fn) {
  model.edit(b, label, o => {
    const had = o.field && typeof o.field === 'object', f = had ? o.field : {}, empty = !Object.keys(f).length;
    fn(f);
    if (Object.keys(f).length) o.field = f;
    else if (had && !empty) delete o.field;
  });
}

function placesClick(b, d) {
  const C = model.C;
  if (d.tick === 'colocated') {
    const no = b.colocated === true ? null : R.colocatedRefused(b);
    if (no) return S.say(no, true), true;
    model.edit(b, `${b.name}: ${b.colocated === true ? 'its own marker' : 'one marker with its port'}`, o => { if (o.colocated === true) delete o.colocated; else o.colocated = true; });
    return true;
  }
  if (d.tick && d.tick.startsWith('nof.')) {
    const side = d.tick.slice(4), list = Array.isArray(b.notObjectiveFor) ? b.notObjectiveFor : [], on = !list.includes(side);
    const no = on ? R.notObjectiveRefused(b, side) : null;
    if (no) return S.say(no, true), true;
    // (An emptied list goes: BaseDefinition reads none as every side's target.)
    model.edit(b, `${b.name}: ${on ? 'not' : 'again'} a target for ${model.sideName(side)}`, o => {
      const next = on ? list.concat([side]) : list.filter(x => x !== side);
      if (next.length) o.notObjectiveFor = next; else delete o.notObjectiveFor;
    });
    return true;
  }
  if (d.tick === 'outpost') {
    const side = b.side, no = R.outpostRefused(b, side), port = viaPort(b);
    if (no) return S.say(no, true), true;
    if (port) return S.say(`${b.name} is an outpost through its port ${port.name}: untick the port to change it.`, true), true;
    const list = outpostsOf(side), on = !list.includes(b.id), all = C.outposts && typeof C.outposts === 'object' ? clone(C.outposts) : {};
    // ((P2c review) A port made one takes its airfields' own ids out: they are outposts through it, EnemyLandingPlaces.Outpost.)
    const fields = on ? (C.bases || []).filter(x => x.port === b.id).map(x => x.id) : [];
    const next = on ? list.filter(x => !fields.includes(x)).concat([b.id]) : list.filter(x => x !== b.id);
    if (next.length) all[side] = next; else delete all[side];
    // (One step on the campaign's "outposts", its other sides kept; the last outpost taken, the side's entry and an empty list go.)
    model.set(C, 'outposts', Object.keys(all).length ? all : undefined, `${b.name}: ${on ? 'an' : 'no'} outpost of ${model.sideName(side)}`);
    if (on && list.length === 0) S.say(`${model.sideName(side)} has an outpost now: its homeland is spared big landings, but on its outposts.`);
    return true;
  }
  if (d.act === 'unStore') {
    model.edit(b, `${b.name}: no extra ${storeWord(d.arg).toLowerCase()} stores`, o => {
      if (!o.stores || !own(o.stores, d.arg)) return;
      delete o.stores[d.arg];
      if (!Object.keys(o.stores).length) delete o.stores;
    });
    return true;
  }
  if (d.act === 'runwayHome') {
    editField(b, `${b.name}: the runway at the base`, f => { delete f.lat; delete f.lon; });
    return true;
  }
  return false;
}

function placesChange(b, key, v, refuse) {
  if (key === 'startShare') {
    const r = R.startShareOf(v);
    if (r.refused) return refuse(r.refused);
    model.edit(b, `${b.name}: stocks at the start ${r.value === undefined ? 'drawn' : R.sharePercent(r.value) + ' %'}`, o => { if (r.value === undefined) delete o.startShare; else o.startShare = r.value; });
    return true;
  }
  if (key === 'addStore') {
    if (!v) return true;
    if (!(vocab.supplyClasses || []).includes(v)) return refuse(`${v} is none of the supply classes.`);
    if (b.stores && own(b.stores, v)) return true;
    // (A store is a count above 0, CD:612-614: it comes in at 1, its count typed in its chip.)
    model.edit(b, `${b.name}: extra ${storeWord(v).toLowerCase()} stores`, o => { o.stores = Object.assign(o.stores && typeof o.stores === 'object' ? o.stores : {}, { [v]: 1 }); });
    S.say(`${storeWord(v)} added at 1: type its count in its chip.`);
    return true;
  }
  if (key.startsWith('store.')) {
    const k = key.slice(6), no = R.storeCountRefused(v);
    if (no) return refuse(no);
    model.edit(b, `${b.name}: ${+v} ${storeWord(k).toLowerCase()} stores`, o => { o.stores = o.stores && typeof o.stores === 'object' ? o.stores : {}; o.stores[k] = +v; });
    return true;
  }
  if (key === 'aircraftCapacity') {
    const s = String(v).trim();
    // ((P2c review) Any whole number the loader reads into its int: 0 or less is read as blank, FieldLimits.Of, and the window says so.)
    if (s !== '' && !(Number.isInteger(+s) && Math.abs(+s) <= 2147483647)) return refuse('That is a whole number.');
    model.edit(b, `${b.name}: room for ${s === '' ? 'the game\'s number of' : +s} aircraft`, o => { if (s === '') delete o.aircraftCapacity; else o.aircraftCapacity = +s; });
    return true;
  }
  switch (key) {
    case 'field.unit': {
      const no = R.fieldModelRefused(v);
      if (no) return refuse(no);
      editField(b, `${b.name}: ${v || 'the nation\'s'} airbase in battle`, f => { if (v) f.unit = v; else delete f.unit; });
      return true;
    }
    case 'field.variant': {
      // (Read trimmed, BattleFields.ModelOf; a blank one is none, Default or the nation's: the page never writes the empty variant the loader
      // refuses, CD:1294-1295.)
      const s = String(v).trim();
      editField(b, `${b.name}: variant ${s || 'the game\'s'}`, f => { if (s) f.variant = s; else delete f.variant; });
      return true;
    }
    case 'field.heading': {
      const r = R.headingOf(v);
      if (r.refused) return refuse(r.refused);
      editField(b, `${b.name}: runway heading ${r.value === undefined ? 'the game\'s' : r.value + '°'}`, f => { if (r.value === undefined) delete f.heading; else f.heading = r.value; });
      return true;
    }
  }
  return false;
}

// ((P2c) The chosen airfield's runway dragged on the globe: its middle moved (inside the theatre, within MostOffNm of the base, CD:1300-1302),
// or turned to where the ring was let go (its heading a whole degree of true bearing, 0 to 359).)
export function moveRunway(b, lat, lon) {
  const no = R.runwayPlaceRefused(b, lat, lon);
  if (no) return S.say(no, true);
  editField(b, `${b.name}: the runway moved`, f => { f.lat = Math.round(lat * 1e4) / 1e4; f.lon = Math.round(model.cont(lon) * 1e4) / 1e4; });
}
export function turnRunway(b, heading) {
  const h = ((Math.round(heading) % 360) + 360) % 360;
  editField(b, `${b.name}: runway heading ${h}°`, f => { f.heading = h; });
}
// The runway's middle as the game places it (BattleFields.PlaceOf: the field's own place, else the base's), and its heading (none: 0).
export function runwayOf(b) {
  const f = fieldOf(b), placed = typeof f.lat === 'number' && typeof f.lon === 'number';
  return { lat: placed ? f.lat : b.lat, lon: placed ? f.lon : b.lon, heading: typeof f.heading === 'number' ? f.heading : 0 };
}
// The bearing from one place to another, degrees from true north (for the ring handle).
export function bearing(from, to) {
  const r = Math.PI / 180, a = from[0] * r, b = to[0] * r, dl = (model.cont(to[1]) - model.cont(from[1])) * r;
  const y = Math.sin(dl) * Math.cos(b), x = Math.cos(a) * Math.sin(b) - Math.sin(a) * Math.cos(b) * Math.cos(dl);
  return ((Math.atan2(y, x) / r) + 360) % 360;
}

// ((Campaign editor 1.1, P1) A base deleted. A saved game holding a base the campaign no longer has is refused (CampaignSave.Read) unless
// "removedBases" names the base its own go to (State/SaveMigration: its groups, ships, squadrons, refits and troops there, or, that base
// not held by their side, to the side's nearest of its kind). So the page asks where, the likeliest base first; the entry and the delete
// are one undo step. A base made on this page since it opened was never in a saved game: nothing to ask. `to`: the answer given already
// (the bridge's), null for none, undefined to ask.)
export async function deleteBase(b, to) {
  const C = model.C, why = R.whyNotRemoved('base', b);
  if (why) return S.say(why, true);
  const choices = model.fresh.has(b) ? [] : R.removedToChoices(b);
  if (to === undefined && choices.length) {
    const pick = { label: 'Its own go to', options: choices.map(x => [x.id, `${x.name} · ${model.sideName(x.side)}`]), value: choices[0].id };
    const answer = await ask({ title: `Delete ${b.name}`, pick, answers: ['DELETE, ITS OWN GO THERE', 'DELETE ONLY', 'CANCEL'],
      text: `A saved game made with ${b.name} on the map loads only if the campaign says where its ships, squadrons and troops go. Deleted without it, the game refuses those saves.` });
    if (answer !== 0 && answer !== 1) return;
    to = answer === 0 ? pick.value : null;
    // (The window was open: whatever changed meanwhile, the base must still go and the base named still be there.)
    if (!C.bases.includes(b)) return;
    const again = R.whyNotRemoved('base', b);
    if (again) return S.say(again, true);
    if (to && (!model.base(to) || to === b.id)) return S.say('That base is no longer there: nothing was deleted.', true);
  }
  if (S.selected && S.selected.ref === b) S.selected = null;
  model.batch(`Delete ${b.name}`, () => {
    model.remove(C.bases, b, `Delete ${b.name}`);
    if (to) {
      if (C.removedBases) model.set(C.removedBases, b.id, to, `${b.name}'s own go to ${model.base(to).name}`);
      else model.set(C, 'removedBases', { [b.id]: to }, `${b.name}'s own go to ${model.base(to).name}`);
    }
  });
  if (to) S.say(`${b.name} deleted: in saved games its own go to ${model.base(to).name}.`);
}

// A port and the airfields that name it change side together, one undo step; a nation the new side doesn't have becomes its first.
export function setSide(b, side) {
  if (side === b.side) return;
  const no = R.sideHeld(b);
  if (no) return S.say(no, true);
  const group = R.baseGroup(b), nations = (model.sideOf(side) || {}).nations || [], old = model.sideName(b.side);
  let dropped = false;
  model.batch(`${b.name} to ${model.sideName(side)}`, () => {
    // ((P2c review) No longer an outpost of the side it leaves, in the same step: R.dropOutposts.)
    dropped = R.dropOutposts(group, side, `${b.name}: no outpost of its old side`);
    for (const x of group)
      model.edit(x, `${x.name} to ${model.sideName(side)}`, y => {
        y.side = side;
        if (!nations.includes(y.nation)) y.nation = nations[0];
        // ((P2c) Never spared from its own side, CD:617-618: the new side leaves its "notObjectiveFor", the list with its last side.)
        if (Array.isArray(y.notObjectiveFor) && y.notObjectiveFor.includes(side)) {
          const rest = y.notObjectiveFor.filter(s => s !== side);
          if (rest.length) y.notObjectiveFor = rest; else delete y.notObjectiveFor;
        }
      });
  });
  const others = group.filter(x => x !== b).map(x => x.name);
  if (others.length || dropped) S.say(`${others.length ? `${others.join(', ')} went with it.` : ''}${dropped ? ` No longer an outpost of ${old}.` : ''}`.trim());
}

// (The bases whose id was typed by hand: theirs never follows the name again.)
const idTyped = new WeakSet();
// The id a fresh base's new name gives it, or null to keep its own: one nothing names, the name with a letter or digit, free.
function followId(b, name) {
  const base = R.slug(name);
  if (!base || R.usedBy(b.id, b).length) return null;
  const id = R.unique(base, i => model.C.bases.some(x => x !== b && x.id === i) || R.removedBase(i));
  return id === b.id || R.baseIdRefused(b, id) ? null : id;
}

// A new base where the globe was clicked: the side whose ground it is (else the nearest base's), that country's game nation when the
// side has it (else the nearest base of the side's). (On the coast, a click on a pixel of sea beside the
// land: the land cell within 0.15° says whose ground it is.)
export function placeBase(kind, g) {
  const C = model.C;
  if (!R.insideBounds(g.lat, g.lon)) return S.say(R.OUTSIDE, true);
  const c = landCellNear(g.lat, g.lon), owner = c >= 0 ? land.owner[c] : 0;
  const nearest = pickSide => {
    let best = null, far = 1e9;
    for (const b of C.bases || []) {
      if (pickSide && b.side !== pickSide) continue;
      const d = (b.lat - g.lat) ** 2 + ((model.cont(b.lon) - g.lon) * Math.cos(g.lat * Math.PI / 180)) ** 2;
      if (d < far) { far = d; best = b; }
    }
    return best;
  };
  const side = owner ? C.sides[owner - 1].id : (nearest(null) || { side: C.sides[0].id }).side;
  const nations = (model.sideOf(side) || {}).nations || [], country = c >= 0 ? land.countries[land.country[c]] : null;
  const near = nearest(side);
  // (The country's game nation first, as the land war names it (landWar "countries": USSR is Soviet, East Germany DDR), then a nation
  // of the country's own name.)
  const named = country && ((((C.landWar || {}).countries || {})[country]) || {}).nation;
  const nation = nations.includes(named) ? named : nations.includes(country) ? country : near && nations.includes(near.nation) ? near.nation : nations[0];
  const word = R.kindName(kind);
  const name = R.uniqueName(`New ${word.toLowerCase()}`, n => C.bases.some(b => b.name === n));
  const id = R.unique(R.slug(`new ${word}`), i => C.bases.some(b => b.id === i) || R.removedBase(i));
  const item = { id, name, side, nation, kind, weight: 'minor', lat: R.round(g.lat), lon: R.round(g.lon), income: 1 };
  model.insert(C.bases, item, `${name} at ${g.lat.toFixed(1)}, ${g.lon.toFixed(1)}`);
  model.fresh.add(item);
  S.placing = null;
  S.select('base', item, false);
  S.say(`${name} made: give it a name. It belongs to ${model.sideName(side)}.`);
}

// A base dragged to a new place; an airfield's runway ("field") keeps its offset from it.
export function moveBase(b, lat, lon) {
  if (!R.insideBounds(lat, lon)) return S.say(R.OUTSIDE, true);
  model.edit(b, `Move ${b.name}`, o => {
    const dLat = lat - o.lat, dLon = lon - model.cont(o.lon);
    o.lat = R.round(lat);
    o.lon = R.round(lon);
    if (o.field && o.field.lat != null && o.field.lon != null) {
      o.field.lat = Math.round((o.field.lat + dLat) * 1e4) / 1e4;
      o.field.lon = Math.round((model.cont(o.field.lon) + dLon) * 1e4) / 1e4;
    }
  });
}
