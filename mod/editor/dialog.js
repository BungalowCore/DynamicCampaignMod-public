// The page's own questions, in a window like the others (the game's Weather window's shape) over a dimmed page: a question with its
// answers, or a name to type with what it makes worked out under it. One at a time; Esc or the X is the last answer (no), Enter the
// first. The browser's own prompt() and confirm() look like nothing in the game and stop the page while they are open.

import { S, esc } from './state.js';

const $ = id => document.getElementById(id);
let open = null;        // { done(answer), keys(e) } while a question is up

// ask({ title, text, list, pick?, answers: [label, ...] }) -> the index of the answer, or -1 for Esc and the X.
// ask({ title, text, name: { value, label, what, works(text) -> { shown, refused } }, answers }) -> the name typed, or null
// (what: the label of what the name makes, shown under it; a folder unless said; null: no such line).
export function ask(q) {
  if (open) open.done(q.name ? null : -1);
  const win = $('dialog'), veil = $('veil'), answers = q.answers || ['OK'];
  $('dialogTitle').textContent = q.title || '';
  $('dialogBody').innerHTML = (q.text ? `<div class="note">${esc(q.text)}</div>` : '')
    + (q.list && q.list.length ? `<div class="list">${q.list.map(line => `<div>${esc(line)}</div>`).join('')}</div>` : '')
    // ((Campaign editor 1.1, P1) pick: { label, options: [[value, label], ...], value }: one choice to make with the answer; the value
    // chosen is in pick.value when the question is answered.)
    + (q.pick ? `<div class="field"><label>${esc(q.pick.label || '')}</label><select id="dialogPick">${q.pick.options.map(([v, l]) => `<option value="${esc(v)}"${v === q.pick.value ? ' selected' : ''}>${esc(l)}</option>`).join('')}</select></div>` : '')
    + (q.name ? `<div class="field"><label>${esc(q.name.label || 'Name')}</label><input type="text" id="dialogName" value="${esc(q.name.value || '')}"></div>
        ${q.name.what === null ? '' : `<div class="field"><label>${esc(q.name.what || 'Folder')}</label><span class="value" id="dialogShown"></span></div>`}<div class="refused" id="dialogRefused"></div>` : '')
    + `<div class="answers">${answers.map((a, i) => `<button class="btn${i === 0 ? ' main' : ''}" data-answer="${i}">${esc(a)}</button>`).join('')}</div>`;
  win.classList.add('open');
  veil.classList.add('open');
  S.asking = true;
  const input = $('dialogName'), first = win.querySelector('[data-answer="0"]');
  // (The name is worked out again at each key: what it makes, and whether it may be used. A refused one cannot be answered with.)
  const works = () => {
    const w = q.name.works(input.value);
    if ($('dialogShown')) $('dialogShown').textContent = w.shown || '';
    $('dialogRefused').textContent = w.refused || '';
    first.disabled = !!w.refused;
    first.title = w.refused || '';
    return w;
  };
  if (input) { works(); input.oninput = works; input.focus(); input.select(); } else first.focus();
  return new Promise(done => {
    const finish = i => {
      if (open !== state) return;
      open = null;
      if (q.pick && $('dialogPick')) q.pick.value = $('dialogPick').value;
      S.asking = false;
      win.classList.remove('open');
      veil.classList.remove('open');
      done(q.name ? (i === 0 ? input.value.trim() : null) : i);
    };
    const state = { done: () => finish(-1) };
    open = state;
    win.querySelector('.answers').onclick = e => {
      const b = e.target.closest('[data-answer]');
      if (b && !b.disabled) finish(+b.dataset.answer);
    };
    $('dialogClose').onclick = () => finish(-1);
    win.onkeydown = e => {
      e.stopPropagation();
      if (e.key === 'Escape') finish(-1);
      else if (e.key === 'Enter' && (!input || !works().refused) && (e.target === input || e.target.tagName !== 'BUTTON')) { e.preventDefault(); finish(0); }
    };
  });
}

export const asking = () => !!open;
