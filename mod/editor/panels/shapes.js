// ((Campaign editor 1.1, P2c part 3; the design page tools/GlobeEditor/places.html, part F) Shapes on the globe: a side's territories
// (campaign.json "territories" { side: [{ name, polygon }] }, a tool of their own under WAR) and the land war's start areas ("landWar"
// "startAreas" [{ name, side, polygon }], in the Land tool). Each is a closed outline of [lat, lon] points, drawn and reshaped as a sea sector's
// area is (sea.js): Draw, then click its points, Enter or a double click closes it, Backspace takes a point back, Esc drops it; the chosen
// one's points are square handles to drag, Delete on one takes it out, a click on an edge puts one there.
//
// What the game does with them (read in the code, worded from it):
// - a territory (TerritoryDefinition.Contains: ray casting on latitude and longitude, its box first; only land counts, the outline may take in
//   sea): under fog of war the land inside the player's side's territories is shown clear on the campaign map (UI/Map/FogLayer.HomeLand :239);
//   when a side has outposts, the enemy's game master makes no big landing on a base or beach inside its territories but an outpost's
//   (EnemyLandingPlaces.Homeland :40-43, read by its Check :121, :152 and by EnemyLandings.Plan :331); a war end "all land" with a "territory"
//   counts the bases inside the loser's territory of that name, the first of the name (FrontOutcomes.Lost :1039-1041).
// - a start area: each land hex whose middle lies inside starts its side's (LandFronts.Build :191, the first area that holds it), over the
//   country's start owner and side; a land region's pockets and start line win over it, and so do the ground round a base taken at the start
//   (:198-209) and the hexes painted by hand (startCells, :211). Read when a campaign starts, never baked: the land map's inputs are the theatre,
//   the land straits, landNations, the bases and the key cities (LandMap.CampaignInputsHash), so a save bakes nothing for it; the page's land
//   tint is the host's (EditorMaps.LandJson, from the file), asked again after a save that changed the start areas (app.js).
// The loader's rules: a territory of a known side, at least three [lat, lon] points (CD:573-580), its points never checked against the
// bounds; a start area of a known side, at least three [lat, lon] points, every one inside the bounds (CD:1106-1109). Nothing else.

import { model } from '../model.js';
import { Globe } from '../globe.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { esc, field, pick, dot } from './kit.js';

const P = [0, 0, 0];
const LEAST = 3;      // (CD:578 and CD:1107: "at least three [lat, lon] points")
const tile = (act, name, on, why) => `<div class="tile${on ? ' on' : ''}${why ? ' off' : ''}" ${why ? `title="${esc(why)}"` : `data-act="${act}"`}>${esc(name)}</div>`;
const plural = (n, one) => `${n} ${one}${n === 1 ? '' : 's'}`;
const WORD = { territory: ['territory', 'Territory', 'territories'], startArea: ['start area', 'Start area', 'start areas'] };
// (The last refusal said here: taken off the status line when its shape is deleted or its tool is left (app.js setTool), never
// another window's words.)
export let shapeRefusal = '';
const refuse = no => { shapeRefusal = no; S.say(no, true); };
const unsay = () => { if (shapeRefusal && S.message() === shapeRefusal) S.say(''); shapeRefusal = ''; };

