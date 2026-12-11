// The campaign's own window: setup. Only what the game reads (CampaignDefinition and where each
// key is used): the name, start, difficulty stars, weather, map names, the description (written in the Texts window, which its line's
// button opens), fog of war, enemy airlifts, where the globe opens ("view": the game centres its globe there, at its own opening zoom,
// and frames the whole theatre when there is none); the theatre's edges, typed or drawn on the globe; each side's name, who plays it,
// starting points, headquarters, where its orders come from, newspaper, nations and countries on land. Every change is one undo step;
// what the game would refuse is refused in its place, in words a player understands. Keys the window doesn't show pass untouched.

import { model, clone } from '../model.js';
import { api } from '../api.js';
import { land, cellAt, isLand, seaNear, sectorAt } from '../maps.js';
import { Globe } from '../globe.js';
import * as R from '../rules.js';
import { S } from '../state.js';
import { ask } from '../dialog.js';
import { choices, vocab } from '../vocab.js';
import { startDrawing, stopDrawing, sizeText, edgesText } from '../theatre.js';
import { esc, field, text, number, pick, tick, nationLabel, nationAliases, byName } from './kit.js';

const words = t => (String(t || '').trim().match(/\S+/g) || []).length;
// ((Campaign editor 1.1, P1) The mod's theatre name files as the host found them (mod/map_names, MapNamesDefinition.FileFor's folders):
// "black_sea" shown as Black Sea; one the campaign names that isn't there is still shown as it is.)
const mapNamesList = () => (model.mapNames.files || []).map(id => [id, id.split(/[_-]/).map(w => w.charAt(0).toUpperCase() + w.slice(1)).join(' ')]);
// (WeatherTheatre.Of: a theatre centred between 100 W and 60 E has the Atlantic's weather, any other the Pacific's.)
const weatherOfBounds = b => { const m = (b.lonMin + b.lonMax) / 2; return m > -100 && m < 60 ? 'Atlantic' : 'Pacific'; };
// ((P2a) The weather theatres are the loader's (WeatherTheatre.Ids, from the host: vocab.js); the page keeps their words.)
const WEATHER_WORDS = { atlantic: 'Atlantic', pacific: 'Pacific' };
const SHOWN = 40;
const chipX = (act, arg, what) => `<i class="x" data-act="${act}" data-arg="${esc(arg)}" title="${esc(what)}">×</i>`;

// ---- The countries the land map knows, asked of the host once ----
export const countries = { list: null, error: '', asking: null };
export function askCountries() {
  if (countries.list || countries.asking) return countries.asking;
  countries.asking = api.countries()
    .then(list => { countries.list = list.slice().sort((a, b) => a.localeCompare(b)); countries.error = ''; })
    .catch(error => { countries.error = error.message; })
    .finally(() => { countries.asking = null; S.openPanel(); if (S.newForm) S.newRedraw(); focusSearch(); });
  return countries.asking;
}

// A picker's search box takes the focus as the picker opens (`root`: the window it opens in), or as its list
// comes in later (the countries, asked of the host): the next search box drawn there takes it, once.
let searchIn = null;
export function focusSearch(root) {
  if (root !== undefined) searchIn = root;
  const box = searchIn && searchIn.querySelector('[data-setupsearch]');
  if (!box) return;
  searchIn = null;
  if (document.activeElement !== box) box.focus();
}

// A search box and the rows it finds: the nations or countries to add. items: [value, words, note?, more words it is found by?]; act: the
// rows' data-act.
export function chooser(act, side, items, q, none) {
  const low = String(q || '').trim().toLowerCase(), found = items.filter(i => !low || i[1].toLowerCase().includes(low) || (i[3] || '').toLowerCase().includes(low));
  return `<div class="picker" style="margin-top:6px"><input class="search" type="text" placeholder="Search" data-setupsearch value="${esc(q || '')}">`
    + (found.slice(0, SHOWN).map(i => `<div class="row" data-act="${act}" data-arg="${esc(side + '|' + i[0])}"><span class="name">${esc(i[1])}</span>${i[2] ? `<small>${esc(i[2])}</small>` : ''}</div>`).join('')
      || `<div class="note">${esc(none || 'Nothing found.')}</div>`)
    + (found.length > SHOWN ? `<div class="note">${found.length - SHOWN} more: search to find them.</div>` : '') + '</div>';
}

// The sides' countries on land ("landNations": a country is one side's, or neutral: left out or "neutral").
const countriesOf = id => Object.entries(model.C.landNations || {}).filter(([, s]) => s === id).map(([c]) => c).sort((a, b) => a.localeCompare(b));

