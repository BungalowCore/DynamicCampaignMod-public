'use strict';
// Saving by hand. Nothing is saved until the user says so: Quicksave (Ctrl+S) writes the edit to one slot in the browser per campaign, dcm-editor-<campaign>, and
// Quickload puts that slot in place of the edit on the page. A page always opens on the campaign as it stands on disk. Export edit and Load edit do the same with a file.
// The slot is an edit (format 2) with savedAt, and orphans when there are any; older autosaves are the same thing, so they load as quicksaves.

let savedBody = null;       // The edit as this page last quicksaved or loaded it.
let exportedBody = null;    // The edit as last exported to a file.
let saveHere = false;       // The slot is this page's own: it quickloaded or quicksaved it. Until then, saving over a slot with work in it asks first.
let slot = null;            // What the slot holds, for the buttons: readSlot().
let orphans = {};
let loadPlan = {};          // What the next load does: { file, what, slot } puts that edit on the campaign, { note } has the last word.

const saveKey = () => `dcm-editor-${data.id}`;

function resetSaveState() {
    orphans = {}; savedBody = null; exportedBody = null; saveHere = false;
}

// --- Orphans -------------------------------------------------------------------------------------------------------------------------

const partCount = p => Object.keys(p?.changed || {}).length + (p?.added?.length || 0) + (p?.removed?.length || 0);
const orphansIn = o => Object.keys(LISTS).reduce((sum, name) => sum + partCount(o[name]), 0) + Object.keys(o.startCells || {}).length + (o.railLinks ? 1 : 0);
const orphanCount = () => orphansIn(orphans);

function addOrphans(left) {
    for (const name of Object.keys(LISTS)) {
        if (!left[name]) continue;
        const have = orphans[name] ||= { changed: {}, added: [], removed: [] };
        Object.assign(have.changed, left[name].changed);
        have.added.push(...(left[name].added || []));
        for (const k of left[name].removed || []) if (!have.removed.includes(k)) have.removed.push(k);
    }
    if (left.startCells) orphans.startCells = { ...orphans.startCells, ...left.startCells };
    if (left.railLinks) orphans.railLinks = left.railLinks;
}

// An edit with the orphans it carries put back in, so each load tries them again: the data may have them by now. The edit's own entries win.
function withOrphans(e) {
    const o = e.orphans;
    if (!isRecord(o)) return e;
    const out = { ...e, railLinks: e.railLinks ?? o.railLinks ?? null };
    if (o.startCells) out.startCells = { ...o.startCells, ...e.startCells };
    for (const name of Object.keys(LISTS)) {
        if (!o[name]) continue;
        const mine = { ...BLANK_LIST, ...e[name] };
        out[name] = { changed: { ...o[name].changed, ...mine.changed }, added: [...(o[name].added || []), ...mine.added], removed: [...(o[name].removed || []), ...mine.removed] };
    }
    return out;
}

function orphanLines() {
    const out = [];
    for (const name of Object.keys(LISTS)) {
        const p = orphans[name];
        if (!p) continue;
        for (const [k, fields] of Object.entries(p.changed || {})) out.push(`${name}: ${k}, changed (${Object.keys(fields).join(', ')})`);
        for (const item of p.added || []) out.push(`${name}: ${item.name || item.id}, added`);
        for (const k of p.removed || []) out.push(`${name}: ${k}, deleted`);
    }
    const painted = Object.keys(orphans.startCells || {}).length;
    if (painted) out.push(`front: ${painted} painted ${painted === 1 ? 'hex' : 'hexes'}`);
    if (orphans.railLinks) out.push('rail: the whole list of lines');
    return out;
}

function showOrphans() {
    const lost = orphanCount(), parts = [];
    if (lost) {
        parts.push(element('div', { className: 'alert skip' }, element('span', { textContent: `${lost} ${lost === 1 ? 'entry' : 'entries'} of this edit match nothing in the campaign. They stay in any quicksave and export.` })));
        parts.push(element('div', { id: 'orphanList', className: 'alertlist' }, ...orphanLines().map(line => element('div', { textContent: line }))));
    }
    $('banner').replaceChildren(...parts);
    if (coast) { size(); redraw(); }
}

// --- Quicksave and Quickload ---------------------------------------------------------------------------------------------------------