// ---- Where each lives ----
const territories = () => (model.C.territories && typeof model.C.territories === 'object' ? model.C.territories : {});
export const territoriesOf = side => Array.isArray(territories()[side]) ? territories()[side] : [];
export const startAreas = () => (model.C.landWar && Array.isArray(model.C.landWar.startAreas) ? model.C.landWar.startAreas : []);
// The side a territory is listed under, or null when it is in no list (taken out, undone).
export const territorySide = t => { for (const [s, l] of Object.entries(territories())) if (Array.isArray(l) && l.includes(t)) return s; return null; };
// The side a shape is of: a territory its list's, a start area its own "side".
export const sideOfShape = (kind, ref) => kind === 'territory' ? territorySide(ref) : ref && ref.side;
export const inCampaign = (kind, ref) => kind === 'territory' ? territorySide(ref) != null : startAreas().includes(ref);
// The shape the open tool has chosen: a territory in Territories, a start area in the Land tool.
export const shapeKind = () => S.tool === 'territories' ? 'territory' : S.tool === 'land' && model.C.landWar ? 'startArea' : null;
export function chosenShape() {
  const kind = shapeKind(), s = S.selected;
  return kind && s && s.kind === kind && inCampaign(kind, s.ref) ? s.ref : null;
}
export const tabSide = () => (model.C.sides[S.territoryTab] || model.C.sides[0]).id;
const nameOf = r => String(r && r.name || '').trim() || '(no name)';
const pointsOf = r => (r && Array.isArray(r.polygon) ? r.polygon : []);

// ---- The Territories window ----
export const territoriesPanel = {
  title: 'Territories',
  html() {
    const C = model.C, chosen = chosenShape();
    // (One chosen on the globe from the other side's dashed outlines: its side's tab.)
    if (chosen) { const i = C.sides.findIndex(s => s.id === territorySide(chosen)); if (i >= 0) S.territoryTab = i; }
    const side = tabSide(), list = territoriesOf(side);
    const tabs = `<div class="tabs whole">${C.sides.map((s, i) => `<button class="${s.id === side ? 'on' : ''}" data-act="territoryTab" data-arg="${i}" title="${esc(s.name)}">${esc(s.name)}</button>`).join('')}</div>`;
    const drawing = S.shapeMode === 'draw' && S.shapeDraft && S.shapeDraft.kind === 'territory';
    return `
      <div class="note">A side's home land. Under fog of war the land inside the player's side's territories is always shown. When a side has outposts, the enemy makes no big landing inside its territories, outposts aside. A war end may count the bases inside one.</div>
      ${tabs}
      <div class="tiles" style="grid-template-columns:1fr 1fr">${tile('drawShape', 'Draw a territory', drawing)}${tile('deleteShape', 'Delete', false, chosen ? null : 'Choose a territory first')}</div>
      ${drawing ? draftNote('territory') : ''}
      <h4>Territories · ${list.length}</h4>
      ${listHtml('territory', list, chosen)}
      ${chosen ? card('territory', chosen) : ''}
      ${landAreasHtml()}`;
  },
  click(t, d) {
    // ((places.html, part F)A start area listed here opens the Land tool with it chosen.)
    if (d.act === 'openStartArea') {
      const r = startAreas()[+d.arg];
      if (!r) return true;
      if (S.shapeMode) stopShape(true);
      S.setTool('land');
      S.select('startArea', r, false);
      const c = centreOf(r);
      if (c) S.fly(c[0], c[1], 0);
      return true;
    }
    if (d.act === 'territoryTab') {
      S.territoryTab = +d.arg;
      if (chosenShape() && territorySide(chosenShape()) !== tabSide()) S.selected = null;
      if (S.shapeMode) stopShape();
      S.openPanel(); S.redraw();
      return true;
    }
    return shapeAct(d);
  },
  change: t => shapeChange(t),
};

// ---- The Land tool's start areas (panels/land.js puts this in its window) ----
export function startAreasHtml() {
  const list = startAreas(), chosen = chosenShape(), drawing = S.shapeMode === 'draw' && S.shapeDraft && S.shapeDraft.kind === 'startArea';
  return `
    <h4>Start areas · ${list.length}</h4>
    <div class="note">Land a side holds when the war starts: each hex whose middle lies inside, over its country's side. A land region's pockets and start line, the ground round a base taken at the start and hexes painted in Front line win over it.</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr">${tile('drawShape', 'Draw a start area', drawing)}${tile('deleteShape', 'Delete', false, chosen ? null : 'Choose a start area first')}</div>
    ${drawing ? draftNote('startArea') : ''}
    ${listHtml('startArea', list, chosen)}
    ${chosen ? card('startArea', chosen) : ''}`;
}

