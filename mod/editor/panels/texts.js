// The Texts window (the design page is tools/GlobeEditor/texts.html): a wide window over the dimmed page
// with the campaign's own texts, and the mod's wording of the medals, the commanders and the intelligence reports with this campaign's
// laid over it. It offers only what the game reads (no features the mod doesn't have): the keys of "texts" the
// host lists, the awards, traits and navies of the mod's files, the report sentences the game fills in.
//
// What it writes, and only that (the page's contract with its host, api.js):
//   description, story.opening.<side>.situation|enemy|intent (lists of paragraphs), texts.<key>, careerStarts.starts[i].firstOrder.title
//   and briefing, cableTap.story; "wording": { awards, awardNavies, alliedAwards, traits, navies } holding only what differs from the mod's;
//   a campaign's own report sentence as texts["intel.<name>"]. No empty string, list or object is left behind.
//
// Every change is a command of the model, one undo step; typing on in one field joins the step until the field is left or two seconds go
// by without a key (model.amend). The list is drawn when the tab, the search or the campaign changes, never while typing: a key in a field
// touches only its own row, the count line and the reading view.

import { model, clone } from '../model.js';
import { S, esc } from '../state.js';
import { api } from '../api.js';
import { morph } from '../morph.js';
import { vocab, choices } from '../vocab.js';

const $ = id => document.getElementById(id);
const words = t => (String(t == null ? '' : t).trim().match(/\S+/g) || []).length;
const paragraphs = t => String(t || '').split(/\n\s*\n/).map(p => p.trim()).filter(Boolean);
const lines = t => String(t || '').split('\n').map(l => l.trim()).filter(Boolean);
const blank = v => v == null || String(v).trim() === '';
const same = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const NAME_IN_BRACES = /\{([A-Za-z0-9_]+)\}/g;
const bracesIn = t => [...String(t || '').matchAll(NAME_IN_BRACES)].map(m => m[1]);
// A ribbon's stripe as the game reads it (MapNames.ColourOf): six or eight hex digits, the '#' optional, eight being #AARRGGBB.
const STRIPE = /^#?([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$/;
const stripeBad = s => !STRIPE.test(String(s).trim());
// (It goes into a style attribute: only a plain colour may, never whatever the file holds. CSS reads eight digits as #RRGGBBAA, so the
// game's alpha is moved to the end.)
const colour = c => {
  const m = String(c).trim().match(STRIPE);
  return !m ? '#555' : m[1].length === 8 ? '#' + m[1].slice(2) + m[1].slice(0, 2) : '#' + m[1];
};

const TABS = [['campaign', 'THIS CAMPAIGN'], ['medals', 'MEDALS'], ['commanders', 'COMMANDERS'], ['intel', 'INTELLIGENCE REPORTS']];
const PARTS = [['situation', 'Situation'], ['enemy', 'The enemy'], ['intent', 'Intent']];
// (The rank keys a campaign may word, CampaignWording.WordedRankKeys: CommanderBook.RankKeys, then the admiral and fleet admiral the game
// reads when a navy names them, PlayerCommander.RankKey. Those two stay optional.) ((P2a) Both lists from the host (vocab.js "rankKeys",
// "neededRankKeys"); the page keeps the words.)
const RANK_WORDS = { captain: 'Captain', flag1: 'First flag rank', rear_admiral: 'Rear admiral', vice_admiral: 'Vice admiral', admiral: 'Admiral', fleet_admiral: 'Fleet admiral' };
const RANKS = () => choices('rankKeys', RANK_WORDS);
const NEEDED_RANKS = () => vocab.neededRankKeys || [];
const AWARD_KINDS = { personal: 'Personal awards', unit: 'Unit awards', service: 'Service awards', allied: 'Allied awards' };
const TRAIT_KINDS = { personality: 'Traits · personality', flaw: 'Traits · flaws', earned: 'Traits · earned by deeds', assignable: 'Traits · chosen by the player' };
const KEY_NAMES = {
  // ((Campaign editor 1.1, P1) No "guideVictory": the game reads it nowhere (CampaignDefinition.KeptUnreadTexts). The opening situation
  // report's note and its tip are read by SitrepViewModel.)
  guideWar: 'The war', guideWarTask: 'Your task', guideEnemy: 'The enemy', guideRoad: 'The road ahead',
  sitrepNote: 'First situation report: its note', sitrepNoteTip: 'First situation report: the note\'s tip',
  guideCarrierPrices: 'Carrier prices', guideLift: 'Landing lift', guideLiftIslands: 'Islands fall with their port', guideReplen: 'Replenishment ships',
  guideReplenStart: 'Replenishment at the start', guideDeckRates: 'Deck rates', guideTanker: 'Tankers', guideSamReach: 'SAM reach',
  guideBatteries: 'Coast batteries', guideSams: 'SAM sites', endingWon: 'The war is won', endingLost: 'The war is lost',
  messageVictory: 'Message on victory', messageDefeat: 'Message on defeat', procurementLift: 'Shipyard: landing lift',
};
const human = key => KEY_NAMES[key] || String(key).replace(/^guideExample(.)/, (m, c) => 'Example: ' + c.toLowerCase()).replace(/^guide/, '')
  .replace(/([a-z])([A-Z0-9])/g, '$1 $2').replace(/^./, c => c.toUpperCase());
const KEY_WHERE = { endingWon: 'The page at the end of the war, when it is won', endingLost: 'The page at the end of the war, when it is lost',
                    procurementLift: 'The Shipyard\'s line on a place in a landing ship' };

// ---- The mod's wording, from the host ----
let W = null, asking = false, retry = 0;
function askWording() {
  if (W || asking) return;
  asking = true;
  api.wording().then(w => { W = w || {}; asking = false; clearInterval(retry); retry = 0; if (isOpen) refresh(true); })
    .catch(() => { asking = false; });
}

// ---- Writing into the campaign ----
const empty = v => v === undefined || v === null || v === '' || (Array.isArray(v) ? v.length === 0 : typeof v === 'object' && Object.keys(v).length === 0);
const get = (root, path) => path.reduce((o, k) => o == null ? undefined : o[k], root);

// Sets root[path] to value; an empty value takes the key out, and every object it leaves empty goes with it (a list's own entries stay
// where they are: taking one out is the list's own change).
function put(root, path, value) {
  const chain = [root];
  let o = root;
  for (let i = 0; i < path.length - 1; i++) {
    if (o[path[i]] == null || typeof o[path[i]] !== 'object') {
      if (empty(value)) return;
      o[path[i]] = {};
    }
    o = o[path[i]];
    chain.push(o);
  }
  const last = path[path.length - 1];
  if (empty(value)) delete o[last]; else o[last] = value;
  for (let i = path.length - 1; i >= 1; i--) {
    if (Array.isArray(chain[i - 1]) || !empty(chain[i])) break;
    delete chain[i - 1][path[i - 1]];
  }
}

// A step keeps what one top-level key held before and after, and where it stood among the keys, so undo puts the file back exactly.
function snap(key) {
  return { at: Object.keys(model.C).indexOf(key), v: clone(model.C[key]) };
}
function back(key, s) {
  const C = model.C;
  if (s.at < 0) { delete C[key]; return; }
  if (Object.keys(C).indexOf(key) === s.at) { C[key] = clone(s.v); return; }
  // (Put back in its place: the keys after it are taken out and put back behind it, the values themselves untouched. A key still there
  // but moved, emptied and written again in one step and so at the end of the file now, is taken out first.)
  delete C[key];
  const after = Object.keys(C).slice(s.at).map(k => [k, C[k]]);
  for (const [k] of after) delete C[k];
  C[key] = clone(s.v);
  for (const [k, v] of after) C[k] = v;
}

