// Opening moves: how the war stands when the player takes command, each part with the game's own fields and rules.
//  - Landings under way (campaign.json "invasions", InvasionDefinition): a landing group at sea, its escort, the enemy base it lands at,
//    the ground forces it carries, the hours it waits before it sails for it. New, edited, deleted; drawn as an arrow, "LANDING · N h".
//  - Bases taken before the start (BaseDefinition.captured): "+ base" hands an enemy base, with the airfields of its port, to the side
//    that took it, under one of that side's nations; the page's side rule (rules.js sideHeld) says what holds a base to its side. The ×
//    gives one back only while this page knows who held it (it was taken here since the page opened); otherwise undo, or the Bases window.
//  - What the enemy may try (campaign.json "enemyLandings" and "enemyDistractions": EnemyLandingPlaces): the game master's big landings
//    and its distractions, as short forms. The game leaves an entry it can't use out of the campaign (it never refuses to load for one),
//    so the page won't make one; an entry left out for any other reason is marked with the reason the host's Check gives.

import { model, clone } from '../model.js';
import * as R from '../rules.js';
import { S, sideColour } from '../state.js';
import { esc, field, text, number, pick, tick, value, dot, byName, nationLabel } from './kit.js';

const refuse = no => (S.say(no, true), true);
const tile = (act, name, on, why, arg) => `<div class="tile${on ? ' on' : ''}${why ? ' off' : ''}" ${why ? `title="${esc(why)}"` : `data-act="${act}"${arg != null ? ` data-arg="${esc(arg)}"` : ''}`}>${esc(name)}</div>`;
const chipX = (act, arg, what) => `<i class="x" data-act="${act}" data-arg="${esc(arg)}" title="${esc(what)}">×</i>`;
const RED = 'color:#e07a6e';
const short = side => String(model.sideName(side)).split(/[ /]/)[0];
const baseName = id => (model.base(id) || {}).name || id;
const forceOf = name => (model.C.forces || []).find(f => f.name === name);
export const chosenLanding = () => S.selected && S.selected.kind === 'invasion' && (model.C.invasions || []).includes(S.selected.ref) ? S.selected.ref : null;

// Who held a base before "+ base" took it, while the page is open: the base -> { takenBy, was: [{ ref, side, nation, captured }] } (its
// port and airfields went together). Forgotten on reload, and never guessed: the game's file doesn't say who held a taken base before.
const heldBefore = new WeakMap();

