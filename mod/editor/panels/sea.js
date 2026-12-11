// The sea's windows. Sea sectors and fleets: the campaign's sea regions (their own file beside the campaign folders, held by the model
// beside the campaign and edited under the same undo) drawn on the globe point by point, reshaped, renamed and deleted; the straits the
// game carves into the sea; the fleets, their navy, base and depot, and which sectors each holds. Supply: which bases are depots, a
// depot's convoys, escorts, airlifts, production and top-ups, who it feeds, a side's merchant pool. (Patrol routes: patrols.js.)
//
// Everything here is something the game reads (CampaignDefinition: ValidateSectors, the bases' supply fields, StraitDefinition,
// SideDefinition.merchantPool); each refusal is one of the game's rules (rules.js), said before the host's Check says it.

import { model } from '../model.js';
import { Globe } from '../globe.js';
import { sea } from '../maps.js';
import { api } from '../api.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { ask } from '../dialog.js';
import { esc, field, text, number, pick, tick, sideTabs, byName } from './kit.js';

const P = [0, 0, 0];
const baseName = id => (model.base(id) || {}).name || id;
const refuse = no => (S.say(no, true), true);
const tile = (act, name, on, why, arg) => `<div class="tile${on ? ' on' : ''}${why ? ' off' : ''}" ${why ? `title="${esc(why)}"` : `data-act="${act}"${arg != null ? ` data-arg="${esc(arg)}"` : ''}`}>${esc(name)}</div>`;
const chipX = (act, arg, what) => `<i class="x" data-act="${act}" data-arg="${esc(arg)}" title="${esc(what)}">×</i>`;
const chosenOf = kind => S.selected && S.selected.kind === kind ? S.selected.ref : null;
const sideOfTab = () => model.C.sides[S.sideTab] || model.C.sides[0];

// ---- The navies the game knows (commanders/navies.json, with the campaign's own "wording" "navies" laid over them) ----
let wording = null, asking = null;
function navies() {
  if (!wording && !asking)
    asking = api.wording().then(w => { wording = w || {}; S.openPanel(); }).catch(() => { /* the navies the campaign names itself are still offered */ });
  const mod = (wording && wording.navies && wording.navies.navies) || [], own = ((model.C.wording || {}).navies) || {};
  const out = mod.map(n => ({ id: n.id, name: (own[n.id] && own[n.id].name) || n.name, nations: (own[n.id] && own[n.id].nations) || n.nations || [] }));
  for (const [id, n] of Object.entries(own)) if (!mod.some(m => m.id === id)) out.push({ id, name: n.name || id, nations: n.nations || [] });
  return out;
}
// A side's navies: those of its nations. (A fleet's navy is one of the lists'; left out, its fleet base's nation's.)
function navyChoices(side, now) {
  const nations = (model.sideOf(side) || {}).nations || [];
  const list = navies().filter(n => n.nations.some(x => nations.includes(x)) || n.id === now);
  if (now && !list.some(n => n.id === now)) list.push({ id: now, name: now });
  return [['', 'By its fleet base\'s nation']].concat(list.map(n => [n.id, n.name]));
}
const navyName = id => (navies().find(n => n.id === id) || { name: id }).name;