export const setup = {
  title: 'Campaign setup',
  html() {
    const C = model.C, b = C.bounds, v = C.view, drawing = S.theatreDraw && S.theatreDraw.for === 'setup';
    const listed = mapNamesList(), maps = listed.some(m => m[0] === C.mapNames) || !C.mapNames ? listed : listed.concat([[C.mapNames, C.mapNames]]);
    const stars = C.stars ? String(C.stars) : '';
    return `
      <h4>The campaign</h4>
      ${field('Name', text('name', C.name || ''))}
      ${seedBlock()}
      ${field('Starts (UTC)', `<input type="datetime-local" data-key="start" value="${esc(String(C.start || '').slice(0, 16))}">`)}
      ${field('Difficulty stars', pick('stars', [['', 'Not rated'], '1', '2', '3', '4', '5'].concat(stars && !['1', '2', '3', '4', '5'].includes(stars) ? [stars] : []), stars))}
      ${field('Weather', pick('weather', [['', `By its place: ${weatherOfBounds(b)}`]].concat(choices('weather', WEATHER_WORDS)), C.weather || ''))}
      ${field('Map names', pick('mapNames', [['', 'Only its own']].concat(maps), C.mapNames || ''))}
      ${model.mapNames.own ? '<div class="note">This campaign has map names of its own: the game draws those, whatever is chosen here.</div>' : ''}
      ${field('Description', `<div class="descLine"><span class="value" title="${esc(words(C.description))} words">${esc(C.description || 'Nothing written')}</span><button class="btn" data-act="editDescription" title="Write it in the Texts window">EDIT IN TEXTS</button></div>`)}
      <div class="two" style="margin-top:6px">${tick('fogOfWar', 'Fog of war', !!C.fogOfWar)}${tick('enemyAirlifts', 'Enemy airlifts', !!C.enemyAirlifts)}</div>
      ${field('Opens at', `<span class="value">${v ? `${esc(v.lat)}°, ${esc(v.lon)}°` : 'The whole theatre in view'}</span>`)}
      <div class="tiles" style="grid-template-columns:1fr 1fr"><div class="tile" data-act="useView" title="The globe opens centred where the middle of the page is now, at the game's own opening zoom">Use what I see now</div>`
        + `<div class="tile${v ? '' : ' off'}" data-act="frameTheatre" title="${v ? 'The globe opens with the whole theatre in view' : 'It does already'}">Whole theatre</div></div>
      <h4>The theatre</h4>
      <div class="two">${field('North', number('b.latMax', b.latMax))}${field('South', number('b.latMin', b.latMin))}${field('West', number('b.lonMin', b.lonMin))}${field('East', number('b.lonMax', b.lonMax))}</div>
      <div class="note">${esc(edgesText(b))} · ${esc(sizeText(b))}</div>
      <button class="btn${drawing ? ' main' : ''}" data-act="drawTheatre">${drawing ? 'DONE DRAWING' : 'DRAW THE THEATRE ON THE GLOBE'}</button>
      <div class="note">${drawing ? 'Drag a new rectangle with the left button, or drag one edge; whole half degrees, at least 3 each way. The right button turns the globe.' : ''}
        The land map and the sea sectors are made again on saving. The land war's hex grid keeps its centre.</div>
      ${C.sides.map((s, i) => sideCard(s, i)).join('')}
      <div class="note">The land map is made again on saving, with the countries as they are here.</div>
      ${aiBlock()}
      ${tapBlock()}
      ${labelsBlock()}
      <h4>Ranks, yards and prices</h4>
      <div class="note">Ranks by renown, what each side can buy and what it costs, its yards, air wings, the war will: one table each, in the Tables window.</div>
      <button class="btn" data-act="openTables">OPEN THE TABLES</button>`;
  },

  click(t, d) {
    const C = model.C;
    if (d.act === 'editDescription') {
      S.textsAt = 'description';
      S.setTool('texts');
      return true;
    }
    // ((Campaign editor 1.1, P2b) The Tables window, which the button long promised.)
    if (d.act === 'openTables') {
      S.setTool('tables');
      return true;
    }
    if (placesClick(d)) return true;
    if ('tick' in d && (d.tick === 'fogOfWar' || d.tick === 'enemyAirlifts')) {
      const on = !C[d.tick];
      model.set(C, d.tick, on, `${d.tick === 'fogOfWar' ? 'Fog of war' : 'Enemy airlifts'} ${on ? 'on' : 'off'}`);
      return true;
    }
    switch (d.act) {
      case 'useView': {
        const v = Globe.view, lat = Math.round(v.lat * 10) / 10, lon = Math.round(model.cont(v.lon) * 10) / 10;
        // (Only the centre: the game opens its globe at its own zoom whatever "pixelsPerDegree" says; one the file has stays.)
        if (C.view) model.edit(C.view, 'Opens where the page looks now', o => { o.lat = lat; o.lon = lon; });
        else model.set(C, 'view', { lat, lon }, 'Opens where the page looks now');
        S.say(`The campaign opens centred at ${lat}°, ${lon}°.`);
        return true;
      }
      case 'frameTheatre':
        if (C.view) model.set(C, 'view', undefined, 'Opens with the whole theatre in view');
        return true;
      case 'drawTheatre':
        if (S.theatreDraw && S.theatreDraw.for === 'setup') { stopDrawing(); S.say(''); }
        else startDrawing('setup', C.bounds, box => setBounds(box, true));
        S.openPanel();
        return true;
      case 'addNation': case 'addCountry': {
        const what = d.act === 'addNation' ? 'nation' : 'country', i = +d.arg;
        S.setupAdd = S.setupAdd && S.setupAdd.side === i && S.setupAdd.what === what ? null : { side: i, what };
        S.setupQuery = '';
        if (what === 'country') askCountries();
        S.openPanel();
        focusSearch(S.setupAdd ? document.getElementById('panelBody') : null);
        return true;
      }
      case 'pickNation': return addNation(...split(d.arg)), true;
      case 'unNation': return dropNation(...split(d.arg)), true;
      case 'pickCountry': return addCountry(...split(d.arg)), true;
      case 'unCountry': takeCountry(split(d.arg)[1]); return true;
    }
    return false;
  },

  change(t) {
    const C = model.C, key = t.dataset.key, v = t.value, refuse = no => (S.say(no, true), true);
    if (!key) return false;
    if (key.startsWith('b.')) {
      const edge = key.slice(2), n = +v;
      if (String(v).trim() === '' || !isFinite(n)) return refuse('Each edge is a number of degrees.');
      const box = { ...C.bounds, [edge]: n };
      // (A typed longitude is put on the same run as the other edge, by whole turns, when that lands it near the edge it replaces: the
      // note under the fields says a Pacific east edge as "150°W", and the file writes it 210. Only that edge turns; setBounds turns the
      // whole box. A typed edge that lands far away is a slip, not a theatre most of the way round the world.)
      if (edge === 'lonMax' || edge === 'lonMin') {
        const east = edge === 'lonMax', step = east ? 360 : -360;
        let turned = n;
        while (east ? turned <= box.lonMin : turned >= box.lonMax) turned += step;
        if (turned !== n && Math.abs(turned - C.bounds[edge]) <= 180) box[edge] = turned;
        if (box.lonMax <= box.lonMin) return refuse('The east edge lies east of the west edge: past 180 it is written as 180 and more (150°W is 210).');
      }
      const no = setBounds(box, false);
      return no ? refuse(no) : true;
    }
    if (key.startsWith('side.')) {
      const [, i, field2] = key.split('.'), s = C.sides[+i];
      return s ? sideChange(s, field2, v, refuse) : false;
    }
    if (key === 'seed' || key.startsWith('ai.') || key.startsWith('tap.')) return placesChange(key, v, refuse);
    switch (key) {
      case 'name': {
        const no = R.campaignNameRefused(v);
        if (no) return refuse(no);
        model.set(C, 'name', v.trim(), `Name the campaign ${v.trim()}`);
        return true;
      }
      case 'start': {
        const s = R.startOf(v);
        if (s.refused) return refuse(s.refused);
        // ((Campaign editor 1.1, P2b) The hull names file is of the campaign's year (ValidateHullNames: its "year", when it gives one, is the
        // start's): now that the page saves the file with the campaign, a start in another year takes the list's year with it, one step.)
        const label = `Starts ${s.iso.slice(0, 16).replace('T', ' ')}`, hulls = model.hullNames, year = new Date(s.iso).getUTCFullYear();
        if (hulls && hulls.year && hulls.year !== year) {
          model.batch(label, () => {
            model.set(C, 'start', s.iso, label);
            model.setHullNames(Object.assign(clone(hulls), { year }), `The names for new ships: ${year}`);
          });
          S.say(`The names new ships take now go with ${year}, the war's new year.`);
        } else model.set(C, 'start', s.iso, label);
        return true;
      }
      case 'stars': model.set(C, 'stars', v ? +v : undefined, v ? `${v} stars` : 'Not rated'); return true;
      case 'weather': model.set(C, 'weather', v || undefined, v ? `${WEATHER_WORDS[v] || v} weather` : 'Weather by its place'); return true;
      case 'mapNames': model.set(C, 'mapNames', v || undefined, v ? `Map names: ${v}` : 'Only its own map names'); return true;
    }
    return false;
  },

  input(t) {
    // ((P2c) The front latitude as it is typed: its line on the globe follows.)
    if (t.dataset.key === 'ai.frontLat') { frontLineAt(t.value); return true; }
    if (!('setupsearch' in t.dataset)) return false;
    S.setupQuery = t.value;
    S.openPanel();
    return true;
  },

  // ((P2c) The front latitude is drawn on the globe only while its field has the focus.)
  focus(t, on) {
    if (t.dataset.key !== 'ai.frontLat') return;
    if (on) frontLineAt(t.value === '' ? frontLat() : t.value); else S.frontLine = null;
    S.redraw();
  },
};

