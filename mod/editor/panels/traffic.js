// ((Campaign editor 1.1, P2c part 2; the design page tools/GlobeEditor/places.html, part E) Traffic: the campaign's shipping lanes and
// airways (campaign.json "traffic" "lanes" and "airways", TrafficDefinition, ShippingLane), the neutral traffic of a battle. Each is an open
// line of points, drawn and reshaped like a patrol route: New lane or New airway, then click its points, Enter ends it, Backspace takes one
// back, Esc drops it; the chosen line's points are square handles to drag, Delete on one takes it out, a click on a leg puts one there.
//
// What the game does with them (read in the code, worded from it):
// - a lane: merchants in a battle are densest along it, by its weight (SeaTraffic.MerchantDensity: weight times the nearness of each leg);
//   "suspended" a lane closed for the war, which an enemy carrier with no contact leaves out of its search (CarrierSearch :97), its merchants
//   still sailing it (SeaTraffic reads every lane);
// - an airway: airliners over a battle fly along it, as many as its weight brings (AirTraffic.Density); its own airliners fly it, else the
//   campaign's general list (AirTraffic.Populate :81); "suspended" is not read for airways (AirTraffic :17), so it is not offered there.
// The loader's rules: a lane has two points or more (CD:675-679); a weight left out is 1 (ShippingLane.weight, CD:2077). Nothing else is
// checked: points outside the theatre are kept as they are, an airway's airliner of a class the game lacks is the Check's warning
// (EditorCampaigns.CheckUnits), never a refusal. The general traffic lists (airliners, merchants, fishing, marine life) are not edited here.

import { model } from '../model.js';
import { Globe } from '../globe.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { vocab } from '../vocab.js';
import { esc, field, tick } from './kit.js';

const P = [0, 0, 0];
const WORD = { lanes: ['Shipping lanes', 'lane', 'Shipping lane'], airways: ['Airways', 'airway', 'Airway'] };
const tile = (act, name, on, why) => `<div class="tile${on ? ' on' : ''}${why ? ' off' : ''}" ${why ? `title="${esc(why)}"` : `data-act="${act}"`}>${esc(name)}</div>`;
const plural = (n, one) => `${n} ${one}${n === 1 ? '' : 's'}`;
const traffic = () => (model.C.traffic && typeof model.C.traffic === 'object' ? model.C.traffic : {});
export const linesOf = kind => Array.isArray(traffic()[kind]) ? traffic()[kind] : [];
// The kind of list a line is in, or null when it is in none (taken out, undone).
export const kindOf = line => line && linesOf('lanes').includes(line) ? 'lanes' : line && linesOf('airways').includes(line) ? 'airways' : null;
export const chosenLine = () => S.selected && S.selected.kind === 'traffic' && kindOf(S.selected.ref) ? S.selected.ref : null;
export const tab = () => { const l = chosenLine(); return l ? kindOf(l) : S.trafficTab || 'lanes'; };
const weightShown = v => typeof v === 'number' ? String(v) : '';
const airlinerWords = entry => {
  const a = R.airlinerOf(entry), m = /^Squadron(\d+)$/.exec(a.squadron || '');
  return `${a.unit} · ${m ? `Squadron ${m[1]}` : a.squadron || 'Default'}`;
};