export const opening = {
  title: 'Opening moves',
  html() {
    const C = model.C, invasions = C.invasions || [], taken = (C.bases || []).filter(b => b.captured).sort(byName);
    const p = chosenLanding();
    const knows = b => { const h = heldBefore.get(b); return h && b.side === h.takenBy ? h : null; };
    const chips = taken.map(b => {
      const h = knows(b);
      return `<span class="chip" style="border-color:${sideColour(model.tint(b.side))}"><span data-base="${esc(b.id)}" style="cursor:pointer">${esc(b.name)}</span>${h ? ' ' + chipX('giveBack', b.id, `Back to ${model.sideName(h.was[0].side)}`) : ''}</span>`;
    }).join('');
    const enemy = enemyHtml();
    return `
      <div class="note">How the war stands when the player takes command: landings already at sea, ground already taken, what the enemy may try next.</div>
      <h4>Landings under way · ${invasions.length}</h4>
      ${invasions.map((i, k) => landingCard(i, k, i === p)).join('')}
      ${S.landingForm ? landingForm() : '<button class="btn" data-act="newLanding">NEW LANDING</button>'}
      <h4>Bases taken before the start · ${taken.length}</h4>
      <div class="note">Held by the side that took it, with half a garrison and low stocks. The × gives back a base taken here since the page opened; for the others the campaign does not say who held them before: undo, or set the side in Bases.</div>
      <div class="chips">${chips}<span class="chip add" data-act="addCaptured">+ base</span></div>
      ${S.captureForm ? captureForm() : ''}
      ${enemy}`;
  },

  click(t, d) {
    const C = model.C, act = d.act, arg = d.arg, p = chosenLanding();
    if ('tick' in d) return enemyTick(d.tick);
    if (!act) return false;
    switch (act) {
      case 'landing': {
        const i = (C.invasions || [])[+arg];
        if (!i) return true;
        if (i === p) { S.selected = null; S.troopsAdd = false; S.openPanel(); S.redraw(); return true; }
        S.landingForm = null;
        S.troopsAdd = false;
        S.select('invasion', i, true);
        return true;
      }
      case 'newLanding': {
        // (The first group at sea that no landing names yet.)
        const taken = new Set((C.invasions || []).flatMap(o => [o.landing, o.escort]));
        const side = (C.sides.find(s => atSea(s.id).length) || C.sides[0]).id, first = atSea(side).find(f => !taken.has(f.name));
        S.landingForm = { side, landing: first ? first.name : '', escort: '', target: '', troops: [], sailHours: 0 };
        S.selected = null;
        S.say('Choose the landing group and its target: click the enemy base on the globe, or pick it.');
        S.openPanel();
        S.redraw();
        return true;
      }
      case 'cancelLanding': S.landingForm = null; S.say(''); S.openPanel(); S.redraw(); return true;
      case 'makeLanding': return makeLanding(), true;
      case 'deleteLanding': {
        if (!p) return true;
        S.selected = null;
        model.remove(C.invasions, p, `Delete the landing by ${p.landing}`);
        return true;
      }
      case 'addTroops': S.troopsAdd = !S.troopsAdd; S.openPanel(); return true;
      case 'untroop': {
        const form = S.landingForm;
        if (form) { form.troops = form.troops.filter(x => x !== arg); S.openPanel(); return true; }
        if (p) editLanding(p, `${p.landing}: without ${arg}`, o => { o.troops = (o.troops || []).filter(x => x !== arg); });
        return true;
      }
      case 'addCaptured': {
        if (S.captureForm) { S.captureForm = null; S.say(''); S.openPanel(); return true; }
        S.captureForm = { base: '', side: '', nation: '' };
        S.say('Click the enemy base on the globe, or pick it. Its port\'s airfields go with it.');
        S.openPanel();
        return true;
      }
      case 'cancelCapture': S.captureForm = null; S.say(''); S.openPanel(); return true;
      case 'capture': return capture(), true;
      case 'giveBack': return giveBack(model.base(arg)), true;
      case 'entry': {
        const [list, k] = String(arg).split(':'), e = (C[list] || [])[+k];
        if (!e) return true;
        if (S.enemyForm && S.enemyForm.ref === e) { closeEnemy(); return true; }
        openEnemy(list, e);
        const at = e.beach && e.beach.lat != null ? [e.beach.lat, e.beach.lon] : e.point ? e.point : model.base(e.target) ? [model.base(e.target).lat, model.base(e.target).lon] : null;
        if (at) S.fly(at[0], model.cont(at[1]), 9);
        return true;
      }
      case 'newEnemy': openEnemy(arg, null); return true;
      case 'cancelEnemy': closeEnemy(); return true;
      case 'keepEnemy': return keepEnemy(), true;
      case 'deleteEnemy': {
        const f = S.enemyForm;
        if (!f || !f.ref) return true;
        const list = C[f.list];
        closeEnemy();
        model.remove(list, f.ref, `Delete ${R.entryName(f.ref)} from what the enemy may try`);
        return true;
      }
      case 'pickPlace': {
        S.openPick = S.openPick === arg ? null : arg;
        S.say(S.openPick === 'beach' ? 'Click the beach on the globe, on the coast of its land region.' : S.openPick === 'point' ? 'Click its place at sea, off the coast it shows itself to.' : '');
        S.openPanel();
        S.redraw();
        return true;
      }
      case 'addFrom': S.fromAdd = !S.fromAdd; S.openPanel(); return true;
      case 'unfrom': if (S.enemyForm) { S.enemyForm.e.from = S.enemyForm.e.from.filter(x => x !== arg); S.openPanel(); } return true;
    }
    return false;
  },

  change(t) {
    const key = t.dataset.key, v = t.value, C = model.C;
    if (!key) return false;
    // (The new landing's form: kept on the page until it is made.)
    if (key.startsWith('lf.') && S.landingForm) {
      const form = S.landingForm, k = key.slice(3);
      if (k === 'troops') { if (v && !form.troops.includes(v)) form.troops.push(v); S.troopsAdd = false; return true; }
      if (k === 'sailHours') { const no = hoursRefused(v); if (no) return refuse(no); form.sailHours = +v; return true; }
      form[k] = v;
      if (k === 'side') { const first = atSea(v)[0]; form.landing = first ? first.name : ''; form.escort = ''; form.target = ''; form.troops = []; }
      if (k === 'landing' && form.escort === v) form.escort = '';
      return true;
    }
    const p = chosenLanding();
    if (key.startsWith('inv.') && p) {
      const k = key.slice(4);
      if (k === 'landing') editLanding(p, `Landing by ${v}`, o => { o.landing = v; if (o.escort === v) delete o.escort; });
      else if (k === 'escort') editLanding(p, v ? `${p.landing}: escorted by ${v}` : `${p.landing}: no escort`, o => { if (v) o.escort = v; else delete o.escort; });
      else if (k === 'target') editLanding(p, `${p.landing}: lands at ${baseName(v)}`, o => { o.target = v; });
      else if (k === 'troops') { if (v) editLanding(p, `${p.landing}: carries ${v}`, o => { o.troops = (o.troops || []).concat([v]); }); S.troopsAdd = false; }
      else if (k === 'sailHours') { const no = hoursRefused(v); if (no) return refuse(no); editLanding(p, `${p.landing}: lands in ${+v} h`, o => { o.sailHours = +v; }); }
      return true;
    }
    if (key.startsWith('cf.') && S.captureForm) {
      const form = S.captureForm, k = key.slice(3);
      form[k] = v;
      if (k === 'base') captureDefaults(form);
      if (k === 'side') form.nation = ((model.sideOf(v) || {}).nations || [])[0] || '';
      return true;
    }
    if (key.startsWith('e.') && S.enemyForm) {
      const f = S.enemyForm, e = f.e, k = key.slice(2);
      if (k === 'from') { if (v && !e.from.includes(v)) e.from.push(v); S.fromAdd = false; return true; }
      if (k === 'once' || k === 'opening' || k === 'weekly') return false;
      if (k.startsWith('beach.')) { e.beach[k.slice(6)] = v; return true; }
      e[k] = v || null;
      if (k === 'kind') {
        if (v === 'feint') { e.beach = null; e.point = null; e.place = 'target'; }
        if (v === 'demonstration') { e.target = null; e.beach = null; e.place = 'point'; }
        if (v === 'landing') { e.point = null; e.place = e.beach ? 'beach' : 'target'; if (e.beach) e.target = null; }
      }
      if (k === 'place') { e.place = v; if (v === 'beach') { e.target = null; e.beach = e.beach || newBeach(); } else { e.beach = null; } }
      return true;
    }
    return false;
  },

  input(t) {
    const key = t.dataset.key;
    // (Typing in a form's name: kept in the draft as typed, the window not drawn again under the caret.)
    if (key === 'e.name' && S.enemyForm) { S.enemyForm.e.name = t.value; refreshWhy(); return true; }
    if (key === 'e.beach.name' && S.enemyForm && S.enemyForm.e.beach) { S.enemyForm.e.beach.name = t.value; refreshWhy(); return true; }
    return false;
  },
};

