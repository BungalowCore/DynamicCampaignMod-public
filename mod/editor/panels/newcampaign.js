// A new campaign on an empty map (the Campaigns window's "New, on an empty map"): a window of the page's own asking what the game needs
// to make one: its name (and the folder that makes), its start, the two sides' names, nations and countries on land, which side the
// player plays, and its theatre, drawn on the globe as Setup draws one (the window steps aside meanwhile). CREATE asks the host to make
// it (POST /api/new: the game's own loader checks it before anything is written, its land map made) and opens it with the Check window,
// which says in the game's words what it still needs before it can be played.

import { api } from '../api.js';
import { model } from '../model.js';
import { morph } from '../morph.js';
import * as R from '../rules.js';
import { S, esc } from '../state.js';
import { ask } from '../dialog.js';
import { startDrawing, stopDrawing, sizeText, edgesText } from '../theatre.js';
import { field, nationLabel, nationAliases } from './kit.js';
import { countries, askCountries, chooser, focusSearch } from './campaign.js';

const $ = id => document.getElementById(id);
const chipX = (act, arg, what) => `<i class="x" data-act="${act}" data-arg="${esc(arg)}" title="${esc(what)}">×</i>`;
let folderOf = () => ({ refused: 'The page is not ready.' });

// app.js gives the copy window's rules for a folder (the host's own: no "campaigns", at most 40 letters, not taken).
export function setupNew(copyFolder) {
  folderOf = copyFolder;
  S.newRedraw = render;
  const win = $('newWin');
  $('newClose').onclick = () => close();
  win.addEventListener('click', click);
  win.addEventListener('input', input);
  win.addEventListener('change', change);
}

// Opens the window; unsaved work on the open campaign is asked about first (the new campaign opens in its place).
export async function openNew() {
  if (S.newForm) return;
  const n = model.C ? model.changes() : 0;
  if (n && (await ask({ title: 'A new campaign', answers: ['GO ON', 'CANCEL'],
    text: `${String(model.C.name || model.folder).replace(/^DCM /, '')} has ${n} change${n === 1 ? '' : 's'} not saved. The new campaign opens in its place, and ${n === 1 ? 'that change is' : 'they are'} lost unless you save first.` })) !== 0)
    return;
  S.newForm = { name: '', start: '1985-06-01T00:00', sides: [0, 1].map(() => ({ name: '', nations: [], countries: [] })), played: [true, false],
                box: null, add: null, q: '', busy: false, error: '', drawing: false, tablesFrom: '', tablesPicked: false };
  S.newForm.tablesFrom = closestSource(S.newForm.start);
  askCountries();
  $('newWin').classList.add('open');
  render();
  const first = $('newBody').querySelector('[data-nk="name"]');
  if (first) first.focus();
}

export function close() {
  if (S.newForm && S.newForm.busy) return;
  if (S.theatreDraw && S.theatreDraw.for === 'new') stopDrawing();
  S.newForm = null;
  $('newWin').classList.remove('open', 'aside');
  S.say('');
  // (On the start screen, back to the campaign list.)
  if (!model.C && S.showCampaigns) { S.showCampaigns(); S.redraw(); }
}

// ("Tables from": the mod's own campaigns (those that load), by name; the one whose start is nearest the new one's
// is chosen until the person chooses.
const sources = () => (S.campaigns || []).filter(c => !c.mine && c.loads !== false);
const shortName = c => String(c.name || c.folder).replace(/^DCM /, '');
// (The grey line under it, two short lines: the year the copied rows are of; yards name bases, so they come later.)
function tablesNote(folder) {
  const c = sources().find(x => x.folder === folder);
  if (!c) return 'Nothing copied: the shop, ranks and prices<br>start empty in Tables.';
  const year = String(c.start || '').slice(0, 4);
  return `Its shop, ranks and prices for your nations${/^\d{4}$/.test(year) ? ` as of ${year}` : ''}, copied;<br>set shipyards in Tables once you have bases.`;
}
function closestSource(start) {
  const list = sources(), s = R.startOf(start), at = s.refused ? NaN : Date.parse(s.iso);
  if (!list.length) return '';
  if (isNaN(at)) return list[0].folder;
  const far = c => { const t = Date.parse(c.start); return isNaN(t) ? Infinity : Math.abs(t - at); };
  return list.reduce((best, c) => far(c) < far(best) ? c : best).folder;
}