// ---- Sea sectors and fleets ----
export const sectors = {
  title: 'Sea sectors and fleets',
  html() {
    const C = model.C, side = sideOfTab(), fleets = (C.fleets || []).filter(f => R.fleetSide(f) === side.id);
    const regions = R.regionList(), sector = chosenOf('sector'), strait = chosenOf('strait');
    const holder = id => fleets.find(f => (f.regions || []).includes(id));
    const drawing = S.seaMode === 'sector' || S.seaMode === 'area' || S.seaMode === 'strait';
    const campaignName = f => String((S.campaigns.find(c => c.folder === f) || { name: f }).name || f).replace(/^DCM /, '');
    const shared = model.sharedWith.length ? `<div class="note">These sectors are shared with ${esc(model.sharedWith.map(campaignName).join(', '))}. On saving, this campaign gets its own: the others keep theirs.</div>` : '';
    const sketch = drawing ? `<div class="note"><b>${S.sketch.length} point${S.sketch.length === 1 ? '' : 's'}.</b> Click the globe to add points; ${S.seaMode === 'strait' ? 'Enter ends the strait' : 'Enter or a double-click closes the area'}, Backspace takes the last point back, Esc drops it.</div>` : '';
    const working = S.preview.busy ? '<div class="note">Working out the sectors…</div>'
      : S.preview.error ? `<div class="note" style="color:#e07a6e">The game can't fill the sectors as they are: ${esc(S.preview.error)}</div>` : '';
    const reshapeWhy = sector || strait ? null : 'Choose a sector or a strait first';
    const tools = `<div class="tiles" style="grid-template-columns:1fr 1fr">${tile('drawSector', 'Draw a sector', S.seaMode === 'sector', regions.length >= R.MOST_SECTORS ? `The game takes at most ${R.MOST_SECTORS} sectors` : null)}${tile('reshape', 'Reshape a sector', S.seaMode === 'reshape', reshapeWhy)}</div>`;
    const head = sector ? sectorHtml(sector) : strait ? straitHtml(strait) : '';
    const leftOver = C.sides.map(s => {
      const own = (C.fleets || []).filter(f => R.fleetSide(f) === s.id);
      if (!own.length) return '';
      const held = r => own.filter(f => (f.regions || []).includes(r.id)).length;
      const none = regions.filter(r => !held(r)).length, twice = regions.filter(r => held(r) > 1).length;
      const line = (n, what) => n ? `<div class="note" style="color:#e07a6e">${n} sector${n === 1 ? '' : 's'} ${what} of ${esc(s.name)}.</div>` : '';
      return line(none, 'in no fleet') + line(twice, 'in more than one fleet');
    }).join('');
    return `
      <div class="note">A sector is an area you draw on the sea; the game fills the water between them. Each side gives every sector to one of its fleets.</div>
      ${shared}${tools}${sketch}${working}${head}
      <h4>Sectors · ${regions.length}</h4>
      ${model.regions ? '' : '<div class="note">This campaign has no sea sectors yet: draw the first one.</div>'}
      ${regions.map(r => `<div class="row${r === sector ? ' sel' : ''}" data-act="sector" data-arg="${esc(r.id)}"><span class="name" title="${esc(r.name)}">${esc(r.name)}</span><small>${esc((holder(r.id) || { name: 'no fleet' }).name)}</small></div>`).join('')}
      ${leftOver}
      <h4>Straits · ${(C.straits || []).length}</h4>
      <div class="note">Water too narrow for the game's terrain: carved into the sea for ships and for the sectors.</div>
      ${(C.straits || []).map((s, i) => `<div class="row${s === strait ? ' sel' : ''}" data-act="strait" data-arg="${i}"><span class="name" title="${esc(s.name)}">${esc(s.name)}</span><small>${(s.points || []).length} points</small></div>`).join('')}
      <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:4px">${tile('drawStrait', 'Draw a strait', S.seaMode === 'strait')}</div>
      <h4>Fleets</h4>
      ${sideTabs(S.sideTab)}
      ${fleets.map(f => fleetCard(f, side, regions)).join('') || '<div class="note">This side has no fleets.</div>'}
      ${S.fleetForm ? fleetForm(side) : '<button class="btn" data-act="newFleet">NEW FLEET</button>'}`;
  },

  click(t, d) {
    const C = model.C, act = d.act, arg = d.arg, sector = chosenOf('sector'), strait = chosenOf('strait');
    if (d.fleet && !t.closest('input,select,.chip,[data-act]')) {
      const f = (C.fleets || []).find(x => x.id === d.fleet);
      if (!f) return true;
      const again = S.selected && S.selected.ref === f;
      S.selected = again ? null : { kind: 'fleet', ref: f };
      S.chipOpen = null;
      S.chipAdd = false;
      const home = model.base(f.base);
      if (!again && home) S.fly(home.lat, model.cont(home.lon), 0);
      S.openPanel();
      S.redraw();
      return true;
    }
    // ((Campaign editor 1.1, P1) StraitDefinition.landLink: carved for ships (the sailing grid, the sectors), never for the land war's
    // cells (StraitDefinition.ForLand); LandMap.CampaignInputsHash holds only the land-cutting straits, so the host's save bakes the land
    // again.)
    if ('tick' in d && d.tick === 'landLink' && strait) {
      const on = !strait.landLink;
      model.edit(strait, `${strait.name}: ${on ? 'the land linked across' : 'the land cut'}`, o => { if (on) o.landLink = true; else delete o.landLink; });
      return true;
    }
    if (!act) return false;
    switch (act) {
      case 'drawSector': return setSeaMode('sector', 'Click the globe for the new sector\'s points, at least three. Enter or a double-click closes it, Backspace takes a point back, Esc drops it.'), true;
      case 'addArea': return setSeaMode('area', `Click the globe for one more area of ${sector.name}. Enter or a double-click closes it, Esc drops it.`), true;
      case 'drawStrait': return setSeaMode('strait', 'Click the points down the strait\'s middle, inside the theatre. Enter ends it, Backspace takes a point back, Esc drops it.'), true;
      case 'reshape': return setSeaMode('reshape', 'Drag a point to move it, click an edge to add one, Delete on a point takes it out. Esc to stop.'), true;
      case 'sector': {
        const r = R.regionList().find(x => x.id === arg);
        if (!r) return true;
        S.select('sector', r, false);
        const at = R.sectorPlaces(sea.sectors).find(x => x.id === r.id);
        if (at && at.lat != null) S.fly(at.lat, model.cont(at.lon), 9);
        return true;
      }
      case 'strait': {
        const s = (C.straits || [])[+arg];
        if (!s) return true;
        S.select('strait', s, false);
        if (s.points && s.points[0]) S.fly(s.points[0][0], model.cont(s.points[0][1]), 30);
        return true;
      }
      case 'deleteArea': {
        if (!sector || (sector.areas || []).length <= 1) return refuse('A sector keeps at least one area.');
        model.edit(sector, `${sector.name}: one area fewer`, o => { o.areas.splice(+arg, 1); });
        return true;
      }
      case 'deleteSector': return sector ? (deleteSector(sector), true) : true;
      case 'deleteStrait': {
        if (!strait) return true;
        S.selected = null;
        model.remove(C.straits, strait, `Delete the strait ${strait.name}`);
        return true;
      }
      case 'newFleet': {
        const side = sideOfTab(), ports = portsOf(side.id);
        S.fleetForm = { name: '', navy: '', base: (ports[0] || {}).id || '', depot: '' };
        S.openPanel();
        return true;
      }
      case 'cancelFleet': S.fleetForm = null; S.openPanel(); return true;
      case 'makeFleet': return makeFleet(), true;
      case 'deleteFleet': {
        const f = chosenOf('fleet');
        if (!f) return true;
        const no = R.fleetRemoveRefused(f);
        if (no) return refuse(no);
        S.selected = null;
        model.remove(C.fleets, f, `Delete the fleet ${f.name}`);
        S.say(`${f.name} deleted: its sectors are in no fleet now.`);
        return true;
      }
      case 'chip': {
        S.chipOpen = S.chipOpen === arg ? null : arg;
        S.openPanel();
        return true;
      }
      case 'addSector': S.chipAdd = !S.chipAdd; S.openPanel(); return true;
      case 'takeSector': {
        const f = chosenOf('fleet');
        if (!f) return true;
        const name = (R.regionList().find(r => r.id === arg) || { name: arg }).name;
        model.edit(f, `${f.name}: without ${name}`, o => {
          o.regions = (o.regions || []).filter(r => r !== arg);
          if (o.sectorNavies && arg in o.sectorNavies) { delete o.sectorNavies[arg]; if (!Object.keys(o.sectorNavies).length) delete o.sectorNavies; }
        });
        if (S.chipOpen === arg) S.chipOpen = null;
        return true;
      }
    }
    return false;
  },

  change(t) {
    const key = t.dataset.key, v = t.value;
    if (!key) return false;
    if (key.startsWith('form.')) {
      S.fleetForm[key.slice(5)] = v;
      return true;
    }
    if (key === 'sector.name') {
      const r = chosenOf('sector'), no = R.noName(v);
      if (!r) return false;
      if (no) return refuse(no);
      model.edit(r, `Rename the sector ${r.name}`, o => { o.name = v.trim(); });
      return true;
    }
    if (key === 'strait.name') {
      const s = chosenOf('strait'), no = R.noName(v);
      if (!s) return false;
      if (no) return refuse(no);
      model.edit(s, `Rename the strait ${s.name}`, o => { o.name = v.trim(); });
      return true;
    }
    const f = chosenOf('fleet');
    if (!f) return false;
    if (key === 'fleet.name') {
      const no = R.noName(v);
      if (no) return refuse(no);
      model.edit(f, `Rename the fleet ${f.name}`, o => { o.name = v.trim(); });
    } else if (key === 'fleet.base') {
      const b = model.base(v);
      if (!b || b.side !== R.fleetSide(f) || b.kind === 'AirBase') return refuse('A fleet\'s base is a port or naval base of its side.');
      model.edit(f, `${f.name}: base at ${b.name}`, o => { o.base = v; });
    } else if (key === 'fleet.depot') {
      const b = v ? model.base(v) : null;
      if (v && !(b && b.depot && b.side === R.fleetSide(f))) return refuse('A fleet\'s depot is a depot of its side.');
      model.edit(f, v ? `${f.name}: supplied from ${b.name}` : `${f.name}: no depot`, o => { if (v) o.depot = v; else delete o.depot; });
    } else if (key === 'fleet.navy') {
      model.edit(f, v ? `${f.name}: ${navyName(v)}` : `${f.name}: its base's navy`, o => { if (v) o.navy = v; else delete o.navy; });
    } else if (key === 'fleet.sectorNavy') {
      const id = S.chipOpen, name = (R.regionList().find(r => r.id === id) || { name: id }).name;
      if (!id) return false;
      model.edit(f, v ? `${name}: ${navyName(v)}` : `${name}: the fleet's navy`, o => {
        if (v) { o.sectorNavies = o.sectorNavies || {}; o.sectorNavies[id] = v; }
        else if (o.sectorNavies) { delete o.sectorNavies[id]; if (!Object.keys(o.sectorNavies).length) delete o.sectorNavies; }
      });
    } else if (key === 'fleet.addSector') {
      if (!v) return false;
      giveSector(f, v);
      S.chipAdd = false;
    } else
      return false;
    return true;
  },

  input(t) {
    const key = t.dataset.key;
    if (key && key.startsWith('form.') && S.fleetForm) { S.fleetForm[key.slice(5)] = t.value; return true; }
    return false;
  },
};