// ---- Landings under way ----
const atSea = side => (model.C.forces || []).filter(f => f.side === side && f.type === 'Surface' && f.at).sort(byName);
const groundOf = side => (model.C.forces || []).filter(f => f.side === side && f.type === 'Ground').sort(byName);
const hoursRefused = v => String(v).trim() !== '' && isFinite(+v) && +v >= 0 ? null : 'It lands in a number of hours, 0 or more.';
const enemyBases = side => (model.C.bases || []).filter(b => b.side !== side).sort(byName);

function landingCard(i, k, open) {
  const f = forceOf(i.landing) || {}, side = f.side, t = model.base(i.target) || {};
  const head = `<div data-act="landing" data-arg="${k}" style="cursor:pointer"><b>${esc(i.landing)} → ${esc(t.name || i.target)}</b><small>${i.escort ? 'Escort ' + esc(i.escort) : 'No escort'}${(i.troops || []).length ? ' · ' + esc(i.troops.join(', ')) : ''} · lands in ${esc(i.sailHours)} h</small></div>`;
  const colour = model.tint(side) === 1 ? 'blueb' : 'redb';
  if (!open) return `<div class="card ${colour}">${head}</div>`;
  const why = R.landingRefused(i, i);
  return `<div class="card ${colour} sel">${head}
    <div style="margin-top:6px">${landingFields('inv.', side, i)}</div>
    ${why ? `<div class="note" style="${RED}">The game would refuse it: ${esc(why)}</div>` : ''}
    <div class="note">Click an enemy base on the globe to make it the target.</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('deleteLanding', 'Delete landing')}</div></div>`;
}