// ======== (Campaign editor 1.1, P2c) Seed, coming soon, the enemy AI, the cable tap, map labels ========
// (tools/GlobeEditor/places.html, P2c.) Each key as CampaignDefinition loads it, the loader's default shown where it
// is left out; a key the campaign lacks is written only when one is set, and every change is one undo step (model.set keeps the key's place).
const has = (o, k) => o != null && typeof o === 'object' && Object.prototype.hasOwnProperty.call(o, k);
const num = (v, d) => typeof v === 'number' && isFinite(v) ? v : d;
const ai = () => (model.C.ai && typeof model.C.ai === 'object' ? model.C.ai : {});
// (AiDefinition.frontLat: 25, the host's "frontLatDefault", when "ai" gives none.)
const frontLat = () => num(ai().frontLat, vocab.frontLatDefault);
function frontLineAt(v) {
  const n = Number(v);
  S.frontLine = String(v).trim() !== '' && isFinite(n) ? n : null;
  S.redraw();
}
// (The tap's place to two decimals, as moveTap stores it.)
const degrees = (v, pos, neg) => `${Math.abs(v).toFixed(2)}° ${v < 0 ? neg : pos}`;
const placeText = (lat, lon) => { const e = ((model.cont(lon) + 540) % 360) - 180; return `${degrees(lat, 'N', 'S')}, ${degrees(e, 'E', 'W')}`; };
const SEED_KEEP = 'KEEP TODAY\'S DRAWS';
// (How the game words a tap with no name: the order's title and the planned operation take "name" as it is, AdmiraltyCableTap.cs:80 and :111,
// AdmiraltyPlans.cs:244; its messages say "the enemy cable", AdmiraltyCableTap.TapName. With no sea, the order's card says "At sea",
// AdmiraltyRescues.cs:44.)
export const tapTitle = name => `Tap the ${name == null ? '' : name} cable`;
// ((P2c review) A tap on land: the loader takes it (it asks only the bounds), and a boat lays it from anywhere at sea within the order's ring
// (Admiralty.CableRingNm, the host's "cableRingNm": TapReach, TapGroupThere). Its warning, or '' at sea.
export function tapLandWords(t) {
  if (!t || typeof t.lat !== 'number' || typeof t.lon !== 'number' || !isLand(t.lat, model.cont(t.lon))) return '';
  const ring = vocab.cableRingNm, p = seaNear(t.lat, model.cont(t.lon), () => true);
  return p && R.nmBetween(t.lat, model.cont(t.lon), p[0], p[1]) <= ring + 0.5 ? `On land: a boat lays it from the sea within ${ring} nm of it.`
    : `On land, with no sea within ${ring} nm: no submarine can reach it.`;
}