function sectorHtml(r) {
  const holders = R.fleetsHolding(r.id).map(f => f.name);
  const areas = r.areas || [];
  return `
    <h4>Sector · ${esc(r.id)}${holders.length ? ' · ' + esc(holders.join(', ')) : ''}</h4>
    ${field('Name', text('sector.name', r.name))}
    ${areas.map((a, i) => `<div class="row"><span class="name">Area ${i + 1}</span><small>${a.length} points</small>${areas.length > 1 ? `<small class="x" data-act="deleteArea" data-arg="${i}" title="Delete this area" style="cursor:pointer;font-size:14px;margin-left:8px">×</small>` : ''}</div>`).join('')}
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin:6px 0">${tile('addArea', 'Add an area', S.seaMode === 'area')}${tile('deleteSector', 'Delete sector')}</div>`;
}

function straitHtml(s) {
  return `
    <h4>Strait · ${(s.points || []).length} points</h4>
    ${field('Name', text('strait.name', s.name))}
    ${tick('landLink', 'The land stays linked across', !!s.landLink)}
    <div class="note">${s.landLink ? 'A tunnel or a bridge: ships sail through, and the land war goes on across it as if no water were there.'
      : 'Ships sail through, and the land war is cut here: the two shores are apart.'} The land map is made again on saving.</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin:6px 0">${tile('deleteStrait', 'Delete strait')}</div>`;
}