// The fields of a landing, the new one's (prefix "lf.") or a chosen one's ("inv."): the side's groups, the enemy's bases.
function landingFields(prefix, side, i) {
  const own = (model.C.forces || []).filter(f => f.side === side && f.type === 'Surface').sort(byName);
  const sea = atSea(side), keep = (list, v) => v && !list.some(x => x[0] === v) ? [[v, v]].concat(list) : list;
  // (A group another landing names already is not offered: R.landingRefused says why.)
  const taken = new Set((model.C.invasions || []).filter(o => o !== i).flatMap(o => [o.landing, o.escort]));
  const landings = keep(sea.filter(f => !taken.has(f.name)).map(f => [f.name, f.name]), i.landing);
  const escorts = [['', 'None']].concat(keep(own.filter(f => f.name !== i.landing && !taken.has(f.name)).map(f => [f.name, f.name + (f.at ? '' : ' (in port)')]), i.escort));
  const targets = [['', 'Choose, or click it on the globe']].concat(keep(enemyBases(side).map(b => [b.id, `${b.name} · ${short(b.side)}`]), i.target));
  const ground = groundOf(side), troops = i.troops || [];
  const troopRow = ground.length || troops.length
    ? field('Troops', `<div class="chips">${troops.map(n => `<span class="chip">${esc(n)} ${chipX('untroop', n, 'Not carried')}</span>`).join('')}<span class="chip add" data-act="addTroops">+ troops</span></div>`)
      + (S.troopsAdd ? field('Ground force', pick(prefix + 'troops', [['', 'Choose']].concat(ground.filter(g => !troops.includes(g.name)).map(g => [g.name, g.name])), '')) : '')
    : '';
  return field('Landing group', sea.length || i.landing ? pick(prefix + 'landing', landings, i.landing) : value('No group of this side is at sea'))
    + field('Escort', pick(prefix + 'escort', escorts, i.escort || ''))
    + field('Target', pick(prefix + 'target', targets, i.target || ''))
    + troopRow
    + field('Lands in (hours)', number(prefix + 'sailHours', i.sailHours));
}

function landingForm() {
  const form = S.landingForm, why = R.landingRefused(draftLanding(form));
  return `<div class="card ${model.tint(form.side) === 1 ? 'blueb' : 'redb'}"><b>New landing</b>
    <div style="margin-top:6px">${field('Side', pick('lf.side', model.C.sides.map(s => [s.id, s.name]), form.side))}${landingFields('lf.', form.side, form)}</div>
    <div class="note">The landing group waits where it is for the hours given, then sails for its target; the escort's ships join it.</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('makeLanding', 'Make the landing', false, why)}${tile('cancelLanding', 'Cancel')}</div></div>`;
}

// (Key order as the campaigns write them.)
function draftLanding(form) {
  const i = { landing: form.landing, troops: form.troops.slice() };
  if (form.escort) i.escort = form.escort;
  i.target = form.target;
  i.sailHours = +form.sailHours || 0;
  return i;
}

function makeLanding() {
  const C = model.C, i = draftLanding(S.landingForm), no = R.landingRefused(i);
  if (no) return refuse(no);
  model.batch(`New landing by ${i.landing}`, () => {
    model.insert(model.list(C, 'invasions', 'Landings'), i, `New landing by ${i.landing}`);
  });
  S.landingForm = null;
  S.select('invasion', i, false);
  S.say(`${i.landing} lands at ${baseName(i.target)} in ${i.sailHours} h.`);
}

// A change to a landing, refused when it would make one the game refuses (a fault it had already is left for the person to mend).
function editLanding(i, label, mutate) {
  const after = clone(i);
  mutate(after);
  const no = R.landingRefused(after, i);
  if (no && no !== R.landingRefused(i, i)) return refuse(no);
  model.edit(i, label, mutate);
}

// ---- Bases taken before the start ----
function captureDefaults(form) {
  const b = model.base(form.base);
  if (!b) return;
  if (!form.side || form.side === b.side) form.side = (model.C.sides.find(s => s.id !== b.side) || {}).id || '';
  const nations = (model.sideOf(form.side) || {}).nations || [];
  if (!nations.includes(form.nation)) form.nation = nations[0] || '';
}

function captureForm() {
  const C = model.C, form = S.captureForm, b = model.base(form.base);
  const bases = [['', 'Choose, or click it on the globe']].concat((C.bases || []).filter(x => !x.captured).sort(byName).map(x => [x.id, `${x.name} · ${short(x.side)}`]));
  const sides = C.sides.filter(s => !b || s.id !== b.side).map(s => [s.id, s.name]);
  const nations = ((model.sideOf(form.side) || {}).nations || []).map(n => [n, nationLabel(n)]);
  const group = b ? R.baseGroup(b).filter(x => x !== b).map(x => x.name) : [];
  const why = R.captureRefused(b, form.side);
  return `<div class="card" style="margin-top:6px"><b>A base taken before the start</b>
    <div style="margin-top:6px">${field('Base', pick('cf.base', bases, form.base))}${field('Taken by', pick('cf.side', [['', 'Choose']].concat(sides), form.side))}${field('Nation', pick('cf.nation', nations, form.nation))}</div>
    ${group.length ? `<div class="note">${esc(group.join(', '))} go${group.length === 1 ? 'es' : ''} with it.</div>` : ''}
    <div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('capture', 'Take it', false, why)}${tile('cancelCapture', 'Cancel')}</div></div>`;
}

