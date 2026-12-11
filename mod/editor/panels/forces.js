// Naval and air forces: the three lists (at sea, in port, air), a force's name, base, start (in port or at sea) and flag, its ships and
// aircraft with their counts and ship names, the picker from the game's own unit list, delete. Dragging a group onto a port docks it,
// onto the sea starts it there; a squadron goes onto an airfield. A new force is made at a base (the Bases window's New force here).

import { model } from '../model.js';
import { isLand, seaNear, waterNear, terrainCame } from '../maps.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { esc, field, text, pick, tick, value, dot, byName, nationLabel } from './kit.js';
import { routesFollow, routesGo } from './patrols.js';
import { ask } from '../dialog.js';

const SHOWN = 30;
const kindOf = f => f.type === 'Air' ? 'air' : 'ship';

export const forces = {
  title: 'Naval and air forces',
  html() {
    const C = model.C, ix = model.index(), f = S.selected && S.selected.kind === 'force' ? S.selected.ref : null;
    const tab = S.forceTab;
    const list = (C.forces || []).filter(x => tab === 'sea' ? x.at : tab === 'air' ? x.type === 'Air' : !x.at && x.type !== 'Air').sort(byName);
    const tabs = `<div class="tabs"><button class="${tab === 'sea' ? 'on' : ''}" data-forces="sea">At sea</button><button class="${tab === 'port' ? 'on' : ''}" data-forces="port">In port</button><button class="${tab === 'air' ? 'on' : ''}" data-forces="air">Air</button></div>`;
    const rows = list.map(x => `<div class="row${x === f ? ' sel' : ''}" data-force="${esc(x.name)}" data-drag="force">${dot(x.side)}<span class="name" title="${esc(x.name)}">${esc(x.name)}</span><small>${esc((ix.bases.get(x.base) || {}).name || x.base)}</small></div>`).join('')
      || '<div class="note">None.</div>';
    if (!f)
      return `<div class="note">Drag a group onto a port to dock it, onto the sea to start it there. Ships and aircraft come from the game's own list, with the mods you run. A new force is made at a base: open it in Bases.</div>${tabs}${rows}`;
    const side = model.sideOf(f.side) || { nations: [] };
    const homes = (C.bases || []).filter(b => b.side === f.side && R.fitsBase(f, b)).sort(byName);
    const homeList = (ix.bases.has(f.base) && !homes.includes(ix.bases.get(f.base)) ? [[f.base, ix.bases.get(f.base).name]] : ix.bases.has(f.base) ? [] : [[f.base || '', `${f.base || 'none'} (no such base)`]]).concat(homes.map(b => [b.id, b.name]));
    const nations = [...new Set(side.nations || [])].sort();
    const why = R.whyNotRemoved('force', f);
    return `
      <h4>${f.type === 'Air' ? 'Squadron' : f.type === 'Ground' ? 'Ground force' : f.at ? 'Group at sea' : 'Group in port'} · ${esc(model.sideName(f.side))}</h4>
      ${field('Name', text('name', f.name))}
      ${field('Side', pick('side', C.sides.map(s => [s.id, s.name]), f.side))}
      ${field('Base', pick('base', homeList, f.base))}
      ${f.type === 'Surface' ? field('Starts', pick('starts', [['port', 'In port'], ['sea', 'At sea']], f.at ? 'sea' : 'port')) : field('Starts', value(f.type === 'Air' ? 'At its airfield' : 'At its base'))}
      ${f.type !== 'Ground' ? field('Flag', pick('nation', [['', 'Side\'s default']].concat(nations.map(n => [n, nationLabel(n)])).concat(f.nation && !nations.includes(f.nation) ? [[f.nation, nationLabel(f.nation)]] : []), f.nation || '')) : ''}
      ${R.replenishes(f) || f.cargo ? tick('cargo', 'Its replenishment ships start loaded', f.cargo === 'full') : ''}
      <h4>${f.type === 'Air' ? 'Aircraft' : f.type === 'Ground' ? 'Battalions' : 'Ships and aircraft'}</h4>
      ${(f.units || []).map((u, i) => unitRow(f, u, i)).join('') || '<div class="note">None yet: the game refuses a force with no units.</div>'}
      ${f.type === 'Ground' ? groundPicker() : picker(f)}
      <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px"><div class="tile" data-findforce>Show on the globe</div><div class="tile${why ? ' off' : ''}" data-delete ${why ? `title="${esc(why)}"` : ''}>Delete force</div></div>
      <h4>All forces</h4>${tabs}${rows}`;
  },

  click(t, d) {
    const C = model.C, f = S.selected && S.selected.kind === 'force' ? S.selected.ref : null;
    if (!f) return false;
    if (d.addunit) {
      const info = R.unitInfo(d.addunit), gone = R.removedUnitRefused(f, d.addunit);
      if (gone) return S.say(gone, true), true;
      model.edit(f, `${f.name}: add ${info ? info.name : d.addunit}`, o => { (o.units = o.units || []).push(d.addunit); });
      return true;
    }
    if (d.addground) {
      const template = R.groundTemplates().find(x => x.id === d.addground);
      if (!template || f.type !== 'Ground') return true;
      model.edit(f, `${f.name}: add ${template.name || template.id}`, o => { (o.units = o.units || []).push(template.id); });
      return true;
    }
    // ((Campaign editor 1.1, P1) StateFactory loads a surface force's replenishment ships full with "cargo": "full".)
    if ('tick' in d && d.tick === 'cargo') {
      const on = f.cargo !== 'full';
      if (on && !R.replenishes(f)) return S.say(`${f.name} has no replenishment ships to load.`, true), true;
      model.edit(f, `${f.name}: ${on ? 'replenishment ships loaded' : 'replenishment ships empty'}`, o => { if (on) o.cargo = 'full'; else delete o.cargo; });
      return true;
    }
    if (d.unitremove != null) {
      const i = +d.unitremove, no = R.unitRemoveRefused(f, i);
      if (no) return S.say(no, true), true;
      takeOff(f, i);
      return true;
    }
    if ('tick' in d && d.tick === 'anyYear') {
      S.anyYear = !S.anyYear;
      t.classList.toggle('on', S.anyYear);
      fillResults(f);
      return true;
    }
    if ('findforce' in d) {
      const home = model.base(f.base), at = f.at || (home ? [home.lat, home.lon] : null);
      if (at) S.fly(at[0], model.cont(at[1]), 24);
      return true;
    }
    if ('delete' in d) {
      const why = R.whyNotRemoved('force', f);
      if (why) return S.say(why, true), true;
      deleteForce(f);
      return true;
    }
    return false;
  },

  change(t) {
    const f = S.selected && S.selected.kind === 'force' ? S.selected.ref : null, key = t.dataset.key;
    if (!f || !key) return false;
    const v = t.value, refuse = no => (S.say(no, true), true);
    if (key === 'name') {
      const name = v.trim(), no = R.forceNameRefused(f, name);
      if (no) return refuse(no);
      renameForce(f, name);
      return true;
    }
    if (key === 'side') {
      if (v === f.side) return true;
      const to = R.forceSide(f, v);
      if (to.refused) return refuse(to.refused);
      model.edit(f, `${f.name} to ${model.sideName(v)}`, o => { o.side = v; o.base = to.base; if (to.nation === undefined) delete o.nation; });
      S.say(`${f.name} is ${model.sideName(v)}'s, based at ${model.base(to.base).name}.`);
      return true;
    }
    if (key === 'base') {
      const b = model.base(v);
      if (!b) return refuse('That base does not exist.');
      if (b.side !== f.side) return refuse(`${f.name} can't base at the other side's ${b.name}.`);
      if (!R.fitsBase(f, b)) return refuse(`${f.name} can't base at ${b.name}: ${f.type === 'Air' ? 'squadrons use airfields' : 'ships use ports'}.`);
      model.edit(f, `${f.name}: based at ${b.name}`, o => { o.base = v; });
      return true;
    }
    if (key === 'starts') {
      if (v === 'port') {
        const no = R.putInPortRefused(f);
        if (no) return refuse(no);
        model.edit(f, `${f.name}: starts in port`, o => { delete o.at; });
        return true;
      }
      // (The water nearest its base, not a ring 10 nm out.)
      if (!terrainCame()) return refuse('The game\'s terrain has not come yet: try again in a moment.');
      const home = model.base(f.base), at = home ? waterNear(home.lat, model.cont(home.lon), R.insideBounds, R.round) : null;
      if (!at) return refuse(`No open sea near ${home ? home.name : 'its base'}: drag the group out to sea instead.`);
      model.edit(f, `${f.name}: starts at sea`, o => { o.at = [R.round(at[0]), R.round(at[1])]; });
      S.say(`${f.name} starts at sea off ${home.name}: drag it where it should be.`);
      return true;
    }
    if (key === 'nation') {
      model.edit(f, v ? `${f.name}: flag of ${v}` : `${f.name}: the side's flag`, o => { if (v) o.nation = v; else delete o.nation; });
      return true;
    }
    if (key === 'unitType') {
      S.unitType = v;
      fillResults(f);
      return true;
    }
    const m = /^(count|names):(\d+)$/.exec(key);
    if (m) {
      const i = +m[2], u = R.parseUnit(f.units[i]), named = R.shipsOf(f.units[i]), info = R.unitInfo(u.id), what = info ? info.name : u.id;
      if (m[1] === 'count') {
        const count = Math.max(1, Math.round(+v) || 1), no = R.countRefused(named.length, count);
        if (no) return refuse(no);
        model.edit(f, `${f.name}: ${count} × ${what}`, o => { o.units[i] = R.unitText(Object.assign({}, u, { count })); });
      } else {
        const list = v.split(';').map(n => n.trim()).filter(Boolean), no = R.namesRefused(f, i, list);
        if (no) return refuse(no);
        model.edit(f, `${f.name}: names of the ${what}`, o => { o.units[i] = R.unitText(Object.assign({}, u, { names: list.join('; '), count: Math.max(u.count, list.length) })); });
      }
      return true;
    }
    return false;
  },

  input(t) {
    const f = S.selected && S.selected.kind === 'force' ? S.selected.ref : null;
    if (!f || t.dataset.key !== 'unitQuery') return false;
    S.unitQuery = t.value;
    fillResults(f);
    return true;
  },
};

