// Patrol routes (campaign.json "patrols", PatrolDefinition): a group of ships that sails its points in order and then again from the
// first, the AI's standing orders for whichever side it commands. New route: choose the group (in the window, or a group at sea on the
// globe; one with a route already goes to it), then click its points on the sea. A chosen route: drag a point, click a leg to put one
// there, Delete on a point takes it out; "Bastion" is the game's "hold" (the AI sends it on nothing else: Commander). A route goes with
// its force, renamed or deleted with it (forces.js).
//
// The game's rules (CampaignDefinition.Validate): the force is a surface force, the points lie inside the campaign's bounds, one at
// least. It has no rule about land under a point, so neither has the page.

import { model } from '../model.js';
import { Globe } from '../globe.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { esc, field, pick, tick, dot, byName } from './kit.js';

const P = [0, 0, 0];
const refuse = no => (S.say(no, true), true);
const tile = (act, name, on, why) => `<div class="tile${on ? ' on' : ''}${why ? ' off' : ''}" ${why ? `title="${esc(why)}"` : `data-act="${act}"`}>${esc(name)}</div>`;
export const chosenRoute = () => S.selected && S.selected.kind === 'patrol' && (model.C.patrols || []).includes(S.selected.ref) ? S.selected.ref : null;
const surface = () => (model.C.forces || []).filter(f => f.type === 'Surface');

export const patrols = {
  title: 'Patrol routes',
  html() {
    const C = model.C, ix = model.index(), p = chosenRoute(), list = C.patrols || [];
    const head = S.routeMode === 'pick' ? pickHtml()
      : S.routeMode === 'points' ? `<div class="note"><b>${esc(S.route.force)}: ${S.route.points.length} point${S.route.points.length === 1 ? '' : 's'}.</b> Click the sea for its points, in the order it sails them. Enter ends the route, Backspace takes the last point back, Esc drops it.</div>`
        + (R.patrolForceNote(model.force(S.route.force)) ? `<div class="note">${esc(R.patrolForceNote(model.force(S.route.force)))}</div>` : '')
      : p ? routeHtml(p, ix) : '';
    return `
      <div class="note">A group of ships sails its route's points in order, then again from the first. The side the AI commands keeps to them when it has nothing else to do.</div>
      <div class="tiles" style="grid-template-columns:1fr 1fr">${tile('newRoute', 'New route', !!S.routeMode)}${tile('deleteRoute', 'Delete route', false, p ? null : 'Choose a route first')}</div>
      ${head}
      <h4>Routes · ${list.length}</h4>
      ${list.map((r, i) => `<div class="row${r === p ? ' sel' : ''}" data-patrol="${i}">${dot((ix.forces.get(r.force) || {}).side)}<span class="name" title="${esc(r.force)}">${esc(r.force)}</span><small>${(r.points || []).length} point${(r.points || []).length === 1 ? '' : 's'}${r.hold ? ' · bastion' : ''}</small></div>`).join('') || '<div class="note">None yet.</div>'}`;
  },

  click(t, d) {
    const C = model.C, p = chosenRoute();
    if (d.act === 'newRoute') {
      if (S.routeMode) return stopRoute(), true;
      S.routeMode = 'pick';
      S.route = null;
      S.selected = null;
      S.say('Choose the group in the window, or click a group at sea on the globe. Esc to stop.');
      S.openPanel();
      S.redraw();
      return true;
    }
    if (d.act === 'deleteRoute' && p) {
      S.selected = null;
      model.remove(C.patrols, p, `Delete the route of ${p.force}`);
      return true;
    }
    if ('tick' in d && d.tick === 'hold' && p) {
      const on = !p.hold;
      model.edit(p, on ? `${p.force}: a bastion` : `${p.force}: no bastion`, o => { if (on) o.hold = true; else delete o.hold; });
      return true;
    }
    return false;
  },

  change(t) {
    if (t.dataset.key === 'route.force') {
      const f = model.force(t.value);
      if (f) chooseForce(f);
      return true;
    }
    return false;
  },
};

function pickHtml() {
  const C = model.C, rows = [['', 'Choose a group of ships']];
  for (const side of C.sides)
    for (const f of surface().filter(x => x.side === side.id).sort(byName))
      rows.push([f.name, `${f.name} · ${side.name.split(/[ /]/)[0]}${(C.patrols || []).some(r => r.force === f.name) ? ' (has a route)' : f.at ? ' (at sea)' : ''}`]);
  return `<div class="card">${field('Group', pick('route.force', rows, ''))}<div class="note">Or click a group at sea on the globe. A group that has a route already opens it.</div></div>`;
}

function routeHtml(p, ix) {
  const f = ix.forces.get(p.force), escorts = R.patrolForceNote(f);
  return `<div class="card ${model.tint(f && f.side) === 2 ? 'redb' : 'blueb'} sel"><b>${esc(p.force)}</b><small>${(p.points || []).length} point${(p.points || []).length === 1 ? '' : 's'} · ${f ? esc(model.sideName(f.side)) : 'no such force'}</small>
    <div style="margin-top:6px">${tick('hold', 'Bastion: it does nothing else (an SSBN\'s bastion)', !!p.hold)}</div>
    ${escorts ? `<div class="note">${esc(escorts)}</div>` : ''}
    <div class="note">Drag a point to move it, click a leg to put a point there, Delete on a point takes it out.</div></div>`;
}