// Esc: the drawing first, then the window.
export function escape() {
  if (!S.newForm) return false;
  if (S.newForm.drawing) doneDrawing(); else close();
  return true;
}

// Why it can't be made yet, in the order a person fills the window, or null. (The host's own rules for POST /api/new, said first.)
function refused(f) {
  const name = f.name.trim();
  const no = R.campaignNameRefused(name);
  if (no) return no;
  const folder = folderOf(name);
  if (folder.refused) return folder.refused;
  const start = R.startOf(f.start);
  if (start.refused) return start.refused;
  if (f.sides.some(s => !s.name.trim())) return 'Name both sides.';
  if (f.sides[0].name.trim().toLowerCase() === f.sides[1].name.trim().toLowerCase()) return 'The two sides need different names.';
  const bare = f.sides.findIndex(s => !s.nations.length);
  if (bare >= 0) return `${f.sides[bare].name.trim()} needs a nation: the game's flags for its ships, aircraft and bases.`;
  if (!f.played.some(Boolean)) return 'One side at least is played: the game starts no campaign with none.';
  if (!f.box) return 'Draw the theatre on the globe.';
  return null;
}

function render() {
  const f = S.newForm, win = $('newWin');
  if (!f) return;
  win.classList.toggle('aside', f.drawing);
  if (f.drawing) {
    morph($('newBody'), `
      <div class="note">Drag the theatre on the globe with the left button, or drag one of its edges; whole half degrees, at least ${R.THEATRE_LEAST} each way. The right button turns the globe, the wheel zooms.</div>
      ${field('Theatre', `<span class="value">${f.box ? esc(edgesText(f.box)) : 'Not drawn yet'}</span>`)}
      ${field('Size', `<span class="value">${f.box ? esc(sizeText(f.box)) : '—'}</span>`)}
      <div class="answers"><button class="btn main" data-act="doneDrawing"${f.box ? '' : ' disabled'}>DONE</button></div>`);
    return;
  }
  const folder = folderOf(f.name.trim()), no = refused(f);
  const sideBlock = (s, i) => {
    const add = f.add && f.add.side === i ? f.add.what : null, other = f.sides[1 - i];
    let picker = '';
    if (add === 'nation')
      picker = chooser('pickNation', i, (S.nations || []).filter(n => !s.nations.includes(n)).map(n => [n, nationLabel(n), other.nations.includes(n) ? `${other.name.trim() || 'the other side'}'s too` : '', nationAliases(n)]), f.q,
        S.nations && S.nations.length ? 'No nation of the game\'s by that name.' : 'The game\'s nations have not come yet.');
    else if (add === 'country')
      picker = countries.list
        ? chooser('pickCountry', i, countries.list.filter(c => !s.countries.includes(c)).map(c => [c, c, other.countries.includes(c) ? `${other.name.trim() || 'the other side'}'s` : '']), f.q, 'No country of the land map\'s by that name.')
        : `<div class="note">${esc(countries.error ? `The countries did not come: ${countries.error}` : 'Asking the game for its countries…')}</div>`;
    return `
      <h4>Side ${i + 1}</h4>
      <div class="card ${i ? 'redb' : 'blueb'}">
        ${field('Name', `<input type="text" data-nk="side.${i}" value="${esc(s.name)}" placeholder="${i ? 'Warsaw Pact' : 'NATO'}">`)}
        <h4>Nations</h4>
        <div class="chips">${s.nations.map(n => `<span class="chip">${esc(nationLabel(n))} ${chipX('unNation', i + '|' + n, 'Take it out')}</span>`).join('')}<span class="chip add" data-act="addNation" data-arg="${i}">+ nation</span></div>
        ${add === 'nation' ? picker : ''}
        <h4>Countries on land · ${s.countries.length}</h4>
        <div class="chips">${s.countries.map(c => `<span class="chip">${esc(c)} ${chipX('unCountry', i + '|' + c, 'Take it out')}</span>`).join('')}<span class="chip add" data-act="addCountry" data-arg="${i}">+ country</span></div>
        ${add === 'country' ? picker : ''}
      </div>`;
  };
  const sideWord = i => esc(f.sides[i].name.trim() || `Side ${i + 1}`);
  morph($('newBody'), `
    <div class="note">A campaign of your own, on an empty map: name it, give it two sides and draw its theatre. The game makes its land map; bases, forces, sea sectors and fleets are yours to place afterwards.</div>
    <h4>The campaign</h4>
    ${field('Its name', `<input type="text" data-nk="name" value="${esc(f.name)}" placeholder="Baltic 1985">`)}
    ${field('Folder', `<span class="value">${esc(folder.shown || '—')}</span>`)}
    ${field('Starts (UTC)', `<input type="datetime-local" data-nk="start" value="${esc(f.start)}">`)}
    ${field('Tables from', `<select data-nk="tablesFrom">${sources().map(c => [c.folder, shortName(c)]).concat([['', 'None, empty']])
      .map(([v, w]) => `<option value="${esc(v)}"${v === f.tablesFrom ? ' selected' : ''}>${esc(w)}</option>`).join('')}</select>`)}
    <div class="note sub">${tablesNote(f.tablesFrom)}</div>
    ${f.sides.map(sideBlock).join('')}
    <div class="note">A country on land belongs to one side; one left out is neutral ground, closed to both.</div>
    <h4>Played by the player</h4>
    <div class="tiles" style="grid-template-columns:1fr 1fr 1fr">
      <div class="tile${f.played[0] && !f.played[1] ? ' on' : ''}" data-act="played" data-arg="0">${sideWord(0)}</div>
      <div class="tile${f.played[1] && !f.played[0] ? ' on' : ''}" data-act="played" data-arg="1">${sideWord(1)}</div>
      <div class="tile${f.played[0] && f.played[1] ? ' on' : ''}" data-act="played" data-arg="both">Either</div></div>
    <div class="note">A side not played is the AI's only.</div>
    <h4>The theatre</h4>
    ${field('Edges', `<span class="value">${f.box ? esc(edgesText(f.box)) : 'Not drawn yet'}</span>`)}
    ${f.box ? field('Size', `<span class="value">${esc(sizeText(f.box))}</span>`) : ''}
    <button class="btn" data-act="draw">DRAW THE THEATRE ON THE GLOBE</button>
    <div class="refused">${esc(f.error || (f.busy ? '' : no || ''))}</div>
    <div class="answers"><button class="btn main" data-act="create"${no || f.busy ? ' disabled' : ''} title="${esc(no || 'The game makes it and its land map')}">${f.busy ? 'MAKING IT…' : 'CREATE'}</button><button class="btn" data-act="cancel">CANCEL</button></div>`);
}