function unitRow(f, text, i) {
  const u = R.parseUnit(text), named = R.shipsOf(text), ground = f.type === 'Ground';
  // (A ground force's rows name the campaign's own battalion templates ("ground" "units"), not the game's units.)
  const info = ground ? null : R.unitInfo(u.id), template = ground ? R.groundTemplates().find(x => x.id === u.id) : null;
  const warn = ground ? (template ? '' : 'Not among the campaign\'s ground units: the game refuses it') : R.unitWarning(u.id);
  const shown = ground ? (template ? template.name || template.id : u.id) : info ? `${info.name} (${info.type})` : u.id;
  return `<div class="unit">
    <div class="head"><input type="number" min="${Math.max(1, named.length)}" value="${u.count}" data-key="count:${i}" title="How many"><span title="${esc(u.id)}">${esc(shown)}</span><button data-unitremove="${i}" title="Take off">×</button></div>
    ${warn ? `<div class="warn">${esc(warn)}</div>` : ''}
    ${f.type === 'Surface' ? `<input class="names" type="text" placeholder="Names, split by ;" value="${esc(u.names)}" data-key="names:${i}">` : ''}
  </div>`;
}

// The picker: the host's whole unit list, searched by name, type, id or nation, of the force's kind (ships for a group, aircraft for
// a squadron), in service at the campaign's start unless ticked otherwise, at most 30 shown.
function picker(f) {
  const kind = kindOf(f), types = [...new Set(R.allUnits().filter(u => u.kind === kind).map(u => u.type).filter(Boolean))].sort();
  if (S.unitType && !types.includes(S.unitType)) S.unitType = '';
  return `<div class="picker">
    <h4>Add from the game's list</h4>
    <input type="text" placeholder="${f.type === 'Air' ? 'Search aircraft' : 'Search ships and submarines'}" data-key="unitQuery" value="${esc(S.unitQuery)}">
    <div class="two">${pick('unitType', [['', 'Every type']].concat(types.map(t => [t, t])), S.unitType)}${tick('anyYear', `Not in service in ${model.startYear()} too`, S.anyYear)}</div>
    <div id="unitResults">${results(f)}</div>
  </div>`;
}