export const trafficPanel = {
  title: 'Traffic',
  html() {
    const kind = tab(), line = chosenLine(), list = linesOf(kind), [many, one, One] = WORD[kind];
    const tabs = `<div class="tabs">${['lanes', 'airways'].map(k => `<button class="${k === kind ? 'on' : ''}" data-act="trafficTab" data-arg="${k}">${WORD[k][0]} · ${linesOf(k).length}</button>`).join('')}</div>`;
    const drawing = S.trafficMode === 'points' && S.trafficDraft;
    const head = drawing
      ? `<div class="note"><b>A new ${WORD[S.trafficDraft.kind][1]}: ${plural(S.trafficDraft.points.length, 'point')}.</b> Click its points on the globe, in order. Enter ends it, Backspace takes the last point back, Esc drops it.</div>`
      : '';
    return `
      <div class="note">Neutral ships and airliners in a battle follow these lines. The more weight, the more traffic on it.</div>
      ${tabs}
      <div class="tiles" style="grid-template-columns:1fr 1fr">${tile('newLine', `New ${one}`, !!drawing)}${tile('deleteLine', `Delete ${one}`, false, line ? null : `Choose ${one === 'airway' ? 'an' : 'a'} ${one} first`)}</div>
      ${head}
      <h4>${many} · ${list.length}</h4>
      <div class="tlist">${list.map((l, i) => `<div class="row${l === line ? ' sel' : ''}" data-act="pickLine" data-arg="${i}"><span class="dot ${l === line ? '' : 'grey'}" style="${l === line ? 'background:var(--orange)' : ''}"></span><span class="name">${esc(l.name || `(no name)`)}</span><small>${plural((l.points || []).length, 'point')}${l.suspended && kind === 'lanes' ? ' · closed' : ''}</small></div>`).join('') || '<div class="note">None yet.</div>'}</div>
      ${line ? card(line, kind, One) : ''}`;
  },

  click(t, d) {
    const line = chosenLine();
    if (d.act === 'trafficTab') {
      S.trafficTab = d.arg;
      if (line && kindOf(line) !== d.arg) S.selected = null;
      S.airlinerAdd = null;
      if (S.trafficMode) stopTraffic();
      S.openPanel(); S.redraw();
      return true;
    }
    if (d.act === 'pickLine') {
      const l = linesOf(tab())[+d.arg];
      if (l) { S.airlinerAdd = null; S.select('traffic', l, true); }
      return true;
    }
    if (d.act === 'newLine') {
      if (S.trafficMode) return stopTraffic(), true;
      S.selected = null;
      S.airlinerAdd = null;
      S.trafficMode = 'points';
      S.trafficDraft = { kind: tab(), points: [] };
      S.say(`Click the points of the new ${WORD[tab()][1]} on the globe. Enter ends it, Backspace takes a point back, Esc drops it.`);
      S.openPanel(); S.redraw();
      return true;
    }
    if (d.act === 'deleteLine' && line) {
      deleteLine(line);
      return true;
    }
    if ('tick' in d && d.tick === 'suspended' && line) {
      const on = !line.suspended;
      // (Left out unless ticked: false is ShippingLane's own.)
      model.edit(line, on ? `${line.name || 'A lane'}: closed for the war` : `${line.name || 'A lane'}: open`, o => { if (on) o.suspended = true; else delete o.suspended; });
      return true;
    }
    if (d.act === 'addAirliner' && line) {
      S.airlinerAdd = S.airlinerAdd ? null : { unit: '' };
      S.openPanel();
      return true;
    }
    if (d.act === 'unAirliner' && line) {
      const k = +d.arg, list = (line.airliners || []).slice();
      if (!(k >= 0 && k < list.length)) return true;
      list.splice(k, 1);
      model.edit(line, `${line.name || 'An airway'}: no ${airlinerWords(line.airliners[k])}`, o => { if (list.length) o.airliners = list; else delete o.airliners; });
      return true;
    }
    return false;
  },

  change(t) {
    const line = chosenLine(), k = t.dataset.key;
    if (!line) return false;
    if (k === 'line.name') {
      const v = String(t.value).trim();
      // (A name emptied is left out: the loader asks none.)
      model.edit(line, `${WORD[kindOf(line)][2]} ${v || line.name || ''}: its name`, o => { if (v) o.name = v; else delete o.name; });
      return true;
    }
    if (k === 'line.weight') {
      const raw = String(t.value).trim();
      if (raw !== '' && !isFinite(Number(raw))) { S.say('That is a number.', true); return true; }
      model.edit(line, `${line.name || 'A line'}: its weight`, o => { if (raw === '') delete o.weight; else o.weight = Number(raw); });
      return true;
    }
    if (k === 'airliner.unit') {
      const u = R.unitInfo(t.value);
      if (!u) { S.airlinerAdd = { unit: '' }; return true; }
      // (An aircraft with no squadron the game names (its _squadrons.ini's NumberOfSquadrons 0, or none known): the unit alone, its Default.)
      if (!(u.squadrons >= 1)) { addAirliner(line, u.id); return true; }
      S.airlinerAdd = { unit: u.id };
      return true;
    }
    if (k === 'airliner.squadron' && S.airlinerAdd && S.airlinerAdd.unit && t.value) {
      addAirliner(line, `${S.airlinerAdd.unit}/${t.value}`);
      return true;
    }
    return false;
  },
};