const split = arg => { const k = String(arg).indexOf('|'); return [+String(arg).slice(0, k), String(arg).slice(k + 1)]; };

function click(e) {
  const f = S.newForm, t = e.target.closest('[data-act]');
  if (!f || !t || t.disabled || f.busy) return;
  const d = t.dataset;
  f.error = '';
  switch (d.act) {
    case 'addNation': case 'addCountry': {
      const what = d.act === 'addNation' ? 'nation' : 'country', i = +d.arg;
      f.add = f.add && f.add.side === i && f.add.what === what ? null : { side: i, what };
      f.q = '';
      if (what === 'country') askCountries();
      render();
      focusSearch(f.add ? $('newBody') : null);
      return;
    }
    case 'pickNation': { const [i, n] = split(d.arg); if (!f.sides[i].nations.includes(n)) f.sides[i].nations.push(n); f.add = null; break; }
    case 'unNation': { const [i, n] = split(d.arg); f.sides[i].nations = f.sides[i].nations.filter(x => x !== n); break; }
    case 'pickCountry': {
      const [i, c] = split(d.arg);
      // (A country is one side's: given to this one, the other gives it up.)
      f.sides[1 - i].countries = f.sides[1 - i].countries.filter(x => x !== c);
      if (!f.sides[i].countries.includes(c)) f.sides[i].countries.push(c);
      f.sides[i].countries.sort((a, b) => a.localeCompare(b));
      f.add = null;
      break;
    }
    case 'unCountry': { const [i, c] = split(d.arg); f.sides[i].countries = f.sides[i].countries.filter(x => x !== c); break; }
    case 'played': f.played = d.arg === 'both' ? [true, true] : [d.arg === '0', d.arg === '1']; break;
    case 'draw':
      f.drawing = true;
      f.add = null;
      startDrawing('new', f.box, box => { f.box = onTheMap(box); render(); return null; });
      S.say('Drag the theatre on the globe with the left button; the right button turns the globe.');
      break;
    case 'doneDrawing': doneDrawing(); return;
    case 'create': create(); return;
    case 'cancel': close(); return;
    default: return;
  }
  render();
}