// ((places.html, part F)The Territories window's last block: the land war's start areas, which the Land tool edits, each its
// name, its side and its points; none without a land war.)
function landAreasHtml() {
  if (!model.C.landWar) return '';
  const list = startAreas();
  const rows = list.map((r, i) => `<div class="row" data-act="openStartArea" data-arg="${i}" title="Open it in the Land tool">${dot(r.side)}<span class="name">${esc(nameOf(r))}</span>`
    + `<small>${esc(String(model.sideName(r.side) || r.side || 'no side').split(/[ /]/)[0])} · ${plural(pointsOf(r).length, 'point')}</small></div>`).join('');
  return `<h4>In the Land tool: start areas · ${list.length}</h4>${rows ? `<div class="tlist">${rows}</div>` : '<div class="note">None.</div>'}`;
}

function draftNote(kind) {
  return `<div class="note"><b>A new ${WORD[kind][0]}: ${plural(S.shapeDraft.points.length, 'point')}.</b> Click its points on the globe${kind === 'startArea' ? ', inside the campaign\'s map' : ''}. Enter or a double click closes it, Backspace takes the last point back, Esc drops it.</div>`;
}

function listHtml(kind, list, chosen) {
  const rows = list.map((r, i) => {
    const on = r === chosen, side = sideOfShape(kind, r);
    // (Its side by the first word of its name, as the design page lists them: "NATO · 8 points".)
    const more = kind === 'startArea' ? `${esc(String(model.sideName(side) || side || 'no side').split(/[ /]/)[0])} · ` : '';
    return `<div class="row${on ? ' sel' : ''}" data-act="pickShape" data-arg="${i}">${on ? '<span class="dot" style="background:var(--orange)"></span>' : dot(side)}<span class="name">${esc(nameOf(r))}</span><small>${more}${plural(pointsOf(r).length, 'point')}</small></div>`;
  }).join('');
  return `<div class="tlist">${rows || '<div class="note">None yet.</div>'}</div>`;
}

function card(kind, r) {
  const side = sideOfShape(kind, r);
  // (The side's whole name: the pick on its own line under its label, the card's full width.)
  const sidePick = kind === 'startArea'
    ? field('Side', pick('shape.side', (model.sideOf(side) ? [] : [[side == null ? '' : side, side == null ? 'none' : side]]).concat(model.C.sides.map(s => [s.id, s.name])), side == null ? '' : side)).replace('class="field"', 'class="field whole"') : '';
  return `<div class="card sel"><b>${esc(nameOf(r))}</b><small>${WORD[kind][1]} · ${plural(pointsOf(r).length, 'point')}</small>
    ${field('Name', `<input type="text" data-key="shape.name" value="${esc(r.name == null ? '' : r.name)}" placeholder="none">`)}
    ${sidePick}
    <button class="btn" data-act="reshapeShape" style="margin:4px 0 2px">RESHAPE ON THE GLOBE</button>
    <div class="note">Drag a point to move it, click an edge to put a point there, Delete on a point takes it out.</div></div>`;
}

