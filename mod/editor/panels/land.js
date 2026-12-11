// The land's windows other than the front: land units and corps, railways, opening moves. Land units: select a division or corps on
// the globe or in the list, drag a division to a hex of land in the war, make a new one where you click (its nation, type and corps
// from the nearest unit of its side), edit it and its corps with the flat editor's rules, delete. Railways: stations, track laid
// station to station along the hexes, lifted a stretch at a time, a node's fields, the key cities and ports with no node yet. (The
// opening moves: opening.js.)

import { model } from '../model.js';
import { Globe } from '../globe.js';
import { land } from '../maps.js';
import * as L from '../landwar.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { choices, vocab } from '../vocab.js';
import { esc, field, text, number, pick, tick, value, dot, byName, nationLabel } from './kit.js';
import { startAreasHtml, shapeAct, shapeChange } from './shapes.js';

const war = () => model.C.landWar;
const P = [0, 0, 0];
const refuse = no => (S.say(no, true), true);
const tile = (act, name, on, why) => `<div class="tile${on ? ' on' : ''}${why ? ' off' : ''}" ${why ? `title="${esc(why)}"` : `data-act="${act}"`}>${esc(name)}</div>`;
const uniques = values => [...new Set(values.filter(v => v != null && v !== ''))];
// ((P2a) A corps' echelons are the loader's (CorpsDefinition, from the host: vocab.js); the page keeps only their words. Left out, a corps.)
const ECHELON_WORDS = { corps: 'Corps', army: 'Army' };
const echelonWord = c => ECHELON_WORDS[c.echelon || 'corps'] || c.echelon;
// ((P2d part 1) A station's kinds are the loader's (RailNodeDefinition.Kinds, vocab "railNodeKinds"); the page keeps only their words.)
const NODE_KIND_WORDS = { city: 'City', junction: 'Junction', port: 'Port', depot: 'Depot' };

// Where a place is on the screen, null round the back of the globe.
function screen(lat, lon) {
  Globe.project(lat, model.cont(lon), P);
  return P[2] > 0.02 ? [P[0], P[1]] : null;
}
// The nearest of some things to a point of the screen, within reach (pixels).
function nearest(items, place, x, y, reach) {
  let best = null;
  for (const item of items) {
    const at = place(item), s = at && screen(at[0], at[1]);
    if (!s) continue;
    const d = Math.hypot(s[0] - x, s[1] - y);
    if (d < reach) { reach = d; best = item; }
  }
  return best;
}

export function setLandMode(mode, hint) {
  S.landMode = S.landMode === mode ? null : mode;
  S.lineFrom = null;
  S.doomed = null;
  S.crossFrom = null;
  S.crossForm = null;
  S.say(S.landMode ? hint : '');
  S.openPanel();
  S.redraw();
}

// ---- Sea crossings: a tunnel, bridge, causeway or rail ferry between two stations (RailCrossingDefinition) ----
// A click in Sea crossing mode: the first station, then the second, which opens the form for its kind and name.
export function crossingClick(g, x, y) {
  const r = war() && war().rail;
  if (!r) return;
  const n = nearest(r.nodes, L.nodePlace, x, y, 10);
  if (!n) return S.say('Click a station: a crossing joins two.', true);
  if (!S.crossFrom || !r.nodes.includes(S.crossFrom)) {
    S.crossFrom = n;
    S.crossForm = null;
    S.say(`From ${n.name}: now click the station at the other end.`);
    S.redraw();
    return;
  }
  const a = S.crossFrom, no = R.crossingRefused(a, n);
  if (no) return S.say(no, true);
  S.crossForm = { a: a.id, b: n.id, kind: 'ferry', name: `${a.name} – ${n.name} ferry` };
  S.crossFrom = null;
  S.landMode = null;
  S.say('');
  S.openPanel();
  S.redraw();
}

function crossingForm() {
  const f = S.crossForm;
  if (!f) return '';
  const a = L.node(f.a), b = L.node(f.b);
  return `<div class="card" style="margin-top:6px"><b>${esc((a || {}).name || f.a)} – ${esc((b || {}).name || f.b)}</b>
    ${field('Kind', pick('cross.kind', R.crossingKinds(), f.kind))}
    ${field('Name', text('cross.name', f.name))}
    <div class="note">A ferry carries supply as track does, but is never a strike target; a tunnel, bridge or causeway is a fixed link.</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('makeCrossing', 'Make the crossing')}${tile('cancelCrossing', 'Cancel')}</div></div>`;
}

function makeCrossing() {
  const f = S.crossForm, r = war() && war().rail;
  if (!f || !r) return;
  const a = L.node(f.a), b = L.node(f.b), no = R.crossingRefused(a, b) || R.noName(f.name);
  if (no) return refuse(no);
  if (!R.crossingKinds().includes(f.kind)) return refuse(`A crossing is a ${R.crossingKinds().join(', ')}.`);
  const crossing = { a: a.id, b: b.id, kind: f.kind, name: f.name.trim() };
  model.batch(`New crossing ${crossing.name}`, () => {
    model.insert(model.list(r, 'crossings', 'Crossings'), crossing, `New crossing ${crossing.name}`);
  });
  S.crossForm = null;
}

