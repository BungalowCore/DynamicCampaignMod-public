// Notes: pins on the globe, from "you" (the person) or from "agent" (the bridge's note command), as the flat page had them. They are
// not part of the campaign: kept with it in this browser (localStorage, one list a campaign) and never saved into campaign.json. NOTES
// turns on the pinning: a click on the globe opens a box to type in, Enter pins it; a click on a pin reads it, with Remove.

import { model } from './model.js';
import { S, esc } from './state.js';

const $ = id => document.getElementById(id);
const key = () => `dcm-editor-notes-${model.folder}`;
export let notes = [];

model.on(({ kind }) => { if (kind === 'load') loadNotes(); });

function loadNotes() {
  try { notes = JSON.parse(localStorage.getItem(key()) || '[]'); } catch { notes = []; }
  if (!Array.isArray(notes)) notes = [];
  notes = notes.filter(n => n && typeof n.text === 'string' && Number.isFinite(n.lat) && Number.isFinite(n.lon));
  // (A note not the person's is the agent's, whatever older name it was kept under.)
  for (const n of notes) if (n.from !== 'you') n.from = 'agent';
}

function saveNotes() {
  try { localStorage.setItem(key(), JSON.stringify(notes)); } catch { /* the page works without it: the notes last until it closes */ }
}

// The campaign now lives in another folder (Save as my own copy): its notes are kept under that one.
export const keepNotes = saveNotes;

const round = v => Math.round(v * 100) / 100;

export function addNote(from, lat, lon, text) {
  const note = { from, lat: round(lat), lon: round(((lon + 540) % 360) - 180), text: String(text).trim() };
  notes.push(note);
  saveNotes();
  S.redraw();
  return note;
}

export function removeNote(note) {
  notes = notes.filter(n => n !== note);
  saveNotes();
  S.redraw();
}

export function clearNotes(from) {
  const before = notes.length;
  notes = from ? notes.filter(n => n.from !== from) : [];
  saveNotes();
  S.redraw();
  return before - notes.length;
}

// Notes an old edit file carried, those this campaign does not have yet.
export function mergeNotes(list) {
  let n = 0;
  for (const x of Array.isArray(list) ? list : [])
    if (x && typeof x.text === 'string' && Number.isFinite(x.lat) && Number.isFinite(x.lon) && !notes.some(m => m.text === x.text && m.lat === x.lat && m.lon === x.lon)) {
      notes.push({ from: x.from && x.from !== 'you' ? 'agent' : 'you', lat: x.lat, lon: x.lon, text: x.text });
      n++;
    }
  if (n) { saveNotes(); S.redraw(); }
  return n;
}

// ---- The pins, drawn over the globe (draw.js calls this with its canvas and its projection) ----
const COLOUR = { you: '#63b970', agent: '#d5a876' };
export function drawNotes(ctx, project, hits, w, h) {
  if (!notes.length) return;
  ctx.font = '12px Roboto, "Segoe UI", Arial, sans-serif';
  ctx.textBaseline = 'middle';
  for (const n of notes) {
    const p = project(n.lat, n.lon);
    if (!p || p[0] < -200 || p[1] < -40 || p[0] > w + 40 || p[1] > h + 40) continue;
    const [x, y] = p, colour = COLOUR[n.from] || COLOUR.you, lit = S.noteOpen === n;
    ctx.fillStyle = colour;
    ctx.strokeStyle = lit ? '#f0a030' : '#1e1f22';
    ctx.lineWidth = lit ? 2 : 1;
    ctx.beginPath();
    ctx.moveTo(x, y);
    ctx.lineTo(x - 6, y - 12);
    ctx.lineTo(x + 6, y - 12);
    ctx.closePath();
    ctx.fill();
    ctx.stroke();
    // (A long note shows its start on the globe; the whole of it opens on a click.)
    const text = n.text.length > 48 ? n.text.slice(0, 46) + '…' : n.text, tw = ctx.measureText(text).width;
    ctx.fillStyle = 'rgba(30,31,34,.88)';
    ctx.fillRect(x + 8, y - 21, tw + 10, 17);
    ctx.fillStyle = colour;
    ctx.fillText(text, x + 13, y - 12.5);
    hits.push({ x, y: y - 8, r: 12, kind: 'note', ref: n, name: n.from !== 'you' ? 'Note from the agent' : 'Your note', more: text });
  }
}

// ---- The note window: a new note to type, or one to read ----
function place(x, y) {
  const win = $('noteWin'), box = $('map').getBoundingClientRect();
  win.style.left = Math.max(60, Math.min(innerWidth - 290, box.left + x + 14)) + 'px';
  win.style.top = Math.max(62, Math.min(innerHeight - 200, box.top + y - 20)) + 'px';
}

export function closeNote() {
  $('noteWin').classList.remove('open');
  if (S.noteOpen) { S.noteOpen = null; S.redraw(); }
}

// A new note where the globe was clicked (g: the place, with x and y on the map).
export function writeNote(g) {
  S.noteOpen = null;
  $('noteTitle').textContent = 'New note';
  $('noteBody').innerHTML = `<input type="text" id="noteText" placeholder="Type the note, then Enter" maxlength="400">
    <div class="note">Kept in this browser with the campaign, not in the campaign itself.${S.info.host === 'dev' ? ' An agent reads it through the bridge.' : ''}</div>`;
  place(g.x, g.y);
  $('noteWin').classList.add('open');
  const input = $('noteText');
  input.focus();
  input.onkeydown = e => {
    e.stopPropagation();
    if (e.key === 'Escape') closeNote();
    if (e.key === 'Enter') {
      if (input.value.trim()) { addNote('you', g.lat, g.lon, input.value); S.say('Note pinned.'); }
      closeNote();
    }
  };
}

export function readNote(n, x, y) {
  S.noteOpen = n;
  $('noteTitle').textContent = n.from !== 'you' ? 'Note from the agent' : 'Your note';
  $('noteBody').innerHTML = `<div class="from">${n.lat.toFixed(2)}°, ${n.lon.toFixed(2)}°</div><div class="text">${esc(n.text)}</div>
    <div class="answers"><button class="btn" id="noteRemove">REMOVE</button><button class="btn" id="noteDone">CLOSE</button></div>`;
  place(x, y);
  $('noteWin').classList.add('open');
  $('noteRemove').onclick = () => { removeNote(n); closeNote(); S.say('Note removed.'); };
  $('noteDone').onclick = closeNote;
  S.redraw();
}

export function setupNotes() {
  $('noteClose').onclick = closeNote;
}