// ---- What the two windows share ----
export function shapeAct(d) {
  const kind = shapeKind(), chosen = chosenShape();
  if (!kind) return false;
  if (d.act === 'pickShape') {
    const r = (kind === 'territory' ? territoriesOf(tabSide()) : startAreas())[+d.arg];
    if (!r) return true;
    if (S.shapeMode) stopShape(true);
    S.select(kind, r, false);
    const c = centreOf(r);
    if (c) S.fly(c[0], c[1], 0);
    return true;
  }
  if (d.act === 'drawShape') {
    if (S.shapeMode) return stopShape(), true;
    S.selected = null;
    S.shapeMode = 'draw';
    S.shapeDraft = { kind, side: kind === 'territory' ? tabSide() : null, points: [] };
    S.say(`Click the points of the new ${WORD[kind][0]} on the globe${kind === 'startArea' ? ', inside the campaign\'s map' : ''}. Enter or a double click closes it, Backspace takes a point back, Esc drops it.`);
    S.openPanel(); S.redraw();
    return true;
  }
  if (d.act === 'deleteShape' && chosen) { deleteShape(kind, chosen); return true; }
  if (d.act === 'reshapeShape' && chosen) {
    // (Brought whole into sight, zoomed in so far as it fits; its points are the squares to drag.)
    const c = centreOf(chosen), [w, h] = Globe.size(), span = spanOf(chosen);
    if (c) S.fly(c[0], c[1], span > 0 ? Math.min(w, h) * 0.6 / span : 0);
    S.say('Drag a point to move it, click an edge to put a point there, Delete on a point takes it out.');
    return true;
  }
  return false;
}

export function shapeChange(t) {
  const kind = shapeKind(), r = chosenShape(), k = t.dataset.key;
  if (!kind || !r) return false;
  if (k === 'shape.name') { rename(kind, r, String(t.value).trim()); return true; }
  if (k === 'shape.side' && kind === 'startArea') {
    // (CD:1107: a known side.)
    if (!model.sideOf(t.value)) { refuse('Choose a side of this campaign.'); return true; }
    model.edit(r, `${nameOf(r)}: ${model.sideName(t.value)}'s at the start`, o => { o.side = t.value; });
    return true;
  }
  return false;
}

// The name, written first among its keys as the shipped campaigns write it; emptied, left out (the loader asks none). A territory's new name
// goes to the war ends that named it (FrontOutcomes.Lost finds the loser's territory by its name), in the same step, unless another of its
// side's territories still has the old name; emptied, those ends name none (the same as naming one that isn't there: no bases counted).
function rename(kind, r, v) {
  const was = r.name == null ? '' : String(r.name);
  if (v === was) return;
  const side = sideOfShape(kind, r), ends = kind === 'territory' && was ? endsNaming(side, was, r) : [];
  model.batch(`${WORD[kind][1]} ${v || was}: its name`, () => {
    model.edit(r, `${WORD[kind][1]} ${v || was}: its name`, o => {
      if (Object.prototype.hasOwnProperty.call(o, 'name')) { if (v) o.name = v; else delete o.name; return; }
      const rest = Object.entries(o);
      for (const key of Object.keys(o)) delete o[key];
      o.name = v;
      for (const [key, value] of rest) o[key] = value;
    });
    for (const e of ends) model.edit(e, `How the war ends: ${e.name || ''}`.trim(), o => { if (v) o.territory = v; else delete o.territory; });
  });
  const twin = v && kind === 'territory' && territoriesOf(side).some(x => x !== r && x.name === v);
  if (twin && endsNaming(side, v, null).length)
    S.say(`${model.sideName(side)} has another territory named ${v}: a war end naming it counts the first of the two only.`);
  else if (ends.length)
    S.say(v ? `The war end${ends.length === 1 ? '' : 's'} ${ends.map(e => e.name).join(', ')} name${ends.length === 1 ? 's' : ''} it as ${v} now.` : `The war end${ends.length === 1 ? '' : 's'} ${ends.map(e => e.name).join(', ')} count${ends.length === 1 ? 's' : ''} no territory's bases now.`);
}
// The war ends of a side's that name a territory by this name, when no other of its territories has the name (`self`: the one renamed).
function endsNaming(side, name, self) {
  const war = model.C.landWar;
  if (!war || !Array.isArray(war.ends)) return [];
  if (self && territoriesOf(side).some(x => x !== self && x.name === name)) return [];
  return war.ends.filter(e => e && e.loser === side && e.territory === name);
}