// ((Campaign editor 1.1, P1) A ground force's battalions: the campaign's own "ground" "units", as StateFactory raises them by id.)
function groundPicker() {
  const list = R.groundTemplates();
  return `<div class="picker"><h4>Add from the campaign's ground units</h4>`
    + (list.map(t => `<div class="row" data-addground="${esc(t.id)}" title="${esc(t.id)}"><span class="name">${esc(t.name || t.id)}</span><small>${esc([t.nation, t.side && model.sideName(t.side)].filter(Boolean).join(' · '))}</small></div>`).join('')
      || '<div class="note">The campaign has no ground units yet.</div>') + '</div>';
}

function results(f) {
  const kind = kindOf(f), q = S.unitQuery.trim().toLowerCase();
  if (!R.allUnits().length) return '<div class="note">The game\'s unit list did not come.</div>';
  if (!q && !S.unitType) return '<div class="note">Type a name, a type or a nation.</div>';
  const found = R.allUnits().filter(u => u.kind === kind && (S.anyYear || R.inService(u)) && (!S.unitType || u.type === S.unitType)
    && (!q || `${u.name} ${u.type} ${u.id} ${(u.nations || []).join(' ')}`.toLowerCase().includes(q))).sort(byName);
  if (!found.length) return `<div class="note">Nothing${S.anyYear ? '' : ` in service in ${model.startYear()}`} matches.</div>`;
  return found.slice(0, SHOWN).map(u => `<div class="row" data-addunit="${esc(u.id)}" title="${esc(u.id)}${u.nations && u.nations.length ? ' · ' + esc(u.nations.join(', ')) : ''}"><span class="name">${esc(u.name)} (${esc(u.type)})</span><small>${u.from ? `${u.from}–${u.to || ''}` : ''}</small></div>`).join('')
    + (found.length > SHOWN ? `<div class="note">${found.length - SHOWN} more: narrow the search.</div>` : '');
}