// The group chosen for a new route: its own route if it has one, else its points are clicked next.
export function chooseForce(f) {
  const no = R.patrolForceRefused(f);
  if (no) return refuse(no);
  const has = (model.C.patrols || []).find(r => r.force === f.name);
  if (has) {
    S.routeMode = null;
    S.route = null;
    S.say(`${f.name} has a route already: here it is.`);
    S.select('patrol', has, true);
    return true;
  }
  S.routeMode = 'points';
  S.route = { force: f.name, points: [] };
  S.say(`Click the sea for the points of ${f.name}'s route. Enter ends it, Backspace takes a point back, Esc drops it.`);
  if (f.at) S.fly(f.at[0], model.cont(f.at[1]), 0);
  S.openPanel();
  S.redraw();
  return true;
}

export function stopRoute() {
  S.routeMode = null;
  S.route = null;
  S.say('');
  S.openPanel();
  S.redraw();
}

export function routeClick(g) {
  const no = R.patrolPointRefused(g.lat, g.lon);
  if (no) return S.say(no, true);
  S.route.points.push([R.round(g.lat), R.round(model.cont(g.lon))]);
  S.openPanel();
  S.redraw();
}

export function routeBack() {
  if (S.route && S.route.points.length) S.route.points.pop();
  S.openPanel();
  S.redraw();
}

// Enter: the route clicked made into the campaign's, one step.
export function routeDone() {
  const C = model.C, r = S.route;
  if (!r) return;
  if (!r.points.length) return S.say('Click at least one point on the sea first.', true);
  const f = model.force(r.force), no = R.patrolForceRefused(f);
  if (no) return S.say(no, true);
  const item = { force: r.force, points: r.points.slice() };
  model.batch(`New route of ${r.force}`, () => {
    model.insert(model.list(C, 'patrols', 'Patrols'), item, `New route of ${r.force}`);
  });
  S.routeMode = null;
  S.route = null;
  S.select('patrol', item, false);
  const escorts = R.patrolForceNote(f);
  S.say(escorts || `${r.force} patrols ${item.points.length} point${item.points.length === 1 ? '' : 's'} in a loop.`, !!escorts);
}

// ---- The chosen route's points ----
export function moveRoutePoint(i, lat, lon) {
  const p = chosenRoute();
  if (!p || !p.points[i]) return;
  const no = R.patrolPointRefused(lat, lon);
  if (no) return S.say(no, true);
  model.edit(p, `${p.force}: a point moved`, o => { o.points[i] = [R.round(lat), R.round(model.cont(lon))]; });
}

export function removeRoutePoint(i) {
  const p = chosenRoute();
  if (!p || !p.points[i]) return;
  const no = R.routePointRemoveRefused(p.points);
  if (no) return S.say(no, true);
  S.hovered = null;
  model.edit(p, `${p.force}: a point taken out`, o => { o.points.splice(i, 1); });
}

// A click on a leg of the chosen route (within 6 pixels; the leg home from the last point too) puts a point there. Returns whether it did.
export function legClick(g) {
  const p = chosenRoute();
  if (!p || (p.points || []).length < 2) return false;
  const pts = p.points, n = pts.length, legs = n > 2 ? n : 1;
  let best = null, reach = 6;
  for (let i = 0; i < legs; i++) {
    const a = pts[i], b = pts[(i + 1) % n];
    Globe.project(a[0], model.cont(a[1]), P);
    if (P[2] <= 0.02) continue;
    const ax = P[0], ay = P[1];
    Globe.project(b[0], model.cont(b[1]), P);
    if (P[2] <= 0.02) continue;
    const dx = P[0] - ax, dy = P[1] - ay, len = dx * dx + dy * dy || 1;
    const k = Math.max(0, Math.min(1, ((g.x - ax) * dx + (g.y - ay) * dy) / len)), dist = Math.hypot(ax + k * dx - g.x, ay + k * dy - g.y);
    if (dist < reach && k > 0.05 && k < 0.95) { reach = dist; best = i + 1; }
  }
  if (best == null) return false;
  const no = R.patrolPointRefused(g.lat, g.lon);
  if (no) { S.say(no, true); return true; }
  model.edit(p, `${p.force}: a point added`, o => { o.points.splice(best, 0, [R.round(g.lat), R.round(model.cont(g.lon))]); });
  return true;
}

// ---- A force renamed or deleted takes its route with it (inside the caller's step) ----
export function routesFollow(oldName, newName) {
  for (const r of (model.C.patrols || []).filter(x => x.force === oldName))
    model.edit(r, `${r.force}'s route to ${newName}`, o => { o.force = newName; });
}
export function routesGo(name) {
  for (const r of (model.C.patrols || []).filter(x => x.force === name))
    model.remove(model.C.patrols, r, `Delete the route of ${name}`);
}