// ---- Land units and corps ----
export const landUnits = {
  title: 'Land units',
  html() {
    const C = model.C, ix = model.index(), w = war();
    if (!w)
      return '<div class="note">This campaign has no land war.</div>';
    const d = S.selected && S.selected.kind === 'division' ? S.selected.ref : null;
    const c = S.selected && S.selected.kind === 'corps' ? ix.corps.get(S.selected.ref.id) : d ? ix.corps.get(d.corps) : null;
    const corps = [...ix.corps.values()];
    const list = (c ? `<h4>${esc(c.name)} · ${c.divisions.length}</h4>` + c.divisions.map((x, i) => `<div class="row${x === d ? ' sel' : ''}" data-division="${esc(c.id)}:${i}" data-drag="division">${dot(x.side)}<span class="name" title="${esc(x.name)}">${esc(x.name)}</span><small>${esc(x.type)}${x.brigade ? ' bde' : ''}</small></div>`).join('') + '<h4>All corps and armies</h4>' : `<h4>Corps and armies · ${corps.length}</h4>`)
      + corps.map(x => `<div class="row${c && x.id === c.id ? ' sel' : ''}" data-corps="${esc(x.id)}">${dot(x.side)}<span class="name" title="${esc(x.name)}">${esc(x.name)}</span><small>${x.divisions.length}</small></div>`).join('')
      + corpsless(d);
    const form = S.corpsForm ? corpsForm() : '';
    if (d) return divisionHtml(d, c) + form + list;
    if (c) return corpsHtml(c) + form + list;
    // ((Campaign editor 1.1, P2c part 3) The land war's start areas (panels/shapes.js), above the long list of corps.)
    return `
      <div class="note">Drag a division to move it: it stands on a hex of land in the war. Zoom in to see the divisions; further out the map shows their corps.</div>
      <div class="tiles" style="grid-template-columns:1fr 1fr">${tile('newDivision', 'New division', S.landMode === 'division', land.none ? (R.hasLand() ? 'The land map has not been made yet' : R.NO_LAND) : '')}${tile('newCorps', 'New corps', !!S.corpsForm)}</div>
      ${form}${startAreasHtml()}${list}`;
  },

  click(t, d) {
    const C = model.C, ix = model.index();
    if (war() && shapeAct(d)) return true;
    const div = S.selected && S.selected.kind === 'division' ? S.selected.ref : null;
    const cor = S.selected && S.selected.kind === 'corps' ? S.selected.ref : div ? (ix.corps.get(div.corps) || {}).corps : null;
    const act = d.act;
    if (act === 'newDivision') { setLandMode('division', 'Click land in the war where the new division stands. Esc to stop.'); return true; }
    if (act === 'newCorps') {
      const from = div || cor || null, side = from ? from.side : C.sides[0].id;
      S.corpsForm = S.corpsForm ? null : { name: '', side, nation: from ? from.nation : ((model.sideOf(side) || {}).nations || [])[0] || '', echelon: 'corps', parent: cor && !div ? cor.name : (cor && cor.parent) || '' };
      S.openPanel();
      return true;
    }
    if (act === 'cancelCorps') { S.corpsForm = null; S.openPanel(); return true; }
    if (act === 'makeCorps') return makeCorps(div), true;
    if (act === 'loose') { const u = ix.divisions[+d.loose]; if (u) S.select('division', u, true); return true; }
    if (act === 'stack') { const x = L.stacks().get(L.unitCell(div)), u = x && x[+d.arg]; if (u) S.select('division', u, false); return true; }
    if (act === 'showDivision' && div) { const at = L.unitPlace(div); if (at) S.fly(at[0], at[1], 40); return true; }
    if (act === 'deleteDivision' && div) return deleteDivision(div), true;
    if (act === 'deleteCorps' && cor) {
      const no = R.corpsRemoveRefused(cor);
      if (no) return refuse(no);
      S.selected = null;
      model.remove(war().corps, cor, `Delete ${cor.name}`);
      return true;
    }
    // ((Campaign editor 1.1, P2d part 1; the design page tools/GlobeEditor/landwar.html, part E) A corps' "support" (CorpsDefinition.support: a command that is no
    // field army; far out its divisions go with the nearest field army of its side on its front, Sim/Fronts/FrontCorps). Left out when off,
    // as the game reads it.)
    if ('tick' in d && d.tick === 'support' && cor && !div) {
      model.edit(cor, `${cor.name}: ${cor.support ? 'a field army' : 'support, no field army'}`, o => { if (o.support) delete o.support; else o.support = true; });
      return true;
    }
    if ('tick' in d && d.tick === 'brigade' && div) {
      model.edit(div, `${div.name}: ${div.brigade ? 'a division' : 'a brigade'}`, o => { if (o.brigade) delete o.brigade; else o.brigade = true; });
      return true;
    }
    return false;
  },

  change(t) {
    const key = t.dataset.key, v = t.value, ix = model.index();
    if (!key) return false;
    if (key.startsWith('shape.')) return shapeChange(t);
    if (key.startsWith('form.')) { S.corpsForm[key.slice(5)] = v; if (key === 'form.side') { S.corpsForm.nation = ((model.sideOf(v) || {}).nations || [])[0] || ''; return true; } return false; }
    const div = S.selected && S.selected.kind === 'division' ? S.selected.ref : null;
    if (key.startsWith('d.') && div) {
      const f = key.slice(2), templates = model.C.divisionTemplates || [];
      switch (f) {
        case 'name': { const no = R.unitNameRefused(div, v); if (no) return refuse(no); model.edit(div, `Rename ${div.name}`, o => { o.name = v.trim(); }); return true; }
        case 'nation': model.edit(div, `${div.name}: ${v}`, o => { o.nation = v; R.fitTemplate(o); }); return true;
        case 'type': model.edit(div, `${div.name}: ${v}`, o => { o.type = v; }); return true;
        case 'strength': { const no = R.strengthRefused(v); if (no) return refuse(no); model.edit(div, `${div.name}: strength ${+v}`, o => { o.strength = +v; }); return true; }
        case 'corps': {
          const c = v ? ix.corps.get(v) : null;
          if (v && (!c || c.side !== div.side)) return refuse('A unit\'s corps is a corps of its side.');
          model.edit(div, v ? `${div.name} to ${c.name}` : `${div.name}: no corps`, o => { if (v) o.corps = v; else delete o.corps; });
          return true;
        }
        case 'side':
          model.edit(div, `${div.name} to ${model.sideName(v)}`, o => {
            o.side = v;
            delete o.corps;
            const own = (model.sideOf(v) || {}).nations || [];
            if (!own.includes(o.nation)) o.nation = own.find(n => templates.some(x => x.nation === n)) || o.nation;
            R.fitTemplate(o);
          });
          return true;
      }
      return false;
    }
    const corps = S.selected && S.selected.kind === 'corps' ? S.selected.ref : div ? (ix.corps.get(div.corps) || {}).corps : null;
    if (key.startsWith('c.') && corps) {
      const f = key.slice(2);
      if (f === 'name') { const no = R.noName(v); if (no) return refuse(no); model.edit(corps, `Rename ${corps.name}`, o => { o.name = v.trim(); }); return true; }
      if (f === 'parent') { model.edit(corps, `${corps.name}: under ${v.trim() || 'nobody'}`, o => { if (v.trim()) o.parent = v.trim(); else delete o.parent; }); return true; }
      if (f === 'echelon') { model.edit(corps, `${corps.name}: ${v}`, o => { o.echelon = v; }); return true; }
    }
    return false;
  },

  input(t) {
    const key = t.dataset.key;
    if (key && key.startsWith('form.') && S.corpsForm) { S.corpsForm[key.slice(5)] = t.value; return true; }
    return false;
  },
};