// A field of "ai" set (undefined: taken out). An "ai" block the campaign has keeps its place and its other keys; none yet, one is made with
// this key alone (AiDefinition reads every key left out as its default). ((P2c review) The last key taken out takes the block with it, in the
// same step: an empty "ai" is every default.)
function setAi(key, value, label) {
  const C = model.C, a = C.ai && typeof C.ai === 'object' ? C.ai : null;
  if (!a) return value === undefined ? false : model.set(C, 'ai', { [key]: value }, label);
  if (value === undefined && has(a, key) && Object.keys(a).length === 1) return model.set(C, 'ai', undefined, label);
  return model.set(a, key, value, label);
}

function seedBlock() {
  const C = model.C, seed = typeof C.seed === 'string' ? C.seed : '';
  // (CampaignDefinition.Seed: "seed", else the name when it is blank.)
  return `
      <div class="field"><label>Random seed</label><input type="text" data-key="seed" value="${esc(seed)}" placeholder="its name (none set)"></div>
      <div class="note sub">Every random draw starts from it: weather, supply, convoys, intelligence, the AI. ${seed.trim() ? `Set: renaming the campaign keeps today's draws.` : `None set: the campaign's name, so a rename gives new draws.`}</div>
      ${seed.trim() ? '' : `<button class="btn" data-act="keepDraws" title="Writes the campaign's name in as its seed: a rename keeps today's draws">${SEED_KEEP}</button>`}
      ${tick('comingSoon', 'Coming soon: listed greyed, cannot be started', C.comingSoon === true)}`;
}