function fillResults(f) {
  const box = document.getElementById('unitResults');
  if (box) box.innerHTML = results(f);
}

// A force renamed or deleted, its patrol route with it, one step (the route is its own: nothing else holds it to its name).
export function renameForce(f, name) {
  const was = f.name;
  if (name === was) return;
  model.batch(`Rename ${was}`, () => {
    model.edit(f, `Rename ${was}`, o => { o.name = name; });
    routesFollow(was, name);
  });
}
// ((Campaign editor 1.1, P1) A ship class that leaves every force and is sold nowhere: saved games still hold its ships, which the game
// takes off the map at their load only when "removedUnits" names the class (State/SaveMigration). So the page asks, with the change it
// comes from; the answer's entry and the change are one undo step. undefined: the question was not answered (nothing to do), else
// the classes to name.)
async function removedUnitsAnswer(ids) {
  if (!ids.length) return [];
  const names = ids.map(id => (R.unitInfo(id) || {}).name || id);
  const answer = await ask({ title: names.length === 1 ? `${names[0]} leaves the campaign` : 'Ship classes leave the campaign', list: names,
    text: `No force starts with ${names.length === 1 ? 'this class' : 'these classes'} any more, and nothing sells ${names.length === 1 ? 'it' : 'them'}. Saved games still hold ${names.length === 1 ? 'its ships' : 'their ships'}: should the game take them off the map when such a save loads?`,
    answers: ['TAKE THEM OFF IN SAVED GAMES', 'KEEP THEM', 'CANCEL'] });
  return answer === 0 ? ids : answer === 1 ? [] : undefined;
}
function nameRemoved(ids) {
  if (!ids.length) return;
  const list = model.list(model.C, 'removedUnits', 'Classes taken out');
  for (const id of ids) model.insert(list, id, `${(R.unitInfo(id) || {}).name || id} taken out in saved games`);
}

// A row of a force's units taken off.
export async function takeOff(f, i) {
  const u = R.parseUnit(f.units[i]), info = R.unitInfo(u.id), row = f.units[i];
  const named = await removedUnitsAnswer(R.classLeaving(u.id, f, i) ? [u.id] : []);
  if (named === undefined) return;
  // (The window was open: the row must still be there.)
  const at = f.units.indexOf(row);
  if (!model.C.forces.includes(f) || at < 0) return;
  model.batch(`${f.name}: take off ${info ? info.name : u.id}`, () => {
    // (Its last replenishment ship gone, "cargo" goes too: Validate wants one aboard for it.)
    model.edit(f, `${f.name}: take off ${info ? info.name : u.id}`, o => { o.units.splice(at, 1); if (o.cargo && !R.replenishes(o)) delete o.cargo; });
    nameRemoved(named);
  });
}

// `asking`: false for the bridge, which deletes with no question (no entry).
export async function deleteForce(f, asking = true) {
  const routes = (model.C.patrols || []).filter(p => p.force === f.name).length;
  const ids = [...new Set((f.units || []).map(u => R.parseUnit(u).id))].filter(id => R.classLeaving(id, f, -1));
  const named = asking ? await removedUnitsAnswer(ids) : [];
  if (named === undefined || !model.C.forces.includes(f)) return;
  if (S.selected && S.selected.ref === f) S.selected = null;
  model.batch(`Delete ${f.name}`, () => {
    routesGo(f.name);
    model.remove(model.C.forces, f, `Delete ${f.name}`);
    nameRemoved(named);
  });
  if (routes) S.say(`${f.name} deleted, with its patrol route.`);
}

// A force dropped on the globe: onto a base it docks there (squadrons on airfields), onto the sea it starts there.
export function dropForce(f, base, lat, lon) {
  const no = R.dropRefused(f, base, lat, lon, isLand);
  if (no) return S.say(no, true);
  if (base)
    model.edit(f, `${f.name} to ${base.name}`, o => { o.base = base.id; delete o.at; });
  else
    model.edit(f, `${f.name} to sea`, o => { o.at = [R.round(lat), R.round(lon)]; });
}