const portsOf = side => (model.C.bases || []).filter(b => b.side === side && b.kind !== 'AirBase').sort(byName);

function fleetCard(f, side, regions) {
  const chosen = chosenOf('fleet') === f, named = id => (regions.find(r => r.id === id) || { name: id }).name;
  const ports = portsOf(side.id), depots = ports.filter(b => b.depot).concat((model.C.bases || []).filter(b => b.depot && b.side === side.id && b.kind === 'AirBase'));
  const head = `<b>${esc(f.name)}</b><small>Base ${esc(baseName(f.base))} · depot ${esc(f.depot ? baseName(f.depot) : 'none')}${f.navy ? ' · ' + esc(navyName(f.navy)) : ''}</small>`;
  const own = f.sectorNavies || {};
  const chip = id => chosen
    ? `<span class="chip" data-act="chip" data-arg="${esc(id)}" style="cursor:pointer${S.chipOpen === id ? ';border-color:#f0a030' : ''}" title="Its navy">${esc(named(id))}${own[id] ? ' · ' + esc(navyName(own[id])) : ''} ${chipX('takeSector', id, 'Take it from this fleet')}</span>`
    : `<span class="chip">${esc(named(id))}</span>`;
  const chips = `<div class="chips" style="margin-top:5px">${(f.regions || []).map(chip).join('')}${chosen ? `<span class="chip add" data-act="addSector">+ sector</span>` : ''}</div>`;
  if (!chosen)
    return `<div class="card ${model.tint(side.id) === 2 ? 'redb' : 'blueb'}" data-fleet="${esc(f.id)}">${head}${chips}</div>`;
  const others = regions.filter(r => !(f.regions || []).includes(r.id)).map(r => {
    const from = (model.C.fleets || []).find(o => o !== f && R.fleetSide(o) === R.fleetSide(f) && (o.regions || []).includes(r.id));
    return [r.id, from ? `${r.name} (from ${from.name})` : r.name];
  });
  const why = R.fleetRemoveRefused(f);
  return `<div class="card ${model.tint(side.id) === 2 ? 'redb' : 'blueb'} sel" data-fleet="${esc(f.id)}">${head}
    <div style="margin-top:6px">
      ${field('Name', text('fleet.name', f.name))}
      ${field('Navy', pick('fleet.navy', navyChoices(side.id, f.navy), f.navy || ''))}
      ${field('Fleet base', pick('fleet.base', (f.base && !ports.some(b => b.id === f.base) ? [[f.base, baseName(f.base)]] : []).concat(ports.map(b => [b.id, b.name])), f.base))}
      ${field('Depot', pick('fleet.depot', [['', 'None']].concat(depots.map(b => [b.id, b.name])), f.depot || ''))}
    </div>
    ${chips}
    ${S.chipAdd ? field('Sector', pick('fleet.addSector', [['', others.length ? 'Choose a sector' : 'It holds every sector']].concat(others), '')) : ''}
    ${S.chipOpen && (f.regions || []).includes(S.chipOpen) ? field(`Navy of ${named(S.chipOpen)}`, pick('fleet.sectorNavy', [['', 'The fleet\'s own']].concat(navyChoices(side.id, own[S.chipOpen]).slice(1)), own[S.chipOpen] || '')) : ''}
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('deleteFleet', 'Delete fleet', false, why)}</div></div>`;
}

function fleetForm(side) {
  const form = S.fleetForm, ports = portsOf(side.id), depots = (model.C.bases || []).filter(b => b.depot && b.side === side.id).sort(byName);
  const works = R.fleetName(form.name);
  return `<div class="card ${model.tint(side.id) === 2 ? 'redb' : 'blueb'}"><b>New fleet of ${esc(side.name)}</b>
    <div style="margin-top:6px">
      ${field('Name', text('form.name', form.name))}
      ${field('Id', `<span class="value">${esc(works.id || '—')}</span>`)}
      ${field('Navy', pick('form.navy', navyChoices(side.id, form.navy), form.navy))}
      ${field('Fleet base', pick('form.base', ports.map(b => [b.id, b.name]), form.base))}
      ${field('Depot', pick('form.depot', [['', 'None']].concat(depots.map(b => [b.id, b.name])), form.depot))}
    </div>
    <div class="note">Give it its sectors once it is made: + sector on its card.</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('makeFleet', 'Make the fleet', false, works.refused || (ports.length ? null : 'This side has no port for its base'))}${tile('cancelFleet', 'Cancel')}</div></div>`;
}