function divisionHtml(d, c) {
  const C = model.C, ix = model.index(), templates = C.divisionTemplates || [];
  const sideNations = [...((model.sideOf(d.side) || {}).nations || []), ...ix.divisions.filter(x => x.side === d.side).map(x => x.nation)];
  const nations = uniques([...sideNations.filter(n => templates.some(t => t.nation === n)), d.nation]).sort();
  const types = uniques([...templates.filter(t => t.nation === d.nation).map(t => t.type), d.type]);
  const corps = [...ix.corps.values()].filter(x => x.side === d.side).sort(byName);
  const stack = d.at ? (L.stacks().get(L.unitCell(d)) || []) : [];
  const others = stack.map((u, i) => [u, i]).filter(([u]) => u !== d);
  return `
    <h4>${d.brigade ? 'Brigade' : 'Division'} · ${esc(model.sideName(d.side))}</h4>
    ${field('Name', text('d.name', d.name))}
    ${field('Nation', pick('d.nation', nations.map(n => [n, nationLabel(n)]), d.nation))}
    ${field('Type', pick('d.type', types, d.type))}
    ${field('Strength', number('d.strength', d.strength == null ? 100 : d.strength))}
    ${field('Corps', pick('d.corps', [['', 'None']].concat(corps.map(x => [x.id, x.name])), d.corps || ''))}
    ${field('Side', pick('d.side', C.sides.map(s => [s.id, s.name]), d.side))}
    <div style="margin:4px 0">${tick('brigade', 'A brigade, not a division', !!d.brigade)}</div>
    ${others.length ? `<h4>Also in this hex · ${others.length}</h4>` + others.map(([u, i]) => `<div class="row" data-act="stack" data-arg="${i}">${dot(u.side)}<span class="name">${esc(u.name)}</span><small>${esc(u.type)}</small></div>`).join('') : ''}
    ${c ? `<h4>Its ${esc(echelonWord(c).toLowerCase())}</h4>${field('Name', text('c.name', c.name))}${field('Parent', text('c.parent', c.parent || ''))}` : ''}
    <div class="tiles" style="margin-top:6px">${tile('showDivision', 'Show on the globe', false, d.at ? '' : 'It has no place')}${tile('newCorps', 'New corps', !!S.corpsForm)}${tile('deleteDivision', 'Delete')}</div>`;
}

function corpsHtml(c) {
  const why = R.corpsRemoveRefused(c.corps);
  return `
    <h4>${esc(echelonWord(c))} · ${esc(model.sideName(c.side))}</h4>
    ${field('Name', text('c.name', c.name))}
    ${field('Parent', text('c.parent', c.parent || ''))}
    ${field('Echelon', pick('c.echelon', choices('echelons', ECHELON_WORDS), c.echelon || 'corps'))}
    ${field('Nation', value(c.nation || ''))}
    <div style="margin:4px 0">${tick('support', 'Support: no field army (airborne, marines, special forces)', !!c.corps.support)}</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('newCorps', 'New corps', !!S.corpsForm)}${tile('deleteCorps', 'Delete corps', false, why)}</div>`;
}

// Divisions in no corps, so every unit can be found in the list.
function corpsless(d) {
  const ix = model.index(), loose = ix.divisions.filter(x => !ix.corps.has(x.corps));
  if (!loose.length) return '';
  return `<h4>In no corps · ${loose.length}</h4>` + loose.map(x => `<div class="row${x === d ? ' sel' : ''}" data-act="loose" data-loose="${ix.divisions.indexOf(x)}" data-drag="division">${dot(x.side)}<span class="name" title="${esc(x.name)}">${esc(x.name)}</span><small>${esc(x.type)}</small></div>`).join('');
}