const bodyOf = e => JSON.stringify(orphanCount() ? { ...e, orphans } : e);

// The slot: { raw, n, when }, or { raw, broken } when it can't be read as an edit, or null when it is empty.
function readSlot() {
    let raw = null;
    try { raw = localStorage.getItem(saveKey()); } catch { /* blocked storage: no slot */ }
    if (raw === null) return null;
    try {
        const parsed = JSON.parse(raw), today = upgraded(parsed);
        return { raw, n: editCount(today) + orphansIn(parsed.orphans || {}), when: parsed.savedAt ? new Date(parsed.savedAt).toLocaleString() : null };
    } catch (error) { return { raw, broken: error.message }; }
}

const slotText = s => `${s.n} ${s.n === 1 ? 'change' : 'changes'}${s.when ? ` from ${s.when}` : ''}`;

// False when nothing was written. (ask: the agent's commands have no one to answer it.)
function quicksave(ask = confirm) {
    if (!ready) return false;
    const held = readSlot(), n = editCount(edit()) + orphanCount();
    if (held && !saveHere && !ask(held.broken ? `Replace the quicksave, which can't be read, with these ${n} changes?` : `Replace the quicksave (${slotText(held)}) with these ${n} changes?`)) return false;
    const body = bodyOf(edit());
    try { localStorage.setItem(saveKey(), `${body.slice(0, -1)},"savedAt":"${new Date().toISOString()}"}`); }
    catch { say('The browser would not store the quicksave. Use Export edit.'); return false; }
    savedBody = body; saveHere = true; slot = readSlot();
    say(`Quicksaved ${n} ${n === 1 ? 'change' : 'changes'}.`);
    topButtons(n);
    return true;
}

function quickload(ask = confirm) {
    if (!ready) return false;
    const held = readSlot();
    if (!held) { say('There is no quicksave.'); return false; }
    if (held.broken) { say(`The quicksave can't be read: ${held.broken}`); return false; }
    if (unsavedWork() && !ask(`Replace the changes on this page with the quicksave (${slotText(held)})?`)) return false;
    open(data.id, { file: JSON.parse(held.raw), what: 'the quicksave', slot: true });
    return true;
}

// Load edit: the file takes the place of the edit on the page, never joins it. Two together would add what each added, twice.
function loadEdit(e, what) {
    if (!ready) return;
    try { upgraded(e); } catch (error) { return say(error.message); }
    if (unsavedWork() && !confirm(`Replace the changes on this page with ${what}? Undo starts again.`)) return;
    open(data.id, { file: e, what });
}

// --- What a load does ----------------------------------------------------------------------------------------------------------------

function applyLoadPlan(plan) {
    slot = readSlot();
    if (plan.file) {
        if (applyEdit(plan.file)) {
            saveHere = !!plan.slot;
            if (!orphanCount()) say(`Loaded ${plan.what}: ${editCount(edit())} changed.`);
        }
    } else if (slot && !slot.broken && slot.n) say(`There is a quicksave: ${slotText(slot)}. Quickload brings it back.`);
    if (plan.note) say(plan.note);
}

// An edit that passes every check can still break the page: the campaign is then loaded without it.
function loadBroke(plan, error) {
    if (!plan.file) throw error;
    open(data.id, { note: `That edit could not be used: ${error.message}.` });
}

function finishLoadPlan() {
    savedBody = bodyOf(edit());
}

// Whether leaving the page now would lose something.
function unsavedWork() {
    if (!ready) return false;
    const body = bodyOf(edit());
    return body !== savedBody && body !== exportedBody;
}

// Before the page drops its changes for a campaign switch. False when the user stays.
function leaveUnsaved() {
    return !unsavedWork() || confirm(`${C.name} has changes that are not saved. Leave them?`);
}

addEventListener('beforeunload', ev => { if (unsavedWork()) ev.preventDefault(); });

function topButtons(n) {
    const any = n || orphanCount();
    $('export').disabled = !any && !notes.length;
    $('reset').disabled = !any;
    $('undo').disabled = !undoStack.length;
    $('quicksave').disabled = !any;
    $('quickload').disabled = !slot;
    $('quickload').title = !slot ? 'No quicksave yet' : slot.broken ? 'The quicksave can\'t be read' : `Quicksave: ${slotText(slot)}`;
}