function capture() {
  const form = S.captureForm, b = model.base(form.base), side = form.side, no = R.captureRefused(b, side);
  if (no) return refuse(no);
  const nations = (model.sideOf(side) || {}).nations || [], nation = nations.includes(form.nation) ? form.nation : nations[0];
  const group = R.baseGroup(b), record = { takenBy: side, was: group.map(x => ({ ref: x, side: x.side, nation: x.nation, captured: !!x.captured })) };
  const old = model.sideName(b.side);
  let dropped = false;
  model.batch(`${b.name} taken by ${model.sideName(side)} before the start`, () => {
    // ((P2c review) No longer an outpost of the side that lost it, in the same step (R.dropOutposts); and never spared from its new side
    // (CD:617-618), as Bases' side change does.)
    dropped = R.dropOutposts(group, side, `${b.name}: no outpost of ${old}`);
    for (const x of group)
      model.edit(x, `${x.name} taken by ${model.sideName(side)}`, o => {
        o.side = side; o.nation = nation; o.captured = true;
        if (Array.isArray(o.notObjectiveFor) && o.notObjectiveFor.includes(side)) { const rest = o.notObjectiveFor.filter(s => s !== side); if (rest.length) o.notObjectiveFor = rest; else delete o.notObjectiveFor; }
      });
  });
  for (const x of group) heldBefore.set(x, record);
  S.captureForm = null;
  const others = group.filter(x => x !== b).map(x => x.name);
  S.say(`${b.name}${others.length ? `, with ${others.join(', ')},` : ''} belongs to ${model.sideName(side)} at the start.${dropped ? ` It is no longer an outpost of ${old}.` : ''}`);
}

function giveBack(b) {
  const h = b && heldBefore.get(b);
  if (!h || b.side !== h.takenBy) return refuse('Who held it before is not known here: undo, or set its side in Bases.');
  const no = R.sideHeld(b);
  if (no) return refuse(no);
  const to = h.was[0].side;
  model.batch(`${b.name} back to ${model.sideName(to)}`, () => {
    for (const w of h.was)
      if ((model.C.bases || []).includes(w.ref))
        model.edit(w.ref, `${w.ref.name} back to ${model.sideName(to)}`, o => { o.side = w.side; o.nation = w.nation; if (w.captured) o.captured = true; else delete o.captured; });
  });
  for (const w of h.was) heldBefore.delete(w.ref);
  S.say(`${b.name} belongs to ${model.sideName(to)} again.`);
}

// A base clicked on the globe while this window waits for one: the base to take, or a landing's target. Returns whether it was used.
export function openingBase(b) {
  if (S.captureForm) {
    S.captureForm.base = b.id;
    captureDefaults(S.captureForm);
    S.openPanel();
    S.redraw();
    return true;
  }
  if (S.landingForm) {
    S.landingForm.target = b.id;
    const no = R.landingRefused(draftLanding(S.landingForm));
    if (no) S.say(no, true);
    S.openPanel();
    return true;
  }
  // (An open form of what the enemy may try comes before a chosen landing: it is what the person is filling in.)
  if (S.enemyForm && S.enemyForm.e.place === 'target') {
    S.enemyForm.e.target = b.id;
    S.openPanel();
    S.redraw();
    return true;
  }
  const p = chosenLanding();
  if (p) { editLanding(p, `${p.landing}: lands at ${b.name}`, o => { o.target = b.id; }); return true; }
  return false;
}

// ---- What the enemy may try ----
const LIST_WORDS = { enemyLandings: 'big landing', enemyDistractions: 'distraction' };
// ((P2a) The kinds themselves are the loader's (R.distractionKinds, from the host); the page keeps their words.)
const KIND_WORDS = { landing: 'Small landing', feint: 'Feint', demonstration: 'Demonstration' };
const newBeach = () => ({ name: '', region: '', lat: null, lon: null });