// A shape taken out; a territory's side list with its last one, and "territories" with its last side (an emptied list or block is not
// written). The war ends that named the territory name none any more, in the same step (FrontOutcomes.Lost then counts no territory's bases,
// as it does for a name that isn't there).
function deleteShape(kind, r) {
  const C = model.C, side = sideOfShape(kind, r), ends = kind === 'territory' && r.name ? endsNaming(side, r.name, r) : [];
  S.selected = null;
  unsay();      // (what was said of it (a refusal of its points) goes with it)
  model.batch(`Delete the ${WORD[kind][0]} ${nameOf(r)}`, () => {
    if (kind === 'territory') {
      const list = territoriesOf(side);
      model.remove(list, r, 'Delete');
      if (!list.length) model.set(C.territories, side, undefined, 'Delete');
      if (!Object.keys(C.territories).length) model.set(C, 'territories', undefined, 'Delete');
      for (const e of ends) model.edit(e, `How the war ends: ${e.name || ''}`.trim(), o => { delete o.territory; });
    } else {
      const list = startAreas();
      model.remove(list, r, 'Delete');
      if (!list.length) model.set(C.landWar, 'startAreas', undefined, 'Delete');
    }
  });
  if (ends.length) S.say(`The war end${ends.length === 1 ? '' : 's'} ${ends.map(e => e.name).join(', ')} count${ends.length === 1 ? 's' : ''} no territory's bases now.`);
}

export function stopShape(quiet) {
  S.shapeMode = null;
  S.shapeDraft = null;
  if (!quiet) S.say('');
  S.openPanel();
  S.redraw();
}

// ---- Drawing a new one ----
// (A start area's points inside the bounds: CD:1108.)
const pointRefused = (kind, lat, lon) => kind === 'startArea' && !R.insideBounds(lat, lon) ? 'A start area\'s points must lie inside the campaign\'s map.' : null;
export function shapeClick(g) {
  const d = S.shapeDraft;
  if (!d) return;
  const no = pointRefused(d.kind, g.lat, g.lon);
  if (no) return refuse(no);
  d.points.push([R.round(g.lat), R.round(model.cont(g.lon))]);
  S.openPanel();
  S.redraw();
}
export function shapeBack() {
  if (S.shapeDraft && S.shapeDraft.points.length) S.shapeDraft.points.pop();
  S.openPanel();
  S.redraw();
}
// Enter or a double click: the outline made into the campaign's, one step, named "New territory" or "New start area" (a start area of the
// first side: the card changes it).
export function shapeDone() {
  const d = S.shapeDraft, C = model.C;
  if (!d) return;
  if (d.points.length < LEAST) return refuse(`A ${WORD[d.kind][0]} needs three points or more (the game refuses fewer).`);
  let item;
  if (d.kind === 'territory') {
    if (!model.sideOf(d.side)) return refuse('Choose a side of this campaign.');
    item = { name: R.uniqueName('New territory', n => territoriesOf(d.side).some(t => t.name === n)), polygon: d.points.slice() };
    model.batch(`New territory ${item.name}`, () => {
      if (!C.territories || typeof C.territories !== 'object') model.set(C, 'territories', {}, 'Territories');
      model.insert(model.list(C.territories, d.side, 'Territories'), item, 'New territory');
    });
  } else {
    if (!C.landWar) return refuse('This campaign has no land war.');
    item = { name: R.uniqueName('New start area', n => startAreas().some(a => a.name === n)), side: C.sides[0].id, polygon: d.points.slice() };
    model.batch(`New start area ${item.name}`, () => {
      model.insert(model.list(C.landWar, 'startAreas', 'Start areas'), item, 'New start area');
    });
  }
  S.shapeMode = null;
  S.shapeDraft = null;
  S.select(d.kind, item, false);
  S.say(`${item.name}: ${plural(item.polygon.length, 'point')}. Name it in the window.${d.kind === 'startArea' ? ' The land tint shows it after saving.' : ''}`);
}