let step = null, stepTimer = 0, typing = false;
function endStep() {
  clearTimeout(stepTimer);
  step = null;
}
// One change: fn() changes what lives under the campaign's top-level key; one undo step. Given the field it came from, the next keys in
// that field join the step, as long as nothing else was done in between.
function change(key, label, fn, field) {
  const C = model.C;
  if (!C) return false;
  if (field && step && step.field === field && step.key === key && model.mark() === step.command) {
    fn();
    const before = step.before, after = snap(key);
    const command = { label, do: () => back(key, after), undo: () => back(key, before) };
    step.command = command;
    typing = true;
    try { model.amend(command); } finally { typing = false; }
    clearTimeout(stepTimer);
    stepTimer = setTimeout(endStep, 2000);
    return true;
  }
  endStep();
  const before = snap(key);
  fn();
  const after = snap(key);
  if (same(before, after)) return false;
  const command = { label, do: () => back(key, after), undo: () => back(key, before) };
  typing = !!field;
  try { model.run(command, true); } finally { typing = false; }
  if (field) {
    step = { field, key, before, command };
    stepTimer = setTimeout(endStep, 2000);
  }
  return true;
}

// ---- The items: every text is one, with its tab and group, its fields, whose it is, and how the player meets it ----
let items = [], byId = new Map();
const added = { texts: new Set(), cites: new Set() };      // (added in this window and not written yet: they stay in the list)

const line = (label, value, set, more) => Object.assign({ label, type: 'line', value: value == null ? '' : String(value), set }, more);
const area = (label, value, set, more) => Object.assign({ label, type: 'area', value: value == null ? '' : String(value), set }, more);
// ((P2c) The cable tap order's opening sentence when the campaign writes none: Sim/OrderBriefing.cs:122.)
const CABLE_STORY = 'The enemy\'s cable can be tapped.';
// A field of the mod's with the campaign's laid over it: a value set back to the mod's, or left empty, takes the campaign's out.
const over = (path, mod) => v => put(model.C, path, blank(v) || v === mod ? undefined : v);
const overList = (path, mod) => v => { const l = lines(v); put(model.C, path, !l.length || same(l, mod || []) ? undefined : l); };
const overNumber = (path, mod) => v => { const n = String(v).trim() === '' ? NaN : Number(v); put(model.C, path, !Number.isFinite(n) || n === mod ? undefined : n); };
const pointsBad = v => String(v).trim() !== '' && !(Number.isInteger(Number(v)) && Number(v) >= 0);

const modAwards = () => (W && W.awards && W.awards.awards) || [];
const modCites = () => (W && W.awards && W.awards.navies) || [];
const modNavies = () => (W && W.navies && W.navies.navies) || [];
const modTraits = () => (W && W.traits && W.traits.traits) || [];
const wording = () => model.C.wording || {};
const modNavy = id => modNavies().find(n => n.id === id);
const modCite = id => modCites().find(n => n.id === id);
function navyName(id) {
  if (id === 'generic') return 'Any other navy';
  const own = (wording().navies || {})[id], m = modNavy(id);
  return (own && own.name) || (m && m.name) || String(id).toUpperCase();
}
// Every navy the campaign knows: the mod's, then those it added.
const navyIds = () => [...modNavies().map(n => n.id), ...Object.keys(wording().navies || {}).filter(id => !modNavy(id))];
// A navy's ranks of the mod's as the game names them in the campaign's first year (NavyDefinition.Rank): the word of the first era that
// covers the year and names the rank, else the navy's own (the US one-star is Commodore in 1985, Rear Admiral (lower half) in 1972).
function modRanks(m) {
  const year = Number(String(model.C.start || '').slice(0, 4));
  const eras = [].concat((m && m.eraRanks) || []).filter(e => e && e.ranks && year >= e.from && year <= e.to);
  return Object.assign({}, (m && m.ranks) || {}, ...eras.reverse().map(e => e.ranks));
}
// A navy as the game will have it: the mod's with the campaign's laid over (ranks key by key; the campaign's word wins over an era's,
// CampaignWording.Apply).
function navyBook(id) {
  const m = modNavy(id) || {}, o = (wording().navies || {})[id] || {};
  return { id, name: o.name || m.name || id, nations: o.nations || m.nations || [], ranks: Object.assign({}, modRanks(m), o.ranks || {}),
           first: o.first || m.first || [], last: o.last || m.last || [], familyFirst: !!m.familyFirst };
}
function citeOf(id) {
  const m = modCite(id) || {}, g = modCite('generic') || {}, o = (wording().awardNavies || {})[id] || {};
  return { id, issuer: o.issuer || m.issuer || g.issuer || '', issuance: o.issuance || m.issuance || g.issuance || '', signatory: o.signatory || m.signatory || g.signatory || '' };
}
// A navy's names of the awards, the mod's with the campaign's laid over (CampaignWording.Apply).
function citeNames(id) {
  const out = Object.assign({}, (modCite(id) || {}).names || {});
  for (const [k, v] of Object.entries(((wording().awardNavies || {})[id] || {}).names || {})) if (!blank(v)) out[k] = v;
  return out;
}
// An award's name in a navy as the game gives it (AwardBook.NameIn): the navy's own, else the generic navy's (never for the US Navy), else
// the award's own.
function nameIn(navy, a) {
  const own = citeNames(navy)[a.id];
  if (!blank(own)) return own;
  const generic = navy !== 'usn' ? citeNames('generic')[a.id] : null;
  if (!blank(generic)) return generic;
  const w = (wording().awards || {})[a.id] || {};
  return !blank(w.name) ? w.name : a.name;
}
// The citation's opening words by the award (Awards.Opening).
const OPENINGS = { navy_cross: 'For extraordinary heroism', distinguished_service: 'For exceptionally meritorious service',
                   silver_star: 'For conspicuous gallantry and intrepidity in action', meritorious_service: 'For outstanding meritorious service',
                   bronze_star: 'For heroic achievement', commendation: 'For meritorious achievement', achievement: 'For professional achievement',
                   combat_action: 'For active participation in combat', sea_service: 'For service in the theatre of operations' };
const openingOf = a => OPENINGS[a.id] || (a.kind === 'unit' ? 'For outstanding heroism in action' : 'For distinguished service');