function makeFleet() {
  const C = model.C, side = sideOfTab(), form = S.fleetForm;
  if (!form) return;
  const works = R.fleetName(form.name);
  if (works.refused) return refuse(works.refused);
  const b = model.base(form.base);
  if (!b || b.side !== side.id || b.kind === 'AirBase') return refuse('A fleet\'s base is a port or naval base of its side.');
  const depot = form.depot ? model.base(form.depot) : null;
  if (form.depot && !(depot && depot.depot && depot.side === side.id)) return refuse('A fleet\'s depot is a depot of its side.');
  const fleet = { id: works.id, name: form.name.trim() };
  if (form.navy) fleet.navy = form.navy;
  fleet.side = side.id;
  fleet.base = b.id;
  if (depot) fleet.depot = depot.id;
  fleet.regions = [];
  model.batch(`New fleet ${fleet.name}`, () => {
    model.insert(model.list(C, 'fleets', 'Fleets'), fleet, `New fleet ${fleet.name}`);
  });
  model.fresh.add(fleet);
  S.fleetForm = null;
  S.select('fleet', fleet, false);
  S.say(`${fleet.name} made: give it its sectors with + sector.`);
}

// A sector given to a fleet: taken from the other fleet of its side that held it, in the same step (a side gives each sector to one).
export function giveSector(f, id) {
  const C = model.C, r = R.regionList().find(x => x.id === id);
  if (!r) return refuse('No such sector.');
  if ((f.regions || []).includes(id)) return refuse(`${f.name} holds ${r.name} already.`);
  const from = (C.fleets || []).filter(o => o !== f && R.fleetSide(o) === R.fleetSide(f) && (o.regions || []).includes(id));
  model.batch(`${r.name} to ${f.name}`, () => {
    for (const o of from)
      model.edit(o, `${o.name}: without ${r.name}`, x => {
        x.regions = x.regions.filter(y => y !== id);
        if (x.sectorNavies && id in x.sectorNavies) { delete x.sectorNavies[id]; if (!Object.keys(x.sectorNavies).length) delete x.sectorNavies; }
      });
    model.edit(f, `${f.name}: ${r.name}`, x => { x.regions = (x.regions || []).concat([id]); });
  });
  if (from.length) S.say(`${r.name} went from ${from.map(o => o.name).join(', ')} to ${f.name}.`);
  return true;
}

// A sector deleted; while fleets hold it, only with "take it from its fleets too", all one step.
async function deleteSector(r) {
  const holders = R.fleetsHolding(r.id);
  if (holders.length) {
    const answer = await ask({ title: 'Delete a sector', answers: ['TAKE IT FROM ITS FLEETS TOO', 'CANCEL'],
      text: `${r.name} is held by ${holders.map(f => f.name).join(', ')}. Delete it and take it from ${holders.length === 1 ? 'that fleet' : 'those fleets'} too?` });
    if (answer !== 0) return;
  }
  if (!model.regions || !model.regions.regions.includes(r)) return;
  S.selected = null;
  model.batch(`Delete the sector ${r.name}`, () => {
    for (const f of R.fleetsHolding(r.id))
      model.edit(f, `${f.name}: without ${r.name}`, o => {
        o.regions = o.regions.filter(x => x !== r.id);
        if (o.sectorNavies && r.id in o.sectorNavies) { delete o.sectorNavies[r.id]; if (!Object.keys(o.sectorNavies).length) delete o.sectorNavies; }
      });
    // ((Campaign editor 1.1, P1) The enemy's crossings name sectors too ("ai" "crossTo", AI/Cast: where a crossing navy's group goes). The
    // loader doesn't check the list, so a sector gone would stay there unseen: it goes with the sector.)
    const ai = model.C.ai;
    if (ai && Array.isArray(ai.crossTo) && ai.crossTo.includes(r.id))
      model.edit(ai, `The crossings: without ${r.name}`, o => { o.crossTo = o.crossTo.filter(x => x !== r.id); if (!o.crossTo.length) delete o.crossTo; });
    model.remove(model.regions.regions, r, `Delete the sector ${r.name}`);
  });
}

// ---- Drawing on the globe: new areas and straits, point by point; reshaping the chosen one ----
export function setSeaMode(mode, hint) {
  S.seaMode = S.seaMode === mode ? null : mode;
  S.sketch = [];
  S.say(S.seaMode ? hint : '');
  S.openPanel();
  S.redraw();
}

export function sketchClick(g) {
  if (S.seaMode === 'strait') { const no = R.straitPointRefused(g.lat, g.lon); if (no) return S.say(no, true); }
  S.sketch.push([R.round(g.lat), R.round(g.lon)]);
  S.openPanel();
  S.redraw();
}

