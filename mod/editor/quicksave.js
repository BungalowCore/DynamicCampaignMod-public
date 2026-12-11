// Quicksave and Quickload: nothing is put aside until the person says so, no autosave, one
// slot a campaign in this browser. The slot holds the whole campaign as the page holds it, its sea regions, and when it was put there. Quickload puts it
// in place of the open campaign as one undo step, so undo brings the work back. Writing over a slot this page did not load or make
// asks first: it may hold work from another day or another tab.

import { model, clone } from './model.js';
import { land, ownersChanged } from './maps.js';

const key = () => `dcm-editor-quicksave-${model.folder}`;
let mine = false;       // the slot is this page's own: it quicksaved or quickloaded it since the campaign opened

model.on(({ kind }) => { if (kind === 'load') mine = false; });

// The slot: { when, campaign }, { broken } when it can't be read, or null when it is empty or the browser keeps nothing.
export function slot() {
  let raw = null;
  try { raw = localStorage.getItem(key()); } catch { return null; }
  if (raw === null) return null;
  try {
    const s = JSON.parse(raw);
    if (!s || s.format !== 'dcm-campaign-quicksave' || !s.campaign || !Array.isArray(s.campaign.sides)) throw new Error('it is not a quicksave of this editor');
    return { when: s.savedAt ? new Date(s.savedAt) : null, campaign: s.campaign, regions: s.regions, hullNames: s.hullNames };
  } catch (error) {
    return { broken: error.message };
  }
}

export const slotText = s => !s ? 'Empty' : s.broken ? 'Can\'t be read' : s.when ? s.when.toLocaleString() : 'Kept';

// Puts the campaign in the slot. ask(text) -> Promise<bool> is asked before a slot this page did not make is written over (the agent's
// commands pass one that says no: the person decides). Returns the words for the person; throws when nothing was written.
export async function quicksave(ask) {
  const held = slot();
  if (held && !mine && !(await ask(held.broken ? 'The quicksave slot holds something that can\'t be read. Write over it?'
    : `The quicksave slot holds this campaign as it was on ${slotText(held)}, which this page did not load or make. Write over it?`)))
    throw new Error('The quicksave slot was kept as it was.');
  const when = new Date();
  try {
    // ((P2b fix) Its hull names too: the Tables window edits them, and Setup carries their year with the start.)
    localStorage.setItem(key(), JSON.stringify({ format: 'dcm-campaign-quicksave', version: 1, folder: model.folder, savedAt: when.toISOString(), campaign: model.C, regions: model.regions,
      hullNames: model.hullNames }));
  } catch {
    throw new Error('The browser would not keep the quicksave (its storage is full or blocked). Save the campaign instead.');
  }
  mine = true;
  return `Quicksaved, ${when.toLocaleTimeString()}. Quickload brings the campaign back as it is now.`;
}

// The slot in place of the open campaign, one undo step. The campaign object stays the one the page holds; what is in it is the slot's.
// (Undo puts back the very objects that were there, and redo the very ones the Quickload put in, never copies: the commands before
// and after it in the history hold those objects, and must find them in the campaign when they are undone or done again.)
export function quickload() {
  const held = slot();
  if (!held) throw new Error('There is no quicksave of this campaign.');
  if (held.broken) throw new Error(`The quicksave can't be read: ${held.broken}.`);
  const C = model.C, live = { ...C }, loaded = clone(held.campaign);
  // (The slot brings back what the campaign held, never the name of its sectors' file: a save since may have given it a file of its
  // own, and the old name would point it back at the shared one.)
  if (C.seaRegions === undefined) delete loaded.seaRegions; else loaded.seaRegions = C.seaRegions;
  loaded.bases = loaded.bases || [];
  loaded.forces = loaded.forces || [];
  // (Who holds which hex comes from startCells: every hex painted before or after is worked out again.)
  const painted = c => Object.keys((c.landWar && c.landWar.startCells) || {});
  const ids = [...new Set([...painted(live), ...painted(loaded)])];
  const put = values => {
    for (const k of Object.keys(C)) delete C[k];
    Object.assign(C, values);
    if (!land.none) ownersChanged(ids);
  };
  // (Its sea regions too, when it kept them: a slot from before they were kept leaves the page's as they are.)
  const liveRegions = model.regions, loadedRegions = held.regions === undefined ? liveRegions : clone(held.regions);
  // (And its hull names, when it kept them: a slot from before they were kept leaves the page's.)
  const liveHulls = model.hullNames, loadedHulls = held.hullNames === undefined ? liveHulls : clone(held.hullNames);
  model.run({ label: `Quickload (${slotText(held)})`, do: () => { model.regions = loadedRegions; model.hullNames = loadedHulls; put(loaded); },
    undo: () => { model.regions = liveRegions; model.hullNames = liveHulls; put(live); } });
  mine = true;
  return `Quickloaded the campaign as it was on ${slotText(held)}. Undo brings back what was here.`;
}