function corpsForm() {
  const C = model.C, f = S.corpsForm, nations = uniques([...((model.sideOf(f.side) || {}).nations || []), f.nation]);
  return `<div class="card" style="margin-top:6px"><b>New corps</b>
    ${field('Name', text('form.name', f.name))}
    ${field('Side', pick('form.side', C.sides.map(s => [s.id, s.name]), f.side))}
    ${field('Nation', pick('form.nation', nations.map(n => [n, nationLabel(n)]), f.nation))}
    ${field('Echelon', pick('form.echelon', choices('echelons', ECHELON_WORDS), f.echelon))}
    ${field('Parent', text('form.parent', f.parent))}
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px"><div class="tile" data-act="makeCorps">Make it</div><div class="tile" data-act="cancelCorps">Cancel</div></div></div>`;
}

// A new corps from the form; a division chosen when it was opened, of the same side, joins it (as the flat page's New corps did).
function makeCorps(div) {
  const f = S.corpsForm, w = war(), name = (f.name || '').trim();
  const no = R.noName(name);
  if (no) return refuse(no);
  w.corps = w.corps || [];
  const id = R.unique(R.slug(name) || 'corps', i => w.corps.some(x => x.id === i));
  const item = { id, name, side: f.side, nation: f.nation, echelon: f.echelon || 'corps' };
  if ((f.parent || '').trim()) item.parent = f.parent.trim();
  const joins = div && div.side === f.side ? div : null;
  model.batch(`New corps ${name}`, () => {
    model.insert(w.corps, item, `New corps ${name}`);
    if (joins) model.edit(joins, `${joins.name} to ${name}`, o => { o.corps = id; });
  });
  S.corpsForm = null;
  if (!joins) S.select('corps', item, false);
  else S.openPanel();
  S.say(joins ? `${name} made, and ${joins.name} is in it.` : `${name} made: give it divisions from their own windows.`);
}

function deleteDivision(d) {
  const list = model.index().listOf.get(d);
  if (!list) return;
  S.selected = null;
  model.remove(list, d, `Delete ${d.name}`);
}

// A division dropped on the globe: on a hex of land in the war, at its centre.
export function dropDivision(d, lat, lon) {
  const c = L.cellOf(lat, lon);
  if (c < 0) return S.say(`${d.name} needs land in the war: ${R.NOT_IN_WAR}.`, true);
  model.edit(d, `Move ${d.name}`, o => { o.at = L.written(c); });
}

// A new division where the globe was clicked: its side the ground's, its nation, type and corps from the nearest unit of that side (the
// likeliest, and all three are to hand in the window).
export function placeDivision(g) {
  const C = model.C, c = L.cellOf(g.lat, g.lon);
  if (c < 0) return S.say(`Click land in the war: ${R.NOT_IN_WAR}.`, true);
  const sideNo = land.owner[c], side = C.sides[sideNo - 1];
  if (!side) return S.say(`Click land in the war: ${R.NOT_IN_WAR}.`, true);
  const s = screen(g.lat, g.lon), ix = model.index();
  const near = s ? nearest(ix.divisions.filter(d => d.side === side.id && d.at), d => d.at, s[0], s[1], 1e9) : null;
  const name = R.uniqueName('New division', n => ix.divisions.some(d => d.name === n));
  const item = { name, side: side.id, nation: near ? near.nation : (side.nations || [])[0], type: near ? near.type : 'infantry' };
  if (near && near.corps) item.corps = near.corps;
  item.strength = 100;
  item.at = L.written(c);
  const country = land.countries[land.country[c]];
  R.fitTemplate(item, country);
  // (The loader refuses a land unit with no template of its nation and type, and the save would fail in its words: said here instead.)
  const no = R.templateMissing(item, side, country);
  if (no) return S.say(no, true);
  // (The list made in the same undo step as the unit, so undo gives back a campaign without the key it never had.)
  const label = `New division at ${g.lat.toFixed(1)}, ${g.lon.toFixed(1)}`;
  model.batch(label, () => model.insert(model.list(war(), 'divisions', 'Land units'), item, label));
  model.fresh.add(item);
  S.landMode = null;          // (one a click, as the flat page's New land unit)
  S.select('division', item, false);
  S.say(`${name} made for ${side.name}: give it a name.`);
}