export function sketchBack() {
  S.sketch.pop();
  S.openPanel();
  S.redraw();
}

// The points clicked made into an area of a new sector (its name asked), one more area of the chosen sector, or a strait.
export async function sketchDone() {
  const mode = S.seaMode, points = S.sketch.slice();
  if (mode === 'strait' ? points.length < 2 : points.length < 3)
    return S.say(mode === 'strait' ? 'A strait needs two points or more.' : 'An area needs three points or more.', true);
  const C = model.C;
  if (mode === 'area') {
    const r = chosenOf('sector');
    if (!r) return S.say('Choose the sector first.', true);
    model.edit(r, `${r.name}: one more area`, o => { o.areas = (o.areas || []).concat([points]); });
    S.seaMode = null;
    S.sketch = [];
    S.say('');
    return;
  }
  const isStrait = mode === 'strait';
  const name = await ask({ title: isStrait ? 'A new strait' : 'A new sector', answers: [isStrait ? 'MAKE THE STRAIT' : 'MAKE THE SECTOR', 'CANCEL'],
    text: isStrait ? 'Its name, as the game\'s lists will show it.' : 'Its name, by its sea: the sector is that sea\'s water, as the game fills it.',
    name: isStrait ? { label: 'Name', what: 'Points', value: 'New strait', works: t => ({ shown: `${points.length}`, refused: R.noName(t) }) }
      : { label: 'Name', what: 'Id', value: R.uniqueName('New sector', n => R.regionList().some(r => r.name === n)), works: R.sectorName } });
  if (!name) return;           // (the points stay: Enter again or Esc)
  S.seaMode = null;
  S.sketch = [];
  S.say('');
  if (isStrait) {
    const strait = { name, points };
    model.batch(`New strait ${name}`, () => {
      model.insert(model.list(C, 'straits', 'Straits'), strait, `New strait ${name}`);
    });
    S.select('strait', strait, false);
    return;
  }
  const region = { id: R.sectorName(name).id, name, areas: [points] };
  model.batch(`New sector ${name}`, () => {
    if (!model.regions) model.setRegions({ name: String(C.name || model.folder).replace(/^DCM /, ''), regions: [] }, 'Sea sectors');
    model.insert(model.regions.regions, region, `New sector ${name}`);
  });
  S.select('sector', region, false);
  S.say(`${name} made. ${(C.fleets || []).length ? 'Give it to a fleet of each side that has fleets: + sector on a fleet\'s card.' : ''}`);
}

// The points being reshaped: the chosen sector's areas, or the chosen strait's line as its one "area".
export function shapeOf() {
  const r = chosenOf('sector'), s = chosenOf('strait');
  if (S.seaMode !== 'reshape') return null;
  if (r) return { ref: r, lines: r.areas || [], closed: true, least: 3, name: r.name };
  if (s) return { ref: s, lines: [s.points || []], closed: false, least: 2, name: s.name };
  return null;
}
const pointsOf = (o, a) => o.areas ? o.areas[a] : o.points;

// A point ("a:i", from the hit) dragged to a place.
export function movePoint(key, lat, lon) {
  const shape = shapeOf();
  if (!shape) return;
  const [a, i] = key.split(':').map(Number);
  if (!shape.closed) { const no = R.straitPointRefused(lat, lon); if (no) return S.say(no, true); }
  model.edit(shape.ref, `${shape.name}: a point moved`, o => { pointsOf(o, a)[i] = [R.round(lat), R.round(model.cont(lon))]; });
}

export function removePoint(key) {
  const shape = shapeOf();
  if (!shape) return;
  const [a, i] = key.split(':').map(Number), points = shape.lines[a];
  if (!points) return;
  const no = R.pointRemoveRefused(points, shape.least);
  if (no) return S.say(no, true);
  S.hovered = null;
  model.edit(shape.ref, `${shape.name}: a point taken out`, o => { pointsOf(o, a).splice(i, 1); });
}

// A click on an edge of the shape being reshaped (within 6 pixels) puts a point there. Returns whether it did.
export function edgeClick(g) {
  const shape = shapeOf();
  if (!shape) return false;
  let best = null, reach = 6;
  shape.lines.forEach((pts, a) => {
    const n = pts.length, last = shape.closed ? n : n - 1;
    for (let i = 0; i < last; i++) {
      const p = pts[i], q = pts[(i + 1) % n];
      Globe.project(p[0], model.cont(p[1]), P);
      if (P[2] <= 0.02) continue;
      const ax = P[0], ay = P[1];
      Globe.project(q[0], model.cont(q[1]), P);
      if (P[2] <= 0.02) continue;
      const dx = P[0] - ax, dy = P[1] - ay, len = dx * dx + dy * dy || 1;
      const k = Math.max(0, Math.min(1, ((g.x - ax) * dx + (g.y - ay) * dy) / len)), d = Math.hypot(ax + k * dx - g.x, ay + k * dy - g.y);
      if (d < reach && k > 0.02 && k < 0.98) { reach = d; best = { a, at: i + 1 }; }
    }
  });
  if (!best) return false;
  if (!shape.closed) { const no = R.straitPointRefused(g.lat, g.lon); if (no) { S.say(no, true); return true; } }
  model.edit(shape.ref, `${shape.name}: a point added`, o => { pointsOf(o, best.a).splice(best.at, 0, [R.round(g.lat), R.round(g.lon)]); });
  return true;
}