function build() {
  const C = model.C, list = [];
  const add = it => list.push(Object.assign({ own: false, fixed: false, removable: false, chips: [], problems: () => [] }, it));

  // ---- This campaign ----
  add({ id: 'description', tab: 'campaign', group: 'The campaign', name: 'Description', where: 'The campaign menu, under the campaign\'s name',
        look: 'paper', key: 'description', fixed: true, own: !blank(C.description),
        fields: [area('Text', C.description, v => put(C, ['description'], blank(v) ? undefined : v), { grow: true })] });
  const opening = (C.story && C.story.opening) || {};
  // (The game reads the opening of the player's side only (Story.cs), and never picks a side played by the AI only or coming soon: such a
  // side gets no briefing to write, and what it already holds is listed as not read, to be taken out.)
  const late = [];
  for (const side of C.sides || []) {
    const playable = !side.aiOnly && !side.comingSoon;
    for (const [part, name] of PARTS) {
      const v = (opening[side.id] || {})[part], paras = Array.isArray(v) ? v : v ? [String(v)] : [], path = ['story', 'opening', side.id, part];
      const short = String(side.name).split(/[ /]/)[0];
      if (!playable && !paras.length) continue;
      const it = { id: `story:${side.id}:${part}`, tab: 'campaign', group: 'Opening briefing · ' + short, name,
                   where: `The first paper on the desk when ${side.name} is played`, look: 'briefing', side, part, key: 'story', fixed: true, own: paras.length > 0,
                   fields: [area(name, paras.join('\n\n'), t => { const p = paragraphs(t); put(C, path, p.length ? p : undefined); }, { grow: true })] };
      if (playable) add(it);
      else late.push(Object.assign(it, { group: 'Not read by the game', name: `Opening briefing · ${short}: ${name.toLowerCase()}`, fixed: false, removable: true,
        where: `${side.name} is never the player's side: the game never shows its opening briefing`, reset: () => put(C, path, undefined) }));
    }
  }
  const T = C.texts || {}, meta = new Map(((W && W.textKeys) || []).map(k => [k.key, k])), intel = new Set(((W && W.intel) || []).map(e => e.key));
  const keys = [...Object.keys(T).filter(k => !intel.has(k) && (W || !/^intel\./.test(k))), ...[...added.texts].filter(k => !(k in T))];
  for (const k of keys) {
    const m = meta.get(k), group = m ? m.group : W ? 'Not read by the game' : /^(message|ending)/.test(k) ? 'Messages' : /^guide/.test(k) ? 'Guide pages' : 'Other';
    add({ id: 'text:' + k, tab: 'campaign', group, name: human(k), key: 'texts', textKey: k, removable: true, own: !blank(T[k]),
          where: !m && W ? `"${k}": the game reads no text of this name, so it is never shown` : KEY_WHERE[k] || (group === 'Messages' ? 'A message window during the campaign' : 'The Guide, in this campaign\'s own words'),
          look: group === 'Messages' ? 'message' : 'paper', names: m ? m.names || [] : null, chips: m ? (m.names || []).map(n => `{${n}}`) : [],
          // (Written once, it stays in the list emptied: what is typed into it next is still this text.)
          fields: [area('Text', typeof T[k] === 'string' ? T[k] : '', v => { added.texts.add(k); put(C, ['texts', k], blank(v) ? undefined : v); }, { grow: true })] });
  }
  late.forEach(add);
  ((C.careerStarts || {}).starts || []).forEach((s, i) => {
    if (!s || !s.firstOrder) return;
    const o = s.firstOrder, at = ['careerStarts', 'starts', i, 'firstOrder'];
    add({ id: 'order:' + (s.id || i), tab: 'campaign', group: 'Career · first orders', name: s.name || s.id || `Start ${i + 1}`,
          where: `The first order of the Career start ${s.name || s.id}`, look: 'order', key: 'careerStarts', fixed: true, own: !blank(o.title) || !blank(o.briefing),
          fields: [line('Title', o.title, v => put(C, [...at, 'title'], blank(v) ? undefined : v)),
                   area('Briefing', o.briefing, v => put(C, [...at, 'briefing'], blank(v) ? undefined : v), { grow: true })] });
  });
  if (C.cableTap && typeof C.cableTap === 'object')
    // ((P2c) Left out, the order's SITUATION opens with the game's own sentence (OrderBriefing: "The enemy's cable can be tapped."), shown grey.)
    add({ id: 'cableTap', tab: 'campaign', group: 'Special orders', name: 'Cable tap · ' + (C.cableTap.name || '(no name)'), where: 'The briefing of the cable tap order',
          look: 'paper', key: 'cableTap', fixed: true, own: !blank(C.cableTap.story), gameDefault: CABLE_STORY,
          // ((P2c) Its paper headed with what the player sees, the order's title, the name taken as it is: AdmiraltyCableTap.cs:80.)
          paperTitle: `Tap the ${C.cableTap.name == null ? '' : C.cableTap.name} cable`,
          fields: [area('Text', C.cableTap.story, v => put(C, ['cableTap', 'story'], blank(v) ? undefined : v), { grow: true, ph: CABLE_STORY })] });

  if (W) {
    const w = wording(), ow = w.awards || {}, oc = w.awardNavies || {};
    const cites = [...modCites().map(n => n.id), ...[...Object.keys(oc), ...added.cites].filter((id, i, all) => !modCite(id) && all.indexOf(id) === i)];
    // ---- Medals ----
    for (const a of modAwards()) {
      const o = ow[a.id] || {}, at = ['wording', 'awards', a.id];
      const named = cites.map(id => {
        const mod = (modCite(id) || { names: {} }).names || {}, own = ((oc[id] || {}).names || {})[a.id];
        return { label: navyName(id), value: own || mod[a.id] || '', ph: mod[a.id] || 'the award\'s own name', set: over(['wording', 'awardNavies', id, 'names', a.id], mod[a.id]) };
      });
      const points = o.points !== undefined ? o.points : a.points;
      // (The award's own name is only AwardBook.NameIn's last fallback: one the US Navy and the generic navy both name is never shown, so
      // it gets no field; each navy's name of it is what is read. What it is given for is the mod's reference text, never read: no field.)
      const shown = !(((modCite('usn') || {}).names || {})[a.id] && ((modCite('generic') || {}).names || {})[a.id]);
      add({ id: 'award:' + a.id, tab: 'medals', group: AWARD_KINDS[a.kind] || a.kind, name: a.name, award: a, look: 'citation', key: 'wording',
            where: a.kind === 'allied' ? 'Given by an ally\'s navy for helping its forces' : 'A Career award; the game gives it by its own rules, the wording is yours',
            own: !!ow[a.id] || cites.some(id => ((oc[id] || {}).names || {})[a.id] !== undefined),
            reset: () => { put(C, at, undefined); for (const id of cites) put(C, ['wording', 'awardNavies', id, 'names', a.id], undefined); },
            fields: [...(shown ? [line('Name', o.name || a.name, over([...at, 'name'], a.name), { ph: a.name })] : []),
                     { label: 'Promotion points', type: 'number', value: String(points), set: overNumber([...at, 'points'], a.points) },
                     { label: 'What each navy calls it', type: 'pairs', pairs: named }],
            problems: () => pointsBad(points) ? ['The promotion points are a whole number, 0 or more.'] : [] });
    }
    // (An allied award left without points takes allied_generic's, CampaignWording.Apply: its placeholder shows them.)
    const generic = modAwards().find(a => a.id === 'allied_generic') || {};
    (w.alliedAwards || []).forEach((x, i) => {
      const at = ['wording', 'alliedAwards', i], nations = [...new Set([...(S.nations || []), ...(model.C.sides || []).flatMap(s => s.nations || [])])].sort();
      if (x.nation && !nations.includes(x.nation)) nations.unshift(x.nation);
      add({ id: 'allied:' + (x.id || i), tab: 'medals', group: 'Allied awards · this campaign\'s', name: x.name || x.id || 'Allied award', award: x, look: 'citation', key: 'wording',
            where: 'Given by an ally\'s navy for helping its forces: this campaign\'s own award', own: true, removable: true, allied: i,
            fields: [line('Name', x.name, v => put(C, [...at, 'name'], blank(v) ? undefined : v), { need: blank(x.name) }),
                     { label: 'Promotion points', type: 'number', value: x.points == null ? '' : String(x.points), set: v => { const n = String(v).trim() === '' ? NaN : Number(v); put(C, [...at, 'points'], Number.isFinite(n) ? n : undefined); },
                       ph: generic.points == null ? '' : String(generic.points) },
                     { label: 'Nation', type: 'select', value: x.nation || '', opts: [['', '(choose)'], ...nations.map(n => [n, String(n).replace(/_/g, ' ')])], set: v => put(C, [...at, 'nation'], v || undefined), need: blank(x.nation) },
                     { label: 'Its navy\'s wording', type: 'select', value: x.navy || '', opts: [['', 'Any other navy'], ...cites.filter(id => id !== 'generic').map(id => [id, navyName(id)])], set: v => put(C, [...at, 'navy'], v || undefined) },
                     line('Ribbon, left to right', (x.stripes || []).join(' '), v => { const l = String(v).split(/[\s,]+/).filter(Boolean); put(C, [...at, 'stripes'], l.length ? l : undefined); }, { ph: '#5A6A7A #D8D0BE #5A6A7A' })],
            problems: () => [blank(x.name) && 'It needs a name.', blank(x.nation) && 'It needs the nation whose navy gives it.',
                             x.points != null && pointsBad(x.points) && 'The promotion points are a whole number, 0 or more.',
                             (x.stripes || []).some(stripeBad) && 'Each ribbon colour is #RRGGBB.'].filter(Boolean) });
    });
    for (const id of cites) {
      const m = modCite(id), g = modCite('generic') || {}, o = oc[id] || {}, at = ['wording', 'awardNavies', id];
      if (!m) added.cites.add(id);      // (the campaign's own stays in the list while its fields are emptied)
      add({ id: 'cite:' + id, tab: 'medals', group: 'Citation wording', name: navyName(id), navy: id, look: 'citation', key: 'wording',
            where: m ? 'How this navy\'s citations begin and who signs them' : 'This campaign\'s own citation wording for this navy; what is left empty is "any other navy"\'s',
            own: m ? ['issuer', 'issuance', 'signatory'].some(k => o[k] !== undefined) : true, removable: !m, cite: id,
            reset: () => { for (const k of ['issuer', 'issuance', 'signatory']) put(C, [...at, k], undefined); },
            fields: [line('Issued by', o.issuer || (m && m.issuer) || '', over([...at, 'issuer'], m && m.issuer), { ph: (m || g).issuer }),
                     area('Opening words', o.issuance || (m && m.issuance) || '', over([...at, 'issuance'], m && m.issuance), { rows: 3, ph: (m || g).issuance }),
                     line('Signed by', o.signatory || (m && m.signatory) || '', over([...at, 'signatory'], m && m.signatory), { ph: (m || g).signatory })] });
    }
    // ---- Commanders ----
    const ot = w.traits || {};
    for (const t of modTraits()) {
      const o = ot[t.id] || {}, at = ['wording', 'traits', t.id];
      add({ id: 'trait:' + t.id, tab: 'commanders', group: TRAIT_KINDS[t.kind] || 'Traits', name: t.name, look: 'trait', key: 'wording', own: !!ot[t.id],
            where: 'A commander\'s trait; what it does is the game\'s, the words are yours', reset: () => put(C, at, undefined),
            fields: [line('Name', o.name || t.name, over([...at, 'name'], t.name), { ph: t.name }),
                     area('What the player is told', o.text || t.text || '', over([...at, 'text'], t.text), { rows: 4, ph: t.text })]
              .concat(t.enemyText ? [area('Told of an enemy admiral', o.enemyText || t.enemyText, over([...at, 'enemyText'], t.enemyText), { rows: 3, ph: t.enemyText })] : []) });
    }
    const on = w.navies || {};
    for (const id of navyIds()) {
      const m = modNavy(id), b = navyBook(id), o = on[id] || {}, at = ['wording', 'navies', id], mr = m ? modRanks(m) : {};
      const ranks = RANKS().map(([k, label]) => ({
        label: NEEDED_RANKS().includes(k) ? label : label + ' (if any)', key: k,
        value: b.ranks[k] || '', ph: mr[k] || '', set: over([...at, 'ranks', k], mr[k]),
        short: b.ranks[k + 'Short'] || '', phShort: mr[k + 'Short'] || '', setShort: over([...at, 'ranks', k + 'Short'], mr[k + 'Short']) }));
      const missing = m ? [] : [blank(b.name) && 'a name', !b.nations.length && 'its nations',
        NEEDED_RANKS().some(k => blank(b.ranks[k]) || blank(b.ranks[k + 'Short'])) && 'every rank below the admiral, with its short form',
        !b.first.length && 'first names', !b.last.length && 'family names'].filter(Boolean);
      add({ id: 'navy:' + id, tab: 'commanders', group: 'Navies · ranks and names', name: b.name, look: 'names', key: 'wording', navy: id, book: b,
            where: m ? 'The navy this campaign\'s commanders of its nations are drawn from' : 'A navy of this campaign\'s own: commanders of its nations are drawn from it',
            own: !!on[id], removable: !m, reset: () => put(C, at, undefined),
            fields: [line('Navy', b.name, over([...at, 'name'], m && m.name), { ph: m && m.name, need: !m && blank(b.name) }),
                     line('Nations', b.nations.join(', '), v => { const l = String(v).split(/[\s,]+/).filter(Boolean); put(C, [...at, 'nations'], !l.length || (m && same(l, m.nations || [])) ? undefined : l); },
                          { ph: m ? (m.nations || []).join(', ') : 'the campaign\'s nation names, such as US, UK', need: !m && !b.nations.length }),
                     { label: 'Ranks · in full and short', type: 'ranks', ranks },
                     area('First names, one a line', b.first.join('\n'), overList([...at, 'first'], m && m.first), { rows: 7, need: !m && !b.first.length }),
                     area('Family names, one a line', b.last.join('\n'), overList([...at, 'last'], m && m.last), { grow: true, need: !m && !b.last.length })],
            problems: () => missing.length ? [`A navy of the campaign's own needs ${missing.join(', ')}.`] : [] });
    }
    // ---- Intelligence reports ----
    for (const e of W.intel || []) {
      const own = typeof T[e.key] === 'string' && !blank(T[e.key]), text = own ? T[e.key] : e.text, names = e.names || [];
      add({ id: 'intel:' + e.key, tab: 'intel', group: e.group || 'Reports', name: e.name || e.key, look: 'intel', key: 'texts', intel: e, own,
            where: 'An intelligence report; the game decides when one comes and fills in the names', chips: names.map(n => `{${n}}`), names,
            reset: () => put(C, ['texts', e.key], undefined),
            fields: [area('Text', text, over(['texts', e.key], e.text), { grow: true, ph: e.text })],
            problems: () => {
              const found = bracesIn(text), lost = names.filter(n => !found.includes(n)), strange = [...new Set(found.filter(n => !names.includes(n)))];
              return [lost.length && `It drops ${lost.map(n => `{${n}}`).join(', ')}: a report keeps every name the game fills in.`,
                      strange.length && `The game fills in no ${strange.map(n => `{${n}}`).join(', ')}.`].filter(Boolean);
            } });
    }
  }
  // (Each group together, in the order it first comes.)
  const first = new Map();
  list.forEach((it, i) => { const g = it.tab + '|' + it.group; if (!first.has(g)) first.set(g, i); });
  list.sort((a, b) => first.get(a.tab + '|' + a.group) - first.get(b.tab + '|' + b.group) || list.indexOf(a) - list.indexOf(b));
  items = list;
  byId = new Map(list.map(it => [it.id, it]));
}