function aiBlock() {
  const C = model.C, a = ai(), add = S.setupAdd && S.setupAdd.side === 'ai' ? S.setupAdd.what : null;
  const from = Array.isArray(a.crossFrom) ? a.crossFrom : [], to = Array.isArray(a.crossTo) ? a.crossTo : [];
  const regions = (model.regions && model.regions.regions) || [], regionName = id => (regions.find(r => r.id === id) || {}).name;
  const baseChip = id => { const b = model.base(id); return `<span class="chip${b ? '' : ' badchip'}"${b ? '' : ' title="No base of this campaign\'s"'}>${esc(b ? b.name : id)} ${chipX('unCross', 'crossFrom|' + id, 'Take it out')}</span>`; };
  const seaChip = id => { const n = regionName(id); return `<span class="chip${n ? '' : ' badchip'}"${n ? '' : ' title="No sea region of this campaign\'s"'}>${esc(n || id)} ${chipX('unCross', 'crossTo|' + id, 'Take it out')}</span>`; };
  let picker = '';
  if (add === 'crossFrom')
    picker = chooser('pickCross', 'crossFrom', (C.bases || []).filter(b => b.kind !== 'AirBase' && !from.includes(b.id)).sort(byName).map(b => [b.id, b.name, model.sideName(b.side)]), S.setupQuery, 'No port or naval base by that name.');
  else if (add === 'crossTo')
    picker = chooser('pickCross', 'crossTo', regions.filter(r => !to.includes(r.id)).map(r => [r.id, r.name || r.id]), S.setupQuery, regions.length ? 'No sea region by that name.' : 'This campaign has no sea regions.');
  const shown = has(a, 'frontLat') ? a.frontLat : '';
  return `
      <h4>Enemy AI</h4>
      ${field('Front latitude', `<span class="withUnit"><input type="number" step="any" data-key="ai.frontLat" value="${esc(shown)}" placeholder="${esc(vocab.frontLatDefault)}"><small>° N · the game's: ${esc(vocab.frontLatDefault)}</small></span>`)}
      <div class="note sub">North of it, one front; south of it, the other (landing ships, landings, air arm). Shown on the globe while its field is in use.</div>
      ${tick('ai.gameMaster', 'Game master: the enemy builds and reinforces', a.gameMaster !== false)}
      ${tick('ai.hold', 'Starts held: attacks nothing until the hold is lifted', a.hold === true)}
      ${field('Crossings from', `<div class="chips">${from.map(baseChip).join('')}<span class="chip add${add === 'crossFrom' ? ' on' : ''}" data-act="addCross" data-arg="crossFrom">+ base</span></div>`)}
      ${add === 'crossFrom' ? picker : ''}
      ${field('Bound for', `<div class="chips">${to.map(seaChip).join('')}${regions.length || add === 'crossTo' ? `<span class="chip add${add === 'crossTo' ? ' on' : ''}" data-act="addCross" data-arg="crossTo">+ sea</span>` : '<span class="value dim">no sea regions</span>'}</div>`)}
      ${add === 'crossTo' ? picker : ''}
      <div class="note sub">The big groups bound for these seas form at these bases and sail across. None: no crossings.</div>`;
}

function tapBlock() {
  const t = model.C.cableTap;
  if (!t || typeof t !== 'object')
    return `
      <h4>Cable tap</h4>
      <div class="note">None: this campaign gives no cable tap order.</div>
      <button class="btn" data-act="addTap" title="A cable the player's submarines can tap, placed where the globe is centred">ADD A CABLE TAP</button>`;
  // (What the game makes of each, tapTitle's comment: a name left out is an empty word in the order's title; a sea left out, "At sea".)
  const named = String(t.name == null ? '' : t.name).trim();
  return `
      <h4>Cable tap</h4>
      ${field('Name', `<input type="text" data-key="tap.name" value="${esc(t.name == null ? '' : t.name)}" placeholder="none">`)}
      <div class="note sub${named ? '' : ' warn'}">The order reads "<span style="white-space:pre">${esc(tapTitle(t.name))}</span>".${named ? '' : ' With no name its title has a gap, and its messages say "the enemy cable".'}</div>
      ${field('Sea', `<input type="text" data-key="tap.sea" value="${esc(t.sea == null ? '' : t.sea)}" placeholder="none: the order says At sea">`)}
      ${field('Place', `<span class="value">${esc(placeText(num(t.lat, 0), num(t.lon, 0)))}<br><small class="dim">drag it on the globe</small></span>`)}
      ${tapLandWords(t) ? `<div class="note sub warn">${esc(tapLandWords(t))}</div>` : ''}
      <div class="btnRow"><button class="btn" data-act="tapStory" title="Its story is the first line of the order's SITUATION">EDIT ITS STORY IN TEXTS</button><button class="btn" data-act="removeTap">REMOVE THE TAP</button></div>`;
}

function labelsBlock() {
  const C = model.C, n = Array.isArray(C.labels) ? C.labels.length : 0;
  // (CampaignDefinition.mapNames: a map names file of the theatre's, or the campaign's own, wins; else "labels".)
  const names = model.mapNames.own ? 'its own map names file' : C.mapNames ? `the "${(mapNamesList().find(m => m[0] === C.mapNames) || [0, C.mapNames])[1]}" map names` : '';
  return `
      <h4>Map labels · ${n}</h4>
      <button class="btn" data-act="openLabels">OPEN THE TABLE</button>
      <div class="note">A table in the Tables window: text, place, size. The game shows these only when no map names file applies. ${names ? `This campaign uses ${esc(names)}, so they are its fallback.` : 'This campaign uses none: the game shows these.'}</div>`;
}

function placesClick(d) {
  const C = model.C;
  // (No tutorial control: a campaign's "tutorial" key stays in its file as it is.)
  if ('tick' in d && d.tick === 'comingSoon') {
    const on = C.comingSoon !== true;
    model.set(C, 'comingSoon', on ? true : undefined, `Coming soon ${on ? 'on' : 'off'}`);
    return true;
  }
  if ('tick' in d && (d.tick === 'ai.gameMaster' || d.tick === 'ai.hold')) {
    const key = d.tick.slice(3), a = ai();
    // (Each written only away from the loader's default, gameMaster true and hold false: back to it, the key goes.)
    if (key === 'gameMaster') { const on = a.gameMaster === false; setAi(key, on ? undefined : false, `The game master ${on ? 'on' : 'off'}`); }
    else { const on = a.hold !== true; setAi(key, on ? true : undefined, on ? 'The enemy starts held' : 'The enemy starts free'); }
    return true;
  }
  switch (d.act) {
    case 'keepDraws':
      model.set(C, 'seed', C.name, 'Keep today\'s draws');
      S.say('The campaign\'s name is now its seed: a rename keeps today\'s weather, supply and AI draws.');
      return true;
    case 'addCross':
      S.setupAdd = S.setupAdd && S.setupAdd.side === 'ai' && S.setupAdd.what === d.arg ? null : { side: 'ai', what: d.arg };
      S.setupQuery = '';
      S.openPanel();
      return true;
    case 'pickCross': case 'unCross': {
      const at = String(d.arg).indexOf('|'), key = String(d.arg).slice(0, at), id = String(d.arg).slice(at + 1);
      const list = Array.isArray(ai()[key]) ? ai()[key] : [], add = d.act === 'pickCross';
      if (add === list.includes(id)) return true;
      const next = add ? list.concat([id]) : list.filter(x => x !== id);
      const what = key === 'crossFrom' ? ((model.base(id) || {}).name || id) : ((((model.regions || {}).regions || []).find(r => r.id === id) || {}).name || id);
      // (An emptied list goes: AiDefinition reads none as no crossings.)
      setAi(key, next.length ? next : undefined, `${key === 'crossFrom' ? 'Crossings from' : 'Crossings bound for'} ${add ? '' : 'no longer '}${what}`);
      if (add) S.setupAdd = null;
      return true;
    }
    case 'addTap':
      addTap();
      return true;
    case 'removeTap':
      model.set(C, 'cableTap', undefined, 'No cable tap');
      S.say('The cable tap is gone, its story with it. Undo brings it back.');
      return true;
    case 'tapStory':
      S.textsAt = 'cableTap';
      S.setTool('texts');
      return true;
    case 'openLabels':
      S.tablesAt = 'labels';
      S.setTool('tables');
      return true;
  }
  return false;
}

function placesChange(key, v, refuse) {
  const C = model.C;
  if (key === 'seed') {
    // (A blank seed is none: CampaignDefinition.Seed takes the name.)
    const s = String(v).trim();
    model.set(C, 'seed', s || undefined, s ? `Seed ${s}` : 'No seed: the name');
    return true;
  }
  if (key === 'ai.frontLat') {
    const s = String(v).trim(), n = Number(s);
    if (s !== '' && !isFinite(n)) return refuse('The front latitude is a number of degrees.');
    setAi('frontLat', s === '' ? undefined : n, s === '' ? 'The front at the game\'s latitude' : `The front at ${n}°`);
    if (S.frontLine != null) S.frontLine = frontLat();
    return true;
  }
  const t = C.cableTap;
  if (!t || typeof t !== 'object') return false;
  if (key === 'tap.name' || key === 'tap.sea') {
    // (Left out, the game says "enemy" and "At sea".)
    const k = key.slice(4), s = String(v).trim();
    model.edit(t, `The cable tap's ${k === 'name' ? 'name' : 'sea'}`, o => { if (s) o[k] = s; else delete o[k]; });
    return true;
  }
  return false;
}