// ---- Railways ----
export const rail = {
  title: 'Railways',
  html() {
    const w = war();
    if (!w) return '<div class="note">This campaign has no land war.</div>';
    if (land.none) return `<div class="note">${R.hasLand() ? 'The land map has not been made yet: save the campaign once and the game makes it.' : esc(R.NO_LAND)}</div>`;
    const sel = S.selected, n = sel && sel.kind === 'node' ? sel.ref : null, place = sel && sel.kind === 'place' ? sel.ref : null;
    const tools = `<div class="tiles">${tile('station', 'New station', S.landMode === 'station')}${tile('line', 'Lay track', S.landMode === 'line')}${tile('erase', 'Lift track', S.landMode === 'erase')}</div>
      <div class="tiles" style="grid-template-columns:1fr;margin-top:4px">${tile('crossing', 'Sea crossing', S.landMode === 'crossing')}</div>${crossingForm()}`;
    const head = n ? nodeHtml(n) : place ? `
      <h4>${esc(place.name)}</h4>
      <div class="note">${esc(place.tags.join(', '))}. No station yet.</div>
      <div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-act="makePlace">Make it a station</div></div>` : `
      <div class="note">Track follows the hexes; one enemy hex on it cuts the line. Lay track clicks station to station: a key city or a port makes a station, plain land a waypoint. Drag a station to move it.</div>`;
    const q = (S.nodeQuery || '').toLowerCase();
    const rows = [
      ...L.nodes().filter(x => !x.bend).map(x => ({ name: x.name, html: `<div class="row${x === n ? ' sel' : ''}" data-node="${esc(x.id)}" data-drag="node"><span class="dot ${L.onTrack(x) ? 'track' : 'city'}"></span><span class="name" title="${esc(x.name)}">${esc(x.name)}</span><small>${esc(L.tagsOf(x).join(', '))}</small></div>` })),
      ...L.unlinkedPlaces().map(p => ({ name: p.name, html: `<div class="row${place && place.name === p.name ? ' sel' : ''}" data-act="place" data-arg="${esc(p.name)}"><span class="dot city"></span><span class="name">${esc(p.name)}</span><small>${esc(p.tags.join(', '))} · no station</small></div>` })),
    ].sort((a, b) => String(a.name).localeCompare(String(b.name)));
    const crossings = L.crossings();
    return `${head}${tools}
      <h4>Sea crossings · ${crossings.length}</h4>
      ${crossings.map((c, i) => `<div class="row" data-node="${esc(c.a)}"><span class="name">${esc(c.name || '')}</span><small>${esc(c.kind || '')} · ${esc((L.node(c.a) || {}).name || c.a)} – ${esc((L.node(c.b) || {}).name || c.b)}</small><small class="x" data-act="deleteCrossing" data-arg="${i}" title="Delete this crossing" style="cursor:pointer;font-size:14px;margin-left:8px">×</small></div>`).join('') || '<div class="note">None.</div>'}
      <h4>Stations, key cities and ports · ${rows.length}</h4>
      <input class="search" type="text" placeholder="Search" data-nodesearch value="${esc(S.nodeQuery || '')}">
      ${rows.map(r => r.html.replace('<div class="row', `<div style="${q && !String(r.name).toLowerCase().includes(q) ? 'display:none' : ''}" data-rowname="${esc(String(r.name).toLowerCase())}" class="row`)).join('')}`;
  },

  click(t, d) {
    const sel = S.selected, n = sel && sel.kind === 'node' ? sel.ref : null;
    const act = d.act;
    if (act === 'station') { setLandMode('station', 'Click a key city, a port or the land where the new station stands. Esc to stop.'); return true; }
    if (act === 'line') { setLandMode('line', 'Click stations, key cities, ports or land to lay track along the hexes, Esc to stop. A city or port makes a station, plain land a waypoint.'); return true; }
    if (act === 'erase') { setLandMode('erase', 'Click a line to lift it from station to station, Esc to stop.'); return true; }
    if (act === 'crossing') { setLandMode('crossing', 'Click the station at one end of the crossing, then the one at the other. Esc to stop.'); return true; }
    if (act === 'makeCrossing') return makeCrossing(), true;
    if (act === 'cancelCrossing') { S.crossForm = null; S.openPanel(); S.redraw(); return true; }
    if (act === 'deleteCrossing') {
      const c = L.crossings()[+d.arg];
      if (c) model.remove(war().rail.crossings, c, `Delete the crossing ${c.name}`);
      return true;
    }
    if (act === 'place') {
      const p = L.unlinkedPlaces().find(x => x.name === d.arg);
      if (p) { S.select('place', p, false); S.fly(p.lat, p.lon, 34); }
      return true;
    }
    if (act === 'makePlace' && sel && sel.kind === 'place') {
      const p = sel.ref, made = tryStation(p.name, p.lat, p.lon, p.tags.includes('port') && !p.tags.includes('city'));
      if (made) S.select('node', made, false);
      return true;
    }
    if (!n) return false;
    if (act === 'unlink') { setLinks(L.links().filter(l => !(l.includes(n.id) && l.includes(d.arg))), `Lift the line ${n.name} – ${(L.node(d.arg) || {}).name || d.arg}`); return true; }
    if (act === 'deleteNode') return removeNode(n), true;
    if (act === 'makeStation') {
      const name = (S.stationName || '').trim(), no = R.noName(name);
      if (no) return refuse(no);
      model.edit(n, `${name}: a station`, o => { o.name = name; o.kind = L.portOnHex(o) ? 'port' : 'city'; delete o.bend; });
      S.stationName = '';
      return true;
    }
    if ('tick' in d) {
      if (d.tick === 'source') { model.edit(n, `${n.name}: ${n.source ? 'no source' : 'a source of supply'}`, o => { if (o.source) delete o.source; else o.source = true; }); return true; }
      if (d.tick === 'port') {
        const on = !L.tagsOf(n).includes('port');
        if (!on && L.portOnHex(n)) return refuse(`A port stands on ${n.name}'s hex: it stays a port.`);
        // (A junction or a depot ticked a port and back is a junction or a depot again, not a city: the game's strike targets.)
        const was = portedFrom.get(n);
        if (on) portedFrom.set(n, n.kind);
        else portedFrom.delete(n);
        model.edit(n, `${n.name}: ${on ? 'a port' : 'no port'}`, o => { o.kind = on ? 'port' : was && was !== 'port' ? was : 'city'; });
        return true;
      }
      if (d.tick === 'city') return cityTag(n), true;
    }
    return false;
  },

  change(t) {
    const n = S.selected && S.selected.kind === 'node' ? S.selected.ref : null, key = t.dataset.key, v = t.value;
    if (key === 'stationName') { S.stationName = v; return false; }
    if (key === 'cross.kind' && S.crossForm) {
      // (A name still the one the page offered follows the kind: "… ferry" becomes "… bridge".)
      const f = S.crossForm, offered = `${(L.node(f.a) || {}).name} – ${(L.node(f.b) || {}).name} ${f.kind}`;
      if (f.name === offered) f.name = offered.slice(0, -f.kind.length) + v;
      f.kind = v;
      return true;
    }
    if (key === 'cross.name' && S.crossForm) { S.crossForm.name = v; return true; }
    if (!n || !key) return false;
    switch (key) {
      case 'n.name': { const no = R.noName(v); if (no) return refuse(no); model.edit(n, `Rename ${n.name}`, o => { o.name = v.trim(); }); return true; }
      case 'n.id': {
        const id = v.trim(), no = R.nodeIdRefused(n, id);
        if (no) return refuse(no);
        renameNode(n, id);
        return true;
      }
      // ((Campaign editor 1.1, P2d part 1; the design page tools/GlobeEditor/landwar.html, part E) The station's kind (RailNodeDefinition.kind, one of Kinds: CD:517-520;
      // left out, a city). Port is the Port tick's own: the kind before it is kept, so the tick taken off puts it back. Another kind takes the
      // node off the tick's memory; a port standing on the hex still ticks Port (L.tagsOf), as the game lands sea supply at a node at a port
      // base whatever its kind (LandRail.PortsOf). The Key city tick is the key city on the hex and stays apart from the kind.
      case 'n.kind': {
        const was = n.kind == null ? vocab.railNodeKindDefault : n.kind;
        if (v === was || !(vocab.railNodeKinds || []).includes(v)) return true;
        if (v === 'port') portedFrom.set(n, n.kind); else portedFrom.delete(n);
        model.edit(n, `${n.name}: a ${String(NODE_KIND_WORDS[v] || v).toLowerCase()}`, o => { o.kind = v; });
        return true;
      }
      case 'n.country': model.edit(n, `${n.name}: ${v}`, o => { o.country = v; }); return true;
      case 'n.theatre': model.edit(n, `${n.name}: theatre ${v.trim() || 'none'}`, o => { if (v.trim()) o.theatre = v.trim(); else delete o.theatre; }); return true;
      case 'n.baseId': model.edit(n, v ? `${n.name}: at ${(model.base(v) || {}).name || v}` : `${n.name}: at no base`, o => { if (v) o.baseId = v; else delete o.baseId; }); return true;
    }
    return false;
  },

  input(t) {
    if (t.dataset.key === 'stationName') { S.stationName = t.value; return true; }
    if (t.dataset.key === 'cross.name' && S.crossForm) { S.crossForm.name = t.value; return true; }
    if (!('nodesearch' in t.dataset)) return false;
    S.nodeQuery = t.value;
    const q = t.value.toLowerCase();
    for (const row of t.parentElement.querySelectorAll('.row[data-rowname]'))
      row.style.display = !q || row.dataset.rowname.includes(q) ? '' : 'none';
    return true;
  },
};