// ---- The window ----
let isOpen = false, tab = 'campaign', at = null, query = '', lastArea = null;
const item = () => byId.get(at);
const inTab = () => items.filter(it => it.tab === tab);
const matches = it => !query || (it.name + ' ' + it.fields.map(f => f.type === 'pairs' ? f.pairs.map(p => p.value).join(' ') : f.type === 'ranks' ? '' : f.value).join(' ')).toLowerCase().includes(query);
const shown = () => inTab().filter(matches);
const textOf = it => it.fields.map(f => f.type === 'pairs' ? f.pairs.map(p => p.value).join(' ') : f.type === 'ranks' ? '' : f.value).join(' ');
const rowName = it => it.fields[0].type === 'line' && it.fields[0].value ? it.fields[0].value : it.name;
const dotOf = it => it.look === 'briefing' ? (model.tint(it.side.id) === 2 ? 'redc' : 'blue') : it.own ? '' : 'std';
const countOf = it => it.look === 'names' ? `${it.book.last.length} names` : (n => n ? `${n.toLocaleString('en')} words` : 'empty')(words(textOf(it)));

function drawTabs() {
  $('txTabs').innerHTML = TABS.map(([id, name]) => `<button data-tab="${id}" class="${id === tab ? 'on' : ''}">${name}<small>${id !== 'campaign' && !W ? '…' : items.filter(i => i.tab === id).length}</small></button>`).join('')
    + '<span class="key"><span><i></i> this campaign\'s own</span><span><i class="std"></i> the mod\'s text</span></span>';
  total();
}
function total() {
  $('txTotal').textContent = `${items.length} texts · ${items.reduce((n, it) => n + words(textOf(it)), 0).toLocaleString('en')} words · English`;
}