function doneDrawing() {
  const f = S.newForm;
  f.drawing = false;
  stopDrawing();
  S.say(f.box ? `The theatre: ${sizeText(f.box)}.` : '');
  render();
  S.redraw();
}

// The box with its western edge between 180 W and 180 E, the eastern one running on past 180 when it crosses the date line, as the
// game's bounds are written.
function onTheMap(b) {
  const turn = Math.floor((b.lonMin + 180) / 360) * 360;
  return { latMin: b.latMin, latMax: b.latMax, lonMin: b.lonMin - turn, lonMax: b.lonMax - turn };
}

function input(e) {
  const f = S.newForm, t = e.target;
  if (!f) return;
  if ('setupsearch' in t.dataset) { f.q = t.value; render(); return; }
  const key = t.dataset.nk;
  if (!key) return;
  if (key === 'name') f.name = t.value;
  else if (key === 'start') { f.start = t.value; if (!f.tablesPicked) f.tablesFrom = closestSource(f.start); }
  else if (key === 'tablesFrom') { f.tablesFrom = t.value; f.tablesPicked = true; }
  else if (key.startsWith('side.')) f.sides[+key.slice(5)].name = t.value;
  f.error = '';
  render();
}
const change = e => input(e);

async function create() {
  const f = S.newForm, no = refused(f);
  if (no || f.busy) return;
  const name = f.name.trim(), folder = folderOf(name).folder;
  const request = { folder, name, start: R.startOf(f.start).iso, bounds: f.box, tablesFrom: f.tablesFrom || null,
                    sides: f.sides.map((s, i) => ({ name: s.name.trim(), nations: s.nations.slice(), countries: s.countries.slice(), played: f.played[i] })) };
  f.busy = true;
  render();
  S.say('The game is making the campaign and its land map…');
  try {
    const made = await api.newCampaign(request);
    // (The host names it as /api/campaigns lists it: its folder alone, or "mine.<folder>" when one of the mod's has the same folder.)
    let open = made.key || ('mine.' + made.folder);
    try { const list = await api.campaigns(); const c = list.find(x => x.mine && (x.folder === made.key || x.folder === made.folder)); if (c) open = c.folder; } catch { /* the key opens it */ }
    S.leaving = true;
    location.search = '?folder=' + encodeURIComponent(open) + '&made=1';
  } catch (error) {
    f.busy = false;
    f.error = error.status === 404 || error.status === 405 ? 'The editor\'s host can\'t make a new campaign yet.' : error.message;
    S.say(f.error, true);
    render();
  }
}