function nodeHtml(n) {
  const C = model.C, tags = L.tagsOf(n);
  const joined = L.links().filter(l => l.includes(n.id)).map(l => l[0] === n.id ? l[1] : l[0]).sort((a, b) => String((L.node(a) || {}).name || a).localeCompare(String((L.node(b) || {}).name || b)));
  const countries = uniques([...Object.keys(C.landNations || {}), n.country]);
  const bases = (C.bases || []).slice().sort(byName);
  const why = R.nodeRemoveRefused(n);
  return `
    <h4>${n.bend ? 'Waypoint · shapes the line, no station' : 'Station' + (tags.includes('station') ? ' · on the track' : ' · no track reaches it')}</h4>
    ${n.bend ? '' : field('Name', text('n.name', n.name)) + field('Id', text('n.id', n.id))}
    ${n.bend ? '' : field('Kind', pick('n.kind', choices('railNodeKinds', NODE_KIND_WORDS), n.kind == null ? vocab.railNodeKindDefault : n.kind))
      + `<div class="note sub">City, junction, port or depot (the game's: ${esc(String(NODE_KIND_WORDS[vocab.railNodeKindDefault] || vocab.railNodeKindDefault).toLowerCase())}). Junctions, depots and any station where three or more tracks meet are targets.</div>`}
    ${n.bend ? '' : `<div class="two" style="margin:4px 0">${tick('city', 'Key city', tags.includes('city'))}${tick('port', 'Port', tags.includes('port'))}</div>`}
    ${field('Country', pick('n.country', countries, n.country || ''))}
    ${field('Theatre', text('n.theatre', n.theatre || ''))}
    ${field('Base', pick('n.baseId', [['', 'None']].concat(bases.map(b => [b.id, b.name])), n.baseId || ''))}
    <div style="margin:4px 0">${tick('source', 'A source of its country\'s supply', !!n.source)}</div>
    <h4>${joined.length ? `Lines to · ${joined.length}` : 'Not linked'}</h4>
    ${joined.map(id => `<div class="row" data-node="${esc(id)}"><span class="name">${esc((L.node(id) || {}).name || id)}</span><small class="x" data-act="unlink" data-arg="${esc(id)}" title="Lift this line" style="cursor:pointer;font-size:14px">×</small></div>`).join('')}
    ${n.bend ? `<div class="card" style="margin-top:6px"><b>Make it a station</b>${field('Name', `<input type="text" data-key="stationName" value="${esc(S.stationName || '')}">`)}<div class="tiles" style="grid-template-columns:1fr;margin-top:6px"><div class="tile" data-act="makeStation">Make it a station</div></div></div>` : ''}
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin:6px 0">${tile('deleteNode', n.bend ? 'Delete waypoint' : 'Delete station', false, why)}</div>`;
}

// The links as a whole, one undo step (the list is replaced, never edited in place: undo puts the one before back).
export function setLinks(after, label) {
  const r = war().rail, before = r.links;
  model.run({ label, do: () => { r.links = after; }, undo: () => { r.links = before; } });
}

// A node's id, and every link and crossing that names it, in one step.
export function renameNode(n, id) {
  const was = n.id, r = war().rail, crossings = (r.crossings || []).filter(c => c.a === was || c.b === was);
  model.batch(`${n.name}: id ${id}`, () => {
    model.edit(n, `${n.name}: id ${id}`, o => { o.id = id; });
    setLinks(L.links().map(l => l.map(x => x === was ? id : x)), `${n.name}: id ${id}`);
    for (const c of crossings) model.edit(c, `${c.name}: ${id}`, o => { if (o.a === was) o.a = id; if (o.b === was) o.b = id; });
  });
}

// The Key city tick (named so apart from the Kind's "City"): a key city on the node's hex comes and goes with it. A city of that name on another hex stays the one city: the game
// refuses two of a name.
const untagged = new Map();     // (a key city ticked off, by its node: ticked back, the campaign's own city returns whole, to its list)
const portedFrom = new Map();   // (a node's kind before its Port tick was set, by the node: the tick taken off puts it back)
function cityTag(n) {
  const ix = model.index(), city = L.cityOfHex(n);
  if (city) {
    const list = ix.listOf.get(city);
    if (!list) return;
    const no = R.cityRemoveRefused(city);
    if (no) return refuse(no);
    untagged.set(n, [city, list]);
    model.remove(list, city, `${n.name}: no key city`);
    return;
  }
  const other = ix.cities.find(k => k.name === n.name);
  if (other) return S.say(`${n.name} is a key city already, on another hex: the game takes one city of a name.`, true);
  const C = model.C, at = L.nodePlace(n), was = untagged.get(n);
  if (was && !ix.cities.some(k => k.name === was[0].name)) return model.insert(was[1], was[0], `${n.name}: a key city`);
  model.batch(`${n.name}: a key city`, () => {
    model.insert(model.list(C, 'keyCities', 'Key cities'), { name: n.name, lat: R.round(at[0]), lon: R.round(at[1]), tier: 'minor' }, `${n.name}: a key city`);
  });
}

// A station on a hex: the waypoint there becomes it (one node a hex), else a new one; its kind a port where a port stands on the hex,
// its country the hex's, its theatre the nearest station's.
export function addStation(name, lat, lon, port) {
  const r = war().rail, cell = L.cellOf(lat, lon);
  if (cell < 0) throw new Error(`${name}: not on land in the war.`);
  const already = r.nodes.find(m => L.nodeCell(m) === cell);
  if (already && !already.bend) throw new Error(`That hex already has a node: ${already.name}.`);
  const kind = port || (L.hexPortIn(cell)) ? 'port' : 'city';
  if (already) {
    model.edit(already, `${name}: a station`, n => { n.name = name; n.kind = kind; n.lat = R.round(lat); n.lon = R.round(model.cont(lon)); delete n.bend; });
    return already;
  }
  const id = R.unique(R.slug(name) || 'station', i => r.nodes.some(m => m.id === i));
  const s = screen(lat, lon), near = s ? nearest(r.nodes.filter(m => !m.bend), L.nodePlace, s[0], s[1], 1e9) : null;
  const station = { id, name, lat: R.round(lat), lon: R.round(model.cont(lon)), kind, country: land.countries[land.country[cell]] };
  if (near && near.theatre) station.theatre = near.theatre;
  model.insert(r.nodes, station, `New station ${name}`);
  model.fresh.add(station);
  return station;
}
function tryStation(name, lat, lon, port) {
  try { return addStation(name, lat, lon, port); } catch (error) { S.say(error.message, true); return null; }
}

// New station: on a key city or a port near the click it takes its name, on plain land it is made to be named.
export function placeStation(g, x, y) {
  const r = war() && war().rail;
  if (!r) return;
  const city = nearest(model.index().cities, k => [k.lat, k.lon], x, y, 12);
  const port = city ? null : nearest((model.C.bases || []).filter(b => b.kind !== 'AirBase'), b => [b.lat, b.lon], x, y, 12);
  const at = city || port, name = at ? at.name : R.uniqueName('New station', n => r.nodes.some(m => m.name === n));
  let made = null;
  model.batch(`New station ${name}`, () => { made = tryStation(name, at ? at.lat : g.lat, at ? at.lon : g.lon, !!port); });
  if (!made) return;
  S.landMode = null;
  S.select('node', made, false);
  if (!at) S.say(`${name} made: give it a name.`);
}

// Lay track: a click on a node, or in a hex that has one, uses it; on a key city or a port, makes its station (of the waypoint there if
// there is one); anywhere else, a waypoint. The line runs from the last click to this one. One click is one undo step.
export function railClick(g, x, y) {
  const r = war().rail, c = L.cellOf(g.lat, g.lon);
  let n = nearest(r.nodes, L.nodePlace, x, y, 10) || (c >= 0 ? r.nodes.find(m => L.nodeCell(m) === c) : null);
  let refused = false;
  model.batch('Lay track', () => {
    const city = !n || n.bend ? nearest(model.index().cities, k => [k.lat, k.lon], x, y, 12) : null;
    const port = !city && (!n || n.bend) ? nearest((model.C.bases || []).filter(b => b.kind !== 'AirBase'), b => [b.lat, b.lon], x, y, 12) : null;
    const at = city || port;
    if (at && (!n || L.cellOf(at.lat, at.lon) === L.nodeCell(n))) {
      const made = tryStation(at.name, at.lat, at.lon, !!port);
      if (!made) { refused = true; return; }
      n = made;
    }
    if (!n) {
      if (c < 0) { S.say(`Track runs on land in the war: ${R.NOT_IN_WAR}.`, true); refused = true; return; }
      const id = R.unique('bend', i => r.nodes.some(m => m.id === i)), at2 = L.written(c);
      const theatre = (S.lineFrom && S.lineFrom.theatre) || (r.nodes[0] || {}).theatre;
      n = { id, name: 'Waypoint', lat: at2[0], lon: at2[1], kind: 'city', bend: true, country: land.countries[land.country[c]] };
      if (theatre) n.theatre = theatre;
      model.insert(r.nodes, n, 'New waypoint');
    }
    const from = S.lineFrom && r.nodes.includes(S.lineFrom) ? S.lineFrom : null, crossing = from && L.crossingOf(from.id, n.id);
    if (crossing) S.say(`${from.name} and ${n.name} are already joined by ${crossing.name}.`);
    else if (from && from !== n && !L.linked(from.id, n.id)) setLinks(L.links().concat([[from.id, n.id]]), `Track ${from.name} – ${n.name}`);
  });
  if (refused) return;
  S.lineFrom = n;
  S.redraw();
}

// The drawn stretch under a point of the screen, within 8 pixels: from one station to the next, its bends included.
export function lineAt(x, y) {
  let best = null, reach = 8;
  for (const h of S.trackHits) {
    const p = h.pts;
    for (let i = 2; i < p.length; i += 2) {
      const ax = p[i - 2], ay = p[i - 1], bx = p[i], by = p[i + 1];
      if (isNaN(ax) || isNaN(bx)) continue;
      const dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy || 1;
      const k = Math.max(0, Math.min(1, ((x - ax) * dx + (y - ay) * dy) / len)), d = Math.hypot(ax + k * dx - x, ay + k * dy - y);
      if (d < reach) { reach = d; best = h.segment; }
    }
  }
  return best;
}

// Lift track: a whole stretch off the map, one undo: its links, and its waypoints left with no track.
export function liftTrack(segment) {
  const r = war().rail, gone = new Set(segment.pairs.map(([a, b]) => [a, b].sort().join('|')));
  const after = L.links().filter(([a, b]) => !gone.has([a, b].sort().join('|')));
  const strays = [...new Set(segment.pairs.flat())].map(L.node).filter(n => n && n.bend && !after.some(l => l.includes(n.id)));
  const names = segment.pairs.flat().map(L.node).filter(n => n && !n.bend).map(n => n.name);
  model.batch(`Lift the track ${names.join(' – ') || 'between waypoints'}`, () => {
    setLinks(after, 'Lift track');
    for (const n of strays) model.remove(r.nodes, n, 'Waypoint');
  });
  if (S.selected && strays.includes(S.selected.ref)) S.selected = null;
}

// A node taken away: its links go; a waypoint is only a shape, so the line closes over it (unless its two ends are a crossing's); a
// station's lines end, and the waypoints that led only to it go too. One undo step puts all of it back.
export function removeNode(n) {
  const no = R.nodeRemoveRefused(n);
  if (no) return S.say(no, true);
  const r = war().rail, beforeNodes = r.nodes.slice(), beforeLinks = r.links;
  const nodesNow = r.nodes.filter(m => m !== n);
  let linksNow = L.links().filter(l => !l.includes(n.id));
  const others = L.links().filter(l => l.includes(n.id)).flat().filter(id => id !== n.id);
  if (n.bend && others.length === 2 && !L.crossingOf(others[0], others[1]) && !linksNow.some(l => l.includes(others[0]) && l.includes(others[1]))) linksNow.push(others);
  const todo = n.bend ? others.filter(id => !linksNow.some(l => l.includes(id))) : others.slice();
  while (todo.length) {
    const id = todo.pop(), m = nodesNow.find(x => x.id === id), left = linksNow.filter(l => l.includes(id));
    if (!m || !m.bend || left.length > 1) continue;
    nodesNow.splice(nodesNow.indexOf(m), 1);
    linksNow = linksNow.filter(l => !l.includes(id));
    todo.push(...left.flat().filter(x => x !== id));
  }
  // (The node list is put back in place, not replaced: the index and the selection hold its nodes.)
  const set = (list, links) => { r.nodes.splice(0, r.nodes.length, ...list); r.links = links; };
  S.selected = null;
  if (S.lineFrom && !nodesNow.includes(S.lineFrom)) S.lineFrom = null;
  model.run({ label: `Delete ${n.bend ? 'a waypoint' : n.name}`, do: () => set(nodesNow, linksNow), undo: () => set(beforeNodes, beforeLinks) });
}

// A node dragged: onto a hex of land in the war with no other node; a station stands at what is in that hex, a waypoint at its centre.
export function moveNode(n, lat, lon) {
  const c = L.cellOf(lat, lon);
  if (c < 0) return S.say(`Stations stand on land in the war: ${R.NOT_IN_WAR}.`, true);
  if (L.nodes().some(m => m !== n && L.nodeCell(m) === c)) return S.say('That hex already has a node: one node a hex.', true);
  const at = n.bend ? L.written(c) : L.placeInHex(c, n) || [R.round(lat), R.round(lon)];
  model.edit(n, `Move ${n.bend ? 'a waypoint' : n.name}`, o => { o.lat = at[0]; o.lon = R.round(at[1]); });
}