function drawList() {
  const t0 = performance.now();
  if (tab !== 'campaign' && !W) {
    $('txList').innerHTML = '<div class="note">The game\'s own wording has not come from the host yet: asking again every half minute.</div>';
    return;
  }
  let html = '', group = null;
  for (const it of shown()) {
    if (it.group !== group) { group = it.group; html += `<h4>${esc(group)}</h4>`; }
    html += `<div class="row${it.id === at ? ' sel' : ''}${it.problems().length ? ' bad' : ''}" data-i="${esc(it.id)}"><i class="${dotOf(it)}"></i><span>${esc(rowName(it))}</span><small>${esc(countOf(it))}</small></div>`;
  }
  $('txList').innerHTML = html || '<div class="note">Nothing here matches.</div>';
  S.textsListMs = performance.now() - t0;
}

// The selected row after a key: its dot, name and count, nothing else of the list.
function drawRow() {
  const it = item(), row = it && $('txList').querySelector(`.row[data-i="${CSS.escape(it.id)}"]`);
  if (!row) return;
  row.querySelector('i').className = dotOf(it);
  row.querySelector('span').textContent = rowName(it);
  row.querySelector('small').textContent = countOf(it);
  row.classList.toggle('bad', it.problems().length > 0);
}

function fieldHtml(it) {
  const only = it.fields.length === 1, k0 = esc(it.id);
  const need = f => f.need ? ' <em class="need">needed</em>' : '';
  return it.fields.map((f, k) => {
    if (f.type === 'pairs')
      return `<div class="sub">${esc(f.label)}</div>` + f.pairs.map((p, j) => `<div class="pair"><label>${esc(p.label)}</label><input type="text" data-key="${k0}:${k}:${j}" data-f="${k}" data-p="${j}" value="${esc(p.value)}" placeholder="${esc(p.ph || '')}"></div>`).join('');
    if (f.type === 'ranks')
      return `<div class="sub">${esc(f.label)}</div>` + f.ranks.map(r => `<div class="pair rank"><label>${esc(r.label)}</label>`
        + `<input type="text" data-key="${k0}:${k}:${r.key}" data-f="${k}" data-r="${esc(r.key)}" value="${esc(r.value)}" placeholder="${esc(r.ph)}">`
        + `<input type="text" data-key="${k0}:${k}:${r.key}Short" data-f="${k}" data-r="${esc(r.key)}" data-s="1" value="${esc(r.short)}" placeholder="${esc(r.phShort)}"></div>`).join('');
    const control = f.type === 'area' ? `<textarea data-key="${k0}:${k}" data-f="${k}" rows="${f.rows || 4}" spellcheck="true" placeholder="${esc(f.ph || '')}">\n${esc(f.value)}</textarea>`
      : f.type === 'select' ? `<select data-key="${k0}:${k}" data-f="${k}">${f.opts.map(([v, l]) => `<option value="${esc(v)}"${v === f.value ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select>`
      : `<input data-key="${k0}:${k}" data-f="${k}" type="${f.type === 'number' ? 'number' : 'text'}"${f.type === 'number' ? ' min="0" step="1"' : ''} value="${esc(f.value)}" placeholder="${esc(f.ph || '')}">`;
    return `<div class="f${f.grow ? ' grow' : ''}${only ? ' only' : ''}"><label>${esc(f.label)}${need(f)}</label>${control}</div>`;
  }).join('');
}

// The middle and the right for the selected text. force: what the campaign holds now goes into every field, even the one being typed in
// (undo, redo, another text); otherwise a field the person is typing in keeps what they typed (morph.js).
function drawItem(force) {
  const list = shown();
  if (!byId.has(at) || byId.get(at).tab !== tab) at = (list[0] || inTab()[0] || {}).id || null;
  const it = item(), mid = $('txMid');
  mid.classList.toggle('none', !it);
  if (!it) {
    $('txTitle').textContent = tab !== 'campaign' && !W ? 'Waiting for the game\'s wording' : 'Nothing to show';
    $('txWhere').textContent = '';
    $('txFields').innerHTML = '';
    $('txProblem').textContent = '';
    $('txPaper').className = 'dark';
    $('txPaper').innerHTML = '';
    return;
  }
  $('txTitle').textContent = rowName(it);
  $('txWhere').textContent = it.where;
  const box = $('txFields');
  if (force) for (const el of box.querySelectorAll('input,textarea,select')) el._committed = true;
  morph(box, fieldHtml(it));
  for (const el of box.querySelectorAll('input,textarea,select')) el._committed = false;
  $('txChips').innerHTML = it.chips.map(c => `<span class="chip" data-put="${esc(c)}" title="The game fills this in: put it in at the caret">${esc(c)}</span>`).join('');
  for (const row of $('txList').querySelectorAll('.row')) row.classList.toggle('sel', row.dataset.i === at);
  const sel = $('txList').querySelector('.row.sel');
  if (sel) sel.scrollIntoView({ block: 'nearest' });
  drawBar();
}

function drawBar() {
  const it = item();
  if (!it) return;
  const main = it.fields.find(f => f.grow) || it.fields.find(f => f.type === 'area') || it.fields[0];
  const text = String(main.value || ''), paras = paragraphs(text);
  $('txCount').textContent = it.look === 'names' ? `${it.book.first.length} first names · ${it.book.last.length} family names`
    : `${words(text).toLocaleString('en')} words` + (it.fields.length === 1 && it.look !== 'intel' ? ` · ${paras.length} paragraph${paras.length === 1 ? '' : 's'} · a blank line starts a new paragraph` : '');
  const state = $('txState');
  state.textContent = it.removable && it.tab !== 'campaign' ? 'this campaign\'s own' : it.tab === 'campaign' ? (it.own ? '' : 'nothing written') : it.own ? 'this campaign\'s own' : 'the mod\'s text';
  state.className = it.own ? 'own' : '';
  const r = $('txRemove');
  r.style.display = it.fixed ? 'none' : '';
  r.textContent = it.removable ? 'REMOVE' : 'USE THE MOD\'S TEXT';
  r.title = it.removable ? (it.tab === 'campaign' ? 'Take this text out of the campaign: the game uses its own' : 'Take this entry out of the campaign') : 'Drop this campaign\'s wording and use the mod\'s again';
  r.disabled = !it.removable && !it.own;
  const list = shown(), i = list.indexOf(it);
  $('txPrev').disabled = i <= 0;
  $('txNext').disabled = i < 0 || i >= list.length - 1;
  $('txProblem').innerHTML = it.problems().map(p => `<div>${esc(p)}</div>`).join('');
  preview(it);
}

// ---- As the player reads it ----
// The values the game would fill a report's names with, read off the host's sample: the sentence matched against the mod's own.
function sampleValues(template, sample) {
  const parts = String(template || '').split(NAME_IN_BRACES), names = [];
  let re = '^';
  // (Two names side by side, "{place}{course}": the first runs to the next comma, which is how the game's own pieces join.)
  parts.forEach((p, i) => {
    if (i % 2) { names.push(p); re += parts[i + 1] === '' && i + 2 < parts.length ? '([^,;:]*)' : '([\\s\\S]*?)'; }
    else re += p.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  });
  const m = String(sample || '').match(new RegExp(re + '$'));
  const out = {};
  if (m) names.forEach((n, i) => { if (!(n in out)) out[n] = m[i + 1]; });
  return out;
}
// The host's sample is the same for every campaign, its places in the Pacific: the places are swapped for this campaign's (the enemy's
// first port where the report is of the enemy at home or at sea, the player's where it warns of an attack on ours), the numbers kept.
const PLACE_NAMES = ['place', 'port', 'base', 'where'];
const AGAINST_OURS = /^(intel\.)?(intentLanding|intentAssault|landingWarning|landingImminent|outside|ashore)/;
const placeTail = v => String(v).match(/^(.*\b(?:of|off) )?(.+)$/) || [v, '', String(v)];
function placesHere(key, values) {
  const C = model.C, sides = C.sides || [], me = sides.find(s => !s.aiOnly && !s.comingSoon) || sides[0] || {}, them = sides.find(s => s !== me) || {};
  const portOf = (side, air) => {
    const bases = (C.bases || []).filter(b => b.side === side.id);
    return (bases.find(b => air ? b.kind === 'AirBase' : b.kind !== 'AirBase') || bases[0] || {}).name;
  };
  const ours = AGAINST_OURS.test(key) ? portOf(me) : portOf(them, /fieldAircraft$/.test(key));
  if (!ours) return values;
  const tails = new Set(((W && W.intel) || []).flatMap(e => (e.names || []).map((n, i) => PLACE_NAMES.includes(n) && Array.isArray(e.values) ? placeTail(e.values[i])[2] : null)).filter(Boolean));
  const out = {};
  for (const [n, v] of Object.entries(values)) {
    if (PLACE_NAMES.includes(n)) { const m = placeTail(v); out[n] = (m[1] || '') + ours; }
    else { let s = String(v); for (const t of tails) s = s.split(t).join(ours); out[n] = s; }
  }
  return out;
}
const fill = (text, values) => esc(text).replace(NAME_IN_BRACES, (all, n) => n in values ? esc(values[n]) : `<span class="name">{${esc(n)}}</span>`);

function caretParagraph() {
  const ta = document.activeElement;
  if (!ta || ta.tagName !== 'TEXTAREA' || !$('txFields').contains(ta)) return -1;
  return Math.max(0, paragraphs(ta.value.slice(0, ta.selectionStart) + 'x').length - 1);
}

function preview(it) {
  const C = model.C, here = caretParagraph();
  const ps = (list, mark, values) => list.length ? list.map((p, i) => `<p class="${mark && i === here ? 'here' : ''}">${(values ? fill(p, values) : esc(p)).replace(/\n/g, '<br>')}</p>`).join('') : '<p class="none">Nothing written.</p>';
  const date = esc(String(C.start || '').slice(0, 10));
  const enemy = (C.sides || [])[1] || {};
  let cls = '', html = '';
  if (it.look === 'briefing') {
    html = `<div class="head">SITUATION REPORT</div><div class="from">${esc(it.side.hq || it.side.name)} · ${date}</div>`;
    for (const [part, name] of PARTS) {
      const x = byId.get(`story:${it.side.id}:${part}`);
      html += `<h5>${esc(name.toUpperCase())}</h5>` + ps(paragraphs(x ? x.fields[0].value : ''), part === it.part);
    }
  } else if (it.look === 'message') {
    cls = 'dark';
    const values = { enemy: enemy.name || 'the enemy', winner: enemy.name || 'the enemy', besides: '' };
    html = `<div class="msg"><div class="t">${esc(it.name)}</div><div class="b">${ps(paragraphs(it.fields[0].value), true, values)}</div></div>`;
  } else if (it.look === 'order') {
    html = `<div class="head">${esc((it.fields[0].value || it.name).toUpperCase())}</div><div class="from">ADMIRALTY ORDER · ${date}</div>${ps(paragraphs(it.fields[1].value), true)}`;
  } else if (it.look === 'citation') {
    cls = 'cite';
    const v = Object.fromEntries(it.fields.map(f => [f.label, f.value]));
    // (An award's own text reads in the US Navy's citation, as the design page has it; a navy's wording with the first award in its own name.)
    const navy = it.navy || (it.allied !== undefined ? it.award.navy || 'generic' : modCite('usn') ? 'usn' : (modCites()[0] || {}).id);
    const cite = it.navy ? { issuer: v['Issued by'] || citeOf(navy).issuer, issuance: v['Opening words'] || citeOf(navy).issuance, signatory: v['Signed by'] || citeOf(navy).signatory } : citeOf(navy);
    const first = modAwards()[0] || {}, a = it.navy ? first : it.award;
    // (The name as AwardBook.NameIn finds it; a campaign's own allied award by its own name, which no navy names.)
    const medal = it.allied !== undefined ? v.Name : nameIn(navy, a);
    // (The body as Awards.Give words it: the award's opening words, his command or the task forces of a unit award, the date and the deed
    // the game takes from the battle. The command and the deed here are only an example.)
    const start = new Date(String(C.start || '').slice(0, 10) + 'T00:00:00Z'), me = (C.sides || []).find(s => !s.aiOnly && !s.comingSoon) || (C.sides || [])[0] || {};
    const day = isNaN(start) ? '' : `${start.getUTCDate()} ${start.toLocaleString('en-GB', { month: 'long', timeZone: 'UTC' })} ${start.getUTCFullYear()}`;
    const force = ((C.forces || []).find(f => f.side === me.id && !/ground|air/i.test(String(f.type || ''))) || {}).name || 'Task Force 1';
    const deed = a.kind === 'unit' ? `${openingOf(a)}, ${force}, ${day}: an enemy surface group turned back` : `${openingOf(a)} as commander of ${force}, ${day}: an enemy surface group turned back`;
    const stripes = (a.stripes && a.stripes.length ? a.stripes : ['#555']), widths = a.widths || [];
    const book = navyBook(modNavy(navy) ? navy : 'usn'), who = book.first.length && book.last.length
      ? `${book.ranks.rear_admiral || 'Rear Admiral'} ${book.familyFirst ? book.last[0] + ' ' + book.first[0] : book.first[book.first.length - 1] + ' ' + book.last[book.last.length > 11 ? 11 : 0]}` : 'Rear Admiral';
    html = `<div class="issuer">${esc(cite.issuer)}</div><div>${esc(cite.issuance)}</div><div class="medal">${esc(medal)}</div>
      <div class="ribbon">${stripes.map((s, i) => `<span style="flex:${Number(widths[i]) > 0 ? Number(widths[i]) : 1};background:${colour(s)}"></span>`).join('')}</div><div>to</div><div><b>${esc(who)}</b></div>
      <p style="margin-top:12px">${esc(deed)}.</p><div class="sign">${esc(cite.signatory)}</div>`;
  } else if (it.look === 'trait') {
    cls = 'dark';
    const v = it.fields;
    html = `<div class="tipbox"><b>${esc(v[0].value)}</b><small>${esc(v[1].value)}</small></div>`
      + (v[2] ? `<h4 class="inline">In an enemy admiral's dossier</h4><div class="tipbox"><small>${esc(v[2].value)}</small></div>` : '');
  } else if (it.look === 'names') {
    cls = 'dark';
    const b = it.book, ranks = NEEDED_RANKS().map(k => b.ranks[k]).filter(Boolean);
    html = '<h4 class="inline">Commanders it could give</h4>' + (b.first.length && b.last.length && ranks.length
      ? Array.from({ length: 9 }, (_, i) => { const f = b.first[(i * 5 + 3) % b.first.length], l = b.last[(i * 7) % b.last.length];
          return `<div class="tipbox"><b>${esc(ranks[(i * 2) % ranks.length])} ${esc(b.familyFirst ? l + ' ' + f : f + ' ' + l)}</b></div>`; }).join('')
      : '<div class="tipbox"><small>It needs ranks, first names and family names before it can give anyone.</small></div>');
  } else if (it.look === 'intel') {
    cls = 'dark';
    const e = it.intel, text = it.fields[0].value;
    // (The host gives each name's value in the sample; an older host only the sample, which is matched against the mod's sentence.)
    const values = Array.isArray(e.values) && e.values.length === (e.names || []).length ? Object.fromEntries(e.names.map((n, i) => [n, String(e.values[i])])) : sampleValues(e.text, e.sample);
    // (The sample begins with the report's own heading, "Intelligence report B2 (signals intercept): ", which the game puts before any wording.)
    const modFilled = String(e.text || '').replace(NAME_IN_BRACES, (all, n) => n in values ? values[n] : all), sample = String(e.sample || '');
    const heading = sample.endsWith(modFilled) ? sample.slice(0, sample.length - modFilled.length) : '';
    const body = esc(heading) + fill(text, placesHere(e.key, values));
    html = `<div class="msg"><div class="t">Intelligence report</div><div class="b">${body}</div></div><div class="tipbox"><small>For example: the places are this campaign's, the rest the game's own sample. The names in braces are filled in by the game. A report keeps them all, in any order.</small></div>`;
  } else {
    const values = it.names ? { enemy: enemy.name || 'the enemy', winner: enemy.name || 'the enemy', besides: '' } : null;
    const own = paragraphs(it.fields[0].value);
    html = (it.paperTitle != null ? `<div class="head" style="white-space:pre-wrap">${esc(it.paperTitle.toUpperCase())}</div>`
      : `<div class="head">${esc(it.id === 'description' ? String(C.name || '').replace(/^DCM /, '') : it.name.toUpperCase())}</div>`)
      + (!own.length && it.gameDefault ? `<p class="none">${esc(it.gameDefault)} (the game's own, while nothing is written)</p>` : ps(own, true, values));
  }
  const paper = $('txPaper');
  paper.className = cls;
  paper.innerHTML = html;
  const mark = paper.querySelector('p.here');
  if (mark) mark.scrollIntoView({ block: 'nearest' });
}

// ---- Drawing it all ----
function refresh(force) {
  build();
  drawTabs();
  drawList();
  drawItem(force);
  drawAdd();
}

function drawAdd() {
  const b = $('txAddButton');
  $('txMenu').classList.remove('open');
  b.textContent = { campaign: '+ ADD A TEXT', medals: '+ ADD AN ALLIED AWARD OR A NAVY\'S WORDING', commanders: '+ ADD A NAVY', intel: 'THE GAME DECIDES WHAT IS REPORTED' }[tab];
  b.disabled = tab === 'intel' || !W;
  b.title = tab === 'intel' ? 'Reports are reworded only: when one comes is the game\'s' : !W ? 'Waiting for the game\'s own list' : '';
}

function select(id, focus) {
  endStep();
  at = id;
  drawItem(true);
  if (focus) { const first = $('txFields').querySelector('input,textarea,select'); if (first) { first.focus(); if (first.select) first.select(); } }
}

function openTab(id) {
  tab = id;
  at = null;
  query = '';
  $('txSearch').value = '';
  drawTabs();
  drawList();
  drawItem(true);
  drawAdd();
}

function move(by) {
  const list = shown(), i = list.indexOf(item()), next = list[Math.max(0, Math.min(list.length - 1, i + by))];
  if (next && next.id !== at) select(next.id);
}

// ---- Adding and removing ----
function menu() {
  const m = $('txMenu'), C = model.C;
  if (tab === 'campaign') {
    const have = new Set([...Object.keys(C.texts || {}), ...added.texts]), groups = new Map();
    for (const k of (W.textKeys || []).filter(k => !have.has(k.key))) { if (!groups.has(k.group)) groups.set(k.group, []); groups.get(k.group).push(k.key); }
    m.innerHTML = groups.size ? [...groups].map(([g, keys]) => `<h4>${esc(g)}</h4>` + keys.map(k => `<div class="row" data-new="text:${esc(k)}"><i class="std"></i><span>${esc(human(k))}</span><small>the mod's text</small></div>`).join('')).join('')
      : '<div class="note">This campaign has written its own of every text the game reads.</div>';
  } else if (tab === 'medals') {
    const have = new Set([...modCites().map(n => n.id), ...Object.keys(wording().awardNavies || {}), ...added.cites]);
    const open = navyIds().filter(id => !have.has(id));
    m.innerHTML = '<h4>Add</h4><div class="row" data-new="allied"><span>An allied award, for a nation</span></div>'
      + `<h4>A navy's own citation wording</h4>` + (open.length ? open.map(id => `<div class="row" data-new="cite:${esc(id)}"><span>${esc(navyName(id))}</span></div>`).join('')
        : '<div class="note">Every navy has its citation wording.</div>');
  } else
    m.innerHTML = '<h4>Add</h4><div class="row" data-new="navy"><span>A navy, with its nations, ranks and names</span></div>';
  m.classList.toggle('open');
}

function addNew(what) {
  const C = model.C;
  $('txMenu').classList.remove('open');
  let id = null;
  if (what.startsWith('text:')) {
    const k = what.slice(5);
    added.texts.add(k);
    id = 'text:' + k;
  } else if (what === 'allied') {
    const taken = new Set([...modAwards().map(a => a.id), ...(wording().alliedAwards || []).map(a => a.id)]);
    let n = 1;
    while (taken.has('allied_own_' + n)) n++;
    const side = (C.sides || [])[0] || {}, nation = (side.nations || [])[1] || (side.nations || [])[0] || '';
    const award = { id: 'allied_own_' + n, name: 'New allied award', points: 5, nation, stripes: ['#5A6A7A', '#D8D0BE', '#5A6A7A'] };
    if (!award.nation) delete award.nation;
    change('wording', 'Add an allied award', () => put(C, ['wording', 'alliedAwards'], [...(wording().alliedAwards || []), award]));
    id = 'allied:' + award.id;
  } else if (what.startsWith('cite:')) {
    const navy = what.slice(5);
    added.cites.add(navy);
    change('wording', `Add ${navyName(navy)}'s citation wording`, () => put(C, ['wording', 'awardNavies', navy, 'issuer'], navyName(navy)));
    id = 'cite:' + navy;
  } else if (what === 'navy') {
    const taken = new Set(navyIds());
    let n = 1;
    while (taken.has('own_navy_' + n)) n++;
    const ranks = { captain: 'Captain', captainShort: 'Capt.', flag1: 'Commodore', flag1Short: 'Cdre', rear_admiral: 'Rear Admiral', rear_admiralShort: 'RADM', vice_admiral: 'Vice Admiral', vice_admiralShort: 'VADM' };
    change('wording', 'Add a navy', () => put(C, ['wording', 'navies', 'own_navy_' + n], { name: 'New navy', ranks }));
    id = 'navy:own_navy_' + n;
  }
  refresh(true);
  if (id) { query = ''; $('txSearch').value = ''; drawList(); select(id, true); }
}

function removeOrReset() {
  const it = item(), C = model.C;
  if (!it || it.fixed) return;
  const list = shown(), i = list.indexOf(it);
  if (it.textKey) {
    added.texts.delete(it.textKey);
    change('texts', `Take out ${it.name}`, () => put(C, ['texts', it.textKey], undefined));
  } else if (it.allied !== undefined) {
    change('wording', `Take out ${it.name}`, () => { const l = (wording().alliedAwards || []).filter((x, k) => k !== it.allied); put(C, ['wording', 'alliedAwards'], l.length ? l : undefined); });
  } else if (it.removable && it.cite) {
    added.cites.delete(it.cite);
    change('wording', `Take out ${it.name}'s citation wording`, () => put(C, ['wording', 'awardNavies', it.cite], undefined));
  } else if (it.removable && it.navy) {
    added.cites.delete(it.navy);
    change('wording', `Take out ${it.name}`, () => put(C, ['wording', 'navies', it.navy], undefined));
  } else if (it.reset && it.own) {
    change(it.key, `Use the mod's text: ${it.name}`, it.reset);
  }
  build();
  if (!byId.has(at)) { const now = shown(); at = (now[Math.min(i, now.length - 1)] || {}).id || null; }
  refresh(true);
}

// ---- Typing ----
function typed(el) {
  const it = item();
  if (!it || el.dataset.f == null) return;
  const f = it.fields[+el.dataset.f], v = el.value;
  let set = f.set, token = `${it.id}|${el.dataset.f}`;
  if (el.dataset.p != null) { set = f.pairs[+el.dataset.p].set; token += '|' + el.dataset.p; }
  if (el.dataset.r != null) { const r = f.ranks.find(x => x.key === el.dataset.r); set = el.dataset.s ? r.setShort : r.set; token += '|' + el.dataset.r + (el.dataset.s ? 's' : ''); }
  const label = it.tab === 'campaign' ? `Write ${it.look === 'briefing' && it.fixed ? `${it.group.replace(/^Opening briefing · /, 'the opening briefing, ')}: ${it.name.toLowerCase()}` : it.name}` : `Reword ${it.name}`;
  change(it.key, label, () => set(v), el.tagName === 'SELECT' ? null : token);
}

function onChange(kind, label) {
  if (!isOpen) return;
  if (kind === 'saved' || kind === 'load') endStep();
  if (kind === 'saved') return;
  if (typing) {
    // (A key in a field: the items again from the campaign, but of the window only the row, the count line and the reading view.)
    build();
    drawRow();
    total();
    drawBar();
    return;
  }
  endStep();
  // (After an undo or a redo a navy's citation wording the file no longer holds is no longer this window's to keep listed: it was taken
  // back, not emptied while typing.)
  if (/^(Undo|Redo): /.test(label || '')) {
    const oc = wording().awardNavies || {};
    for (const id of [...added.cites]) if (!(id in oc)) added.cites.delete(id);
  }
  refresh(false);
}
model.on(({ kind, label }) => onChange(kind, label));

function undoRedo(redo) {
  endStep();
  const focus = document.activeElement, keyOf = focus && $('txFields').contains(focus) ? focus.dataset.key : null;
  if (!(redo ? model.redo() : model.undo())) return;
  S.say(`${redo ? 'Done again' : 'Undone'}: ${(redo ? model.undoLabel() : model.redoLabel())}`);
  build();
  drawTabs();
  drawList();
  drawItem(true);
  if (keyOf) { const el = $('txFields').querySelector(`[data-key="${CSS.escape(keyOf)}"]`); if (el) el.focus(); }
}

function wire() {
  const win = $('texts');
  $('txClose').onclick = () => S.setTool(null);
  $('txTabs').onclick = e => { const b = e.target.closest('[data-tab]'); if (b && b.dataset.tab !== tab) openTab(b.dataset.tab); };
  $('txList').onclick = e => { const r = e.target.closest('.row'); if (r && r.dataset.i !== at) select(r.dataset.i); };
  $('txSearch').oninput = () => { query = $('txSearch').value.trim().toLowerCase(); drawList(); };
  $('txFields').addEventListener('input', e => typed(e.target));
  $('txFields').addEventListener('focusin', e => { if (e.target.tagName === 'TEXTAREA') lastArea = e.target; });
  // (Leaving the field ends its step; the field then shows what the campaign holds, an emptied one the mod's text again.)
  $('txFields').addEventListener('focusout', () => { endStep(); setTimeout(() => { if (isOpen && !$('txFields').contains(document.activeElement)) drawItem(false); }, 0); });
  // (The caret moved: the reading view marks its paragraph.)
  const caret = () => { const it = item(); if (it && (it.look === 'briefing' || it.fields.length <= 2)) preview(it); };
  $('txFields').addEventListener('keyup', e => { if (e.key.startsWith('Arrow') || e.key === 'Home' || e.key === 'End' || e.key === 'PageUp' || e.key === 'PageDown') caret(); });
  $('txFields').addEventListener('click', caret);
  $('txChips').addEventListener('mousedown', e => e.preventDefault());      // (the field keeps its caret)
  $('txChips').onclick = e => {
    const c = e.target.closest('[data-put]'), ta = lastArea && $('txFields').contains(lastArea) ? lastArea : $('txFields').querySelector('textarea');
    if (!c || !ta) return;
    ta.focus();
    ta.setRangeText(c.dataset.put, ta.selectionStart, ta.selectionEnd, 'end');
    typed(ta);
  };
  $('txPrev').onclick = () => move(-1);
  $('txNext').onclick = () => move(1);
  $('txRemove').onclick = removeOrReset;
  $('txAddButton').onclick = () => { if (W && tab !== 'intel') menu(); };
  $('txMenu').onclick = e => { const r = e.target.closest('[data-new]'); if (r) addNew(r.dataset.new); };
  win.addEventListener('keydown', e => {
    const k = e.key.toLowerCase();
    if (e.key === 'Escape') {
      e.stopPropagation();
      if ($('txMenu').classList.contains('open')) $('txMenu').classList.remove('open'); else S.setTool(null);
    } else if (e.altKey && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
      e.preventDefault(); e.stopPropagation();
      move(e.key === 'ArrowDown' ? 1 : -1);
    } else if (e.ctrlKey && (k === 'z' || k === 'y')) {
      // (The page's undo, in a field too: the browser's own would keep a history apart from the campaign's.)
      e.preventDefault(); e.stopPropagation();
      undoRedo(k === 'y' || e.shiftKey);
    }
  });
}

// ---- Open and close (app.js: the rail's "Briefings and texts" tool) ----
let wired = false;
export const textsWindow = {
  get isOpen() { return isOpen; },
  // id: the text to show (Setup's "Edit in Texts": the description).
  open(id) {
    if (!wired) { wire(); wired = true; }
    if (!W) { askWording(); if (!retry) retry = setInterval(askWording, 30000); }
    // ((P2c) Setup's "Edit its story in Texts": the cable tap's, on the campaign's tab too.)
    if (id) { const t = id.startsWith('story:') || id === 'description' || id === 'cableTap' || id.startsWith('text:') ? 'campaign' : null; if (t) tab = t; at = id; }
    if (isOpen) { if (id) { build(); openTabKeep(); } return; }
    isOpen = true;
    $('texts').classList.add('open');
    $('textsDim').classList.add('open');
    refresh(true);
  },
  close() {
    if (!isOpen) return;
    endStep();
    isOpen = false;
    clearInterval(retry);
    retry = 0;
    $('texts').classList.remove('open');
    $('textsDim').classList.remove('open');
    if ($('texts').contains(document.activeElement)) document.activeElement.blur();
  },
  // (For the tests and the bridge: what the window holds.)
  items: () => items,
  select: id => { const it = byId.get(id); if (it) { if (it.tab !== tab) openTab(it.tab); select(id); } },
  tab: id => openTab(id),
  wording: () => W,
};
function openTabKeep() { drawTabs(); drawList(); drawItem(true); drawAdd(); }