function enemyHtml() {
  const C = model.C, dropped = R.droppedEntries(S.check.answer && S.check.answer.warnings), f = S.enemyForm;
  const n = (C.enemyLandings || []).length + (C.enemyDistractions || []).length;
  const row = (list, e, k) => {
    const why = dropped[list + ':' + R.entryName(e)], open = f && f.ref === e;
    const what = list === 'enemyLandings' ? `Landing at ${e.name || baseName(e.target) || (e.beach || {}).name || '?'}` : `${KIND_WORDS[e.kind] || e.kind || '?'} · ${e.name || baseName(e.target) || (e.beach || {}).name || ''}`;
    const small = list === 'enemyLandings' ? (e.opening ? 'opening retry' : e.once ? 'counter-landing' : '') : [e.weekly && 'weekly', e.once && 'counter'].filter(Boolean).join(' · ');
    return `<div class="row${open ? ' sel' : ''}" data-act="entry" data-arg="${list}:${k}">${dot(e.side)}<span class="name" title="${esc(what)}"${why ? ` style="${RED}"` : ''}>${esc(what)}</span><small>${esc(small)}</small></div>`
      + (why ? `<div class="note" style="${RED};margin:0 0 4px 22px">The game leaves ${why.length > 1 || /dropped|port/.test(why[0]) ? 'part of it' : 'it'} out: ${esc(why.map(check => check.replace(/^.*?campaign\.json:\s*/i, '')).join('; '))}.</div>` : '')
      + (open ? enemyForm() : '');
  };
  const stale = S.check.stale || !S.check.answer ? '<div class="note">The marks are the game\'s Check of the campaign as it was last asked.</div>' : '';
  return `
    <h4>What the enemy may try · ${n}</h4>
    <div class="note">The game master's own plan for the side it plays: its big landings in their order, and the places of its distractions. An entry the game can't use is left out of the campaign, and marked here with the game's reason.</div>
    ${stale}
    ${(C.enemyLandings || []).map((e, k) => row('enemyLandings', e, k)).join('')}
    ${(C.enemyDistractions || []).map((e, k) => row('enemyDistractions', e, k)).join('')}
    ${f && !f.ref ? enemyForm() : `<div class="tiles" style="grid-template-columns:1fr 1fr;margin-top:6px">${tile('newEnemy', 'New big landing', false, null, 'enemyLandings')}${tile('newEnemy', 'New distraction', false, null, 'enemyDistractions')}</div>`}`;
}

// The draft a form edits: the entry's own fields, with "place" (where a small landing goes: its target or a beach).
function openEnemy(list, ref) {
  const C = model.C, side = (ref && ref.side) || (C.sides.find(s => (C[list] || []).some(e => e.side === s.id)) || C.sides[0]).id;
  const e = ref ? clone(ref) : { side, kind: list === 'enemyDistractions' ? 'landing' : undefined, name: '' };
  e.target = e.target == null ? null : e.target;
  e.beach = e.beach || null;
  e.point = e.point || null;
  e.from = (e.from || []).slice();
  e.place = e.kind === 'demonstration' ? 'point' : e.beach && !e.target && list === 'enemyDistractions' ? 'beach' : 'target';
  S.enemyForm = { list, ref, e };
  S.fromAdd = false;
  S.openPick = null;
  S.landingForm = null;
  S.captureForm = null;
  // (A chosen landing is let go: a base clicked for this form would otherwise become its target.)
  S.selected = null;
  S.troopsAdd = false;
  S.openPanel();
  S.redraw();
}

function closeEnemy() {
  S.enemyForm = null;
  S.openPick = null;
  S.fromAdd = false;
  S.say('');
  S.openPanel();
  S.redraw();
}

// The entry the draft makes, in the campaigns' key order; a small landing's "homeland" worked out as the game checks it.
const KEYS = { enemyLandings: ['side', 'name', 'target', 'once', 'beach', 'from', 'opening'],
               enemyDistractions: ['side', 'kind', 'name', 'target', 'homeland', 'once', 'beach', 'point', 'weekly', 'from'] };
function built(list, e) {
  const out = {};
  out.side = e.side;
  if (list === 'enemyDistractions') out.kind = e.kind;
  if (String(e.name || '').trim()) out.name = String(e.name).trim();
  if (e.target) out.target = e.target;
  if (list === 'enemyDistractions' && e.kind === 'landing') {
    const b = model.base(e.target), d = R.defenderOf(e.side);
    if (b ? R.inSparedHome(d, b) : e.beach && e.beach.lat != null && R.inSparedHome(d, null, e.beach.lat, e.beach.lon)) out.homeland = true;
  }
  // ((Campaign editor 1.1, P1) What the form doesn't show is kept as the entry has it: its "once" word and any key of its beach a later
  // version of the game reads (EnemyBeachDefinition); keepEnemy leaves the entry's own other keys where they are.)
  if (e.once) out.once = typeof e.once === 'string' ? e.once : 'his';
  if (e.beach) out.beach = { ...e.beach, name: String(e.beach.name || '').trim(), region: e.beach.region, lat: e.beach.lat, lon: e.beach.lon };
  if (e.point) out.point = e.point.slice();
  if (list === 'enemyDistractions' && e.weekly) out.weekly = true;
  if (e.from.length) out.from = e.from.slice();
  if (list === 'enemyLandings' && e.opening) out.opening = true;
  return out;
}
const whyOf = (list, x) => list === 'enemyLandings' ? R.enemyLandingWhy(x) : R.distractionWhy(x);