// ((P2c review) A new cable tap: on the sea where the page looks (inside the theatre, else its middle; on land, the nearest open sea within
// 150 nm, else where it looks after all, with Setup's warning: the loader asks only the bounds), its name and sea asked in the page's own
// window and written with its place, one step. `answer`: the answers given already ({ name, sea }: the tests and the bridge), else asked.
export async function addTap(answer) {
  const C = model.C, v = Globe.view, b = C.bounds, inside = R.insideBounds(v.lat, model.cont(v.lon));
  let lat = inside ? v.lat : (b.latMin + b.latMax) / 2, lon = inside ? model.cont(v.lon) : (b.lonMin + b.lonMax) / 2;
  if (isLand(lat, lon)) {
    const p = seaNear(lat, lon, R.insideBounds);
    if (p) [lat, lon] = p;
  }
  lat = Math.round(lat * 100) / 100;
  lon = Math.round(model.cont(lon) * 100) / 100;
  const here = sectorAt(lat, lon, true), seas = ((model.regions && model.regions.regions) || []).map(r => r.name).filter(Boolean);
  if (!answer) {
    const pick = { label: 'Sea', options: [['', 'none: the order says At sea']].concat(seas.map(n => [n, n])), value: here && seas.includes(here.name) ? here.name : '' };
    const name = await ask({ title: 'A cable tap', answers: ['ADD THE TAP', 'CANCEL'],
      text: `It goes ${isLand(lat, lon) ? 'on land, no sea within 150 nm,' : 'on the sea'} at ${placeText(lat, lon)}, to be dragged onto its cable. Its name is the cable's, as the order says it; its story is written in the Texts window.`,
      pick, name: { label: 'Name', value: '', what: 'The order', works: t => ({ shown: `"${tapTitle(t.trim())}"`, refused: '' }) } });
    if (name == null) return;
    answer = { name, sea: pick.value };
  }
  if (C.cableTap) return;          // (one was made while the window was open)
  const tap = {};
  if (String(answer.name || '').trim()) tap.name = String(answer.name).trim();
  if (String(answer.sea || '').trim()) tap.sea = String(answer.sea).trim();
  Object.assign(tap, { lat, lon });
  model.set(C, 'cableTap', tap, 'A cable tap');
  const land = tapLandWords(tap);
  if (land) S.say(`The cable tap is at ${placeText(lat, lon)}, the middle of the view, with no sea within 150 nm. ${land} Drag it onto its cable.`);
  else S.say(`The cable tap is on the sea at ${placeText(lat, lon)}: drag it onto its cable, and write its story in Texts.`);
}

// ((P2c) The cable tap dragged on the globe: inside the theatre (the order is a place of it, Sim/AdmiraltyCableTap), to a hundredth of a degree.)
export function moveTap(lat, lon) {
  const t = model.C.cableTap;
  if (!t || typeof t !== 'object') return;
  if (!R.insideBounds(lat, lon)) return S.say(R.OUTSIDE, true);
  const la = Math.round(lat * 100) / 100, lo = Math.round(model.cont(lon) * 100) / 100;
  model.edit(t, 'Move the cable tap', o => { o.lat = la; o.lon = lo; });
}

const split = arg => { const k = String(arg).indexOf('|'); return [+String(arg).slice(0, k), String(arg).slice(k + 1)]; };