// ---- Supply ----
// (A depot's "convoys" and "escorts" are not offered: since rework N2 the game reads them only for an older save's dissolved convoy
// fleets, so a new campaign plays the same whatever they hold. A file that has them keeps them as they are.)
const DEPOT_NUMBERS = [['airlifts', 'Airlifts'], ['production', 'Production']];

export const supply = {
  title: 'Supply',
  html() {
    const C = model.C, side = sideOfTab(), depots = (C.bases || []).filter(b => b.depot && b.side === side.id).sort(byName);
    const open = S.supplyAt && depots.includes(S.supplyAt) ? S.supplyAt : null;
    const lanes = S.lanes.off ? `<div class="note">The game's own routes can't be shown here (${esc(S.lanes.off)}): the lines go straight from depot to base.</div>`
      : S.lanes.list ? '<div class="note">The lines on the globe are the game\'s own sea lanes, round the land.</div>' : '';
    // (What the game's chain leaves unsupplied by sea, for this side, in its own words.)
    const unreached = (S.lanes.list && S.lanes.unreached || []).filter(u => u.side === side.id);
    const cut = unreached.length ? `<h4>Not reached by sea · ${unreached.length}</h4>${unreached.map(u => `<div class="row" data-base="${esc(u.to)}"><span class="name">${esc(baseName(u.to))}</span><small>${esc(u.why || '')}</small></div>`).join('')}` : '';
    const card = d => {
      const fed = C.bases.filter(b => b.supplyFrom === d.id).sort(byName), fleets = (C.fleets || []).filter(f => f.depot === d.id);
      // (Airlift.FlightsAt: 0 or none is one flight, so the head says what the game flies.)
      const flights = d.airlifts > 0 ? d.airlifts : 1;
      const head = `<b>${esc(d.name)}</b><small>${esc(flights)} airlift flight${flights === 1 ? '' : 's'}${d.airlifts > 0 ? '' : ' (game default)'} · production ${esc(d.production || 0)}${(d.topsUp || []).length ? ' · tops up ' + esc(d.topsUp.map(baseName).join(', ')) : ''}</small>`;
      const chips = `<div class="chips" style="margin-top:5px">${fleets.map(f => `<span class="chip" title="Fleet: its depot">${esc(f.name)}</span>`).join('')}`
        + fed.map(b => `<span class="chip">${esc(b.name)}${d === open ? ' ' + chipX('unfeed', b.id, 'Supplied from the nearest depot instead') : ''}</span>`).join('')
        + (d === open ? '<span class="chip add" data-act="addFeeds">+ feeds</span>' : '') + '</div>';
      if (d !== open)
        return `<div class="card ${model.tint(d.side) === 1 ? 'blueb' : 'redb'}" data-act="depot" data-arg="${esc(d.id)}" style="cursor:pointer">${head}${chips}</div>`;
      const others = depots.filter(x => x !== d && !(d.topsUp || []).includes(x.id));
      const feedable = C.bases.filter(b => b.side === d.side && b !== d && b.supplyFrom !== d.id).sort(byName);
      const why = R.depotInUse(d);
      // (Open, only its head closes it again: a click on a field's label or a note leaves it open.)
      return `<div class="card ${model.tint(d.side) === 1 ? 'blueb' : 'redb'} sel"><div data-act="depot" data-arg="${esc(d.id)}" style="cursor:pointer">${head}</div>
        <div style="margin-top:6px">${DEPOT_NUMBERS.map(([k, label]) => field(label, number('depot.' + k, d[k] || 0))).join('')}</div>
        <div class="note">Airlifts at 0: the game's own, one flight. Production weighs this depot against its side's others (0 counts as 1).</div>
        <h4>Feeds</h4>${chips}
        ${S.supplyAdd === 'feeds' ? field('Base', pick('depot.feeds', [['', feedable.length ? 'Choose a base' : 'No other base']].concat(feedable.map(b => [b.id, b.name])), '')) : ''}
        <h4>Tops up</h4>
        <div class="chips">${(d.topsUp || []).map(id => `<span class="chip">${esc(baseName(id))} ${chipX('untop', id, 'No longer tops it up')}</span>`).join('')}<span class="chip add" data-act="addTopsUp">+ tops up</span></div>
        ${S.supplyAdd === 'topsUp' ? field('Depot', pick('depot.topsUp', [['', others.length ? 'Choose a depot' : 'No other depot']].concat(others.map(b => [b.id, b.name])), '')) : ''}
        <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('undepot', 'No longer a depot', false, why)}<div class="tile" data-base="${esc(d.id)}">Open in Bases</div></div></div>`;
    };
    const candidates = C.bases.filter(b => b.side === side.id && !b.depot).sort(byName);
    return `
      <div class="note">You choose the depots and who feeds whom. The game routes the convoys themselves, round the land.</div>
      ${lanes}
      ${sideTabs(S.sideTab)}
      ${field('Merchant pool', number('side.merchantPool', side.merchantPool || 0))}
      <div class="note">The share of its lanes' need this side's merchants start with (0: all of it; 1.2 starts it with a fifth more). The game uses it for the player's side.</div>
      <h4>Depots · ${depots.length}</h4>
      ${depots.map(card).join('') || '<div class="note">This side has no depots.</div>'}
      ${cut}
      ${S.makingDepot ? field('Base', pick('supply.makeDepot', [['', candidates.length ? 'Choose a base' : 'Every base is a depot']].concat(candidates.map(b => [b.id, b.name])), '')) : ''}
      <button class="btn" data-act="makeDepot">MAKE A BASE A DEPOT</button>`;
  },

  click(t, d) {
    const act = d.act, open = S.supplyAt;
    if (!act) return false;
    if (act === 'depot') {
      const b = model.base(d.arg);
      if (!b) return true;
      S.supplyAt = S.supplyAt === b ? null : b;
      S.supplyAdd = null;
      if (S.supplyAt) S.fly(b.lat, model.cont(b.lon), 0);
      S.openPanel();
      S.redraw();
      return true;
    }
    if (act === 'makeDepot') { S.makingDepot = !S.makingDepot; S.openPanel(); return true; }
    if (!open) return false;
    switch (act) {
      case 'addFeeds': S.supplyAdd = S.supplyAdd === 'feeds' ? null : 'feeds'; S.openPanel(); return true;
      case 'addTopsUp': S.supplyAdd = S.supplyAdd === 'topsUp' ? null : 'topsUp'; S.openPanel(); return true;
      case 'unfeed': {
        const b = model.base(d.arg);
        if (b) model.edit(b, `${b.name}: supplied from the nearest depot`, o => { delete o.supplyFrom; });
        return true;
      }
      case 'untop': {
        const other = d.arg;
        model.edit(open, `${open.name}: no longer tops up ${baseName(other)}`, o => {
          o.topsUp = (o.topsUp || []).filter(x => x !== other);
          if (!o.topsUp.length) delete o.topsUp;
        });
        return true;
      }
      case 'undepot': {
        const no = R.depotInUse(open);
        if (no) return refuse(no);
        const b = open;
        S.supplyAt = null;
        // (Validate refuses "convoys" or "escorts" on a base that is not a depot: they go with it, in the same step.)
        model.edit(b, `${b.name}: no depot`, o => { delete o.depot; delete o.convoys; delete o.escorts; });
        return true;
      }
    }
    return false;
  },

  change(t) {
    const key = t.dataset.key, v = t.value, C = model.C;
    if (!key) return false;
    if (key === 'side.merchantPool') {
      const side = sideOfTab(), no = R.merchantPoolRefused(v);
      if (no) return refuse(no);
      model.edit(side, `${side.name}: merchant pool ${+v}`, o => { if (+v) o.merchantPool = +v; else delete o.merchantPool; });
      return true;
    }
    if (key === 'supply.makeDepot') {
      const b = model.base(v);
      if (!b) return false;
      model.edit(b, `${b.name}: a depot`, o => { o.depot = true; });
      S.makingDepot = false;
      S.supplyAt = b;
      return true;
    }
    const d = S.supplyAt;
    if (!d || !C.bases.includes(d)) return false;
    if (key.startsWith('depot.') && DEPOT_NUMBERS.some(([k]) => key === 'depot.' + k)) {
      const k = key.slice(6), no = R.depotNumberRefused(k, v);
      if (no) return refuse(no);
      // (0 is the game's own default, as when the field is left out: the file keeps only what differs.)
      model.edit(d, `${d.name}: ${k} ${+v}`, o => { if (+v) o[k] = +v; else delete o[k]; });
      return true;
    }
    if (key === 'depot.feeds') {
      const b = model.base(v);
      if (!b) return false;
      const no = R.supplyFromRefused(b, d.id);
      if (no) return refuse(no);
      model.edit(b, `${b.name}: supplied from ${d.name}`, o => { o.supplyFrom = d.id; });
      S.supplyAdd = null;
      return true;
    }
    if (key === 'depot.topsUp') {
      const other = model.base(v);
      if (!other) return false;
      const no = R.topsUpRefused(d, other);
      if (no) return refuse(no);
      model.edit(d, `${d.name}: tops up ${other.name}`, o => { o.topsUp = (o.topsUp || []).concat([other.id]); });
      S.supplyAdd = null;
      return true;
    }
    return false;
  },
};

// What the game's lanes depend on, as text: when it changes, the host is asked for them again.
export function lanesKey() {
  const C = model.C;
  return JSON.stringify([(C.bases || []).map(b => [b.id, b.side, b.kind, b.lat, b.lon, b.port, b.depot, b.supplyFrom, b.topsUp, b.production]),
    (C.fleets || []).map(f => [f.id, f.side, f.base, f.depot, f.regions]), C.straits, C.bounds, model.regions]);
}
// What the game's fill of the sectors depends on.
export const previewKey = () => JSON.stringify([model.regions, model.C.straits, model.C.bounds]);