function card(line, kind, One) {
  const pts = (line.points || []).length, general = traffic().airliners;
  const warns = [];
  // (SeaTraffic and AirTraffic add up weight × nearness of every leg: 0 adds nothing, below 0 takes traffic away near the line.)
  if (line.weight === 0) warns.push('A weight of 0 brings no traffic to it.');
  else if (typeof line.weight === 'number' && line.weight < 0) warns.push('A weight below 0 takes traffic away from the waters near it.');
  if (kind === 'airways' && pts < 2) warns.push('Fewer than two points: no leg for an airliner to fly.');
  if (kind === 'airways' && !(Array.isArray(general) && general.length)) warns.push('The campaign\'s general airliner list is empty: the game flies no airliner at all, on this airway either.');
  let airliners = '';
  if (kind === 'airways') {
    const list = line.airliners || [];
    const chips = list.map((a, i) => {
      const known = !!R.unitInfo(R.airlinerOf(a).unit);
      return `<span class="chip${known ? '' : ' badchip'}"${known ? '' : ` title="${esc(`This game has no ${R.airlinerOf(a).unit}: left out in play`)}"`}>${esc(airlinerWords(a))}<i class="x" data-act="unAirliner" data-arg="${i}" title="Take it off">×</i></span>`;
    }).join('');
    const add = S.airlinerAdd ? addHtml() : '';
    airliners = field('Airliners', `<div class="chips">${chips}<span class="chip add${S.airlinerAdd ? ' on' : ''}" data-act="addAirliner">+ airliner</span></div>`) + add
      + (list.length ? '' : '<div class="note sub">None listed: the campaign\'s general airliner list.</div>');
  }
  const own = vocab.laneWeight;
  return `<div class="card sel"><b>${esc(line.name || '(no name)')}</b><small>${One} · ${plural(pts, 'point')}</small>
    ${field('Name', `<input type="text" data-key="line.name" value="${esc(line.name == null ? '' : line.name)}" placeholder="none">`)}
    ${field('Weight', `<input type="number" step="any" data-key="line.weight" value="${esc(weightShown(line.weight))}" placeholder="${esc(own)}">`)}
    <div class="note sub">${kind === 'lanes' ? `Blank: ${own}, an ordinary route; 3 is one of the world's busiest. Merchants in a battle are densest along the busiest lanes.` : `Blank: ${own}. The more weight, the more airliners over a battle near it.`}</div>
    ${kind === 'lanes' ? tick('suspended', 'Closed for the war', !!line.suspended) + '<div class="note sub">An enemy carrier with no contact leaves it out of its search; its merchants still sail it.</div>' : ''}
    ${airliners}
    ${warns.map(w => `<div class="note warn">${esc(w)}</div>`).join('')}
    <div class="note">Drag a point to move it, click a leg to put a point there, Delete on a point takes it out.</div></div>`;
}

// "+ airliner": the game's civilian aircraft, then one of its squadrons (Squadron1 to the NumberOfSquadrons the host serves as "squadrons").
function addHtml() {
  const a = S.airlinerAdd, units = R.airlinerUnits().slice().sort((x, y) => String(x.id).localeCompare(String(y.id)));
  const u = a.unit ? R.unitInfo(a.unit) : null;
  const unitPick = `<select data-key="airliner.unit"><option value="">Choose an airliner</option>${units.map(x => `<option value="${esc(x.id)}"${x.id === a.unit ? ' selected' : ''}>${esc(`${x.id} · ${x.name || ''}`)}</option>`).join('')}</select>`;
  const sq = u && u.squadrons >= 1 ? `<select data-key="airliner.squadron"><option value="">Choose its squadron</option>${Array.from({ length: u.squadrons }, (_, k) => `<option value="Squadron${k + 1}">Squadron ${k + 1}</option>`).join('')}</select>` : '';
  return field('', unitPick) + (sq ? field('', sq) : '');
}

function addAirliner(line, entry) {
  S.airlinerAdd = null;
  model.edit(line, `${line.name || 'An airway'}: ${airlinerWords(entry)}`, o => { o.airliners = (o.airliners || []).concat([entry]); });
}

// A line taken out; its list taken out with its last line, and "traffic" with its last key (an emptied list or block is not written).
function deleteLine(line) {
  const kind = kindOf(line), C = model.C;
  S.selected = null;
  model.batch(`Delete the ${WORD[kind][1]} ${line.name || ''}`.trim(), () => {
    const list = linesOf(kind);
    model.remove(list, line, 'Delete');
    if (!list.length) model.set(C.traffic, kind, undefined, 'Delete');
    if (!Object.keys(C.traffic).length) model.set(C, 'traffic', undefined, 'Delete');
  });
}

export function stopTraffic() {
  S.trafficMode = null;
  S.trafficDraft = null;
  S.airlinerAdd = null;
  S.say('');
  S.openPanel();
  S.redraw();
}

// ---- Drawing a new line ----
export function trafficClick(g) {
  if (!S.trafficDraft) return;
  S.trafficDraft.points.push([R.round(g.lat), R.round(model.cont(g.lon))]);
  S.openPanel();
  S.redraw();
}
export function trafficBack() {
  if (S.trafficDraft && S.trafficDraft.points.length) S.trafficDraft.points.pop();
  S.openPanel();
  S.redraw();
}
// Enter: the line clicked made into the campaign's, one step, named "New lane" or "New airway" (its weight left out: 1).
export function trafficDone() {
  const d = S.trafficDraft;
  if (!d) return;
  const no = R.laneDoneRefused(d.kind, d.points);
  if (no) return S.say(no, true);
  const C = model.C, taken = n => linesOf(d.kind).some(l => l.name === n);
  const item = { name: R.uniqueName(`New ${WORD[d.kind][1]}`, taken), points: d.points.slice() };
  model.batch(`New ${WORD[d.kind][1]} ${item.name}`, () => {
    if (!C.traffic || typeof C.traffic !== 'object') model.set(C, 'traffic', {}, 'Traffic');
    model.insert(model.list(C.traffic, d.kind, d.kind), item, 'New line');
  });
  S.trafficMode = null;
  S.trafficDraft = null;
  S.select('traffic', item, false);
  const lone = d.kind === 'airways' && item.points.length < 2;
  S.say(lone ? 'One point: no leg for an airliner to fly.' : `${item.name}: ${plural(item.points.length, 'point')}. Name it in the window.`, lone);
}

// ---- The chosen line's points ----
export function moveTrafficPoint(i, lat, lon) {
  const l = chosenLine();
  if (!l || !l.points || !l.points[i]) return;
  model.edit(l, `${l.name || 'A line'}: a point moved`, o => { o.points[i] = [R.round(lat), R.round(model.cont(lon))]; });
}
export function removeTrafficPoint(i) {
  const l = chosenLine();
  if (!l || !l.points || !l.points[i]) return;
  const kind = kindOf(l), no = R.lanePointRemoveRefused(kind, l.points) || (l.points.length <= 1 ? 'Its last point: delete the airway instead.' : null);
  if (no) return S.say(no, true);
  S.hovered = null;
  model.edit(l, `${l.name || 'A line'}: a point taken out`, o => { o.points.splice(i, 1); });
  if (kind === 'airways' && l.points.length < 2) S.say('One point left: no leg for an airliner to fly.', true);
}
// A click on a leg of the chosen line (within 6 pixels; an open line: no leg from the last point back) puts a point there. Returns whether it did.
export function trafficLegClick(g) {
  const l = chosenLine();
  if (!l || (l.points || []).length < 2) return false;
  const pts = l.points;
  let best = null, reach = 6;
  for (let i = 0; i < pts.length - 1; i++) {
    const a = pts[i], b = pts[i + 1];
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
  model.edit(l, `${l.name || 'A line'}: a point added`, o => { o.points.splice(best, 0, [R.round(g.lat), R.round(model.cont(g.lon))]); });
  return true;
}