function sideCard(s, i) {
  const C = model.C, add = S.setupAdd && S.setupAdd.side === i ? S.setupAdd.what : null;
  const played = s.comingSoon ? 'soon' : s.aiOnly ? 'ai' : 'player';
  const plays = [['player', 'The player'], ['ai', 'The AI only']].concat(s.comingSoon ? [['soon', 'Coming soon']] : []);
  const mine = countriesOf(s.id);
  let picker = '';
  if (add === 'nation') {
    const other = C.sides.find(x => x !== s) || { nations: [] };
    picker = chooser('pickNation', i, (S.nations || []).filter(n => !(s.nations || []).includes(n)).map(n => [n, nationLabel(n), (other.nations || []).includes(n) ? `${other.name}'s too` : '', nationAliases(n)]), S.setupQuery,
      S.nations && S.nations.length ? 'No nation of the game\'s by that name.' : 'The game\'s nations have not come yet.');
  } else if (add === 'country') {
    const given = C.landNations || {};
    picker = countries.list
      ? chooser('pickCountry', i, countries.list.filter(c => !given[c] || given[c] === R.NEUTRAL).map(c => [c, c]), S.setupQuery, 'No country of the land map\'s by that name, or it is a side\'s already.')
      : `<div class="note">${esc(countries.error ? `The countries did not come: ${countries.error}` : 'Asking the game for its countries…')}</div>`;
  }
  return `
    <h4>Side ${i + 1}</h4>
    <div class="card ${model.colourOfNo(i + 1) === 2 ? 'redb' : 'blueb'}">
      ${field('Name', text(`side.${i}.name`, s.name))}
      ${field('Played by', pick(`side.${i}.played`, plays, played))}
      ${field('Starting points', number(`side.${i}.startingPoints`, s.startingPoints || 0))}
      ${field('Headquarters', text(`side.${i}.hq`, s.hq || ''))}
      ${field('Orders from', text(`side.${i}.command`, s.command || ''))}
      ${field('Newspaper', text(`side.${i}.newspaper`, s.newspaper || ''))}
      <h4>Nations</h4>
      <div class="chips">${(s.nations || []).map(n => `<span class="chip">${esc(nationLabel(n))} ${chipX('unNation', i + '|' + n, 'Take it out')}</span>`).join('')}<span class="chip add${add === 'nation' ? ' on' : ''}" data-act="addNation" data-arg="${i}">+ nation</span></div>
      ${add === 'nation' ? picker : ''}
      <h4>Countries on land · ${mine.length}</h4>
      <div class="chips">${mine.map(c => `<span class="chip">${esc(c)} ${chipX('unCountry', i + '|' + c, 'Take it from the side: neutral ground')}</span>`).join('')}<span class="chip add${add === 'country' ? ' on' : ''}" data-act="addCountry" data-arg="${i}">+ country</span></div>
      ${add === 'country' ? picker : ''}
    </div>`;
}

function sideChange(s, key, v, refuse) {
  const C = model.C, short = s.name;
  switch (key) {
    case 'name': {
      const no = R.sideNameRefused(s, v);
      if (no) return refuse(no);
      model.edit(s, `Rename ${short} ${v.trim()}`, o => { o.name = v.trim(); });
      return true;
    }
    case 'played': {
      const no = R.playedRefused(s, v);
      if (no) return refuse(no);
      model.edit(s, `${short}: ${v === 'ai' ? 'the AI only' : v === 'soon' ? 'coming soon' : 'played'}`, o => {
        if (v === 'ai') o.aiOnly = true; else delete o.aiOnly;
        if (v === 'soon') o.comingSoon = true; else delete o.comingSoon;
      });
      return true;
    }
    case 'startingPoints': {
      const no = R.wholeNumber(v);
      if (no) return refuse(no);
      model.edit(s, `${short}: ${+v} starting points`, o => { o.startingPoints = +v; });
      return true;
    }
    case 'hq': case 'command': case 'newspaper': {
      const t = v.trim(), what = { hq: 'headquarters', command: 'orders from', newspaper: 'newspaper' }[key];
      model.edit(s, `${short}: ${what} ${t || 'the game\'s own'}`, o => { if (t) o[key] = t; else delete o[key]; });
      return true;
    }
  }
  return false;
}

// ---- The theatre ----
// New bounds for the campaign, one undo step, or why not. A box drawn on the globe comes with its longitudes wherever the drag put
// them: it is moved by whole turns next to the bounds the campaign has, so that every longitude in the file stays on the same run.
export function setBounds(box, drawn) {
  const C = model.C, b = C.bounds, mid = (b.lonMin + b.lonMax) / 2, turn = Math.round((mid - (box.lonMin + box.lonMax) / 2) / 360) * 360;
  const next = { latMin: box.latMin, latMax: box.latMax, lonMin: box.lonMin + turn, lonMax: box.lonMax + turn };
  const no = R.theatreRefused(next);
  if (no) return no;
  if (model.edit(b, drawn ? 'Theatre drawn on the globe' : 'Theatre\'s edges', o => Object.assign(o, next))) {
    if (S.theatreDraw && S.theatreDraw.for === 'setup') S.theatreDraw.box = { ...b };
    S.say(`The theatre is now ${edgesText(b)}. Saving makes the land map and the sea sectors again.`);
  }
  return null;
}

// ---- Nations ----
function addNation(i, nation) {
  const s = model.C.sides[i];
  if (!s || (s.nations || []).includes(nation)) return;
  if (!(S.nations || []).includes(nation)) return S.say(`${nationLabel(nation)} is none of the game's nations.`, true);
  // (A side with land gets the game's five starting templates for a nation that has none, as a new campaign's countries do: else no
  // land unit of the nation could be made, and the page has no window for templates.)
  const starters = countriesOf(s.id).length && !hasTemplates(nation);
  model.batch(`${s.name}: ${nationLabel(nation)}`, () => {
    model.edit(s, `${s.name}: ${nationLabel(nation)}`, o => { (o.nations = o.nations || []).push(nation); });
    if (starters) addStarters(nation);
  });
  S.setupAdd = null;
  if (starters) S.say(`${nationLabel(nation)} joins ${s.name}, with starting templates for its five kinds of land unit.`);
}
const hasTemplates = nation => (model.C.divisionTemplates || []).some(t => t && t.nation === nation);
function addStarters(nation) {
  const list = model.list(model.C, 'divisionTemplates', 'Land unit templates');
  for (const t of R.starterTemplates(nation)) model.insert(list, t, `${nationLabel(nation)} ${t.type}`);
}
function dropNation(i, nation) {
  const s = model.C.sides[i];
  if (!s) return;
  const no = R.nationRemoveRefused(s, nation);
  if (no) return S.say(no, true);
  model.edit(s, `${s.name}: no ${nationLabel(nation)}`, o => { o.nations = (o.nations || []).filter(n => n !== nation); });
}