// ---- The chosen one's points ----
export function moveShapePoint(i, lat, lon) {
  const kind = shapeKind(), r = chosenShape();
  if (!r || !pointsOf(r)[i]) return;
  const no = pointRefused(kind, lat, lon);
  if (no) return refuse(no);
  model.edit(r, `${nameOf(r)}: a point moved`, o => { o.polygon[i] = [R.round(lat), R.round(model.cont(lon))]; });
}
export function removeShapePoint(i) {
  const r = chosenShape();
  if (!r || !pointsOf(r)[i]) return;
  const no = R.pointRemoveRefused(pointsOf(r), LEAST);
  if (no) return refuse(no);
  S.hovered = null;
  model.edit(r, `${nameOf(r)}: a point taken out`, o => { o.polygon.splice(i, 1); });
}
// A click on an edge of the chosen shape (within 6 pixels; the closing edge too) puts a point there. Returns whether it did (or refused).
export function shapeEdgeClick(g) {
  const kind = shapeKind(), r = chosenShape(), pts = pointsOf(r);
  if (!r || pts.length < 2) return false;
  let best = null, reach = 6;
  for (let i = 0; i < pts.length; i++) {
    const a = pts[i], b = pts[(i + 1) % pts.length];
    Globe.project(a[0], model.cont(a[1]), P);
    if (P[2] <= 0.02) continue;
    const ax = P[0], ay = P[1];
    Globe.project(b[0], model.cont(b[1]), P);
    if (P[2] <= 0.02) continue;
    const dx = P[0] - ax, dy = P[1] - ay, len = dx * dx + dy * dy || 1;
    const k = Math.max(0, Math.min(1, ((g.x - ax) * dx + (g.y - ay) * dy) / len)), dist = Math.hypot(ax + k * dx - g.x, ay + k * dy - g.y);
    if (dist < reach && k > 0.02 && k < 0.98) { reach = dist; best = i + 1; }
  }
  if (best == null) return false;
  const no = pointRefused(kind, g.lat, g.lon);
  if (no) { refuse(no); return true; }
  model.edit(r, `${nameOf(r)}: a point added`, o => { o.polygon.splice(best, 0, [R.round(g.lat), R.round(model.cont(g.lon))]); });
  return true;
}

// ---- Places ----
// Its box's middle on the theatre's run.
export function centreOf(r) {
  const pts = pointsOf(r).filter(p => Array.isArray(p) && p.length >= 2);
  if (!pts.length) return null;
  const lats = pts.map(p => p[0]), lons = pts.map(p => model.cont(p[1]));
  return [(Math.min(...lats) + Math.max(...lats)) / 2, (Math.min(...lons) + Math.max(...lons)) / 2];
}
function spanOf(r) {
  const pts = pointsOf(r).filter(p => Array.isArray(p) && p.length >= 2);
  if (!pts.length) return 0;
  const lats = pts.map(p => p[0]), lons = pts.map(p => model.cont(p[1])), mid = (Math.min(...lats) + Math.max(...lats)) / 2;
  return Math.max(Math.max(...lats) - Math.min(...lats), (Math.max(...lons) - Math.min(...lons)) * Math.cos(mid * Math.PI / 180));
}
// What the globe draws in the open tool: { kind, list: [{ ref, side, dashed }], chosen } or null.
export function shapesShown() {
  const kind = shapeKind();
  if (!kind) return null;
  const chosen = chosenShape(), list = [];
  if (kind === 'territory') {
    const tab = tabSide();
    for (const [side, l] of Object.entries(territories()))
      if (Array.isArray(l)) for (const r of l) if (r) list.push({ ref: r, side, dashed: side !== tab });
  } else
    for (const r of startAreas()) if (r) list.push({ ref: r, side: r.side, dashed: false });
  return { kind, list, chosen };
}