// (Typing a name: only the form's button and its reason change, so the field keeps its caret.)
function refreshWhy() {
  const f = S.enemyForm, why = whyOf(f.list, built(f.list, f.e)), button = document.querySelector('#panelBody [data-enemy-keep]');
  const note = document.querySelector('#panelBody [data-enemy-why]');
  if (note) note.textContent = why ? `The game would leave it out: ${why}` : '';
  if (button) { button.classList.toggle('off', !!why); if (why) { button.title = why; button.removeAttribute('data-act'); } else { button.removeAttribute('title'); button.dataset.act = 'keepEnemy'; } }
}

function enemyForm() {
  const C = model.C, f = S.enemyForm, e = f.e, list = f.list, distraction = list === 'enemyDistractions';
  const x = built(list, e), why = whyOf(list, x), defender = R.defenderOf(e.side);
  const lander = e.side, bases = (C.bases || []).slice().sort((a, b) => (a.side === lander) - (b.side === lander) || byName(a, b));
  const targetList = (distraction && e.kind === 'landing' ? bases.filter(R.minorPlace) : bases).map(b => [b.id, `${b.name} · ${short(b.side)}`]);
  if (e.target && !targetList.some(t => t[0] === e.target)) targetList.unshift([e.target, baseName(e.target)]);
  const regions = R.landRegions();
  const place = (what, at) => `${field(what, value(at ? `${(+at[0]).toFixed(2)}, ${(+at[1]).toFixed(2)}` : 'not yet'))}<div class="tiles" style="grid-template-columns:1fr;margin:2px 0 6px">${tile('pickPlace', at ? `Click it again on the globe` : `Click it on the globe`, S.openPick === (what === 'Beach at' ? 'beach' : 'point'), null, what === 'Beach at' ? 'beach' : 'point')}</div>`;
  const beachFields = e.beach ? field('Beach', text('e.beach.name', e.beach.name))
      + field('Land region', pick('e.beach.region', [['', 'Choose']].concat(regions.map(r => [r.id, r.name])), e.beach.region || ''))
      + place('Beach at', e.beach.lat != null ? [e.beach.lat, e.beach.lon] : null) : '';
  const fields = [field('Side', pick('e.side', C.sides.map(s => [s.id, s.name]), e.side))];
  if (distraction) fields.push(field('Kind', pick('e.kind', R.distractionKinds().map(k => [k, KIND_WORDS[k] || k]), e.kind)));
  fields.push(field('Name', text('e.name', e.name || '')));
  if (!distraction) {
    fields.push(field('Target', pick('e.target', [['', 'None (a beach only)']].concat(targetList), e.target || '')));
    fields.push(regions.length ? tick('beach', 'Lands on a beach (with a target: the port\'s other way in)', !!e.beach) : '');
    fields.push(beachFields);
  } else if (e.kind === 'landing') {
    fields.push(regions.length ? field('Goes for', pick('e.place', [['target', 'A minor place'], ['beach', 'A beach']], e.place)) : '');
    fields.push(e.place === 'beach' ? beachFields : field('Target', pick('e.target', [['', 'Choose, or click it on the globe']].concat(targetList), e.target || '')));
    fields.push(`<div class="note">${x.homeland ? `In ${esc(model.sideName(defender))}'s spared homeland: allowed for a small landing.` : 'A small landing takes a port that is no depot or yard, or an airfield with no port.'}</div>`);
  } else if (e.kind === 'feint')
    fields.push(field('Decoy target', pick('e.target', [['', 'Choose, or click it on the globe']].concat(targetList), e.target || '')));
  else
    fields.push(place('Off the coast at', e.point));
  fields.push(tick('once', 'A counter-landing: only while the other side holds the place', !!e.once));
  if (!distraction) fields.push(tick('opening', 'Only the retry of a failed opening landing on this target', !!e.opening));
  else fields.push(tick('weekly', 'Weekly only: too far to show itself before a big landing', !!e.weekly));
  const ports = (C.bases || []).filter(b => b.kind !== 'AirBase' && !e.from.includes(b.id)).sort((a, b) => (a.side !== lander) - (b.side !== lander) || byName(a, b));
  fields.push(field('Sails from', `<div class="chips">${e.from.map(id => `<span class="chip">${esc(baseName(id))} ${chipX('unfrom', id, 'Not from here')}</span>`).join('')}<span class="chip add" data-act="addFrom">+ port</span></div>`));
  if (S.fromAdd) fields.push(field('Port', pick('e.from', [['', 'Choose, the first preferred']].concat(ports.map(b => [b.id, `${b.name} · ${short(b.side)}`])), '')));
  const keep = why ? `<div class="tile off" data-enemy-keep title="${esc(why)}">${f.ref ? 'Keep the changes' : 'Make it'}</div>` : `<div class="tile" data-enemy-keep data-act="keepEnemy">${f.ref ? 'Keep the changes' : 'Make it'}</div>`;
  return `<div class="card ${model.tint(e.side) === 1 ? 'blueb' : 'redb'} sel" style="margin:2px 0 6px"><b>${f.ref ? 'Edit the' : 'New'} ${LIST_WORDS[list]}</b>
    <div style="margin-top:6px">${fields.join('')}</div>
    <div class="note" data-enemy-why style="${RED}">${why ? esc('The game would leave it out: ' + why) : ''}</div>
    <div class="tiles" style="grid-template-columns:1fr 1fr 1fr;margin-top:6px">${keep}${tile('cancelEnemy', 'Cancel')}${f.ref ? tile('deleteEnemy', 'Delete') : ''}</div></div>`;
}

// The ticks of the form (once, opening, weekly, beach) flip the draft.
export function enemyTick(key) {
  const f = S.enemyForm;
  if (!f) return false;
  const e = f.e;
  if (key === 'once') e.once = e.once ? null : 'his';
  else if (key === 'opening') e.opening = !e.opening;
  else if (key === 'weekly') e.weekly = !e.weekly;
  else if (key === 'beach') e.beach = e.beach ? null : newBeach();
  else return false;
  S.openPanel();
  S.redraw();
  return true;
}

function keepEnemy() {
  const C = model.C, f = S.enemyForm;
  if (!f) return;
  const x = built(f.list, f.e), why = whyOf(f.list, x);
  if (why) return refuse(why);
  const name = R.entryName(x);
  if (f.ref) {
    const keys = KEYS[f.list];
    model.edit(f.ref, `${name}: what the enemy may try`, o => { for (const k of keys) { if (k in x) o[k] = x[k]; else delete o[k]; } });
  } else
    model.batch(`New ${LIST_WORDS[f.list]} ${name}`, () => {
      model.insert(model.list(C, f.list), x, `New ${LIST_WORDS[f.list]} ${name}`);
    });
  closeEnemy();
}

// A click on the globe for the form's beach or demonstration point. Returns whether it was used.
export function openingPlace(g) {
  const f = S.enemyForm;
  if (!f || !S.openPick) return false;
  if (!R.insideBounds(g.lat, g.lon)) { S.say(R.OUTSIDE, true); return true; }
  const at = [R.round(g.lat), R.round(model.cont(g.lon))];
  if (S.openPick === 'point') f.e.point = at;
  else {
    const b = f.e.beach = f.e.beach || newBeach();
    b.lat = at[0];
    b.lon = at[1];
    // (The region it lies in, when the one chosen does not hold it.)
    const r = R.landRegions().find(x => x.id === b.region);
    if (!R.regionContains(r, b.lat, b.lon)) { const there = R.landRegions().find(x => R.regionContains(x, b.lat, b.lon)); if (there) b.region = there.id; }
  }
  S.openPick = null;
  S.say('');
  S.openPanel();
  S.redraw();
  return true;
}

// What the open form or landing shows on the globe: its beach, point or target, as rings.
export function openingMarks() {
  const out = [], f = S.enemyForm;
  if (f) {
    const e = f.e, t = model.base(e.target);
    if (t) out.push({ lat: t.lat, lon: t.lon, name: t.name });
    if (e.beach && e.beach.lat != null) out.push({ lat: e.beach.lat, lon: e.beach.lon, name: e.beach.name || 'Beach' });
    if (e.point) out.push({ lat: e.point[0], lon: e.point[1], name: e.name || 'Demonstration' });
  }
  const form = S.captureForm && model.base(S.captureForm.base);
  if (form) out.push({ lat: form.lat, lon: form.lon, name: form.name });
  const lf = S.landingForm && model.base(S.landingForm.target);
  if (lf) out.push({ lat: lf.lat, lon: lf.lon, name: lf.name });
  return out;
}