// ---- Countries on land ----
function addCountry(i, country) {
  const C = model.C, s = C.sides[i], given = (C.landNations || {})[country];
  if (!s) return;
  if (given && given !== R.NEUTRAL) return S.say(`${country} belongs to ${model.sideName(given)}: take it from them first.`, true);
  if (countries.list && !countries.list.includes(country)) return S.say(`${country} is no country of the land map's.`, true);
  const starters = (s.nations || []).some(hasTemplates) ? null : (s.nations || [])[0];
  model.batch(`${country} to ${s.name}`, () => {
    if (!C.landNations) model.set(C, 'landNations', {}, 'Countries on land');
    // (The loader wants the hex grid's centre inside the bounds as soon as a country is given: the theatre's middle, where the game's
    // own new campaigns put it, set once and never moved.)
    if (!Array.isArray(C.landGridOrigin)) model.set(C, 'landGridOrigin', [R.snapHalf((C.bounds.latMin + C.bounds.latMax) / 2), R.snapHalf((C.bounds.lonMin + C.bounds.lonMax) / 2)], 'The hex grid\'s centre');
    model.edit(C.landNations, `${country} to ${s.name}`, o => { o[country] = s.id; });
    // (Its land units need a template of one of the side's nations: the first nation gets the starting ones when none of them has any.)
    if (starters) addStarters(starters);
  });
  S.setupAdd = null;
  S.say(`${country} belongs to ${s.name}.${starters ? ` ${nationLabel(starters)} has starting templates for its land units.` : ''} Saving makes the land map again.`);
}

// What stands on a country's land as the land map shows it: bases, key cities, land units, rail stations.
function standingOn(country) {
  const C = model.C, ix = model.index(), out = [];
  const on = (lat, lon) => { if (land.none) return false; const c = cellAt(lat, model.cont(lon)); return c >= 0 && land.countries[land.country[c]] === country; };
  for (const b of C.bases || []) if (on(b.lat, b.lon)) out.push(b.name);
  for (const k of ix.cities) if (on(k.lat, k.lon)) out.push(k.name);
  for (const d of ix.divisions) if (d.at && on(d.at[0], d.at[1])) out.push(d.name);
  for (const n of ix.nodes.values()) if (n.country === country || on(n.lat, n.lon)) out.push(`the station ${n.name}`);
  return [...new Set(out)];
}

// A country taken from its side: neutral ground, closed to both. Refused while the game's loader would refuse it (the land war's own
// entries for it); asked first while something stands on it: on neutral ground there is no hex (a base there is still a port or an
// airfield, but no city of the land war's; a land unit or a station goes on the nearest hex of the war within a few dozen km, or on none).
// A country a rail station names stays in the list as "neutral" (the loader wants a station's country listed); any other is left out.
export async function takeCountry(country) {
  const C = model.C, side = (C.landNations || {})[country];
  if (!side || side === R.NEUTRAL) return S.say(`${country} is neutral already.`);
  const no = R.countryRemoveRefused(country);
  if (no) return S.say(no, true);
  const there = standingOn(country);
  // (Its own land war settings go with it: the loader wants each a side's land. One that holds no more than the country's game nation,
  // as a new campaign writes them, goes without a word; one with settings of the designer's is named in the question.)
  const war = C.landWar || {}, own = (war.countries || {})[country];
  const settings = own ? Object.keys(own).filter(k => k !== 'nation') : [];
  const pools = R.poolsOf(country);
  if (there.length || settings.length || pools.length) {
    // (Its hexes leave the land map as the next bake runs: a saved game forgets what was taken there, as the check says too, EditorSetup.CheckLandMoved.)
    const baked = !land.none && (land.countries || []).includes(country);
    const lose = (settings.length ? ` Its own land war settings (${settings.join(', ')}) go with it.` : '')
      + (pools.length ? ` Its old reinforcement ${pools.length === 1 ? 'list' : 'lists'} (${pools.map(p => p.name).join(', ')}) ${pools.length === 1 ? 'goes' : 'go'} with it: the game makes no troops from ${pools.length === 1 ? 'it' : 'them'} any more.` : '')
      + (baked ? ' Games already saved of this campaign forget the land they took there.' : '');
    const yes = await ask({ title: `${country} to neutral ground`, answers: ['MAKE IT NEUTRAL', 'CANCEL'],
      text: there.length ? `Neutral ground has no hexes of the land war. ${there.length === 1 ? 'This stands' : `These ${there.length} stand`} on ${country}: a base keeps its port or airfield but no city of the land war's; a land unit or a station is put on the nearest hex of the war within a few dozen km, or on none.${lose}`
        : `Neutral ground has no hexes of the land war.${lose}`,
      list: there.slice(0, 12).concat(there.length > 12 ? [`and ${there.length - 12} more`] : []) });
    if (yes !== 0 || (C.landNations || {})[country] !== side) return;
  }
  const named = [...model.index().nodes.values()].some(n => n.country === country);
  model.batch(`${country} to neutral ground`, () => {
    model.edit(C.landNations, `${country} to neutral ground`, o => { if (named) o[country] = R.NEUTRAL; else delete o[country]; });
    if (C.landWar && C.landWar.countries && C.landWar.countries[country]) model.edit(C.landWar.countries, `${country}'s land war settings`, o => { delete o[country]; });
    for (const p of R.poolsOf(country)) model.remove(C.landWar.pools, p, `${p.name}: gone with ${country}`);
  });
  S.say(`${country} is neutral ground. Saving makes the land map again.`);
}
